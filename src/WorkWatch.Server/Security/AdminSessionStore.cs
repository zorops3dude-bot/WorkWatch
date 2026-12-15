using Microsoft.Data.Sqlite;

namespace WorkWatch.Server.Security;

/// <summary>
/// Persists administrator sessions by token hash only. Call InitializeAsync during
/// server startup before accepting requests. This store does not issue cookies or
/// authenticate users; those responsibilities remain in the HTTP authentication layer.
/// </summary>
public sealed class AdminSessionStore
{
    private readonly string _connectionString;

    public AdminSessionStore(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS AdminSessions (
                TokenHash TEXT PRIMARY KEY,
                AdminUserId TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL,
                ExpiresUtc TEXT NOT NULL,
                RevokedUtc TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_AdminSessions_AdminUserId
            ON AdminSessions (AdminUserId);
            CREATE INDEX IF NOT EXISTS IX_AdminSessions_ExpiresUtc
            ON AdminSessions (ExpiresUtc);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<CreatedAdminSession> CreateAsync(
        string adminUserId,
        TimeSpan lifetime,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adminUserId);
        if (adminUserId.Length > 128)
            throw new ArgumentOutOfRangeException(nameof(adminUserId));
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromHours(12))
            throw new ArgumentOutOfRangeException(nameof(lifetime), "Session lifetime must be greater than zero and no more than 12 hours.");

        var issued = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var expires = issued.Add(lifetime);
        var token = AdminSessionTokens.Create();
        var hash = AdminSessionTokens.Hash(token);

        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);

        // Opportunistically remove expired/revoked rows whenever a new session is
        // issued, so a long-running server does not retain stale sessions forever.
        var cleanup = db.CreateCommand();
        cleanup.CommandText = "DELETE FROM AdminSessions WHERE ExpiresUtc <= $now OR RevokedUtc IS NOT NULL;";
        cleanup.Parameters.AddWithValue("$now", issued.ToString("O"));
        await cleanup.ExecuteNonQueryAsync(cancellationToken);

        var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO AdminSessions (TokenHash, AdminUserId, CreatedUtc, ExpiresUtc, RevokedUtc)
            VALUES ($hash, $userId, $created, $expires, NULL);
            """;
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$userId", adminUserId);
        command.Parameters.AddWithValue("$created", issued.ToString("O"));
        command.Parameters.AddWithValue("$expires", expires.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);

        return new CreatedAdminSession(token, adminUserId, issued, expires);
    }

    public async Task<bool> IsValidAsync(
        string token,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token))
            return false;

        string hash;
        try
        {
            hash = AdminSessionTokens.Hash(token);
        }
        catch (ArgumentException)
        {
            return false;
        }

        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var command = db.CreateCommand();
        command.CommandText = """
            SELECT ExpiresUtc
            FROM AdminSessions
            WHERE TokenHash = $hash AND RevokedUtc IS NULL;
            """;
        command.Parameters.AddWithValue("$hash", hash);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is not string expiresText ||
            !DateTimeOffset.TryParse(expiresText, out var expires))
            return false;

        return expires > (now ?? DateTimeOffset.UtcNow);
    }

    public async Task<string?> GetAdminUserIdAsync(
        string token,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token))
            return null;

        string hash;
        try
        {
            hash = AdminSessionTokens.Hash(token);
        }
        catch (ArgumentException)
        {
            return null;
        }

        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var command = db.CreateCommand();
        command.CommandText = """
            SELECT AdminUserId, ExpiresUtc
            FROM AdminSessions
            WHERE TokenHash = $hash AND RevokedUtc IS NULL;
            """;
        command.Parameters.AddWithValue("$hash", hash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        var expiresText = reader.GetString(1);
        if (!DateTimeOffset.TryParse(expiresText, out var expires) ||
            expires <= (now ?? DateTimeOffset.UtcNow))
            return null;

        return reader.GetString(0);
    }

    public async Task<bool> RevokeAsync(
        string token,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(token))
            return false;

        string hash;
        try
        {
            hash = AdminSessionTokens.Hash(token);
        }
        catch (ArgumentException)
        {
            return false;
        }

        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var command = db.CreateCommand();
        command.CommandText = """
            UPDATE AdminSessions SET RevokedUtc = $revoked
            WHERE TokenHash = $hash AND RevokedUtc IS NULL;
            """;
        command.Parameters.AddWithValue("$revoked", (now ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$hash", hash);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }


    public async Task<int> RevokeAllForAdminAsync(
        string adminUserId, DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adminUserId);
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var command = db.CreateCommand();
        command.CommandText = """
            UPDATE AdminSessions SET RevokedUtc = $revoked
            WHERE AdminUserId = $userId AND RevokedUtc IS NULL;
            """;
        command.Parameters.AddWithValue("$revoked", (now ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$userId", adminUserId);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<int> DeleteExpiredAsync(
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var command = db.CreateCommand();
        command.CommandText = "DELETE FROM AdminSessions WHERE ExpiresUtc <= $now OR RevokedUtc IS NOT NULL;";
        command.Parameters.AddWithValue("$now", (now ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O"));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

public sealed record CreatedAdminSession(
    string Token,
    string AdminUserId,
    DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc);
