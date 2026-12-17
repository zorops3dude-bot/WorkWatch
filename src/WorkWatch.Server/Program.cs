using WorkWatch.Server.Security;
using System.Security.Cryptography;
using System.Text;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.Data.Sqlite;

// Create an offline SQLite backup using SQLite's online-backup API.
// This mode refuses to run while the dashboard server is listening.
if (args.Length == 2 && string.Equals(args[0], "--backup-db", StringComparison.OrdinalIgnoreCase))
{
    using (var serverProbe = new TcpClient())
    {
        try
        {
            serverProbe.Connect("127.0.0.1", 5080);
            Console.Error.WriteLine("The normal WorkWatch server is still running. Stop it before creating a backup.");
            Environment.ExitCode = 3;
            return;
        }
        catch (SocketException)
        {
            // No listener is present on the local WorkWatch port.
        }
    }

    var sourcePath = Environment.GetEnvironmentVariable("WorkWatch__DatabasePath") ?? "workwatch.db";
    var destinationPath = Path.GetFullPath(args[1]);
    if (!File.Exists(sourcePath))
    {
        Console.Error.WriteLine("WorkWatch database was not found. No backup was created.");
        Environment.ExitCode = 2;
        return;
    }
    if (string.Equals(Path.GetFullPath(sourcePath), destinationPath, StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine("The backup destination must be different from the live database.");
        Environment.ExitCode = 2;
        return;
    }
    if (File.Exists(destinationPath))
    {
        Console.Error.WriteLine("The backup destination already exists. Choose a new filename; existing backups are never overwritten.");
        Environment.ExitCode = 2;
        return;
    }

    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var sourceConnectionString = new SqliteConnectionStringBuilder { DataSource = sourcePath }.ToString();
        var destinationConnectionString = new SqliteConnectionStringBuilder { DataSource = destinationPath }.ToString();
        await using (var sourceDb = new SqliteConnection(sourceConnectionString))
        await using (var destinationDb = new SqliteConnection(destinationConnectionString))
        {
            await sourceDb.OpenAsync();
            await destinationDb.OpenAsync();
            sourceDb.BackupDatabase(destinationDb);
            var integrity = destinationDb.CreateCommand();
            integrity.CommandText = "PRAGMA integrity_check;";
            var result = (string?)await integrity.ExecuteScalarAsync();
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("SQLite integrity check failed for the new backup.");
        }

        Console.WriteLine($"Database backup created and verified: {destinationPath}");
        return;
    }
    catch (Exception exception)
    {
        try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
        Console.Error.WriteLine($"Database backup failed: {exception.Message}");
        Environment.ExitCode = 1;
        return;
    }
}

