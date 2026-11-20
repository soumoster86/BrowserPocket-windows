using System.Security.Cryptography;

namespace BrowsePocket.Data;

/// <summary>
/// The app lock's PIN (FR-37), kept as a salted PBKDF2 hash in its own file, never in a backup.
/// After five wrong tries in a row the PIN refuses for 30 seconds, then for twice as long after each
/// further miss, up to 15 minutes. A right PIN clears the count.
/// </summary>
public sealed class PinLockFile
{
    public string Salt { get; set; } = "";
    public string Hash { get; set; } = "";
    public int Iterations { get; set; }
    public int Failures { get; set; }
    /// <summary>Unix milliseconds until which no PIN is accepted; 0 when not locked out.</summary>
    public long LockedUntil { get; set; }
    public bool IsSet => Hash.Length > 0;
}

public enum PinResult
{
    Ok,
    Wrong,
    /// <summary>Too many misses: wait for <see cref="PinCheck.WaitMs"/>.</summary>
    LockedOut,
}

public readonly record struct PinCheck(PinResult Result, long WaitMs = 0, int TriesBeforeWait = 0);

public static class PinLock
{
    public const int MinLength = 4;
    public const int MaxLength = 32;
    public const int FreeTries = 5;
    private const int DefaultIterations = 210_000;
    private const long FirstWaitMs = 30_000;
    private const long MaxWaitMs = 15 * 60_000;

    public static bool IsValidFormat(string pin) => pin.Length is >= MinLength and <= MaxLength && pin.All(c => !char.IsControl(c));

    public static PinLockFile Create(string pin, int iterations = DefaultIterations)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return new PinLockFile { Salt = Convert.ToBase64String(salt), Hash = Convert.ToBase64String(Derive(pin, salt, iterations)), Iterations = iterations };
    }

    /// <summary>Checks <paramref name="pin"/> and updates the failure count and lock-out in <paramref name="file"/>; the caller saves it.</summary>
    public static PinCheck Verify(PinLockFile file, string pin, long nowMs)
    {
        if (!file.IsSet) return new PinCheck(PinResult.Wrong);
        if (file.LockedUntil > nowMs) return new PinCheck(PinResult.LockedOut, file.LockedUntil - nowMs);
        var expected = Convert.FromBase64String(file.Hash);
        var actual = Derive(pin, Convert.FromBase64String(file.Salt), file.Iterations);
        if (CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            file.Failures = 0;
            file.LockedUntil = 0;
            return new PinCheck(PinResult.Ok);
        }
        file.Failures++;
        if (file.Failures < FreeTries) return new PinCheck(PinResult.Wrong, 0, FreeTries - file.Failures);
        var wait = FirstWaitMs;
        for (var i = FreeTries; i < file.Failures && wait < MaxWaitMs; i++) wait *= 2;
        wait = Math.Min(wait, MaxWaitMs);
        file.LockedUntil = nowMs + wait;
        return new PinCheck(PinResult.LockedOut, wait);
    }

    private static byte[] Derive(string pin, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, salt, iterations, HashAlgorithmName.SHA256, 32);
}
