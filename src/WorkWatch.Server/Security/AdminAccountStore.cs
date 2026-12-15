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


    public async Task<IReadOnlyList<AdminAccountRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var query = db.CreateCommand();
        query.CommandText = """
            SELECT Id, UsernameNormalized, PasswordAlgorithm, PasswordIterations,
                   PasswordSalt, PasswordHash, Role, CreatedUtc, IsDisabled
            FROM AdminUsers ORDER BY UsernameNormalized;
            """;
        var accounts = new List<AdminAccountRecord>();
        await using var reader = await query.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            accounts.Add(new AdminAccountRecord(
                reader.GetString(0), reader.GetString(1),
                new AdminPasswordHash(reader.GetString(2), reader.GetInt32(3), reader.GetString(4), reader.GetString(5)),
                reader.GetString(6), DateTimeOffset.Parse(reader.GetString(7)), reader.GetBoolean(8)));
        }
        return accounts;
    }

    public async Task<AdminAccountRecord> CreateAsync(
        string username, string password, string role,
        DateTimeOffset? now = null, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeUsername(username);
        if (password is null || password.Length is < 12 or > 256)
            throw new ArgumentException("Password must be between 12 and 256 characters.", nameof(password));
        if (role is not ("Administrator" or "ReadOnly"))
            throw new ArgumentException("Role must be Administrator or ReadOnly.", nameof(role));

        var passwordRecord = AdminPasswordHasher.Create(password);
        var id = Guid.NewGuid().ToString("N");
        var created = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        var insert = db.CreateCommand();
        insert.CommandText = """
            INSERT INTO AdminUsers
                (Id, UsernameNormalized, PasswordAlgorithm, PasswordIterations,
                 PasswordSalt, PasswordHash, Role, CreatedUtc, IsDisabled)
            VALUES ($id, $username, $algorithm, $iterations, $salt, $hash, $role, $created, 0);
            """;
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$username", normalized);
        insert.Parameters.AddWithValue("$algorithm", passwordRecord.Algorithm);
        insert.Parameters.AddWithValue("$iterations", passwordRecord.Iterations);
        insert.Parameters.AddWithValue("$salt", passwordRecord.SaltBase64);
        insert.Parameters.AddWithValue("$hash", passwordRecord.HashBase64);
        insert.Parameters.AddWithValue("$role", role);
        insert.Parameters.AddWithValue("$created", created.ToString("O"));
        await insert.ExecuteNonQueryAsync(cancellationToken);
        return new AdminAccountRecord(id, normalized, passwordRecord, role, created, false);
    }

    public async Task<bool> DisableAsync(
        string id, string actingAdminId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
            return false;
        if (string.Equals(id, actingAdminId, StringComparison.Ordinal))
            throw new InvalidOperationException("You cannot disable the account you are currently using.");

        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(cancellationToken);
        using var transaction = db.BeginTransaction(deferred: false);

        var target = db.CreateCommand();
        target.Transaction = transaction;
        target.CommandText = "SELECT Role, IsDisabled FROM AdminUsers WHERE Id = $id;";
        target.Parameters.AddWithValue("$id", id);
        await using var reader = await target.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            await reader.DisposeAsync();
            transaction.Rollback();
            return false;
        }
        var role = reader.GetString(0);
        var disabled = reader.GetBoolean(1);
        await reader.DisposeAsync();
        if (disabled)
        {
            transaction.Rollback();
            return false;
        }

        if (role == "Administrator")
        {
            var count = db.CreateCommand();
            count.Transaction = transaction;
            count.CommandText = "SELECT COUNT(*) FROM AdminUsers WHERE Role = 'Administrator' AND IsDisabled = 0;";
            var activeAdmins = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken));
            if (activeAdmins <= 1)
                throw new InvalidOperationException("The last active administrator cannot be disabled.");
        }

        var update = db.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE AdminUsers SET IsDisabled = 1 WHERE Id = $id AND IsDisabled = 0;";
        update.Parameters.AddWithValue("$id", id);
        var changed = await update.ExecuteNonQueryAsync(cancellationToken);
        transaction.Commit();
        return changed == 1;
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