if (args.Length > 0 && string.Equals(args[0], "--backup-db", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Usage: WorkWatch.Server.exe --backup-db <new-backup-file-path>");
    Environment.ExitCode = 2;
    return;
}

// Explicit local-console recovery. Stop the normal server before running this mode.
// Device records and the audit trail are preserved; only administrator accounts and
// administrator sessions are cleared so the next normal start can issue setup once.
if (args.Contains("--reset-admin", StringComparer.OrdinalIgnoreCase))
{
    using (var serverProbe = new TcpClient())
    {
        try
        {
            serverProbe.Connect("127.0.0.1", 5080);
            Console.Error.WriteLine("The normal WorkWatch server is still running. Stop it before administrator recovery.");
            Environment.ExitCode = 3;
            return;
        }
        catch (SocketException)
        {
            // No listener is present on the local WorkWatch port.
        }
    }

    var recoveryDatabasePath = Environment.GetEnvironmentVariable("WorkWatch__DatabasePath") ?? "workwatch.db";
    if (!File.Exists(recoveryDatabasePath))
    {
        Console.Error.WriteLine("WorkWatch database was not found. No changes were made.");
        Environment.ExitCode = 2;
        return;
    }

    Console.WriteLine("This will remove all administrator accounts and revoke all administrator sessions.");
    Console.WriteLine("Registered devices and the existing audit history will be preserved.");
    Console.Write("Type RESET ADMIN to continue: ");
    if (!string.Equals(Console.ReadLine(), "RESET ADMIN", StringComparison.Ordinal))
    {
        Console.WriteLine("Recovery cancelled. No changes were made.");
        Environment.ExitCode = 1;
        return;
    }

    var recoveryConnectionString = new SqliteConnectionStringBuilder
    {
        DataSource = recoveryDatabasePath
    }.ToString();
    var recoveryAccounts = new WorkWatch.Server.Security.AdminAccountStore(recoveryConnectionString);
    var recoverySessions = new WorkWatch.Server.Security.AdminSessionStore(recoveryConnectionString);
    await recoveryAccounts.InitializeAsync();
    await recoverySessions.InitializeAsync();

    await using (var recoveryDb = new SqliteConnection(recoveryConnectionString))
    {
        await recoveryDb.OpenAsync();
        var ensureAudit = recoveryDb.CreateCommand();
        ensureAudit.CommandText = """
            CREATE TABLE IF NOT EXISTS AuditEvents (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                OccurredUtc TEXT NOT NULL,
                EventType TEXT NOT NULL,
                SourceIp TEXT NOT NULL,
                TargetDeviceId TEXT NULL
            );
            """;
        await ensureAudit.ExecuteNonQueryAsync();

        using var recoveryTransaction = recoveryDb.BeginTransaction(deferred: false);
        var reset = recoveryDb.CreateCommand();
        reset.Transaction = recoveryTransaction;
        reset.CommandText = """
            DELETE FROM AdminSessions;
            DELETE FROM AdminUsers;
            INSERT INTO AuditEvents (OccurredUtc, EventType, SourceIp, TargetDeviceId)
            VALUES ($occurred, 'admin_recovery_reset', 'local-console', NULL);
            """;
        reset.Parameters.AddWithValue("$occurred", DateTimeOffset.UtcNow.ToString("O"));
        await reset.ExecuteNonQueryAsync();
        recoveryTransaction.Commit();
    }

    Console.WriteLine("Administrator accounts and sessions were reset.");
    Console.WriteLine("Restart WorkWatch normally. A new one-time setup secret will appear in the server console.");
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Network access is opt-in. Without all LAN settings, Kestrel binds only to loopback HTTP.
var lanCertificatePath = Environment.GetEnvironmentVariable("WorkWatch__LanCertificatePath");
var lanCertificatePassword = Environment.GetEnvironmentVariable("WorkWatch__LanCertificatePassword");
var lanHostNames = (Environment.GetEnvironmentVariable("WorkWatch__LanHostNames") ?? string.Empty)
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var lanSettingsProvided = !string.IsNullOrWhiteSpace(lanCertificatePath) ||
                          !string.IsNullOrWhiteSpace(lanCertificatePassword) ||
                          lanHostNames.Length > 0;
var lanMode = !string.IsNullOrWhiteSpace(lanCertificatePath) &&
              !string.IsNullOrWhiteSpace(lanCertificatePassword) &&
              lanHostNames.Length > 0;
if (lanSettingsProvided && !lanMode)
    throw new InvalidOperationException("LAN mode requires a PFX path, PFX password, and explicit allowed host names.");
if (lanMode && !File.Exists(lanCertificatePath))
    throw new FileNotFoundException("The configured WorkWatch LAN TLS certificate was not found.", lanCertificatePath);

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 16 * 1024;
    if (lanMode)
        options.ListenAnyIP(5080, listen => listen.UseHttps(lanCertificatePath!, lanCertificatePassword));
    else
        options.ListenLocalhost(5080);
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("admin", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("tv-pair", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("device", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// Keep the first milestone local-only. Configure a trusted HTTPS reverse proxy
// before allowing connections from other devices on the company network.
var databasePath = builder.Configuration["WorkWatch:DatabasePath"] ?? "workwatch.db";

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

 
// Initialize individual administrator accounts and server-side sessions.
// The former shared-key authentication path has been retired.
var adminAccountStore = new WorkWatch.Server.Security.AdminAccountStore(connectionString);
var adminSessionStore = new WorkWatch.Server.Security.AdminSessionStore(connectionString);
var screenShareCoordinator = new WorkWatch.Server.Security.ScreenShareCoordinator();
var tvControlCoordinator = new WorkWatch.Server.Security.TvControlCoordinator();
var tvPairingCoordinator = new WorkWatch.Server.Security.TvPairingCoordinator();
var transferRoot = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!, "tv-transfers");
var tvTransferCoordinator = new WorkWatch.Server.Security.TvTransferCoordinator(transferRoot);
await adminAccountStore.InitializeAsync();
await adminSessionStore.InitializeAsync();
await adminSessionStore.DeleteExpiredAsync();

var setupSecret = await adminAccountStore.HasAnyAdministratorAsync()
    ? null
    : WorkWatch.Server.Security.OneTimeSetupSecret.Create();
if (setupSecret is not null)
{
    Console.WriteLine();
    Console.WriteLine("WorkWatch first-run administrator setup secret (displayed once for this server run):");
    Console.WriteLine(setupSecret.Secret);
    Console.WriteLine("Open the dashboard on this PC to create the first administrator.");
    Console.WriteLine();
}

var app = builder.Build();

// Discovery is disabled for the default loopback-only server. It advertises
// only the HTTPS hostname; pairing and all data still use verified HTTPS.
if (lanMode)
{
    var discoveryHost = lanHostNames.FirstOrDefault(host =>
        System.Net.IPAddress.TryParse(host, out var address) && !System.Net.IPAddress.IsLoopback(address))
        ?? lanHostNames.FirstOrDefault(host =>
            !host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            !host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase));
    if (string.IsNullOrWhiteSpace(discoveryHost))
    {
        app.Logger.LogInformation("TV discovery is disabled because this LAN configuration has no non-loopback host name.");
    }
    else
    {
        var discovery = new WorkWatch.Server.Security.TvDiscoveryService(
            discoveryHost, app.Services.GetRequiredService<ILogger<WorkWatch.Server.Security.TvDiscoveryService>>());
        _ = Task.Run(() => discovery.RunAsync(app.Lifetime.ApplicationStopping));
    }
}

// Reject unexpected Host headers to reduce DNS-rebinding risk. The service is
// deliberately local-only and accepts only its documented loopback addresses.
app.Use(async (context, next) =>
{
    var host = context.Request.Host;
    var isLoopbackHost = host.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                         host.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    var isConfiguredLanHost = lanMode &&
        lanHostNames.Contains(host.Host, StringComparer.OrdinalIgnoreCase);
    var validHost = (isLoopbackHost || isConfiguredLanHost) &&
                    (host.Port is null || host.Port == 5080) &&
                    (!lanMode || context.Request.IsHttps);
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
        "img-src 'self' data: blob:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    context.Response.Headers.CacheControl = "no-store";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
// Every device-management and audit endpoint requires an active administrator
// session. Mutations additionally require a same-origin CSRF token.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/screen-share/device/sessions") &&
        context.Request.Path.Value?.EndsWith("/frame", StringComparison.OrdinalIgnoreCase) == true)
    {
        var bodyLimit = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false })
            bodyLimit.MaxRequestBodySize = ScreenShareCoordinator.MaximumFrameBytes;
    }
    if (context.Request.Path.StartsWithSegments("/api/tv-connect/transfers"))
    {
        var bodyLimit = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false })
            bodyLimit.MaxRequestBodySize = TvTransferCoordinator.MaximumFileBytes + 1024 * 1024;
    }
    await next();
});

