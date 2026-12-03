using System.Globalization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Idea 18 (2026-11-28): an assistant asks the plugin for the document's bound values through
/// the AML MCP server. The name of the pipe and the JSON are a contract with AMLMcp; the golden
/// values here stand in its tests too.
/// </summary>
public class BoundValueQueryTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));

    [Fact]
    public void The_pipe_is_named_after_the_document_path()
    {
        Assert.Equal("AMLOpcUa.BoundValues.00a18e28d8a231f4", BoundValuePipe.NameFor(@"C:\Models\Plant.aml"));
        // The same file however it is written.
        Assert.Equal(BoundValuePipe.NameFor(@"C:\Models\Plant.aml"), BoundValuePipe.NameFor("c:/models/PLANT.aml"));
        Assert.NotEqual(BoundValuePipe.NameFor(@"C:\Models\Plant.aml"), BoundValuePipe.NameFor(@"C:\Models\Plant2.aml"));
    }

    [Fact]
    public void A_request_reads_as_the_contract_writes_it()
    {
        var request = BoundValueRequest.Parse("""{"version":1,"element":{"id":"a1","path":"Plant/ST10"},"limit":50}""");

        Assert.Equal(new BoundValueRequest(1, new BoundValueElement("a1", "Plant/ST10"), 50), request);
        Assert.Equal(new BoundValueRequest(1, null, BoundValueRequest.DefaultLimit), BoundValueRequest.Parse("""{"version":1}"""));
    }

    [Fact]
    public void An_answer_is_written_as_the_contract_says()
    {
        var answer = new BoundValueAnswer
        {
            ReadAt = "2026-11-28T10:42:07+01:00",
            Servers = [new BoundValueServer("AMLOpcUa ST10", "opc.tcp://localhost:4840")],
            Values = [new BoundValueRow("id1", "Plant/ST10/Speed", "Value", "AMLOpcUa ST10", "nsu=http://hsu-hh.de/UA/MPS500/;i=1074", "1183", "rpm", "Good")],
            NotRead = 2,
            Problems = ["Gone: no such node"],
        };

        Assert.Equal(
            """{"version":1,"refused":null,"readAt":"2026-11-28T10:42:07+01:00","servers":[{"name":"AMLOpcUa ST10","url":"opc.tcp://localhost:4840"}],"values":[{"id":"id1","path":"Plant/ST10/Speed","attribute":"Value","server":"AMLOpcUa ST10","node":"nsu=http://hsu-hh.de/UA/MPS500/;i=1074","value":"1183","unit":"rpm","status":"Good"}],"notRead":2,"problems":["Gone: no such node"],"truncated":false}""",
            answer.ToJson());
        Assert.Equal("""{"version":1,"refused":"busy","readAt":null,"servers":[],"values":[],"notRead":0,"problems":[],"truncated":false}""",
            BoundValueAnswer.Refuse("busy").ToJson());
    }

    private static (CAEXDocument Doc, InternalElementType Station) NewDocument()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("ST10");
        return (doc, station);
    }

    private static InternalElementType Bound(InternalElementType parent, string name, UaNodeAddress address)
    {
        var e = parent.InternalElement.Append(name);
        AnnexANodeId.Write(e, address);
        e.Attribute.Append("Value").Value = "0";
        return e;
    }

    private static async Task Served(Func<UaClient, Task> body)
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-boundvalues-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        await body(client);
    }

    // Whole-branch review, M8: the live page showed its problem lines in English whatever the plugin's language.
    [Fact]
    public async Task The_problems_of_a_read_are_said_in_the_words_given()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        BoundValueAnswer answer = null!;
        using var late = new CancellationTokenSource();

        await Served(async client =>
        {
            var plan = await BoundValuePlan.PrepareAsync(doc, [(client, "ST10")], null);
            late.Cancel();
            answer = await plan.ReadAsync(200, () => DateTimeOffset.Now, late.Token, (format, args) => "[de] " + string.Format(CultureInfo.InvariantCulture, format, args));
        });

        Assert.Equal(["[de] ST10 did not answer in time."], answer.Problems);
    }

    [Fact]
    public async Task The_bound_values_are_read_fresh_from_the_server_and_the_document_stays()
    {
        var (doc, station) = NewDocument();
        var speed = Bound(station, "Speed", Node(1074));
        var before = doc.CAEXFile.Node.ToString();
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], null, 200, () => new DateTimeOffset(2026, 11, 28, 10, 42, 7, TimeSpan.FromHours(1))));

        Assert.Null(answer.Refused);
        Assert.Equal("2026-11-28T10:42:07+01:00", answer.ReadAt);
        var row = Assert.Single(answer.Values);
        Assert.Equal((speed.ID, "Plant/ST10/Speed", "Value", "ST10", "Good"), (row.Id, row.Path, row.Attribute, row.Server, row.Status));
        Assert.Equal(Node(1074).ToString(), row.Node);
        Assert.NotNull(row.Value);
        Assert.Equal(before, doc.CAEXFile.Node.ToString());
    }

    [Fact]
    public async Task Only_the_values_below_the_element_asked_for_are_read()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        var other = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append("ST20");
        Bound(other, "Speed", Node(1074));
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], new BoundValueElement(other.ID, null), 200, () => DateTimeOffset.Now));

        Assert.Equal("Plant/ST20/Speed", Assert.Single(answer.Values).Path);
    }

    [Fact]
    public async Task An_element_is_also_found_by_its_path()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], new BoundValueElement("not-in-the-editor", "Plant/ST10"), 200, () => DateTimeOffset.Now));

        Assert.Single(answer.Values);
    }

    [Fact]
    public async Task An_element_the_editor_does_not_have_is_refused()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], new BoundValueElement("gone", "Plant/Gone"), 200, () => DateTimeOffset.Now));

        Assert.Equal("element", answer.Refused);
        Assert.Empty(answer.Values);
    }

    [Fact]
    public async Task Values_past_the_limit_are_left_out_and_said_so()
    {
        var (doc, station) = NewDocument();
        Bound(station, "A", Node(1074));
        Bound(station, "B", Node(1074));
        Bound(station, "C", Node(1074));
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], null, 2, () => DateTimeOffset.Now));

        Assert.Equal(new[] { "Plant/ST10/A", "Plant/ST10/B" }, answer.Values.Select(v => v.Path).ToArray());
        Assert.True(answer.Truncated);
    }

    [Fact]
    public async Task Bindings_to_no_server_connected_are_counted_as_not_read()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Here", Node(1074));
        Bound(station, "Elsewhere", Node(1074) with { ServerUri = "urn:plc:somewhere" });
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], null, 200, () => DateTimeOffset.Now));

        Assert.Equal("Plant/ST10/Here", Assert.Single(answer.Values).Path);
        Assert.Equal(1, answer.NotRead);
    }

    [Fact]
    public async Task A_node_the_server_lacks_is_a_row_with_its_status()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Gone", Node(999999));
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], null, 200, () => DateTimeOffset.Now));

        var row = Assert.Single(answer.Values);
        Assert.Equal("BadNodeIdUnknown", row.Status);
        Assert.Null(row.Value);
    }
    // Review 2026-11-28 (6): a hierarchy is asked for by its name or ID, its counts are its own.
    [Fact]
    public async Task A_hierarchy_is_asked_for_by_its_name_or_its_id()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        var other = doc.CAEXFile.InstanceHierarchy.Append("Other");
        other.ID = "ih-other";
        Bound(other.InternalElement.Append("ST20"), "Speed", Node(1074));
        Bound(other.InternalElement.Append("ST30"), "Elsewhere", Node(1074) with { ServerUri = "urn:plc:somewhere" });
        (BoundValueAnswer ByName, BoundValueAnswer ById) seen = default;

        await Served(async client => seen = (
            await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], new BoundValueElement(null, "Other"), 200, () => DateTimeOffset.Now),
            await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], new BoundValueElement(other.ID, null), 200, () => DateTimeOffset.Now)));

        Assert.Equal("Other/ST20/Speed", Assert.Single(seen.ByName.Values).Path);
        Assert.Equal(1, seen.ByName.NotRead);
        Assert.Equal("Other/ST20/Speed", Assert.Single(seen.ById.Values).Path);
    }

    // Review 2026-11-28 (10): an element of a class library holds no bound values of the plant.
    [Fact]
    public async Task An_element_outside_the_instance_hierarchies_is_refused()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        var template = doc.CAEXFile.SystemUnitClassLib.Append("Lib").SystemUnitClass.Append("Station").InternalElement.Append("Speed");
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], new BoundValueElement(template.ID, null), 200, () => DateTimeOffset.Now));

        Assert.Equal("element", answer.Refused);
    }

    // Review 2026-11-28 (1, 3): past the deadline the answer says which server did not answer in time, it does not throw.
    [Fact]
    public async Task A_server_not_answering_in_time_is_named_in_the_answer()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        BoundValueAnswer answer = null!;
        using var passed = new CancellationTokenSource();
        passed.Cancel();

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10")], null, 200, () => DateTimeOffset.Now, passed.Token));

        Assert.Null(answer.Refused);
        Assert.Contains("ST10 did not answer in time.", answer.Problems);
    }

    // Review 2026-11-28 (9): what does not depend on the server is named once, with several servers.
    [Fact]
    public async Task A_problem_of_the_document_is_named_once_with_several_servers()
    {
        var (doc, station) = NewDocument();
        var broken = station.InternalElement.Append("Broken");
        broken.Attribute.Append("Value");
        broken.Attribute.Append(AnnexANodeId.AttributeName).Attribute.Append("RootNodeId");
        BoundValueAnswer answer = null!;

        await Served(async client =>
            answer = await BoundValueQuery.ReadAsync(doc, [(client, "ST10"), (client, "ST10 again")], null, 200, () => DateTimeOffset.Now));

        Assert.Single(answer.Problems);
    }

    // Review 2026-11-28 (5): a question about one element resolves the indirect NodeIds below it only.
    [Fact]
    public async Task Only_the_bindings_within_are_resolved()
    {
        var (doc, station) = NewDocument();
        Bound(station, "Speed", Node(1074));
        var elsewhere = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append("ST20").InternalElement.Append("Aliased");
        elsewhere.Attribute.Append("Value");
        elsewhere.Attribute.Append(AnnexANodeId.AttributeName).Attribute.Append("Alias").Attribute.Append("AliasName").Value = "NoSuchAlias";
        var unresolved = new List<ValueSnapshot.Unresolved>();

        await Served(async client =>
            await ValueSnapshot.ResolvedTargetsAsync(doc, client, unresolved, e => e.Node == station.Node || e.Node.Ancestors().Contains(station.Node), CancellationToken.None));

        Assert.Empty(unresolved);
    }
}
