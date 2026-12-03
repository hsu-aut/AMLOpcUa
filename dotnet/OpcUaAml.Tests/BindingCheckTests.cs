using System.Globalization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Check bindings (2026-11-27): every bound value beside its variable, a change
/// counted only after the first value, and the list as CSV. Whether a binding
/// is right is the person's call; the check only shows what reacts.
/// </summary>
public class BindingCheckTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));
    private static readonly UaNodeAddress SwivelSpeed = Node(1074), StationNumber = Node(1059);

    private static UaReadResult Read(UaNodeAddress address, object? value, bool good = true) =>
        new(address, value, value?.GetType().Name, good, good ? "Good" : "BadCommunicationError");

    private static (CAEXDocument Doc, InternalElementType Plant) Document()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var plant = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
        return (doc, plant);
    }

    private static InternalElementType Bound(InternalElementType parent, string name, UaNodeAddress address)
    {
        var element = parent.InternalElement.Append(name);
        AnnexANodeId.Write(element, address);
        element.Attribute.Append("Value");
        return element;
    }

    private static BindingCheckRow Row(UaNodeAddress address) => new(null, "Station/Swivel", address, "ST/Swivel/Speed");

    [Fact]
    public void The_first_value_is_no_change()
    {
        var row = Row(SwivelSpeed);

        Assert.False(row.Take(Read(SwivelSpeed, 1000.0), DateTime.Now));

        Assert.Equal("1000", row.Value);
        Assert.Equal(0, row.Changes);
        Assert.Null(row.Last);
    }

    [Fact]
    public void Another_value_is_a_change_and_the_same_one_is_none()
    {
        var row = Row(SwivelSpeed);
        var at = new DateTime(2026, 11, 27, 14, 3, 12);
        row.Take(Read(SwivelSpeed, 1000.0), at.AddSeconds(-5));

        Assert.True(row.Take(Read(SwivelSpeed, 1500.0), at));
        Assert.False(row.Take(Read(SwivelSpeed, 1500.0), at.AddSeconds(1)));

        Assert.Equal(1, row.Changes);
        Assert.Equal(at, row.Last);
        Assert.Equal("1500", row.Value);
    }

    [Fact]
    public void A_value_turning_bad_is_a_change()
    {
        var row = Row(SwivelSpeed);
        row.Take(Read(SwivelSpeed, 1000.0), DateTime.Now);

        Assert.True(row.Take(Read(SwivelSpeed, null, good: false), DateTime.Now));

        Assert.False(row.Good);
        Assert.Equal("BadCommunicationError", row.Status);
    }

    // Review 2026-11-27: servers report BadWaitingForInitialData first; the first real value is where it stands.
    [Fact]
    public void A_bad_value_before_the_first_good_one_is_no_change()
    {
        var row = Row(SwivelSpeed);
        row.Take(Read(SwivelSpeed, null, good: false), DateTime.Now);

        Assert.False(row.Take(Read(SwivelSpeed, 1000.0), DateTime.Now));

        Assert.Equal(0, row.Changes);
        Assert.True(row.Good);
    }

    [Fact]
    public void Starting_again_counts_from_zero_and_keeps_the_tick_and_the_value()
    {
        var row = Row(SwivelSpeed);
        row.Take(Read(SwivelSpeed, 1000.0), DateTime.Now);
        row.Take(Read(SwivelSpeed, 1500.0), DateTime.Now);
        row.Checked = true;

        row.Restart();

        Assert.Equal(0, row.Changes);
        Assert.Null(row.Last);
        Assert.True(row.Checked);
        Assert.Equal("1500", row.Value);
        Assert.False(row.Take(Read(SwivelSpeed, 1500.0), DateTime.Now));
        Assert.True(row.Take(Read(SwivelSpeed, 1200.0), DateTime.Now));
    }

    [Fact]
    public void The_list_as_csv_names_the_server_and_what_was_ticked()
    {
        var a = new BindingCheckRow(null, "Station/Swivel", SwivelSpeed, "ST10/Swivel/Speed") { Checked = true };
        a.Take(Read(SwivelSpeed, 1000.0), DateTime.Now);
        a.Take(Read(SwivelSpeed, 1500.5), new DateTime(2026, 11, 27, 14, 3, 12));
        var b = new BindingCheckRow(null, "Station/Number", StationNumber, "ST10/StationNumber");
        var c = new BindingCheckRow(null, "Station/Broken", null, "", "'NodeId' has no RootNodeId.");

        var csv = BindingCheck.ToCsv([a, b, c], ["opc.tcp://plant:4840"], new DateTime(2026, 11, 27, 14, 5, 0), CultureInfo.GetCultureInfo("de-DE"));
        var lines = csv.Split(Environment.NewLine);

        Assert.Equal("Server;opc.tcp://plant:4840", lines[0]);
        Assert.Equal("Checked at;2026-11-27 14:05:00", lines[1]);
        Assert.Equal("Checked;Element;Variable;NodeId;Value;Last change;Changes;Status;Server;Quality;Source timestamp (UTC)", lines[3]);
        Assert.Equal($"yes;Station/Swivel;ST10/Swivel/Speed;\"{SwivelSpeed}\";1500,5;2026-11-27 14:03:12;1;Good;opc.tcp://plant:4840;good;", lines[4]);
        Assert.Equal($"no;Station/Number;ST10/StationNumber;\"{StationNumber}\";;;0;;opc.tcp://plant:4840;;", lines[5]);
        Assert.Equal("no;Station/Broken;;;;;0;'NodeId' has no RootNodeId.;opc.tcp://plant:4840;;", lines[6]);
    }

    // Review 2026-11-27: with several servers a row of the CSV could not be told to its server.
    [Fact]
    public void Each_line_of_the_csv_names_its_server_where_several_are_checked()
    {
        var a = new BindingCheckRow(null, "Station/Swivel", SwivelSpeed, "ST10/Swivel/Speed") { Server = "Line A" };
        var b = new BindingCheckRow(null, "Station/Swivel", SwivelSpeed, "ST10/Swivel/Speed") { Server = "Line B" };

        var c = new BindingCheckRow(null, "Station/Loose", SwivelSpeed, "ST10/Swivel/Speed");

        var lines = BindingCheck.ToCsv([a, b, c], ["opc.tcp://a:4840", "opc.tcp://b:4840"], DateTime.Now, CultureInfo.InvariantCulture)
            .Split(Environment.NewLine);

        Assert.Equal("Server,\"opc.tcp://a:4840, opc.tcp://b:4840\"", lines[0]);
        // The server is the third column from the end: Quality and Source timestamp (UTC) follow it (P1b).
        Assert.Equal("Line A", lines[4].Split(',')[^3]);
        Assert.Equal("Line B", lines[5].Split(',')[^3]);
        // Review 2026-12-02: a row of no server got the list of all of them.
        Assert.Equal("", lines[6].Split(',')[^3]);
    }

    // Review 2026-12-04 (P1b, minor): a value stale while its connection is lost was written "good".
    [Fact]
    public void The_csv_writes_stale_for_a_value_of_a_lost_connection()
    {
        var row = Row(SwivelSpeed);
        row.Take(Read(SwivelSpeed, 12.5), DateTime.Now);
        row.MarkStale(DateTime.Now);

        var line = BindingCheck.ToCsv([row], ["opc.tcp://plant:4840"], DateTime.Now, CultureInfo.InvariantCulture).Split(Environment.NewLine)[4];

        Assert.Equal("stale", line.Split(',')[^2]);
    }

    // Review 2026-12-04 (P1b, minor): a screen reader heard an Uncertain or stale value as a good one; only the colour told.
    [Fact]
    public void A_row_names_its_quality_for_a_screen_reader()
    {
        var good = Row(SwivelSpeed);
        good.Take(Read(SwivelSpeed, 12.5), DateTime.Now);
        var uncertain = Row(SwivelSpeed);
        uncertain.Take(new UaReadResult(SwivelSpeed, 12.5, "Double", false, "UncertainLastUsableValue"), DateTime.Now);
        var bad = Row(SwivelSpeed);
        bad.Take(new UaReadResult(SwivelSpeed, null, null, false, "BadSensorFailure"), DateTime.Now);
        var stale = Row(SwivelSpeed);
        stale.Take(Read(SwivelSpeed, 12.5), DateTime.Now);
        stale.MarkStale(new DateTime(2026, 12, 4, 10, 42, 13));

        Assert.Equal("Station/Swivel: 12.5", good.ToString());
        Assert.Equal("Station/Swivel: 12.5, uncertain (UncertainLastUsableValue)", uncertain.ToString());
        Assert.Equal("Station/Swivel: bad (BadSensorFailure)", bad.ToString());
        Assert.Equal("Station/Swivel: 12.5, stale since 10:42:13", stale.ToString());
    }

    // Review 2026-11-27: the value went through a double, "0012" became 12 and an integer above 2^53 was rounded.
    [Theory]
    [InlineData("0012", "0012")]
    [InlineData(9007199254740993UL, "9007199254740993")]
    [InlineData(-12345678901234567L, "-12345678901234567")]
    [InlineData(2.5e-8, "2,5E-08")]
    [InlineData("1.5.2026", "1.5.2026")]
    public void The_csv_keeps_the_value_as_the_server_gave_it(object value, string cell)
    {
        var row = Row(SwivelSpeed);
        row.Take(Read(SwivelSpeed, value), DateTime.Now);

        var line = BindingCheck.ToCsv([row], ["opc.tcp://plant:4840"], DateTime.Now, CultureInfo.GetCultureInfo("de-DE")).Split(Environment.NewLine)[4];

        // The NodeId holds a semicolon and is quoted: counted from the end.
        Assert.Equal(cell, line.Split(';')[^7]);
    }

    // Review 2026-11-27: a binding the server cannot resolve is the one the check should show.
    [Fact]
    [Trait("Speed", "Slow")]
    public async Task A_binding_that_cannot_be_resolved_has_a_row_that_says_why()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-bindingcheck-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var (doc, station) = Document();
        var broken = station.InternalElement.Append("Broken");
        broken.Attribute.Append(AnnexANodeId.AttributeName).Attribute.Append("RootNodeId");
        broken.Attribute.Append("Value");

        var row = Assert.Single(await BindingCheck.RowsAsync(doc, client, null));

        Assert.Equal("Plant/Station/Broken", row.Element);
        Assert.Null(row.Address);
        Assert.False(row.Good);
        Assert.Contains("NamespaceUri", row.Problem);
    }

    [Fact]
    [Trait("Speed", "Slow")]
    public async Task Each_bound_value_comes_with_its_element_and_variable_below_the_chosen_element()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-bindingcheck-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var (doc, station) = Document();
        var swivel = Bound(station, "Swivel", SwivelSpeed);
        var other = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append("Other");
        Bound(other, "Number", StationNumber);

        var all = await BindingCheck.RowsAsync(doc, client, null);
        var below = await BindingCheck.RowsAsync(doc, client, station);

        Assert.Equal(["Plant/Station/Swivel", "Plant/Other/Number"], all.Select(r => r.Element));
        var row = Assert.Single(below);
        Assert.Same(swivel.Node, row.Owner!.Node);
        Assert.Equal(SwivelSpeed, row.Address);
        Assert.EndsWith("/Speed", row.Variable);
    }
}