app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var isAdminApi = path.StartsWithSegments("/api/devices") ||
                     path.StartsWithSegments("/api/audit") ||
                     path.StartsWithSegments("/api/admin-users") ||
                     path.StartsWithSegments("/api/screen-share/sessions") ||
                     path.StartsWithSegments("/api/tv-control/sessions") ||
                     path.StartsWithSegments("/api/tv-connect/pairing-codes") ||
                     path.StartsWithSegments("/api/tv-connect/transfers");
    if (!isAdminApi)
    {
        await next();
        return;
    }

    var sessionToken = context.Request.Cookies["ww_admin_session"];
    var userId = sessionToken is null
        ? null
        : await adminSessionStore.GetAdminUserIdAsync(sessionToken, cancellationToken: context.RequestAborted);
    var account = userId is null
        ? null
        : await adminAccountStore.FindByIdAsync(userId, context.RequestAborted);

    if (account is null || account.IsDisabled ||
        (account.Role != "Administrator" && account.Role != "ReadOnly"))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    context.Items["WorkWatch.AdminAccount"] = account;
    if ((path.StartsWithSegments("/api/admin-users") || path.StartsWithSegments("/api/screen-share/sessions") ||
         path.StartsWithSegments("/api/tv-control/sessions") ||
         path.StartsWithSegments("/api/tv-connect/pairing-codes") ||
         path.StartsWithSegments("/api/tv-connect/transfers")) && account.Role != "Administrator")
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    if (!HttpMethods.IsGet(context.Request.Method))
    {
        if (account.Role != "Administrator")
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!HasSameOrigin(context.Request) || !HasValidCsrf(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }

    await next();
});


// First-run setup and individual administrator sessions.
app.MapGet("/api/auth/status", async () => Results.Ok(new
{
    setupRequired = !await adminAccountStore.HasAnyAdministratorAsync()
}));

app.MapPost("/api/auth/setup", async (HttpRequest request) =>
{
    if (!HasSameOrigin(request))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (setupSecret is null || await adminAccountStore.HasAnyAdministratorAsync())
        return Results.Conflict(new { error = "Initial administrator setup is already complete." });

    var input = await request.ReadFromJsonAsync<SetupAdministratorRequest>();
    if (input is null || !IsValidUsername(input.Username) ||
        input.Password is null || input.Password.Length is < 12 or > 256 ||
        !setupSecret.TryConsume(input.SetupSecret))
        return Results.BadRequest(new { error = "Setup details or one-time setup secret are invalid." });

    bool created;
    try
    {
        created = await adminAccountStore.TryCreateFirstAdministratorAsync(input.Username, input.Password);
    }
    catch (ArgumentException)
    {
        return Results.BadRequest(new { error = "Choose a valid username and password." });
    }

    if (!created)
        return Results.Conflict(new { error = "An administrator account already exists." });

    var account = await adminAccountStore.FindByUsernameAsync(input.Username);
    if (account is null)
        return Results.Problem("Administrator account was created but could not be loaded.");

    var session = await adminSessionStore.CreateAsync(account.Id, TimeSpan.FromHours(12));
    var csrfToken = CreateCsrfToken();
    SetAdminCookies(request, session.Token, session.ExpiresUtc, csrfToken);
    await RecordAuditAsync(connectionString, "admin_account_created", request);
    await RecordAuditAsync(connectionString, "admin_signed_in", request);
    return Results.Ok(new { username = account.Username, role = account.Role, csrfToken });
}).RequireRateLimiting("auth");

