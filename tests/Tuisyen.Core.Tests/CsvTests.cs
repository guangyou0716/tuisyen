using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

public class CsvTests
{
    [Theory]
    [InlineData("Aina binti Ahmad (demo)", "Aina binti Ahmad (demo)")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("陈小明", "陈小明")]
    [InlineData("12", "12")]
    public void Plain_text_stays_as_it_is(string? value, string expected) => Assert.Equal(expected, Csv.Cell(value));

    [Theory]
    [InlineData("Tan, Mei Ling", "\"Tan, Mei Ling\"")]
    [InlineData("Ali \"Boy\" Hassan", "\"Ali \"\"Boy\"\" Hassan\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("semi;colon", "\"semi;colon\"")] // Excel in BM/ZH locales may split on semicolons
    [InlineData(" padded ", "\" padded \"")]
    public void Separators_quotes_and_line_breaks_are_quoted(string value, string expected) => Assert.Equal(expected, Csv.Cell(value));

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+60 12-345 6789", "'+60 12-345 6789")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("  =cmd|' /C calc'!A0", "'  =cmd|' /C calc'!A0")]    // leading spaces do not hide it
    [InlineData("\uFF1D1+1", "'\uFF1D1+1")]                              // full-width equals sign
    [InlineData("\t=1+1", "'\t=1+1")]
    [InlineData("\r=1+1", "\"'\r=1+1\"")]
    public void Cells_a_spreadsheet_would_run_as_a_formula_get_an_apostrophe(string value, string expected) =>
        Assert.Equal(expected, Csv.Cell(value));

    [Fact]
    public void A_formula_with_quotes_and_commas_is_both_escaped_and_quoted() =>
        Assert.Equal("\"'=HYPERLINK(\"\"http://evil.example\"\",\"\"x\"\")\"", Csv.Cell("=HYPERLINK(\"http://evil.example\",\"x\")"));

    [Theory]
    [InlineData("a=b")]
    [InlineData("Form 4 - Add Maths")]
    [InlineData("x@y")]
    public void Formula_characters_later_in_the_text_are_left_alone(string value) => Assert.Equal(value, Csv.Cell(value));

    [Fact]
    public void A_row_joins_cells_with_commas_and_ends_with_crlf()
    {
        Assert.Equal("a,\"b,c\",'=d,\r\n", Csv.Row("a", "b,c", "=d", null));
        Assert.Equal("\r\n", Csv.Row());
    }
}
