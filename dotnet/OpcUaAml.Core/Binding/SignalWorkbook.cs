// A signal list as it comes: a CSV saved from a spreadsheet, or an Excel
// workbook (xlsx). Only the cells' text is read, sheet by sheet, row by row,
// with the rows and columns where Excel has them (an empty row stays, so a
// line number is the one Excel shows). An xlsx is a zip of XML parts
// (ECMA-376 Part 1, SpreadsheetML); no library is needed for its values.

using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace OpcUaAml.Binding;

/// <summary>A sheet of a signal list: its name and its rows of cells, the first row being line 1.</summary>
public sealed record SignalTable(string Name, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    /// <summary>The cell in a row, empty beyond its end.</summary>
    public static string Cell(IReadOnlyList<string> row, int column) => column >= 0 && column < row.Count ? row[column] : "";

    /// <summary>The number of columns of the widest row.</summary>
    public int Columns => Rows.Count == 0 ? 0 : Rows.Max(r => r.Count);
}

/// <summary>The sheets of a signal list; a CSV has one.</summary>
public sealed record SignalWorkbook(IReadOnlyList<SignalTable> Sheets)
{
    /// <summary>Reads a .xlsx or, for anything else, a CSV.</summary>
    /// <exception cref="InvalidDataException">The file is no workbook or table this can read.</exception>
    public static SignalWorkbook Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase)
            ? ReadXlsx(bytes)
            : ReadCsv(bytes, Path.GetFileName(path));
    }

    // ---- CSV ----

    /// <summary>
    /// A CSV in UTF-8, or else in Windows-1252 as Excel saves "CSV (semicolon separated)";
    /// the separator is what the first line holds most of: semicolon, comma or tab.
    /// </summary>
    public static SignalWorkbook ReadCsv(byte[] bytes, string name)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { text = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes); }
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var separator = Separator(text);
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }
        return new SignalWorkbook([new SignalTable(name, rows)]);
    }

    private static char Separator(string text)
    {
        var end = text.IndexOfAny(['\r', '\n']);
        var first = end < 0 ? text : text[..end];
        int Count(char s)
        {
            var n = 0;
            var quoted = false;
            foreach (var c in first)
            {
                if (c == '"') quoted = !quoted;
                else if (c == s && !quoted) n++;
            }
            return n;
        }
        return new[] { ';', ',', '\t' }.OrderByDescending(Count).First();
    }

    // ---- xlsx ----

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>The sheets of an xlsx in their order in the workbook, with the text of each cell.</summary>
    /// <exception cref="InvalidDataException">No xlsx (not a zip, or without a workbook).</exception>
    public static SignalWorkbook ReadXlsx(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        XDocument Part(string name) =>
            zip.GetEntry(name) is { } entry ? XDocument.Load(entry.Open()) : throw new InvalidDataException($"The workbook has no part '{name}'.");
        var workbook = Part("xl/workbook.xml");
        var targets = zip.GetEntry("xl/_rels/workbook.xml.rels") is { } r
            ? XDocument.Load(r.Open()).Root!.Elements(PackageRel + "Relationship").ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!)
            : new Dictionary<string, string>();
        var shared = zip.GetEntry("xl/sharedStrings.xml") is { } s
            ? XDocument.Load(s.Open()).Root!.Elements(Main + "si").Select(Text).ToList()
            : new List<string>();

        var sheets = new List<SignalTable>();
        foreach (var sheet in workbook.Root!.Element(Main + "sheets")?.Elements(Main + "sheet") ?? [])
        {
            var id = (string?)sheet.Attribute(Rel + "id");
            if (id == null || !targets.TryGetValue(id, out var target)) continue;
            var path = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            if (zip.GetEntry(path) is not { } entry) continue;
            sheets.Add(new SignalTable((string?)sheet.Attribute("name") ?? path, Rows(XDocument.Load(entry.Open()), shared)));
        }
        if (sheets.Count == 0) throw new InvalidDataException("The workbook has no sheet.");
        return new SignalWorkbook(sheets);
    }

    private static List<IReadOnlyList<string>> Rows(XDocument sheet, IReadOnlyList<string> shared)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in sheet.Root!.Element(Main + "sheetData")?.Elements(Main + "row") ?? [])
        {
            var line = (int?)row.Attribute("r") ?? rows.Count + 1;
            while (rows.Count < line - 1) rows.Add([]);
            var cells = new List<string>();
            foreach (var c in row.Elements(Main + "c"))
            {
                var column = Column((string?)c.Attribute("r")) ?? cells.Count;
                while (cells.Count < column) cells.Add("");
                cells.Add(Value(c, shared));
            }
            rows.Add(cells);
        }
        return rows;
    }

    /// <summary>The column of a cell reference ("C3" is 2), null without one.</summary>
    private static int? Column(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var n = 0;
        foreach (var ch in reference)
        {
            if (ch is < 'A' or > 'Z') break;
            n = n * 26 + (ch - 'A' + 1);
        }
        return n == 0 ? null : n - 1;
    }

    private static string Value(XElement c, IReadOnlyList<string> shared)
    {
        var v = (string?)c.Element(Main + "v");
        return (string?)c.Attribute("t") switch
        {
            "s" => int.TryParse(v, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
            "inlineStr" => c.Element(Main + "is") is { } inline ? Text(inline) : "",
            "b" => v == "1" ? "TRUE" : "FALSE",
            _ => v ?? "",
        };
    }

    /// <summary>The text of a string item: its t, or the t of its runs, without the phonetic hints.</summary>
    private static string Text(XElement item) =>
        item.Element(Main + "t") is { } t ? t.Value : string.Concat(item.Elements(Main + "r").Select(r => r.Element(Main + "t")?.Value));
}
