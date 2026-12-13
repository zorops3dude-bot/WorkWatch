using Xunit;
using WorkWatch.Server.Security;

namespace WorkWatch.Server.Tests;

public sealed class AdminPasswordHasherTests
{
    [Fact]
    public void Create_UsesCurrentVersionAndWorkFactor()
    {
        var record = AdminPasswordHasher.Create("correct horse battery staple");

        Assert.Equal(AdminPasswordHasher.CurrentAlgorithm, record.Algorithm);
        Assert.Equal(AdminPasswordHasher.CurrentIterations, record.Iterations);
        Assert.Equal(16, Convert.FromBase64String(record.SaltBase64).Length);
        Assert.Equal(32, Convert.FromBase64String(record.HashBase64).Length);
    }

    [Fact]
    public void Create_UsesUniqueRandomSalt()
    {
        var first = AdminPasswordHasher.Create("correct horse battery staple");
        var second = AdminPasswordHasher.Create("correct horse battery staple");

        Assert.NotEqual(first.SaltBase64, second.SaltBase64);
        Assert.NotEqual(first.HashBase64, second.HashBase64);
    }

    [Fact]
    public void Verify_AcceptsCorrectPasswordAndRejectsIncorrectPassword()
    {
        var record = AdminPasswordHasher.Create("correct horse battery staple");

        Assert.True(AdminPasswordHasher.Verify("correct horse battery staple", record));
        Assert.False(AdminPasswordHasher.Verify("incorrect password", record));
    }

    [Fact]
    public void Verify_RejectsUnsupportedOrMalformedRecords()
    {
        var record = AdminPasswordHasher.Create("correct horse battery staple");

        Assert.False(AdminPasswordHasher.Verify("correct horse battery staple", record with { Algorithm = "unknown" }));
        Assert.False(AdminPasswordHasher.Verify("correct horse battery staple", record with { Iterations = 1 }));
        Assert.False(AdminPasswordHasher.Verify("correct horse battery staple", record with { SaltBase64 = "not-base64" }));
        Assert.False(AdminPasswordHasher.Verify("correct horse battery staple", record with { HashBase64 = Convert.ToBase64String(new byte[8]) }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    public void Create_RejectsPasswordsBelowMinimumLength(string password)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AdminPasswordHasher.Create(password));
    }

    [Fact]
    public void Verify_RejectsOversizedPasswordInput()
    {
        var record = AdminPasswordHasher.Create("correct horse battery staple");

        Assert.False(AdminPasswordHasher.Verify(new string('x', 257), record));
    }

    [Fact]
    public void Create_RejectsPasswordsAboveMaximumLength()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AdminPasswordHasher.Create(new string('x', 257)));
    }
}