app.MapPost("/api/auth/login", async (HttpRequest request) =>
{
    if (!HasSameOrigin(request))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var input = await request.ReadFromJsonAsync<AdministratorLoginRequest>();
    if (input is null || string.IsNullOrWhiteSpace(input.Username) ||
        input.Password is null || input.Username.Length > 64 || input.Password.Length > 256)
    {
        await RecordAuditAsync(connectionString, "admin_sign_in_failed", request);
        return Results.Unauthorized();
    }

    WorkWatch.Server.Security.AdminAccountRecord? account;
    try
    {
        account = await adminAccountStore.AuthenticateAsync(input.Username, input.Password);
    }
    catch (ArgumentException)
    {
        account = null;
    }
    if (account is null)
    {
        await RecordAuditAsync(connectionString, "admin_sign_in_failed", request);
        return Results.Unauthorized();
    }

    // Rotate any existing browser session on successful re-authentication so
    // an older cookie from this browser cannot remain usable.
    var previousSessionToken = request.Cookies["ww_admin_session"];
    if (!string.IsNullOrEmpty(previousSessionToken) &&
        await adminSessionStore.RevokeAsync(previousSessionToken))
    {
        await RecordAuditAsync(connectionString, "admin_session_replaced", request);
    }

    var session = await adminSessionStore.CreateAsync(account.Id, TimeSpan.FromHours(12));
    var csrfToken = CreateCsrfToken();
    SetAdminCookies(request, session.Token, session.ExpiresUtc, csrfToken);
    await RecordAuditAsync(connectionString, "admin_signed_in", request);
    return Results.Ok(new { username = account.Username, role = account.Role, csrfToken });
}).RequireRateLimiting("auth");

app.MapGet("/api/auth/session", async (HttpRequest request) =>
{
    var token = request.Cookies["ww_admin_session"];
    var userId = token is null ? null : await adminSessionStore.GetAdminUserIdAsync(token);
    var account = userId is null ? null : await adminAccountStore.FindByIdAsync(userId);
    if (account is null || account.IsDisabled)
    {
        ClearAdminCookies(request);
        return Results.Unauthorized();
    }

    var csrfToken = request.Cookies["ww_csrf"];
    if (string.IsNullOrEmpty(csrfToken))
    {
        csrfToken = CreateCsrfToken();
        SetCsrfCookie(request, csrfToken);
    }
    return Results.Ok(new { username = account.Username, role = account.Role, csrfToken });
});

app.MapPost("/api/auth/logout", async (HttpRequest request) =>
{
    if (!HasSameOrigin(request) || !HasValidCsrf(request))
        return Results.StatusCode(StatusCodes.Status403Forbidden);

    var token = request.Cookies["ww_admin_session"];
    if (!string.IsNullOrEmpty(token))
    {
        if (await adminSessionStore.RevokeAsync(token))
            await RecordAuditAsync(connectionString, "admin_signed_out", request);
    }
    ClearAdminCookies(request);
    return Results.Ok(new { status = "signed_out" });
}).RequireRateLimiting("admin");


app.MapGet("/api/admin-users", async () =>
{
    var accounts = await adminAccountStore.ListAsync();
    return Results.Ok(accounts.Select(account => new
    {
        id = account.Id,
        username = account.Username,
        role = account.Role,
        createdUtc = account.CreatedUtc,
        isDisabled = account.IsDisabled
    }));
}).RequireRateLimiting("admin");

app.MapPost("/api/admin-users", async (CreateAdministratorRequest input, HttpRequest request) =>
{
    if (!IsValidUsername(input.Username) || input.Password is null ||
        input.Password.Length is < 12 or > 256 ||
        input.Role is not ("Administrator" or "ReadOnly"))
        return Results.BadRequest(new { error = "Enter a valid username, a password of 12–256 characters, and a permitted role." });

    try
    {
        var account = await adminAccountStore.CreateAsync(input.Username, input.Password, input.Role);
        await RecordAuditAsync(connectionString, "admin_account_created", request, account.Id);
        return Results.Created($"/api/admin-users/{account.Id}", new
        {
            id = account.Id,
            username = account.Username,
            role = account.Role,
            createdUtc = account.CreatedUtc,
            isDisabled = false
        });
    }
    catch (ArgumentException)
    {
        return Results.BadRequest(new { error = "Choose a valid username, password, and role." });
    }
    catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
    {
        return Results.Conflict(new { error = "That username is already in use." });
    }
}).RequireRateLimiting("admin");

