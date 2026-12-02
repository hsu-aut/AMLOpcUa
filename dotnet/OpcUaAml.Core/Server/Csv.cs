// CSV for the spreadsheet on this computer: the list separator and the
// decimal sign of the user's culture (semicolon and comma in German), and a
// text that starts like a formula gets an apostrophe, so it stays text.

using System.Globalization;
using System.Text;

namespace OpcUaAml.Server;

internal static class Csv
{
    /// <summary>The culture's list separator; a semicolon where it has none.</summary>
    public static string Separator(CultureInfo culture) =>
        string.IsNullOrEmpty(culture.TextInfo.ListSeparator) ? ";" : culture.TextInfo.ListSeparator;

    /// <summary>Appends one line of cells; a number is written as it is, a text guarded and quoted where needed.</summary>
    public static void Line(StringBuilder text, string separator, params (string Text, bool Number)[] cells) =>
        text.Append(string.Join(separator, cells.Select(c => Cell(c.Text, c.Number, separator)))).Append(Environment.NewLine);

    /// <summary>A number in the culture's notation; null for anything else (arrays too, which stay text).</summary>
    public static string? Number(object? raw, CultureInfo culture) => raw switch
    {
        float f => f.ToString("R", culture),
        double d => d.ToString("R", culture),
        decimal or sbyte or byte or short or ushort or int or uint or long or ulong => ((IFormattable)raw).ToString(null, culture),
        _ => null,
    };

    /// <summary>
    /// A value's text as AML writes it (invariant), for a cell: a plain number keeps its digits as given,
    /// "0012" and integers beyond a double's precision too, with the culture's decimal sign; anything else
    /// is text. Never through a double (review 2026-11-27).
    /// </summary>
    public static (string Text, bool Number) Value(string text, CultureInfo culture) =>
        PlainNumber.IsMatch(text) ? (text.Replace(".", culture.NumberFormat.NumberDecimalSeparator), true) : (text, false);

    private static readonly System.Text.RegularExpressions.Regex PlainNumber =
        new(@"^-?[0-9]+(\.[0-9]+)?([eE][+-]?[0-9]+)?\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string Cell(string s, bool number, string separator)
    {
        if (!number && s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
        return s.Contains(separator) || s.IndexOfAny(['"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
