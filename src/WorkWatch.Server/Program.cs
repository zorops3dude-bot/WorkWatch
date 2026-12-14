using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);

// The API accepts only small JSON payloads (device registration); keep oversized
// requests from consuming unnecessary memory on this local service.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 16 * 1024);

builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("admin", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// Keep the first milestone local-only. Configure a trusted HTTPS reverse proxy
// before allowing connections from other devices on the company network.
var databasePath = builder.Configuration["WorkWatch:DatabasePath"] ?? "workwatch.db";
var adminKey = builder.Configuration["WorkWatch:AdminKey"];

if (string.IsNullOrWhiteSpace(adminKey) || adminKey.Length < 32 || adminKey.Length > 256)
{
    throw new InvalidOperationException(
        "Set WorkWatch__AdminKey to a random secret between 32 and 256 characters before starting the server.");
}

var connectionString = new SqliteConnectionStringBuilder
{
    DataSource = databasePath
}.ToString();

await using (var connection = new SqliteConnection(connectionString))
{
    await connection.OpenAsync();
    var command = connection.CreateCommand();
    command.CommandText = """
        CREATE TABLE IF NOT EXISTS Devices (
            Id TEXT PRIMARY KEY,
            DisplayName TEXT NOT NULL,
            DeviceTokenHash TEXT NOT NULL,
            CreatedUtc TEXT NOT NULL,
            LastSeenUtc TEXT NULL,
            IsRevoked INTEGER NOT NULL DEFAULT 0,
            RevokedUtc TEXT NULL
        );

        CREATE TABLE IF NOT EXISTS AuditEvents (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            OccurredUtc TEXT NOT NULL,
            EventType TEXT NOT NULL,
            SourceIp TEXT NOT NULL,
            TargetDeviceId TEXT NULL
        );

        CREATE INDEX IF NOT EXISTS IX_AuditEvents_OccurredUtc
        ON AuditEvents (OccurredUtc DESC);
        """;
    await command.ExecuteNonQueryAsync();

    // Upgrade existing prototype databases without deleting registered-device history.
    var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var inspect = connection.CreateCommand();
    inspect.CommandText = "PRAGMA table_info(Devices);";
    await using (var reader = await inspect.ExecuteReaderAsync())
    {
        while (await reader.ReadAsync())
            columns.Add(reader.GetString(1));
    }

    if (!columns.Contains("IsRevoked"))
    {
        var migrate = connection.CreateCommand();
        migrate.CommandText = "ALTER TABLE Devices ADD COLUMN IsRevoked INTEGER NOT NULL DEFAULT 0;";
        await migrate.ExecuteNonQueryAsync();
    }

    if (!columns.Contains("RevokedUtc"))
    {
        var migrate = connection.CreateCommand();
        migrate.CommandText = "ALTER TABLE Devices ADD COLUMN RevokedUtc TEXT NULL;";
        await migrate.ExecuteNonQueryAsync();
    }
}

 
// Prepare the new administrator-account and session tables without changing
// the active shared-key authentication until the complete login migration is ready.
var adminAccountStore = new WorkWatch.Server.Security.AdminAccountStore(connectionString);
var adminSessionStore = new WorkWatch.Server.Security.AdminSessionStore(connectionString);
await adminAccountStore.InitializeAsync();
await adminSessionStore.InitializeAsync();

var app = builder.Build();

// Reject unexpected Host headers to reduce DNS-rebinding risk. The service is
// deliberately local-only and accepts only its documented loopback addresses.
app.Use(async (context, next) =>
{
    var host = context.Request.Host;
    var validHost = (host.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                     host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) &&
                    (host.Port is null || host.Port == 5080);
    if (!validHost)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("Invalid host.");
        return;
    }

    // Browser requests carrying an Origin must be same-origin. This supplements
    // the custom admin header and prevents cross-site browser requests.
    if (context.Request.Headers.TryGetValue("Origin", out var origins) &&
        !Microsoft.Extensions.Primitives.StringValues.IsNullOrEmpty(origins))
    {
        var originText = origins.ToString();
        var expectedOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
        if (!Uri.TryCreate(originText, UriKind.Absolute, out var origin) ||
            !string.Equals(origin.GetLeftPart(UriPartial.Authority), expectedOrigin,
                StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("Cross-origin requests are not allowed.");
            return;
        }
    }

    await next();
});

// Baseline browser security headers. Dashboard JavaScript and CSS are external,
// allowing scripts to run only from this origin. Inline style attributes are avoided.
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
    context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self'; " +
        "img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    context.Response.Headers.CacheControl = "no-store";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();

app.MapGet("/api/health", () => Results.Ok(new
{
    service = "WorkWatch",
    milestone = "device-status-dashboard",
    status = "running"
}));

app.MapPost("/api/devices", async (HttpRequest request) =>
{
    if (!HasAdminKey(request, adminKey))
    {
        await RecordAuditAsync(connectionString, "admin_auth_failed", request);
        return Results.Unauthorized();
    }

    var input = await request.ReadFromJsonAsync<RegisterDeviceRequest>();
    if (input is null || string.IsNullOrWhiteSpace(input.DisplayName))
        return Results.BadRequest(new { error = "A device displayName is required." });

    var displayName = input.DisplayName.Trim();
    if (displayName.Length > 100)
        return Results.BadRequest(new { error = "Display name must be 100 characters or fewer." });

    var id = Guid.NewGuid().ToString("N");
    var deviceToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deviceToken)));

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    var insert = db.CreateCommand();
    insert.CommandText = """
        INSERT INTO Devices (Id, DisplayName, DeviceTokenHash, CreatedUtc, LastSeenUtc)
        VALUES ($id, $name, $hash, $created, NULL);
        """;
    insert.Parameters.AddWithValue("$id", id);
    insert.Parameters.AddWithValue("$name", displayName);
    insert.Parameters.AddWithValue("$hash", tokenHash);
    insert.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
    await insert.ExecuteNonQueryAsync();

    await RecordAuditAsync(connectionString, "device_registered", request, id);

    // The device token is shown only at registration time. Store it securely.
    return Results.Created($"/api/devices/{id}", new
    {
        id,
        displayName,
        deviceToken
    });
}).RequireRateLimiting("admin");

