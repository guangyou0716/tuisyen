using System.Security.Cryptography;
using System.Text;
using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

public sealed class ParentCodesTests
{
    [Fact]
    public void Encodes_80_bits_as_16_crockford_characters_most_significant_first()
    {
        Assert.Equal("0000000000000000", ParentCodes.Encode(new byte[10]));
        Assert.Equal("ZZZZZZZZZZZZZZZZ", ParentCodes.Encode(Enumerable.Repeat((byte)0xFF, 10).ToArray()));
        // 0x08 = 00001 000..: the first 5 bits are 1.
        Assert.Equal("1000000000000000", ParentCodes.Encode([0x08, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.Equal("0000000000000001", ParentCodes.Encode([0, 0, 0, 0, 0, 0, 0, 0, 0, 0x01]));
        Assert.Throws<ArgumentException>(() => ParentCodes.Encode(new byte[9]));
    }

    [Fact]
    public void New_codes_are_16_alphabet_characters_and_do_not_repeat()
    {
        var codes = Enumerable.Range(0, 2000).Select(_ => ParentCodes.NewCode()).ToList();
        Assert.All(codes, c =>
        {
            Assert.Equal(16, c.Length);
            Assert.All(c, ch => Assert.Contains(ch, ParentCodes.Alphabet));
        });
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
        // Every character position uses most of the alphabet (no stuck bits).
        for (var i = 0; i < 16; i++)
        {
            Assert.True(codes.Select(c => c[i]).Distinct().Count() >= 28, $"position {i}");
        }
    }

    [Theory]
    [InlineData("ABCD-EFGH-JKMN-PQRS", "ABCDEFGHJKMNPQRS")]
    [InlineData("abcd efgh jkmn pqrs", "ABCDEFGHJKMNPQRS")]
    [InlineData("  ABCDEFGHJKMNPQRS\t", "ABCDEFGHJKMNPQRS")]
    [InlineData("O0Il-1111-2222-3333", "0011111122223333")] // look-alikes
    [InlineData("ABCD-EFGH-JKMN-PQR", null)] // 15
    [InlineData("ABCD-EFGH-JKMN-PQRST", null)] // 17
    [InlineData("ABCD-EFGH-JKMN-PQRU", null)] // U is not in the alphabet
    [InlineData("ABCD_EFGH_JKMN_PQRS", null)]
    [InlineData("ABCD-EFGH-JKMN-PQR\u0661", null)] // Arabic-Indic digit one
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalize_reads_what_people_type(string? typed, string? expected) =>
        Assert.Equal(expected, ParentCodes.Normalize(typed));

    [Fact]
    public void Normalize_refuses_very_long_input() =>
        Assert.Null(ParentCodes.Normalize(new string('-', 60) + "ABCDEFGHJKMNPQRS"));

    [Fact]
    public void Formats_in_groups_of_four_and_splits_into_selector_and_verifier()
    {
        Assert.Equal("ABCD-EFGH-JKMN-PQRS", ParentCodes.Format("ABCDEFGHJKMNPQRS"));
        Assert.Equal("ABCDE", ParentCodes.Selector("ABCDEFGHJKMNPQRS"));
        Assert.Equal("FGHJKMNPQRS", ParentCodes.Verifier("ABCDEFGHJKMNPQRS"));
        Assert.Throws<ArgumentException>(() => ParentCodes.Selector("ABCD"));
    }

    [Fact]
    public void Only_a_sha256_of_the_verifier_is_kept_and_it_is_matched_exactly()
    {
        var hash = ParentCodes.HashVerifier("FGHJKMNPQRS");
        Assert.Equal(SHA256.HashData(Encoding.ASCII.GetBytes("FGHJKMNPQRS")), hash);
        Assert.Equal(32, hash.Length);
        Assert.True(ParentCodes.Matches(hash, "FGHJKMNPQRS"));
        Assert.False(ParentCodes.Matches(hash, "FGHJKMNPQRT"));
        Assert.False(ParentCodes.Matches(hash.AsSpan(0, 31), "FGHJKMNPQRS"));
    }
}