app.MapDelete("/api/admin-users/{id}", async (string id, HttpRequest request) =>
{
    var actor = request.HttpContext.Items["WorkWatch.AdminAccount"] as WorkWatch.Server.Security.AdminAccountRecord;
    if (actor is null)
        return Results.Unauthorized();

    try
    {
        var disabled = await adminAccountStore.DisableAsync(id, actor.Id, request.HttpContext.RequestAborted);
        if (!disabled)
            return Results.NotFound(new { error = "Active account was not found." });

        var revokedSessions = await adminSessionStore.RevokeAllForAdminAsync(id, cancellationToken: request.HttpContext.RequestAborted);
        await RecordAuditAsync(connectionString, "admin_account_disabled", request, id);
        return Results.Ok(new { status = "disabled", revokedSessions });
    }
    catch (InvalidOperationException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
}).RequireRateLimiting("admin");


// TV Connect pairing: an administrator creates a short-lived code in the dashboard.
app.MapPost("/api/tv-connect/pairing-codes", async (HttpRequest request) =>
{
    var pairing = tvPairingCoordinator.Create();
    await RecordAuditAsync(connectionString, "tv_pairing_code_created", request);
    return Results.Ok(new { code = pairing.Code, expiresUtc = pairing.ExpiresUtc });
}).RequireRateLimiting("admin");

// PC-to-TV file transfer. Uploads are administrator-only, limited to 100 MB,
// stored under generated names, and scoped to the paired TV device.
app.MapPost("/api/tv-connect/transfers/{deviceId}", async (string deviceId, HttpRequest request) =>
{
    var deviceExists = await IsActiveDeviceAsync(deviceId, connectionString, request.HttpContext.RequestAborted);
    if (!deviceExists)
        return Results.NotFound(new { error = "The paired device was not found or has been revoked." });

    if (!request.HasFormContentType)
        return Results.BadRequest(new { error = "Upload a file using multipart/form-data." });

    var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
    var file = form.Files.GetFile("file");
    if (file is null)
        return Results.BadRequest(new { error = "Choose a file to send." });
    try
    {
        var transfer = await tvTransferCoordinator.AddAsync(deviceId, file, request.HttpContext.RequestAborted);
        await RecordAuditAsync(connectionString, "tv_file_queued", request, deviceId);
        return Results.Created($"/api/tv-connect/transfers/{transfer.Id}", transfer);
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
}).RequireRateLimiting("admin");

app.MapGet("/api/tv-connect/device/transfers", async (HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    return deviceId is null
        ? Results.Unauthorized()
        : Results.Ok(tvTransferCoordinator.GetPending(deviceId));
}).RequireRateLimiting("device");

app.MapGet("/api/tv-connect/device/transfers/{transferId}/download", async (string transferId, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null)
        return Results.Unauthorized();
    var transfer = tvTransferCoordinator.OpenRead(deviceId, transferId);
    if (transfer is null)
        return Results.NotFound();
    return Results.File(transfer.Value.Content, "application/octet-stream",
        transfer.Value.Info.FileName, enableRangeProcessing: false);
}).RequireRateLimiting("device");

app.MapPost("/api/tv-connect/device/transfers/{transferId}/complete", async (string transferId, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null)
        return Results.Unauthorized();
    if (!tvTransferCoordinator.Complete(deviceId, transferId))
        return Results.NotFound();
    await RecordAuditAsync(connectionString, "tv_file_received", request, deviceId);
    return Results.Ok(new { status = "received" });
}).RequireRateLimiting("device");

// The TV companion redeems the one-time code. The returned device token is shown
// only once and must be stored by the companion using Android Keystore-backed storage.
app.MapPost("/api/tv-connect/pair", async (TvPairRequest input, HttpRequest request) =>
{
    if (input is null || string.IsNullOrWhiteSpace(input.DisplayName) ||
        input.DisplayName.Trim().Length > 100 || !tvPairingCoordinator.TryConsume(input.PairingCode))
        return Results.BadRequest(new { error = "The pairing code is invalid, expired, or already used." });

    var displayName = input.DisplayName.Trim();
    var id = Guid.NewGuid().ToString("N");
    var deviceToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deviceToken)));

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(request.HttpContext.RequestAborted);
    var insert = db.CreateCommand();
    insert.CommandText = """
        INSERT INTO Devices (Id, DisplayName, DeviceTokenHash, CreatedUtc, LastSeenUtc)
        VALUES ($id, $name, $hash, $created, NULL);
        """;
    insert.Parameters.AddWithValue("$id", id);
    insert.Parameters.AddWithValue("$name", displayName);
    insert.Parameters.AddWithValue("$hash", tokenHash);
    insert.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O"));
    await insert.ExecuteNonQueryAsync(request.HttpContext.RequestAborted);

    await RecordAuditAsync(connectionString, "tv_companion_paired", request, id);
    return Results.Ok(new { id, displayName, deviceToken });
}).RequireRateLimiting("tv-pair");

