using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;

namespace PluginTests;

/// <summary>
/// Seen in the editor (campaign 06, 2026-12-04): the editor's theme writes column headers in capitals,
/// and "SOURCE TIME" of the list Not current showed as "SOURCE TIMI" in its 80 wide column; the
/// German headers ("ZEIT DER QUELLE", "VERÖFFENTLICHT") are longer still. Every fixed column of the
/// plugin's lists is as wide as its header in capitals, in English and in German.
/// </summary>
public class ColumnHeaderTests
{
    /// <summary>Room the header needs beside its text: padding and the gripper of the column.</summary>
    private const double Room = 10;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_fixed_column_is_as_wide_as_its_header_in_capitals(bool german)
    {
        var narrow = new List<string>();
        Exception? failure = null;
        var before = L.German;
        L.German = german;
        try
        {
            var thread = new Thread(() =>
            {
                try
                {
                    var plugin = new OpcUaPlugin();
                    var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                    foreach (var list in Logical<ListView>(plugin))
                    {
                        if (list.View is not GridView grid) continue;
                        foreach (var column in grid.Columns)
                        {
                            if (column.Header is not string header || double.IsNaN(column.Width)) continue;
                            var text = new FormattedText(header.ToUpper(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                                typeface, 12, Brushes.Black, 1.0);
                            var need = Math.Ceiling(text.WidthIncludingTrailingWhitespace + Room);
                            if (column.Width < need) narrow.Add($"{list.Name}: '{header}' {column.Width} < {need}");
                        }
                    }
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        finally { L.German = before; }
        if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        Assert.True(narrow.Count == 0, string.Join(Environment.NewLine, narrow));
    }

    /// <summary>
    /// The windows that build their lists in code, as Write model values to the plant does: there "SCHREIBEN"
    /// and "AUF DER ANLAGE" were cut off in German (campaign 06). Their columns are read from the source.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_column_made_in_code_is_as_wide_as_its_header_in_capitals(bool german)
    {
        var columns = Directory.EnumerateFiles(PluginFolder(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f),
                    @"new GridViewColumn \{ Header = L\.T\(""([^""]+)""\), Width = (\d+)")
                .Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value, Width: double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))))
            .ToList();
        Assert.NotEmpty(columns);
        var narrow = new List<string>();
        Exception? failure = null;
        var before = L.German;
        L.German = german;
        try
        {
            var thread = new Thread(() =>
            {
                try
                {
                    foreach (var (file, key, width) in columns)
                    {
                        var need = Need(L.T(key));
                        if (width < need) narrow.Add($"{file}: '{L.T(key)}' {width} < {need}");
                    }
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        finally { L.German = before; }
        if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        Assert.True(narrow.Count == 0, string.Join(Environment.NewLine, narrow));
    }

    private static double Need(string header)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(header.ToUpper(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, 12, Brushes.Black, 1.0);
        return Math.Ceiling(text.WidthIncludingTrailingWhitespace + Room);
    }

    private static string PluginFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AMLOpcUa.sln")))
                return Path.Combine(dir.FullName, "Aml.Editor.Plugin.OpcUa");
        throw new DirectoryNotFoundException("AMLOpcUa.sln was not found above the test folder.");
    }

    private static IEnumerable<T> Logical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var d in Logical<T>(child)) yield return d;
        }
    }
}
