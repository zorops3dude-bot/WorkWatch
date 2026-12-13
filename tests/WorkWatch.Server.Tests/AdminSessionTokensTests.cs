using WorkWatch.Server.Security;
using Xunit;

namespace WorkWatch.Server.Tests;

public sealed class AdminSessionTokensTests
{
    [Fact]
    public void Create_ReturnsHighEntropyUrlSafeOpaqueToken()
    {
        var token = AdminSessionTokens.Create();

        Assert.Equal(43, token.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
    }

    [Fact]
    public void Create_GeneratesUniqueTokens()
    {
        var first = AdminSessionTokens.Create();
        var second = AdminSessionTokens.Create();

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Hash_IsStableAndDoesNotReturnPlaintext()
    {
        var token = AdminSessionTokens.Create();

        var firstHash = AdminSessionTokens.Hash(token);
        var secondHash = AdminSessionTokens.Hash(token);

        Assert.Equal(firstHash, secondHash);
        Assert.Equal(64, firstHash.Length);
        Assert.DoesNotContain(token, firstHash);
    }

    [Fact]
    public void Verify_AcceptsMatchingTokenAndRejectsDifferentToken()
    {
        var token = AdminSessionTokens.Create();
        var hash = AdminSessionTokens.Hash(token);

        Assert.True(AdminSessionTokens.Verify(token, hash));
        Assert.False(AdminSessionTokens.Verify(AdminSessionTokens.Create(), hash));
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("not a valid token with spaces")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public void Verify_RejectsMalformedTokens(string token)
    {
        Assert.False(AdminSessionTokens.Verify(token, new string('A', 64)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
    public void Verify_RejectsMalformedHashes(string hash)
    {
        Assert.False(AdminSessionTokens.Verify(AdminSessionTokens.Create(), hash));
    }

    [Fact]
    public void Hash_RejectsMalformedToken()
    {
        Assert.Throws<ArgumentException>(() => AdminSessionTokens.Hash("bad token"));
    }
}