app.MapPost("/api/screen-share/sessions", async (CreateScreenShareRequest input, HttpRequest request) =>
{
    if (string.IsNullOrWhiteSpace(input.DeviceId) || input.DeviceId.Length > 128)
        return Results.BadRequest(new { error = "A valid device ID is required." });

    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync();
    var lookup = db.CreateCommand();
    lookup.CommandText = "SELECT DisplayName FROM Devices WHERE Id = $id AND IsRevoked = 0;";
    lookup.Parameters.AddWithValue("$id", input.DeviceId);
    var deviceName = await lookup.ExecuteScalarAsync() as string;
    if (deviceName is null)
        return Results.NotFound(new { error = "Active device was not found." });

    var session = screenShareCoordinator.Create(input.DeviceId, deviceName);
    if (session is null)
        return Results.Conflict(new { error = "A screen-sharing request is already pending or active for this device." });

    await RecordAuditAsync(connectionString, "screen_share_requested", request, input.DeviceId);
    return Results.Created($"/api/screen-share/sessions/{session.Id}", session);
}).RequireRateLimiting("admin");

app.MapGet("/api/screen-share/sessions/{id}", (string id) =>
{
    var session = screenShareCoordinator.GetSession(id);
    return session is null ? (IResult)Results.NotFound() : Results.Ok(session);
}).RequireRateLimiting("admin");

app.MapGet("/api/screen-share/sessions/{id}/frame", (string id, HttpResponse response) =>
{
    response.Headers.CacheControl = "no-store";
    var frame = screenShareCoordinator.GetLatestFrame(id);
    return frame is null ? (IResult)Results.NoContent() : Results.File(frame, "image/jpeg");
}).RequireRateLimiting("admin");

app.MapPost("/api/screen-share/sessions/{id}/stop", async (string id, HttpRequest request) =>
{
    var session = screenShareCoordinator.GetSession(id);
    if (session is null || !screenShareCoordinator.StopByAdministrator(id))
        return Results.Conflict(new { error = "The screen-sharing session is no longer active." });
    await RecordAuditAsync(connectionString, "screen_share_stopped_by_administrator", request, session.DeviceId);
    return Results.Ok(new { status = "stopped" });
}).RequireRateLimiting("admin");

// TV remote control: separate short-lived session, approved on the TV itself.
// Commands are allow-listed and are never shell/ADB commands.
app.MapPost("/api/tv-control/sessions", async (CreateTvControlRequest input, HttpRequest request) =>
{
    if (string.IsNullOrWhiteSpace(input.DeviceId) || input.DeviceId.Length > 128)
        return Results.BadRequest(new { error = "A valid device ID is required." });
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(request.HttpContext.RequestAborted);
    var lookup = db.CreateCommand();
    lookup.CommandText = "SELECT DisplayName FROM Devices WHERE Id = $id AND IsRevoked = 0;";
    lookup.Parameters.AddWithValue("$id", input.DeviceId);
    var deviceName = await lookup.ExecuteScalarAsync(request.HttpContext.RequestAborted) as string;
    if (deviceName is null) return Results.NotFound(new { error = "Active paired TV was not found." });
    var session = tvControlCoordinator.Create(input.DeviceId, deviceName);
    if (session is null) return Results.Conflict(new { error = "A TV control request is already pending or active." });
    await RecordAuditAsync(connectionString, "tv_control_requested", request, input.DeviceId);
    return Results.Created($"/api/tv-control/sessions/{session.Id}", session);
}).RequireRateLimiting("admin");

app.MapGet("/api/tv-control/sessions/{id}", (string id) =>
{
    var session = tvControlCoordinator.Get(id);
    return session is null ? (IResult)Results.NotFound() : Results.Ok(session);
}).RequireRateLimiting("admin");

app.MapPost("/api/tv-control/sessions/{id}/commands", (string id, TvControlCommandRequest input) =>
{
    if (!tvControlCoordinator.Enqueue(id, input.Action ?? "", input.X, input.Y,
            input.EndX, input.EndY, input.DurationMs, input.Text, out var error))
        return Results.Conflict(new { error });
    return Results.Accepted($"/api/tv-control/sessions/{id}", new { status = "queued" });
}).RequireRateLimiting("admin");

