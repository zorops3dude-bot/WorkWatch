using System.Security.Cryptography;
using System.Text;

namespace WorkWatch.Server.Security;

/// <summary>
/// Short-lived, single-use pairing codes for explicitly pairing a TV companion.
/// Codes are kept only in memory and are consumed once.
/// </summary>
public sealed class TvPairingCoordinator
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _codes = new(StringComparer.Ordinal);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public (string Code, DateTimeOffset ExpiresUtc) Create()
    {
        lock (_gate)
        {
            RemoveExpired();
            string code;
            string hash;
            do
            {
                code = RandomNumberGenerator.GetInt32(10_000_000, 100_000_000).ToString();
                hash = Hash(code);
            } while (_codes.ContainsKey(hash));

            var expires = DateTimeOffset.UtcNow.Add(Lifetime);
            _codes[hash] = expires;
            return (code, expires);
        }
    }

    public bool TryConsume(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != 8 || code.Any(c => c is < '0' or > '9'))
            return false;

        lock (_gate)
        {
            RemoveExpired();
            var hash = Hash(code);
            if (!_codes.TryGetValue(hash, out var expires) || expires <= DateTimeOffset.UtcNow)
                return false;
            _codes.Remove(hash);
            return true;
        }
    }

    private void RemoveExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in _codes.Where(item => item.Value <= now).ToArray())
            _codes.Remove(item.Key);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
