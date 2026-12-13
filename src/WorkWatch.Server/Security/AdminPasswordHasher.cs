using System.Security.Cryptography;

namespace WorkWatch.Server.Security;

/// <summary>
/// Creates and verifies versioned PBKDF2-SHA256 password records.
/// Only the salt and derived hash are intended for persistent storage.
/// </summary>
public static class AdminPasswordHasher
{
    public const string CurrentAlgorithm = "PBKDF2-SHA256";
    public const int CurrentIterations = 600_000;
    private const int SaltSizeBytes = 16;
    private const int HashSizeBytes = 32;
    private const int MinimumAcceptedIterations = 600_000;
    private const int MaximumAcceptedIterations = 2_000_000;

    public static AdminPasswordHash Create(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (password.Length is < 12 or > 256)
            throw new ArgumentOutOfRangeException(nameof(password), "Password must be between 12 and 256 characters.");

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, CurrentIterations, HashAlgorithmName.SHA256, HashSizeBytes);

        return new AdminPasswordHash(
            CurrentAlgorithm,
            CurrentIterations,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    public static bool Verify(string password, AdminPasswordHash record)
    {
        if (password is null || password.Length is < 1 or > 256 || record is null ||
            !string.Equals(record.Algorithm, CurrentAlgorithm, StringComparison.Ordinal) ||
            record.Iterations < MinimumAcceptedIterations ||
            record.Iterations > MaximumAcceptedIterations)
            return false;

        try
        {
            var salt = Convert.FromBase64String(record.SaltBase64);
            var expectedHash = Convert.FromBase64String(record.HashBase64);
            if (salt.Length is < SaltSizeBytes or > 64 || expectedHash.Length != HashSizeBytes)
                return false;

            var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                password, salt, record.Iterations, HashAlgorithmName.SHA256, HashSizeBytes);
            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

public sealed record AdminPasswordHash(
    string Algorithm,
    int Iterations,
    string SaltBase64,
    string HashBase64);
