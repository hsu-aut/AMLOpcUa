// The texts of the files the plugin writes for people (CSV, reports): in English
// here, for the command line; the plugin passes its own lookup, so a file saved
// from a German user interface is German too. Each text is an English format,
// looked up by the plugin as every text it shows.

using System.Globalization;

namespace OpcUaAml.Server;

public static class FileTexts
{
    public const string HistoryStopped = "The server stopped after {0} value(s): {1}.";
    public const string HistoryUntimed = "{0} value(s) without a time left out.";

    /// <summary>Every text, for the plugin's check that each has a translation.</summary>
    public static readonly IReadOnlyList<string> All = [HistoryStopped, HistoryUntimed];

    /// <summary><paramref name="format"/> through <paramref name="t"/>, in English without one.</summary>
    public static string T(Func<string, object?[], string>? t, string format, params object?[] args) =>
        t != null ? t(format, args) : string.Format(CultureInfo.InvariantCulture, format, args);
}
