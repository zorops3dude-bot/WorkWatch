using Microsoft.Data.Sqlite;

namespace WorkWatch.Server.Security;

/// <summary>
/// Stores administrator identities. Bootstrap is one-time: an immediate SQLite
/// transaction ensures only the first caller can create the initial administrator.
/// </summary>
public sealed class AdminAccountStore
{
    private readonly string _connectionString;

    public AdminAccountStore(string connectionString)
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
            CREATE TABLE IF NOT EXISTS AdminUsers (
                Id TEXT PRIMARY KEY,
                UsernameNormalized TEXT NOT NULL UNIQUE,
                PasswordAlgorithm TEXT NOT NULL,
                PasswordIterations INTEGER NOT NULL,
                PasswordSalt TEXT NOT NULL,
                PasswordHash TEXT NOT NULL,
                Role TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL,
                IsDisabled INTEGER NOT NULL DEFAULT 0
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> HasAnyAdministratorAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var command = db.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM AdminUsers);";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) == 1;
    }

    public async Task<AdminAccountRecord?> FindByIdAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
            return null;

        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var query = db.CreateCommand();
        query.CommandText = """
            SELECT Id, UsernameNormalized, PasswordAlgorithm, PasswordIterations,
                   PasswordSalt, PasswordHash, Role, CreatedUtc, IsDisabled
            FROM AdminUsers WHERE Id = $id LIMIT 1;
            """;
        query.Parameters.AddWithValue("$id", id);
        await using var reader = await query.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return new AdminAccountRecord(
            reader.GetString(0),
            reader.GetString(1),
            new AdminPasswordHash(reader.GetString(2), reader.GetInt32(3), reader.GetString(4), reader.GetString(5)),
            reader.GetString(6),
            DateTimeOffset.Parse(reader.GetString(7)),
            reader.GetBoolean(8));
    }

    public async Task<bool> TryCreateFirstAdministratorAsync(
        string username,
        string password,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeUsername(username);
        var passwordRecord = AdminPasswordHasher.Create(password);

        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        using var transaction = db.BeginTransaction(deferred: false);

        var count = db.CreateCommand();
        count.Transaction = transaction;
        count.CommandText = "SELECT COUNT(*) FROM AdminUsers;";
        var existing = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken));
        if (existing != 0)
        {
            transaction.Rollback();
            return false;
        }

        var insert = db.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO AdminUsers
                (Id, UsernameNormalized, PasswordAlgorithm, PasswordIterations,
                 PasswordSalt, PasswordHash, Role, CreatedUtc, IsDisabled)
            VALUES
                ($id, $username, $algorithm, $iterations, $salt, $hash,
                 'Administrator', $created, 0);
            """;
        insert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        insert.Parameters.AddWithValue("$username", normalized);
        insert.Parameters.AddWithValue("$algorithm", passwordRecord.Algorithm);
        insert.Parameters.AddWithValue("$iterations", passwordRecord.Iterations);
        insert.Parameters.AddWithValue("$salt", passwordRecord.SaltBase64);
        insert.Parameters.AddWithValue("$hash", passwordRecord.HashBase64);
        insert.Parameters.AddWithValue("$created", (now ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O"));
        await insert.ExecuteNonQueryAsync(cancellationToken);
        transaction.Commit();
        return true;
    }

    public async Task<AdminAccountRecord?> AuthenticateAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (password is null || password.Length is < 1 or > 256)
            return null;

        var account = await FindByUsernameAsync(username, cancellationToken);
        if (account is null || account.IsDisabled ||
            !AdminPasswordHasher.Verify(password, account.Password))
            return null;

        return account;
    }

    public async Task<AdminAccountRecord?> FindByUsernameAsync(
        string username,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeUsername(username);
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var query = db.CreateCommand();
        query.CommandText = """
            SELECT Id, UsernameNormalized, PasswordAlgorithm, PasswordIterations,
                   PasswordSalt, PasswordHash, Role, CreatedUtc, IsDisabled
            FROM AdminUsers WHERE UsernameNormalized = $username LIMIT 1;
            """;
        query.Parameters.AddWithValue("$username", normalized);
        await using var reader = await query.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            return null;

        return new AdminAccountRecord(
            reader.GetString(0),
            reader.GetString(1),
            new AdminPasswordHash(reader.GetString(2), reader.GetInt32(3), reader.GetString(4), reader.GetString(5)),
            reader.GetString(6),
            DateTimeOffset.Parse(reader.GetString(7)),
            reader.GetBoolean(8));
    }

    private static string NormalizeUsername(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        var normalized = username.Trim().ToLowerInvariant();
        if (normalized.Length is < 3 or > 64)
            throw new ArgumentOutOfRangeException(nameof(username), "Username must be between 3 and 64 characters.");
        foreach (var character in normalized)
        {
            if (!(character is >= 'a' and <= 'z') &&
                !(character is >= '0' and <= '9') &&
                character is not '.' and not '_' and not '-' and not '@')
                throw new ArgumentException("Username contains unsupported characters.", nameof(username));
        }
        return normalized;
    }
}

public sealed record AdminAccountRecord(
    string Id,
    string Username,
    AdminPasswordHash Password,
    string Role,
    DateTimeOffset CreatedUtc,
    bool IsDisabled);