app.MapPost("/api/heartbeat", async (HttpRequest request) =>
{
    var token = GetBearerToken(request);
    if (token is null)
        return Results.Unauthorized();

    var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();

    var update = db.CreateCommand();
    update.CommandText = """
        UPDATE Devices SET LastSeenUtc = $now
        WHERE DeviceTokenHash = $hash AND IsRevoked = 0;
        """;
    update.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
    update.Parameters.AddWithValue("$hash", tokenHash);
    var changed = await update.ExecuteNonQueryAsync();

    if (changed == 1)
        return (IResult)Results.Ok(new { status = "online", lastSeenUtc = DateTimeOffset.UtcNow });

    return Results.Unauthorized();
});

app.MapGet("/api/devices", async (HttpRequest request) =>
{
    if (!HasAdminKey(request, adminKey))
    {
        await RecordAuditAsync(connectionString, "admin_auth_failed", request);
        return Results.Unauthorized();
    }

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    var query = db.CreateCommand();
    query.CommandText = """
        SELECT Id, DisplayName, CreatedUtc, LastSeenUtc
        FROM Devices WHERE IsRevoked = 0 ORDER BY DisplayName;
        """;

    var devices = new List<DeviceStatus>();
    await using var reader = await query.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        DateTimeOffset? lastSeen = reader.IsDBNull(3)
            ? null
            : DateTimeOffset.Parse(reader.GetString(3));

        var online = lastSeen.HasValue &&
            DateTimeOffset.UtcNow - lastSeen.Value <= TimeSpan.FromSeconds(45);

        devices.Add(new DeviceStatus(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2)),
            lastSeen,
            online));
    }

    return Results.Ok(devices);
}).RequireRateLimiting("admin");


app.MapPost("/api/devices/{id}/rotate-token", async (string id, HttpRequest request) =>
{
    if (!HasAdminKey(request, adminKey))
    {
        await RecordAuditAsync(connectionString, "admin_auth_failed", request, id);
        return Results.Unauthorized();
    }

    var newToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    var newHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(newToken)));

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    var rotate = db.CreateCommand();
    rotate.CommandText = """
        UPDATE Devices SET DeviceTokenHash = $hash, LastSeenUtc = NULL
        WHERE Id = $id AND IsRevoked = 0;
        """;
    rotate.Parameters.AddWithValue("$hash", newHash);
    rotate.Parameters.AddWithValue("$id", id);
    var changed = await rotate.ExecuteNonQueryAsync();

    if (changed == 0)
        return Results.NotFound(new { error = "Active device was not found." });

    await RecordAuditAsync(connectionString, "device_token_rotated", request, id);
    return Results.Ok(new { status = "rotated", deviceId = id, deviceToken = newToken });
}).RequireRateLimiting("admin");

