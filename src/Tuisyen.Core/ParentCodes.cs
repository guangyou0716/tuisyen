using System.Security.Cryptography;
using System.Text;

namespace Tuisyen.Core;

/// <summary>
/// One-time codes that let a parent see one child's summary. A code is 16 Crockford base32 characters (80 random bits),
/// shown as <c>XXXX-XXXX-XXXX-XXXX</c>. The first <see cref="SelectorLength"/> characters (the selector) find the stored
/// row; only a SHA-256 hash of the rest (the verifier, 55 bits) is stored, and it is compared in constant time.
/// </summary>
public static class ParentCodes
{
    public const int Length = 16;
    public const int SelectorLength = 5;
    public const int VerifierLength = Length - SelectorLength;

    /// <summary>Crockford base32: digits and capitals without I, L, O and U.</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>The hours a code may be valid for when issued.</summary>
    public const int MinHours = 1;
    public const int MaxHours = 72;
    public const int DefaultHours = 24;

    /// <summary>A new random code (16 characters, no hyphens) from the system's cryptographic generator.</summary>
    public static string NewCode()
    {
        Span<byte> bytes = stackalloc byte[10]; // 80 bits = 16 x 5 bits
        RandomNumberGenerator.Fill(bytes);
        return Encode(bytes);
    }

    /// <summary>16 characters from 10 bytes, 5 bits each, most significant first.</summary>
    public static string Encode(ReadOnlySpan<byte> tenBytes)
    {
        if (tenBytes.Length != 10)
        {
            throw new ArgumentException("A parent code needs exactly 10 bytes.", nameof(tenBytes));
        }

        var sb = new StringBuilder(Length);
        var buffer = 0;
        var bits = 0;
        foreach (var b in tenBytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                sb.Append(Alphabet[(buffer >> bits) & 31]);
            }
        }

        return sb.ToString();
    }

    /// <summary>Shown to people in groups of four: <c>ABCD-EFGH-JKMN-PQRS</c>.</summary>
    public static string Format(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Length != Length ? code : $"{code[..4]}-{code[4..8]}-{code[8..12]}-{code[12..]}";
    }

    /// <summary>
    /// What a person typed, as a 16-character code: case, spaces and hyphens do not matter, and the look-alikes
    /// O, I and L read as 0, 1 and 1. Null when it cannot be a code (wrong length or other characters).
    /// </summary>
    public static string? Normalize(string? typed)
    {
        if (typed is null || typed.Length > 64)
        {
            return null;
        }

        var sb = new StringBuilder(Length);
        foreach (var raw in typed)
        {
            if (raw is ' ' or '-' or '\t')
            {
                continue;
            }

            var c = char.ToUpperInvariant(raw) switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                var other => other,
            };
            if (!Alphabet.Contains(c, StringComparison.Ordinal) || sb.Length == Length)
            {
                return null;
            }

            sb.Append(c);
        }

        return sb.Length == Length ? sb.ToString() : null;
    }

    public static string Selector(string code) => Check(code)[..SelectorLength];

    public static string Verifier(string code) => Check(code)[SelectorLength..];

    /// <summary>SHA-256 of the verifier: the only part of the secret that is stored.</summary>
    public static byte[] HashVerifier(string verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        return SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
    }

    /// <summary>True when <paramref name="verifier"/> hashes to <paramref name="storedHash"/>; constant time for equal lengths.</summary>
    public static bool Matches(ReadOnlySpan<byte> storedHash, string verifier) =>
        CryptographicOperations.FixedTimeEquals(storedHash, HashVerifier(verifier));

    private static string Check(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Length == Length ? code : throw new ArgumentException("Not a normalized parent code.", nameof(code));
    }
}
