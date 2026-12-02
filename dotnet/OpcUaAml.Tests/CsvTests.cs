using System.Globalization;
using System.Text;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>A value's cell in the CSV files (review 2026-12-02).</summary>
public class CsvTests
{
    private static string Cell((string Text, bool Number) value, string separator)
    {
        var text = new StringBuilder();
        Csv.Line(text, separator, value);
        return text.ToString().TrimEnd('\r', '\n');
    }

    // "$" also matched before a closing line break: "12\n" was taken for a number and kept its break unguarded.
    [Fact]
    public void A_number_followed_by_a_line_break_is_text()
    {
        Assert.False(Csv.Value("12\n", CultureInfo.InvariantCulture).Number);
    }

    [Theory]
    [InlineData("NaN", "NaN")]
    [InlineData("Infinity", "Infinity")]
    [InlineData("-Infinity", "'-Infinity")]
    [InlineData("+5", "'+5")]
    [InlineData("-5", "-5")]
    public void Values_that_are_no_plain_number_stay_text_and_a_formula_start_is_guarded(string value, string cell)
    {
        Assert.Equal(cell, Cell(Csv.Value(value, CultureInfo.InvariantCulture), ","));
    }

    [Fact]
    public void Where_the_decimal_sign_is_the_list_separator_the_number_is_quoted()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("de-DE").Clone();
        culture.TextInfo.ListSeparator = ",";

        Assert.Equal("\"1,5\"", Cell(Csv.Value("1.5", culture), Csv.Separator(culture)));
    }
}