app.MapDelete("/api/devices/{id}", async (string id, HttpRequest request) =>
{
    if (!HasAdminKey(request, adminKey))
    {
        await RecordAuditAsync(connectionString, "admin_auth_failed", request, id);
        return Results.Unauthorized();
    }

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    var revoke = db.CreateCommand();
    revoke.CommandText = """
        UPDATE Devices
        SET IsRevoked = 1, RevokedUtc = $revokedUtc
        WHERE Id = $id AND IsRevoked = 0;
        """;
    revoke.Parameters.AddWithValue("$revokedUtc", DateTimeOffset.UtcNow.ToString("O"));
    revoke.Parameters.AddWithValue("$id", id);
    var changed = await revoke.ExecuteNonQueryAsync();

    if (changed == 0)
        return Results.NotFound(new { error = "Device was not found." });

    await RecordAuditAsync(connectionString, "device_revoked", request, id);
    return Results.Ok(new { status = "revoked", deviceId = id });
}).RequireRateLimiting("admin");

app.MapGet("/api/audit", async (HttpRequest request) =>
{
    if (!HasAdminKey(request, adminKey))
    {
        await RecordAuditAsync(connectionString, "admin_auth_failed", request);
        return Results.Unauthorized();
    }

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    var query = db.CreateCommand();
    query.CommandText = """
        SELECT OccurredUtc, EventType, SourceIp, TargetDeviceId
        FROM AuditEvents
        ORDER BY Id DESC
        LIMIT 100;
        """;

    var events = new List<AuditEvent>();
    await using var reader = await query.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        events.Add(new AuditEvent(
            DateTimeOffset.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3)));
    }

    return Results.Ok(events);
}).RequireRateLimiting("admin");


app.MapGet("/api/devices/history", async (HttpRequest request) =>
{
    if (!HasAdminKey(request, adminKey))
    {
        await RecordAuditAsync(connectionString, "admin_auth_failed", request);
        return Results.Unauthorized();
    }

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    var query = db.CreateCommand();
    query.CommandText = """
        SELECT Id, DisplayName, CreatedUtc, LastSeenUtc, RevokedUtc
        FROM Devices WHERE IsRevoked = 1 ORDER BY RevokedUtc DESC;
        """;
    var devices = new List<RevokedDevice>();
    await using var reader = await query.ExecuteReaderAsync();
    while (await reader.ReadAsync())
    {
        devices.Add(new RevokedDevice(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2)),
            reader.IsDBNull(3) ? null : DateTimeOffset.Parse(reader.GetString(3)),
            reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4))));
    }
    return Results.Ok(devices);
}).RequireRateLimiting("admin");

app.Run("http://127.0.0.1:5080");

static async Task RecordAuditAsync(
    string connectionString,
    string eventType,
    HttpRequest request,
    string? targetDeviceId = null)
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();

    var insert = db.CreateCommand();
    insert.CommandText = """
        INSERT INTO AuditEvents (OccurredUtc, EventType, SourceIp, TargetDeviceId)
        VALUES ($occurred, $eventType, $sourceIp, $targetDeviceId);
        """;
    insert.Parameters.AddWithValue("$occurred", DateTimeOffset.UtcNow.ToString("O"));
    insert.Parameters.AddWithValue("$eventType", eventType);
    insert.Parameters.AddWithValue("$sourceIp", request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    insert.Parameters.AddWithValue("$targetDeviceId", (object?)targetDeviceId ?? DBNull.Value);
    await insert.ExecuteNonQueryAsync();
}

static bool HasAdminKey(HttpRequest request, string expected) =>
    request.Headers.TryGetValue("X-WorkWatch-Admin-Key", out var supplied) &&
    CryptographicOperations.FixedTimeEquals(
        Encoding.UTF8.GetBytes(supplied.ToString()),
        Encoding.UTF8.GetBytes(expected));

static string? GetBearerToken(HttpRequest request)
{
    var header = request.Headers.Authorization.ToString();
    return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? header["Bearer ".Length..].Trim()
        : null;
}

record RegisterDeviceRequest(string DisplayName);
record DeviceStatus(
    string Id,
    string DisplayName,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? LastSeenUtc,
    bool Online);
record AuditEvent(
    DateTimeOffset OccurredUtc,
    string EventType,
    string SourceIp,
    string? TargetDeviceId);

record RevokedDevice(
    string Id,
    string DisplayName,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? LastSeenUtc,
    DateTimeOffset? RevokedUtc);
