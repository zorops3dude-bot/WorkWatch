using Microsoft.Data.Sqlite;
using WorkWatch.Server.Security;
using Xunit;

namespace WorkWatch.Server.Tests;

public sealed class AdminSessionStoreTests
{
    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), "workwatch-session-" + Guid.NewGuid().ToString("N") + ".db");

    [Fact]
    public async Task CreateAndValidate_StoresOnlyTokenHashAndExpiresAtExpectedTime()
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            var now = DateTimeOffset.Parse("2026-01-02T03:04:05Z");

            var session = await store.CreateAsync("admin-1", TimeSpan.FromHours(2), now);

            Assert.Equal(now.AddHours(2), session.ExpiresUtc);
            Assert.True(await store.IsValidAsync(session.Token, now.AddHours(1)));
            Assert.False(await store.IsValidAsync(session.Token, now.AddHours(2)));

            await using var db = new SqliteConnection(connectionString);
            await db.OpenAsync();
            var query = db.CreateCommand();
            query.CommandText = "SELECT TokenHash FROM AdminSessions;";
            var storedHash = (string?)await query.ExecuteScalarAsync();
            Assert.NotNull(storedHash);
            Assert.Equal(64, storedHash!.Length);
            Assert.DoesNotContain(session.Token, storedHash);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Revoke_InvalidatesSessionAndIsIdempotent()
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            var session = await store.CreateAsync("admin-1", TimeSpan.FromHours(1));

            Assert.True(await store.RevokeAsync(session.Token));
            Assert.False(await store.IsValidAsync(session.Token));
            Assert.False(await store.RevokeAsync(session.Token));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task ExpiredAndRevokedSessionsCanBePurged()
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            var now = DateTimeOffset.Parse("2026-01-02T03:04:05Z");
            var expired = await store.CreateAsync("admin-1", TimeSpan.FromMinutes(1), now);
            var active = await store.CreateAsync("admin-1", TimeSpan.FromHours(1), now);
            await store.RevokeAsync(active.Token, now);

            Assert.Equal(2, await store.DeleteExpiredAsync(now.AddMinutes(2)));
            Assert.False(await store.IsValidAsync(expired.Token, now.AddMinutes(2)));
            Assert.False(await store.IsValidAsync(active.Token, now.AddMinutes(2)));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Create_PurgesExpiredAndRevokedRowsBeforeIssuingNewSession()
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            var now = DateTimeOffset.Parse("2026-01-02T03:04:05Z");

            var expired = await store.CreateAsync("admin-1", TimeSpan.FromMinutes(1), now.AddHours(-2));
            var revoked = await store.CreateAsync("admin-1", TimeSpan.FromHours(1), now.AddHours(-1));
            await store.RevokeAsync(revoked.Token, now.AddMinutes(-30));

            var fresh = await store.CreateAsync("admin-1", TimeSpan.FromHours(1), now);

            await using var db = new SqliteConnection(connectionString);
            await db.OpenAsync();
            var count = db.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM AdminSessions;";
            Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
            Assert.True(await store.IsValidAsync(fresh.Token, now));
            Assert.False(await store.IsValidAsync(expired.Token, now));
            Assert.False(await store.IsValidAsync(revoked.Token, now));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Create_RejectsMissingUserId(string userId)
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.CreateAsync(userId, TimeSpan.FromHours(1)));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Create_RejectsExcessiveLifetime()
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                store.CreateAsync("admin-1", TimeSpan.FromHours(13)));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
    [Fact]
    public async Task GetAdminUserId_ReturnsIdentityOnlyForActiveSession()
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            var now = DateTimeOffset.Parse("2026-01-02T03:04:05Z");
            var session = await store.CreateAsync("admin-42", TimeSpan.FromHours(1), now);

            Assert.Equal("admin-42", await store.GetAdminUserIdAsync(session.Token, now.AddMinutes(1)));
            Assert.Null(await store.GetAdminUserIdAsync(session.Token, now.AddHours(1)));
            await store.RevokeAsync(session.Token, now.AddMinutes(2));
            Assert.Null(await store.GetAdminUserIdAsync(session.Token, now.AddMinutes(3)));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }


    [Fact]
    public async Task RevokeAllForAdmin_InvalidatesEverySessionForThatAccountOnly()
    {
        var path = NewDatabasePath();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            var store = new AdminSessionStore(connectionString);
            await store.InitializeAsync();
            var first = await store.CreateAsync("admin-1", TimeSpan.FromHours(1));
            var second = await store.CreateAsync("admin-1", TimeSpan.FromHours(1));
            var other = await store.CreateAsync("admin-2", TimeSpan.FromHours(1));

            Assert.Equal(2, await store.RevokeAllForAdminAsync("admin-1"));
            Assert.False(await store.IsValidAsync(first.Token));
            Assert.False(await store.IsValidAsync(second.Token));
            Assert.True(await store.IsValidAsync(other.Token));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}\n