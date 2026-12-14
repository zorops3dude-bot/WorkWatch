using System.Security.Cryptography;
using System.Text;

namespace WorkWatch.Server.Security;

/// <summary>
/// Holds a one-time setup secret and its SHA-256 hash in memory. The plaintext is
/// exposed only for one local-console display; validation uses the hash. Consumption
/// is atomic so concurrent requests cannot both win.
/// </summary>
public sealed class OneTimeSetupSecret
{
    private readonly byte[] _secretHash;
    private int _consumed;

    private OneTimeSetupSecret(string secret)
    {
        Secret = secret;
        _secretHash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
    }

    /// <summary>The plaintext is intended for one local console display at startup.</summary>
    public string Secret { get; }

    public static OneTimeSetupSecret Create()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var secret = Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        CryptographicOperations.ZeroMemory(bytes);
        return new OneTimeSetupSecret(secret);
    }

    public bool TryConsume(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || candidate.Length != 43 ||
            Volatile.Read(ref _consumed) != 0)
            return false;

        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        var matches = CryptographicOperations.FixedTimeEquals(_secretHash, candidateHash);
        CryptographicOperations.ZeroMemory(candidateHash);

        return matches && Interlocked.CompareExchange(ref _consumed, 1, 0) == 0;
    }
}
