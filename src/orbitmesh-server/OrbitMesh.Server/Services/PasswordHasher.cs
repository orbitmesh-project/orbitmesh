using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace OrbitMesh.Server.Services;

/// <summary>
/// Salted Argon2id over the password the user actually typed, for Human credentials. Only ever run at
/// sign-in (a session cookie carries every later request, see <see cref="SessionStore"/>), which is what
/// allows a deliberately slow function here, unlike <see cref="AccessKeyHasher"/> that had to stay cheap
/// because it ran on every request. The parameters are part of the stored value, so they can be raised
/// later and existing hashes are upgraded at their next successful sign-in.
/// Argon2id (memory-hard) is OWASP's first choice and, at the same strength, far cheaper to verify on a
/// small ARM board than the PBKDF2-SHA256 at 600,000 iterations that earlier Servers stored (the "PWD$"
/// form, still verified and replaced at the next sign-in).
/// </summary>
public static class PasswordHasher
{
    private const string Prefix = "PWD$";
    private const string ArgonPrefix = "ARGON2ID$";

    // OWASP's minimum equivalent profile for Argon2id: 19 MiB, 2 passes, 1 lane.
    private const int MemoryKiB = 19_456;
    private const int Passes = 2;
    private const int Lanes = 1;

    private const int SaltSize = 16;
    private const int KeySize = 32;

    // Verified against when the user name doesn't exist, so "unknown user" costs the same time as
    // "wrong password" and the response time doesn't tell the two apart.
    private static readonly Lazy<string> DummyHash = new(() => Hash("orbitmesh-timing-equalizer"));

    public static bool IsHashed(string value) =>
        value.StartsWith(ArgonPrefix, StringComparison.Ordinal) || value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Argon2(password, salt, MemoryKiB, Passes, Lanes, KeySize);
        return $"{ArgonPrefix}{MemoryKiB}${Passes}${Lanes}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public static bool Verify(string hashed, string password)
    {
        if (TryParseArgon(hashed, out var memory, out var passes, out var lanes, out var argonSalt, out var argonKey))
        {
            // The library refuses an empty password; the sign-in endpoint rejects one before it gets here anyway.
            return password.Length > 0 && CryptographicOperations.FixedTimeEquals(argonKey, Argon2(password, argonSalt, memory, passes, lanes, argonKey.Length));
        }
        if (!TryParse(hashed, out var iterations, out var salt, out var expected))
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>True for a PBKDF2 hash, or an Argon2id hash made with weaker parameters than the current ones.</summary>
    public static bool NeedsRehash(string hashed)
    {
        if (TryParseArgon(hashed, out var memory, out var passes, out var lanes, out _, out _))
        {
            return memory < MemoryKiB || passes < Passes || lanes < Lanes;
        }
        return TryParse(hashed, out _, out _, out _);
    }

    private static byte[] Argon2(string password, byte[] salt, int memoryKiB, int passes, int lanes, int length)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memoryKiB,
            Iterations = passes,
            DegreeOfParallelism = lanes,
        };
        return argon.GetBytes(length);
    }

    private static bool TryParseArgon(string hashed, out int memory, out int passes, out int lanes, out byte[] salt, out byte[] key)
    {
        memory = passes = lanes = 0;
        salt = key = [];
        if (!hashed.StartsWith(ArgonPrefix, StringComparison.Ordinal))
        {
            return false;
        }
        var parts = hashed[ArgonPrefix.Length..].Split('$');
        // Bounds keep a hand-edited or hostile configuration from asking for gigabytes of memory.
        if (parts.Length != 5
            || !int.TryParse(parts[0], out memory) || memory is < 8 or > 262_144
            || !int.TryParse(parts[1], out passes) || passes is < 1 or > 16
            || !int.TryParse(parts[2], out lanes) || lanes is < 1 or > 16)
        {
            return false;
        }
        try
        {
            salt = Convert.FromBase64String(parts[3]);
            key = Convert.FromBase64String(parts[4]);
            return salt.Length >= 8 && key.Length >= 16;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static void BurnVerify(string password) => Verify(DummyHash.Value, password);

    /// <summary>What the Console used to send as a Human credential's key before sessions existed:
    /// SHA-1 of "username" + "password", lower-case hex. Servers up to 1.2.x stored a PBKDF2 hash of it
    /// (<see cref="AccessKeyHasher"/>); signing in still accepts that form so existing accounts keep working,
    /// and upgrades it to a real password hash on the way.</summary>
    public static string LegacyAccessKey(string username, string password) =>
        Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(username + password)));

    private static bool TryParse(string hashed, out int iterations, out byte[] salt, out byte[] key)
    {
        iterations = 0;
        salt = key = [];
        if (!IsHashed(hashed))
        {
            return false;
        }
        var parts = hashed[Prefix.Length..].Split('$');
        if (parts.Length != 3 || !int.TryParse(parts[0], out iterations) || iterations <= 0)
        {
            return false;
        }
        try
        {
            salt = Convert.FromBase64String(parts[1]);
            key = Convert.FromBase64String(parts[2]);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
