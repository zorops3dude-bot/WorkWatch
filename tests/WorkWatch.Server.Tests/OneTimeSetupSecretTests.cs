using WorkWatch.Server.Security;
using Xunit;

namespace WorkWatch.Server.Tests;

public sealed class OneTimeSetupSecretTests
{
    [Fact]
    public void Create_GeneratesDistinctUrlSafeSecret()
    {
        var first = OneTimeSetupSecret.Create();
        var second = OneTimeSetupSecret.Create();

        Assert.Equal(43, first.Secret.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", first.Secret);
        Assert.NotEqual(first.Secret, second.Secret);
    }

    [Fact]
    public void TryConsume_RejectsWrongSecretWithoutConsumingCorrectOne()
    {
        var setup = OneTimeSetupSecret.Create();

        Assert.False(setup.TryConsume("incorrect-secret"));
        Assert.True(setup.TryConsume(setup.Secret));
        Assert.False(setup.TryConsume(setup.Secret));
    }

    [Fact]
    public async Task TryConsume_AllowsOnlyOneConcurrentSuccessfulConsumption()
    {
        var setup = OneTimeSetupSecret.Create();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => setup.TryConsume(setup.Secret))));

        Assert.Single(attempts.Where(result => result));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    public void TryConsume_RejectsMalformedInput(string? candidate)
    {
        var setup = OneTimeSetupSecret.Create();

        Assert.False(setup.TryConsume(candidate));
        Assert.True(setup.TryConsume(setup.Secret));
    }
}
