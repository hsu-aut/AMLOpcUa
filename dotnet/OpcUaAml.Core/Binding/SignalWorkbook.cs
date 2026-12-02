// A signal list as it comes: a CSV saved from a spreadsheet, or an Excel
// workbook (xlsx). Only the cells' text is read, sheet by sheet, row by row,
// with the rows and columns where Excel has them (an empty row stays, so a
// line number is the one Excel shows). An xlsx is a zip of XML parts
// (ECMA-376 Part 1, SpreadsheetML); no library is needed for its values.

using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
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
    /// <summary>
    /// Reads an xlsx (a zip) or else a CSV, by what the file holds, not its name. A file
    /// Excel holds open is read too: Excel lets others read while it writes.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is no workbook or table this can read.</exception>
    public static SignalWorkbook Read(string path)
    {
        byte[] bytes;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var copy = new MemoryStream())
        {
            file.CopyTo(copy);
            bytes = copy.ToArray();
        }
        if (bytes is [(byte)'P', (byte)'K', ..]) return ReadXlsx(bytes);
        // Named a workbook and none: no table to guess from its text.
        if (path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Ole(bytes) ? OldWorkbook : "The file is named a workbook (.xlsx) but is none.");
        return ReadCsv(bytes, Path.GetFileName(path));
    }

    private const string OldWorkbook = "This is an Excel 97-2003 workbook (.xls) or a protected one; save it as .xlsx or as CSV.";

    /// <summary>An OLE compound file: an Excel 97-2003 workbook, or one protected by a password or a label.</summary>
    private static bool Ole(byte[] b) => b is [0xD0, 0xCF, 0x11, 0xE0, ..];

    // ---- CSV ----

    /// <summary>
    /// A CSV in UTF-16 with its mark (Excel's "Unicode Text"), in UTF-8, or else in Windows-1252
    /// as Excel saves "CSV (semicolon separated)". The separator is the one of semicolon, comma
    /// and tab that the first lines hold equally often; a semicolon inside a NodeId
    /// ("ns=3;s=...") does not count, and in a semicolon list such a NodeId stays one cell.
    /// A cell the table of bindings guarded with an apostrophe ("'=Plant") is read as written.
    /// </summary>
    /// <exception cref="InvalidDataException">An Excel 97-2003 or protected workbook.</exception>
    public static SignalWorkbook ReadCsv(byte[] bytes, string name)
    {
        if (Ole(bytes))
            throw new InvalidDataException(OldWorkbook);
        string text;
        if (bytes is [0xFF, 0xFE, ..]) text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        else if (bytes is [0xFE, 0xFF, ..]) text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        else
        {
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes); }
        }
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        var separator = Separator(text);
        string Done(StringBuilder c) =>
            c.Length > 1 && c[0] == '\'' && "=+-@".Contains(c[1]) ? c.ToString(1, c.Length - 1) : c.ToString();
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
            else if (c == separator) { row.Add(Done(cell)); cell.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(Done(cell));
                cell.Clear();
                rows.Add(separator == ';' ? Rejoined(row) : row);
                row = new List<string>();
            }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(Done(cell));
            rows.Add(separator == ';' ? Rejoined(row) : row);
        }
        return new SignalWorkbook([new SignalTable(name, rows)]);
    }

    /// <summary>The semicolons that belong to a NodeId: after its namespace, before its identifier.</summary>
    private static readonly Regex NodeIdSemicolon = new(@"(svu=[^;,\t""]*|nsu=[^;,\t""]*|ns=\d+);(?=(nsu=|ns=\d|[isgb]=))", RegexOptions.CultureInvariant);

    private static readonly Regex NodeIdStart = new(@"^(svu=[^;]*|nsu=[^;]*|ns=\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex NodeIdRest = new(@"^(nsu=|ns=\d|[isgb]=)", RegexOptions.CultureInvariant);

    /// <summary>A NodeId written without quotes in a semicolon list, split at its own semicolons, made one cell again.</summary>
    private static List<string> Rejoined(List<string> row)
    {
        for (var i = 0; i + 1 < row.Count; i++)
        {
            if (!NodeIdStart.IsMatch(row[i]) || !NodeIdRest.IsMatch(row[i + 1])) continue;
            row[i] = row[i] + ";" + row[i + 1];
            row.RemoveAt(i + 1);
            i--;
        }
        return row;
    }

    private static char Separator(string text)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Take(20).Select(l => NodeIdSemicolon.Replace(l, "$1")).ToList();
        int Count(string line, char s)
        {
            var n = 0;
            var quoted = false;
            foreach (var c in line)
            {
                if (c == '"') quoted = !quoted;
                else if (c == s && !quoted) n++;
            }
            return n;
        }
        // The lines that hold the separator as often as most do: a title line or a comment counts for none.
        int Score(char s) => lines.Select(l => Count(l, s)).Where(n => n > 0).GroupBy(n => n).Select(g => g.Count()).DefaultIfEmpty(0).Max();
        return new[] { ';', ',', '\t' }.OrderByDescending(Score).First();
    }

    // ---- xlsx ----

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>The sheets of an xlsx in their order in the workbook, with the text of each cell.</summary>
    /// <exception cref="InvalidDataException">No xlsx (not a zip, or without a workbook).</exception>
    public static SignalWorkbook ReadXlsx(byte[] bytes)
    {
        if (Ole(bytes))
            throw new InvalidDataException(OldWorkbook);
        try { return ReadZip(bytes); }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException($"The workbook cannot be read: {ex.Message}", ex);
        }
    }

    /// <summary>A part of a workbook unpacked, and the whole: a signal list of 100 000 rows is a few ten megabytes.</summary>
    private const long MaxPart = 256L * 1024 * 1024, MaxWorkbook = 512L * 1024 * 1024;

    private static SignalWorkbook ReadZip(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        // No DTD, no part that unpacks to far more than it holds (review 2026-12-02).
        SafeZip.Check(zip, MaxPart, MaxWorkbook);
        static XDocument Load(ZipArchiveEntry entry)
        {
            using var stream = SafeZip.Open(entry, MaxPart);
            return SafeXml.Load(stream);
        }
        XDocument Part(string name) =>
            zip.GetEntry(name) is { } entry ? Load(entry) : throw new InvalidDataException($"The workbook has no part '{name}'.");
        var workbook = Part("xl/workbook.xml");
        var targets = zip.GetEntry("xl/_rels/workbook.xml.rels") is { } r
            ? Load(r).Root!.Elements(PackageRel + "Relationship").ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!)
            : new Dictionary<string, string>();
        var shared = zip.GetEntry("xl/sharedStrings.xml") is { } s
            ? Load(s).Root!.Elements(Main + "si").Select(Text).ToList()
            : new List<string>();

        var sheets = new List<SignalTable>();
        foreach (var sheet in workbook.Root!.Element(Main + "sheets")?.Elements(Main + "sheet") ?? [])
        {
            var id = (string?)sheet.Attribute(Rel + "id");
            if (id == null || !targets.TryGetValue(id, out var target)) continue;
            var path = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            if (zip.GetEntry(path) is not { } entry) continue;
            sheets.Add(new SignalTable((string?)sheet.Attribute("name") ?? path, Rows(Load(entry), shared)));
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