app.MapPost("/api/tv-control/sessions/{id}/stop", async (string id, HttpRequest request) =>
{
    var session = tvControlCoordinator.Get(id);
    if (session is null || !tvControlCoordinator.StopByAdministrator(id))
        return Results.Conflict(new { error = "The TV control session is no longer active." });
    await RecordAuditAsync(connectionString, "tv_control_stopped_by_administrator", request, session.DeviceId);
    return Results.Ok(new { status = "stopped" });
}).RequireRateLimiting("admin");

app.MapGet("/api/tv-control/device/pending", async (HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null) return Results.Unauthorized();
    var pending = tvControlCoordinator.GetPending(deviceId);
    return pending is null ? (IResult)Results.NoContent() : Results.Ok(pending);
}).RequireRateLimiting("device");

app.MapPost("/api/tv-control/device/sessions/{id}/decision", async
    (string id, TvControlDecisionRequest input, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null) return Results.Unauthorized();
    if (!tvControlCoordinator.Decide(id, deviceId, input.SessionToken, input.Accept))
        return Results.Conflict(new { error = "The TV control request expired or is no longer pending." });
    await RecordAuditAsync(connectionString,
        input.Accept ? "tv_control_approved_on_tv" : "tv_control_declined_on_tv", request, deviceId);
    return Results.Ok(new { status = input.Accept ? "active" : "declined" });
}).RequireRateLimiting("device");

app.MapGet("/api/tv-control/device/sessions/{id}/commands", async (string id, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null) return Results.Unauthorized();
    var token = request.Headers["X-WorkWatch-Control-Token"].ToString();
    var commands = tvControlCoordinator.GetCommands(id, deviceId, token);
    return commands is null ? (IResult)Results.Conflict() : Results.Ok(commands);
}).RequireRateLimiting("device");

app.MapPost("/api/tv-control/device/sessions/{id}/commands/{commandId}/complete", async
    (string id, string commandId, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null) return Results.Unauthorized();
    var token = request.Headers["X-WorkWatch-Control-Token"].ToString();
    return tvControlCoordinator.Acknowledge(id, deviceId, token, commandId)
        ? (IResult)Results.NoContent() : Results.Conflict();
}).RequireRateLimiting("device");

app.MapPost("/api/tv-control/device/sessions/{id}/stop", async (string id, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null) return Results.Unauthorized();
    var token = request.Headers["X-WorkWatch-Control-Token"].ToString();
    if (!tvControlCoordinator.StopByDevice(id, deviceId, token)) return Results.Conflict();
    await RecordAuditAsync(connectionString, "tv_control_stopped_on_tv", request, deviceId);
    return Results.Ok(new { status = "stopped" });
}).RequireRateLimiting("device");

// Device endpoints use the registered device token, not administrator cookies.
app.MapGet("/api/screen-share/device/pending", async (HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null)
        return Results.Unauthorized();
    var pending = screenShareCoordinator.GetPendingForDevice(deviceId);
    return pending is null ? (IResult)Results.NoContent() : Results.Ok(pending);
});

app.MapPost("/api/screen-share/device/sessions/{id}/decision", async
    (string id, ScreenShareDecisionRequest input, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null)
        return Results.Unauthorized();
    if (!screenShareCoordinator.Decide(id, deviceId, input.SessionToken, input.Accept))
        return Results.Conflict(new { error = "The screen-sharing request expired or is no longer pending." });

    await RecordAuditAsync(connectionString,
        input.Accept ? "screen_share_approved_by_user" : "screen_share_declined_by_user",
        request, deviceId);
    return Results.Ok(new { status = input.Accept ? "active" : "declined" });
});

app.MapGet("/api/screen-share/device/sessions/{id}", async (string id, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null)
        return Results.Unauthorized();
    var session = screenShareCoordinator.GetSession(id);
    if (session is null || session.DeviceId != deviceId)
        return Results.NotFound();
    return Results.Ok(session);
});

app.MapPost("/api/screen-share/device/sessions/{id}/frame", async (string id, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null)
        return Results.Unauthorized();
    if (request.ContentType is null || !request.ContentType.StartsWith("image/jpeg", StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    if (request.ContentLength.HasValue && request.ContentLength.Value > ScreenShareCoordinator.MaximumFrameBytes)
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer, request.HttpContext.RequestAborted);
    if (buffer.Length is 0 or > ScreenShareCoordinator.MaximumFrameBytes)
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);

    var sessionToken = request.Headers["X-WorkWatch-Screen-Token"].ToString();
    if (!screenShareCoordinator.TryStoreFrame(id, deviceId, sessionToken, buffer.ToArray()))
        return Results.Conflict(new { error = "The session is not approved, has ended, or the frame arrived too quickly." });
    return Results.NoContent();
});

