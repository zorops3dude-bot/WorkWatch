using System.Security.Cryptography;
using System.Text;

namespace WorkWatch.Server.Security;

/// <summary>
/// Creates opaque administrator session tokens and the fixed-size hashes stored
/// by the session repository. The plaintext token is returned only once to the caller.
/// </summary>
public static class AdminSessionTokens
{
    private const int TokenSizeBytes = 32;
    private const int HashSizeBytes = 32;

    public static string Create()
    {
        var bytes = RandomNumberGenerator.GetBytes(TokenSizeBytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string Hash(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!IsWellFormed(token))
            throw new ArgumentException("Session token is not in the expected format.", nameof(token));

        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
    }

    public static bool Verify(string token, string expectedHash)
    {
        if (!IsWellFormed(token) || string.IsNullOrEmpty(expectedHash) ||
            expectedHash.Length != HashSizeBytes * 2)
            return false;

        try
        {
            var expected = Convert.FromHexString(expectedHash);
            var actual = SHA256.HashData(Encoding.ASCII.GetBytes(token));
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsWellFormed(string? token)
    {
        if (token is null || token.Length != 43)
            return false;

        foreach (var character in token)
        {
            if (!(character is >= 'A' and <= 'Z') &&
                !(character is >= 'a' and <= 'z') &&
                !(character is >= '0' and <= '9') &&
                character != '-' && character != '_')
                return false;
        }

        return true;
    }
}
