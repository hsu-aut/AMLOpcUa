using System.Globalization;
using System.IO.Compression;
using System.Text;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Binding;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Bindings from a signal list (2026-11-27): any table with a row per signal, an
/// element named by name or path, a variable by NodeId, path or name; and the
/// bindings as a table that is read back without asking for its columns.
/// </summary>
public class SignalListTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly IReadOnlyList<string> Namespaces = ["http://opcfoundation.org/UA/", Mps500];
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));

    private static readonly IReadOnlyList<ServerVariable> Variables =
    [
        new(Node(1074), ["MPS500", "ST10", "Swivel", "Speed"], "Double"),
        new(Node(1080), ["MPS500", "ST30", "Spindle", "Speed"], "Double"),
        new(Node(1059), ["MPS500", "ST10", "StationNumber"], "String"),
    ];

    private static CAEXDocument Plant()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var plant = doc.CAEXFile.InstanceHierarchy.Append("Plant");
        plant.InternalElement.Append("ST30").InternalElement.Append("Spindle").InternalElement.Append("Speed");
        plant.InternalElement.Append("ST10").InternalElement.Append("Swivel").InternalElement.Append("Speed");
        plant.InternalElement.Append("Cooling");
        return doc;
    }

    private static InternalElementType Find(CAEXDocument doc, string path)
    {
        var parts = path.Split('/');
        var e = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement[parts[0]]!;
        foreach (var p in parts.Skip(1)) e = e.InternalElement[p]!;
        return e;
    }

    private static SignalTable Table(params string[][] rows) => new("Sheet", rows);

    private static readonly SignalColumns Columns = new(Header: 0, Element: 0, Variable: 1);

    // ---- reading the file ----

    [Fact]
    public void A_csv_from_excel_in_windows_1252_with_semicolons_and_quotes()
    {
        var text = "Element;NodeId\r\nKühlung;\"ns=3;s=\"\"DB\"\".\"\"X\"\"\"\r\n\r\nLüfter;i=5\r\n";
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(text);

        var table = Assert.Single(SignalWorkbook.ReadCsv(bytes, "list.csv").Sheets);

        Assert.Equal("list.csv", table.Name);
        Assert.Equal(["Element", "NodeId"], table.Rows[0]);
        Assert.Equal(["Kühlung", "ns=3;s=\"DB\".\"X\""], table.Rows[1]);
        Assert.Empty(table.Rows[2].Where(c => c.Length > 0));
        Assert.Equal(["Lüfter", "i=5"], table.Rows[3]);
    }

    [Fact]
    public void A_csv_in_utf8_with_commas()
    {
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("Element,Variable\nSpindel,\"a, b\"\n")).ToArray();

        var table = Assert.Single(SignalWorkbook.ReadCsv(bytes, "list.csv").Sheets);

        Assert.Equal(["Spindel", "a, b"], table.Rows[1]);
    }

    [Fact]
    public void An_xlsx_with_two_sheets_shared_and_inline_strings_and_gaps()
    {
        var bytes = Xlsx(
            ("ST10", """
                <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>Variable</t></is></c></row>
                <row r="3"><c r="A3" t="s"><v>1</v></c><c r="C3"><v>1074</v></c></row>
                """),
            ("ST20", """<row r="1"><c r="A1" t="str"><v>Drill</v></c><c r="B1" t="b"><v>1</v></c></row>"""));

        var sheets = SignalWorkbook.ReadXlsx(bytes).Sheets;

        Assert.Equal(["ST10", "ST20"], sheets.Select(s => s.Name));
        Assert.Equal(["Element", "Variable"], sheets[0].Rows[0]);
        Assert.Empty(sheets[0].Rows[1].Where(c => c.Length > 0));
        Assert.Equal(["Swivel", "", "1074"], sheets[0].Rows[2]);
        Assert.Equal(["Drill", "TRUE"], sheets[1].Rows[0]);
    }

    /// <summary>A workbook as Excel writes it, reduced to what a reader needs.</summary>
    private static byte[] Xlsx(params (string Name, string Rows)[] sheets)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Entry(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
            Entry("xl/workbook.xml", $"""<workbook xmlns="{main}" xmlns:r="{rel}"><sheets>"""
                + string.Concat(sheets.Select((s, i) => $"""<sheet name="{s.Name}" sheetId="{i + 1}" r:id="rId{i + 1}"/>""")) + "</sheets></workbook>");
            Entry("xl/_rels/workbook.xml.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">"""
                + string.Concat(sheets.Select((_, i) => $"""<Relationship Id="rId{i + 1}" Type="{rel}/worksheet" Target="worksheets/sheet{i + 1}.xml"/>""")) + "</Relationships>");
            Entry("xl/sharedStrings.xml", $"""<sst xmlns="{main}"><si><t>Element</t></si><si><r><t>Swi</t></r><r><t>vel</t></r></si></sst>""");
            for (var i = 0; i < sheets.Length; i++)
                Entry($"xl/worksheets/sheet{i + 1}.xml", $"""<worksheet xmlns="{main}"><sheetData>{sheets[i].Rows}</sheetData></worksheet>""");
        }
        return stream.ToArray();
    }

    // ---- which columns ----

    [Fact]
    public void The_columns_are_guessed_from_their_heading()
    {
        var table = Table(["Signalliste ST30"], [], ["Nr", "Bezeichnung", "Datentyp", "OPC UA NodeId"], ["1", "Speed", "REAL", "ns=1;i=1080"]);

        Assert.Equal(new SignalColumns(Header: 2, Element: 1, Variable: 3), SignalList.Guess(table));
    }

    [Fact]
    public void Without_a_heading_the_first_two_columns_are_taken()
    {
        Assert.Equal(new SignalColumns(Header: -1, Element: 0, Variable: 1), SignalList.Guess(Table(["Speed", "ns=1;i=1080"])));
    }

    // ---- what each row finds ----

    [Fact]
    public void Each_row_finds_its_element_and_variable_or_says_what_is_missing()
    {
        var doc = Plant();
        var table = Table(
            ["Element", "Variable"],
            ["Plant/ST30/Spindle/Speed", $"nsu={Mps500};i=1080"],
            ["Swivel/Speed", "ST10/Swivel/Speed"],
            ["speed", "StationNumber"],
            ["Cooling", "Speed"],
            ["Heater", "ns=1;i=1059"],
            ["Cooling", "NoSuch"],
            [],
            ["Note: station 30", ""]);

        var rows = SignalList.Propose(doc, table, Columns, Variables, Namespaces);

        Assert.Equal([2, 3, 4, 5, 6, 7, 9], rows.Select(r => r.Line));
        Assert.Equal(
        [
            SignalRowState.Found, SignalRowState.Found, SignalRowState.ElementAmbiguous, SignalRowState.VariableAmbiguous,
            SignalRowState.ElementMissing, SignalRowState.VariableMissing, SignalRowState.Skipped,
        ], rows.Select(r => r.State));
        Assert.Equal(Node(1080), rows[0].Variable!.Address);
        Assert.Equal(Node(1074), rows[1].Variable!.Address);
        Assert.Equal(2, rows[2].Elements.Count);
        Assert.Equal(Node(1059), rows[2].Variable!.Address);
        Assert.True(rows[0].Bind);
        Assert.False(rows[2].Bind);
    }

    // Cleanup 2026-12-01 (signal-list, deferred): paths took '/' only; a list written on Windows has '\'.
    [Fact]
    public void Paths_may_be_written_with_backslashes()
    {
        var doc = Plant();
        var table = Table(["Element", "Variable"], [@"Plant\ST30\Spindle\Speed", @"ST10\Swivel\Speed"]);

        var rows = SignalList.Propose(doc, table, Columns, Variables, Namespaces);

        Assert.Equal(SignalRowState.Found, rows.Single().State);
        Assert.Equal(Node(1074), rows[0].Variable!.Address);
    }

    // Review 2026-12-01 (R5): a name holding a backslash still matches, as the bindings table writes it.
    [Fact]
    public void A_name_with_a_backslash_still_matches()
    {
        var doc = Plant();
        doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["ST30"]!.InternalElement.Append(@"Pump\1");
        var table = Table(["Element", "Variable"], [@"Plant/ST30/Pump\1", "ST10/Swivel/Speed"]);

        var rows = SignalList.Propose(doc, table, Columns, Variables, Namespaces);

        Assert.Equal(SignalRowState.Found, rows.Single().State);
        Assert.Equal(@"Pump\1", rows[0].Element!.Name);
    }

    [Fact]
    public void A_choice_among_several_makes_the_row_bindable()
    {
        var doc = Plant();
        var rows = SignalList.Propose(doc, Table(["Element", "Variable"], ["Speed", "StationNumber"]), Columns, Variables, Namespaces);

        var chosen = SignalList.Judge([rows[0] with { Element = rows[0].Elements.First(e => e.CAEXParent is InternalElementType { Name: "Swivel" }) }]);

        Assert.Equal(SignalRowState.Found, chosen[0].State);
        Assert.True(chosen[0].Bind);
    }

    [Fact]
    public void Bound_already_bound_elsewhere_and_twice_in_the_list()
    {
        var doc = Plant();
        AnnexANodeId.Write(Find(doc, "ST30/Spindle/Speed"), Node(1080));
        AnnexANodeId.Write(Find(doc, "ST10/Swivel/Speed"), Node(1059));
        var table = Table(
            ["Element", "Variable"],
            ["ST30/Spindle/Speed", "ns=1;i=1080"],
            ["ST10/Swivel/Speed", "ns=1;i=1074"],
            ["Cooling", "ns=1;i=1059"],
            ["Cooling", "ns=1;i=1074"]);

        var rows = SignalList.Propose(doc, table, Columns, Variables, Namespaces);

        Assert.Equal([SignalRowState.BoundAlready, SignalRowState.BoundElsewhere, SignalRowState.Found, SignalRowState.Twice], rows.Select(r => r.State));
        Assert.Equal([false, false, true, false], rows.Select(r => r.Bind));
    }

    [Fact]
    public void Binding_gives_the_element_its_nodeid_with_the_server_and_a_value()
    {
        var doc = Plant();
        var rows = SignalList.Propose(doc, Table(["Element", "Variable"], ["Cooling", "ns=1;i=1059"]), Columns, Variables, Namespaces);

        Assert.Equal(1, SignalList.Apply(rows, "urn:plant"));

        var cooling = Find(doc, "Cooling");
        Assert.Equal(Node(1059) with { ServerUri = "urn:plant" }, AnnexANodeId.Of(cooling));
        Assert.NotNull(cooling.Attribute["Value"]);
    }

    // ---- the bindings as a table ----

    [Fact]
    [Trait("Speed", "Slow")]
    public async Task The_bindings_as_a_table_are_read_back_without_asking_for_the_columns()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-signallist-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var doc = Plant();
        var swivel = Find(doc, "ST10/Swivel/Speed");
        AnnexANodeId.Write(swivel, Node(1074));
        var value = swivel.Attribute.Append("Value");
        value.AttributeDataType = "xs:double";
        value.Unit = "1/min";
        AnnexANodeId.Write(Find(doc, "Cooling"), Node(1059));
        Find(doc, "Cooling").Attribute.Append("Value");

        var csv = await BindingTable.ToCsvAsync(doc, client, CultureInfo.GetCultureInfo("de-DE"));
        var lines = csv.Split(Environment.NewLine);
        Assert.Equal("Element;Attribute;NodeId;Server path;Data type;Unit", lines[0]);
        Assert.StartsWith($"Plant/ST10/Swivel/Speed;Value;\"{Node(1074)}\";", lines[1]);
        Assert.EndsWith("/Speed;xs:double;1/min", lines[1]);

        // Unbound again, the table binds it once more.
        swivel.Attribute[AnnexANodeId.AttributeName]!.Remove();
        var table = Assert.Single(SignalWorkbook.ReadCsv(new UTF8Encoding(true).GetBytes(csv), "bindings.csv").Sheets);
        var columns = SignalList.Guess(table);
        var all = (await ServerVariables.CollectAsync(client)).Variables;
        var rows = SignalList.Propose(doc, table, columns, all, client.NamespaceTable);

        Assert.Equal(new SignalColumns(Header: 0, Element: 0, Variable: 2) { Attribute = 1 }, columns);
        Assert.Equal([SignalRowState.Found, SignalRowState.BoundAlready], rows.Select(r => r.State));
    }

    // ---- review 2026-11-27 ----

    [Fact]
    public void An_element_bound_another_way_is_not_bound_again()
    {
        var doc = Plant();
        var cooling = Find(doc, "Cooling");
        cooling.Attribute.Append("Temperature").Attribute.Append(LegacyOpcUaVariable.SubAttribute);

        var rows = SignalList.Propose(doc, Table(["Element", "Variable"], ["Cooling", "ns=1;i=1059"]), Columns, Variables, Namespaces);

        Assert.Equal(SignalRowState.BoundOtherwise, rows[0].State);
        Assert.False(rows[0].Bind);
        Assert.False(rows[0].Bindable);
    }

    [Fact]
    public void A_browse_path_binding_to_the_same_variable_is_bound_already()
    {
        var doc = Plant();
        var cooling = Find(doc, "Cooling");
        var nodeId = cooling.Attribute.Append(AnnexANodeId.AttributeName);
        var root = nodeId.Attribute.Append("RootNodeId");
        root.Attribute.Append("NamespaceUri").Value = Mps500;
        root.Attribute.Append("NumericId").Value = "1000";
        var target = nodeId.Attribute.Append("BrowsePath").Attribute.Append("Elements").Attribute.Append("0").Attribute.Append("TargetName");
        target.Attribute.Append("NamespaceUri").Value = Mps500;
        target.Attribute.Append("Name").Value = "StationNumber";
        var resolved = new Dictionary<System.Xml.Linq.XElement, UaNodeAddress> { [cooling.Node] = Node(1059) };

        var rows = SignalList.Propose(doc, Table(["Element", "Variable"], ["Cooling", "ns=1;i=1059"], ["Cooling", "ns=1;i=1074"]), Columns, Variables, Namespaces, resolved);

        Assert.Equal([SignalRowState.BoundAlready, SignalRowState.Twice], rows.Select(r => r.State));
    }

    // Review 2026-11-27: twin plants have the same NodeIds; an element bound to the other twin read "bound already".
    [Fact]
    public void An_element_bound_to_the_same_nodeid_on_another_server_is_bound_elsewhere()
    {
        var doc = Plant();
        AnnexANodeId.Write(Find(doc, "Cooling"), Node(1059) with { ServerUri = "urn:twin-a" });
        var table = Table(["Element", "Variable"], ["Cooling", "ns=1;i=1059"]);

        var onB = SignalList.Propose(doc, table, Columns, Variables, Namespaces, serves: uri => uri == "urn:twin-b");
        var onA = SignalList.Propose(doc, table, Columns, Variables, Namespaces, serves: uri => uri == "urn:twin-a");

        Assert.Equal(SignalRowState.BoundElsewhere, onB[0].State);
        Assert.True(onB[0].Bindable);
        Assert.Equal(SignalRowState.BoundElsewhere, SignalList.Judge(onB, serves: uri => uri == "urn:twin-b")[0].State);
        Assert.Equal(SignalRowState.BoundAlready, onA[0].State);
    }

    [Fact]
    public void Full_paths_match_variables_read_below_a_selected_object()
    {
        IReadOnlyList<ServerVariable> below = [new(Node(1074), ["Swivel", "Speed"], "Double")];

        var rooted = SignalList.Rooted(below, ["MPS500", "ST10"]);
        var rows = SignalList.Propose(Plant(), Table(["Element", "Variable"], ["Swivel/Speed", "Objects/MPS500/ST10/Swivel/Speed"]), Columns, rooted, Namespaces);

        Assert.Equal(SignalRowState.Found, rows[0].State);
        Assert.Equal(["MPS500", "ST10", "Swivel", "Speed"], rooted[0].Path);
    }

    [Fact]
    public void A_list_open_in_excel_is_read()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("opcuaaml-signallist-").FullName, "list.csv");
        File.WriteAllText(path, "Element;NodeId\r\nCooling;i=5\r\n");
        using var excel = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var table = Assert.Single(SignalWorkbook.Read(path).Sheets);

        Assert.Equal(["Cooling", "i=5"], table.Rows[1]);
    }

    [Fact]
    public void A_comma_list_whose_nodeids_hold_semicolons_is_split_at_the_commas()
    {
        var table = Assert.Single(SignalWorkbook.ReadCsv(Encoding.UTF8.GetBytes("Motor1,ns=3;s=Speed\nMotor2,ns=3;s=Torque\n"), "l.csv").Sheets);

        Assert.Equal(["Motor1", "ns=3;s=Speed"], table.Rows[0]);
    }

    [Fact]
    public void A_title_line_does_not_decide_the_separator()
    {
        var table = Assert.Single(SignalWorkbook.ReadCsv(Encoding.UTF8.GetBytes("Signalliste Anlage 3\nElement,NodeId\nMotor1,i=5\n"), "l.csv").Sheets);

        Assert.Equal(["Motor1", "i=5"], table.Rows[2]);
    }

    [Fact]
    public void An_unquoted_nodeid_in_a_semicolon_list_stays_one_cell()
    {
        var table = Assert.Single(SignalWorkbook.ReadCsv(Encoding.UTF8.GetBytes("Element;NodeId;Comment\nMotor1;ns=3;s=\"DB\".\"Speed\";fast\n"), "l.csv").Sheets);

        Assert.Equal(["Motor1", "ns=3;s=\"DB\".\"Speed\"", "fast"], table.Rows[1]);
    }

    [Fact]
    public void Unicode_text_from_excel_is_read()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Element\tNodeId\r\nKühlung\ti=5\r\n")).ToArray();

        var table = Assert.Single(SignalWorkbook.ReadCsv(bytes, "list.txt").Sheets);

        Assert.Equal(["Kühlung", "i=5"], table.Rows[1]);
    }

    [Fact]
    public void An_old_or_protected_workbook_says_so()
    {
        byte[] ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0];

        var ex = Assert.Throws<InvalidDataException>(() => SignalWorkbook.ReadCsv(ole, "list.xls"));

        Assert.Contains("xlsx", ex.Message);
    }

    [Fact]
    public void A_broken_workbook_is_no_crash_but_says_so()
    {
        var bytes = Xlsx(("ST10", """<row r="abc"><c r="A1"><v>1</v></c></row>"""));

        Assert.Throws<InvalidDataException>(() => SignalWorkbook.ReadXlsx(bytes));
    }

    [Fact]
    public void A_name_that_starts_like_a_formula_comes_back_from_the_table()
    {
        var table = Assert.Single(SignalWorkbook.ReadCsv(Encoding.UTF8.GetBytes("Element;NodeId\n'=Anlage1/Motor;i=5\n"), "l.csv").Sheets);

        Assert.Equal("=Anlage1/Motor", table.Rows[1][0]);
    }

    [Fact]
    [Trait("Speed", "Slow")]
    public async Task NodeIds_beyond_the_search_are_asked_of_the_server_at_once()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-signallist-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var book = new SignalWorkbook([Table(["Element", "Variable", "Other"], ["A", $"nsu={Mps500};i=1074", "i=85"], ["B", $"nsu={Mps500};i=999999", ""])]);

        var more = await SignalList.CompleteAsync(book, [], client);

        Assert.Equal([Node(1074)], more.Select(v => v.Address));
    }
}