app.MapPost("/api/screen-share/device/sessions/{id}/stop", async (string id, HttpRequest request) =>
{
    var deviceId = await GetActiveDeviceIdAsync(request, connectionString);
    if (deviceId is null)
        return Results.Unauthorized();
    var sessionToken = request.Headers["X-WorkWatch-Screen-Token"].ToString();
    if (!screenShareCoordinator.StopByDevice(id, deviceId, sessionToken))
        return Results.Conflict(new { error = "The screen-sharing session is no longer active." });
    await RecordAuditAsync(connectionString, "screen_share_stopped_by_user", request, deviceId);
    return Results.Ok(new { status = "stopped" });
});

app.MapGet("/api/health", () => Results.Ok(new
{
    service = "WorkWatch",
    milestone = "device-status-dashboard",
    status = "running"
}));

app.MapPost("/api/devices", async (HttpRequest request) =>
{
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

app.Run();

static bool IsValidUsername(string? username)
{
    if (string.IsNullOrWhiteSpace(username))
        return false;
    var value = username.Trim();
    if (value.Length is < 3 or > 64)
        return false;
    return value.All(character =>
        character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-' or '@');
}

static bool HasSameOrigin(HttpRequest request)
{
    var originText = request.Headers.Origin.ToString();
    if (string.IsNullOrWhiteSpace(originText) ||
        !Uri.TryCreate(originText, UriKind.Absolute, out var origin))
        return false;
    var expectedOrigin = $"{request.Scheme}://{request.Host}";
    return string.Equals(origin.GetLeftPart(UriPartial.Authority), expectedOrigin,
        StringComparison.OrdinalIgnoreCase);
}

static string CreateCsrfToken()
{
    var bytes = RandomNumberGenerator.GetBytes(32);
    return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

static bool HasValidCsrf(HttpRequest request)
{
    var cookie = request.Cookies["ww_csrf"];
    var header = request.Headers["X-WorkWatch-CSRF"].ToString();
    if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(header))
        return false;
    return CryptographicOperations.FixedTimeEquals(
        Encoding.UTF8.GetBytes(cookie), Encoding.UTF8.GetBytes(header));
}

static void SetAdminCookies(HttpRequest request, string sessionToken, DateTimeOffset expiresUtc, string csrfToken)
{
    request.HttpContext.Response.Cookies.Append("ww_admin_session", sessionToken, new CookieOptions
    {
        HttpOnly = true,
        Secure = request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = expiresUtc
    });
    SetCsrfCookie(request, csrfToken);
}

static void SetCsrfCookie(HttpRequest request, string csrfToken)
{
    request.HttpContext.Response.Cookies.Append("ww_csrf", csrfToken, new CookieOptions
    {
        HttpOnly = false,
        Secure = request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = DateTimeOffset.UtcNow.AddHours(12)
    });
}

static void ClearAdminCookies(HttpRequest request)
{
    var options = new CookieOptions
    {
        HttpOnly = true,
        Secure = request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = DateTimeOffset.UnixEpoch
    };
    request.HttpContext.Response.Cookies.Delete("ww_admin_session", options);
    options.HttpOnly = false;
    request.HttpContext.Response.Cookies.Delete("ww_csrf", options);
}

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

static async Task<bool> IsActiveDeviceAsync(string deviceId, string connectionString, CancellationToken cancellationToken)
{
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(cancellationToken);
    var query = db.CreateCommand();
    query.CommandText = "SELECT COUNT(1) FROM Devices WHERE Id = $id AND IsRevoked = 0;";
    query.Parameters.AddWithValue("$id", deviceId);
    return Convert.ToInt64(await query.ExecuteScalarAsync(cancellationToken)) == 1;
}

static async Task<string?> GetActiveDeviceIdAsync(HttpRequest request, string connectionString)
{
    var token = GetBearerToken(request);
    if (token is null)
        return null;
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    await using var db = new SqliteConnection(connectionString);
    await db.OpenAsync(request.HttpContext.RequestAborted);
    var query = db.CreateCommand();
    query.CommandText = "SELECT Id FROM Devices WHERE DeviceTokenHash = $hash AND IsRevoked = 0 LIMIT 1;";
    query.Parameters.AddWithValue("$hash", hash);
    return await query.ExecuteScalarAsync(request.HttpContext.RequestAborted) as string;
}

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

record SetupAdministratorRequest(string SetupSecret, string Username, string Password);
record AdministratorLoginRequest(string Username, string Password);
record CreateScreenShareRequest(string DeviceId);
record CreateTvControlRequest(string DeviceId);
record TvControlDecisionRequest(bool Accept, string SessionToken);
record TvControlCommandRequest(string Action, int X, int Y, int EndX, int EndY, int DurationMs, string? Text);
record ScreenShareDecisionRequest(bool Accept, string SessionToken);
record CreateAdministratorRequest(string Username, string Password, string Role);

record TvPairRequest(string PairingCode, string DisplayName);
