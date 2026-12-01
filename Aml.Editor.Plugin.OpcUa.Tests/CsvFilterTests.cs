using System.Globalization;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;

namespace PluginTests;

/// <summary>
/// Cleanup 2026-12-01 (signal-list, deferred): the save dialogs said "semicolons" while the files take the list
/// separator of Windows' regional format (a comma in English, US); the dialog names the one written.
/// </summary>
public class CsvFilterTests
{
    [Fact]
    public void The_save_dialog_names_the_separator_the_file_gets()
    {
        var german = L.German;
        try
        {
            L.German = false;
            Assert.Equal("CSV, separated by , (*.csv)|*.csv", OpcUaPlugin.CsvFilter(new CultureInfo("en-US")));
            Assert.Equal("CSV, separated by ; (*.csv)|*.csv", OpcUaPlugin.CsvFilter(new CultureInfo("de-DE")));
            // Review 2026-12-01 (R6): a separator a filter cannot hold, or one not seen, gives the plain filter.
            foreach (var odd in new[] { "|", " ", "\t" })
            {
                var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
                culture.TextInfo.ListSeparator = odd;
                Assert.Equal("CSV (*.csv)|*.csv", OpcUaPlugin.CsvFilter(culture));
            }
        }
        finally { L.German = german; }
    }
}
