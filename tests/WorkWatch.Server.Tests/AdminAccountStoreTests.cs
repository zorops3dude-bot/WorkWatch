using Microsoft.Data.Sqlite;
using WorkWatch.Server.Security;
using Xunit;

namespace WorkWatch.Server.Tests;

public sealed class AdminAccountStoreTests
{
    private static string NewConnectionString(string path) =>
        new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();

    [Fact]
    public async Task Bootstrap_CreatesOnlyOneAdministrator()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();

            Assert.True(await store.TryCreateFirstAdministratorAsync("First.Admin", "a sufficiently long password"));
            Assert.False(await store.TryCreateFirstAdministratorAsync("second.admin", "another sufficiently long password"));

            var account = await store.FindByUsernameAsync("FIRST.ADMIN");
            Assert.NotNull(account);
            Assert.Equal("first.admin", account!.Username);
            Assert.Equal("Administrator", account.Role);
            Assert.False(account.IsDisabled);
            Assert.True(AdminPasswordHasher.Verify("a sufficiently long password", account.Password));
            Assert.False(AdminPasswordHasher.Verify("wrong password", account.Password));
            Assert.Null(await store.FindByUsernameAsync("second.admin"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("not a valid username")]
    public async Task Bootstrap_RejectsInvalidUsername(string username)
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();
            await Assert.ThrowsAnyAsync<ArgumentException>(() =>
                store.TryCreateFirstAdministratorAsync(username, "a sufficiently long password"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Bootstrap_ConcurrentRequestsCreateExactlyOneAdministrator()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var connectionString = NewConnectionString(path);
            var firstStore = new AdminAccountStore(connectionString);
            var secondStore = new AdminAccountStore(connectionString);
            await firstStore.InitializeAsync();

            var results = await Task.WhenAll(
                firstStore.TryCreateFirstAdministratorAsync("first.admin", "a sufficiently long password"),
                secondStore.TryCreateFirstAdministratorAsync("second.admin", "another sufficiently long password"));

            Assert.Single(results.Where(created => created));
            Assert.True(await firstStore.HasAnyAdministratorAsync());
            var first = await firstStore.FindByUsernameAsync("first.admin");
            var second = await firstStore.FindByUsernameAsync("second.admin");
            Assert.NotEqual(first is not null, second is not null);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Authenticate_ReturnsAccountOnlyForCorrectPassword()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();
            await store.TryCreateFirstAdministratorAsync("admin.user", "a sufficiently long password");

            var authenticated = await store.AuthenticateAsync("ADMIN.USER", "a sufficiently long password");
            var rejected = await store.AuthenticateAsync("admin.user", "incorrect password");
            var missing = await store.AuthenticateAsync("missing.user", "a sufficiently long password");

            Assert.NotNull(authenticated);
            Assert.Equal("admin.user", authenticated!.Username);
            Assert.Null(rejected);
            Assert.Null(missing);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task FindByUsername_ReturnsNullForUnknownUser()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();
            Assert.Null(await store.FindByUsernameAsync("unknown.user"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
    [Fact]
    public async Task HasAnyAdministrator_TracksFirstAccountCreation()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();

            Assert.False(await store.HasAnyAdministratorAsync());
            Assert.True(await store.TryCreateFirstAdministratorAsync("first.admin", "a sufficiently long password"));
            Assert.True(await store.HasAnyAdministratorAsync());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task FindById_ReturnsMatchingAdministratorOnly()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();
            await store.TryCreateFirstAdministratorAsync("first.admin", "a sufficiently long password");

            var byName = await store.FindByUsernameAsync("first.admin");
            Assert.NotNull(byName);
            var byId = await store.FindByIdAsync(byName!.Id);

            Assert.NotNull(byId);
            Assert.Equal(byName.Id, byId!.Id);
            Assert.Null(await store.FindByIdAsync("not-a-real-id"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }


    [Fact]
    public async Task CreateAndList_StoresSeparateReadOnlyAccount()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();
            await store.TryCreateFirstAdministratorAsync("primary.admin", "a sufficiently long password");

            var created = await store.CreateAsync("viewer.user", "another sufficiently long password", "ReadOnly");
            var accounts = await store.ListAsync();

            Assert.Equal("viewer.user", created.Username);
            Assert.Equal("ReadOnly", created.Role);
            Assert.False(created.IsDisabled);
            Assert.True(AdminPasswordHasher.Verify("another sufficiently long password", created.Password));
            Assert.Contains(accounts, account => account.Id == created.Id && account.Role == "ReadOnly");
            Assert.Null(await store.AuthenticateAsync("viewer.user", "incorrect password"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Disable_PreventsSelfDisableAndDisablingLastAdministrator()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();
            await store.TryCreateFirstAdministratorAsync("primary.admin", "a sufficiently long password");
            var admin = await store.FindByUsernameAsync("primary.admin");
            Assert.NotNull(admin);

            await Assert.ThrowsAsync<InvalidOperationException>(() => store.DisableAsync(admin!.Id, admin.Id));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.DisableAsync(admin!.Id, "another-admin"));
            Assert.NotNull(await store.AuthenticateAsync("primary.admin", "a sufficiently long password"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Disable_AllowsDisablingNonLastAdministratorAndReadOnlyAccount()
    {
        var path = Path.Combine(Path.GetTempPath(), "workwatch-admin-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var store = new AdminAccountStore(NewConnectionString(path));
            await store.InitializeAsync();
            await store.TryCreateFirstAdministratorAsync("primary.admin", "a sufficiently long password");
            var second = await store.CreateAsync("second.admin", "another sufficiently long password", "Administrator");
            var viewer = await store.CreateAsync("viewer.user", "third sufficiently long password", "ReadOnly");

            Assert.True(await store.DisableAsync(second.Id, "primary-admin-id"));
            Assert.True(await store.DisableAsync(viewer.Id, "primary-admin-id"));
            Assert.Null(await store.AuthenticateAsync("second.admin", "another sufficiently long password"));
            Assert.Null(await store.AuthenticateAsync("viewer.user", "third sufficiently long password"));
            Assert.NotNull(await store.AuthenticateAsync("primary.admin", "a sufficiently long password"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}\n