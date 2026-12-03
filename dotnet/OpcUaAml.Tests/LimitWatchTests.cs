using System.Globalization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Alarms;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Watch limits (2026-11-27): the limits a document sets for bound values, a
/// minimum and maximum or the values allowed (CAEX constraints) and the limit
/// and state alarms "Create alarm…" writes, checked against the values the
/// server reports. Nothing is written into the document or the plant.
/// </summary>
public class LimitWatchTests(DiDocument di) : IClassFixture<DiDocument>
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));
    private static readonly UaNodeAddress SwivelSpeed = Node(1074), StationNumber = Node(1059);

    private static UaReadResult Read(object? value, bool good = true) =>
        new(SwivelSpeed, value, value?.GetType().Name, good, good ? "Good" : "BadCommunicationError");

    private static Limit Range(double? min, double? max) =>
        new(null!, "Plant/Station/Speed", SwivelSpeed, LimitKind.Range) { Min = min, Max = max };

    private static Limit Allowed(params string[] values) =>
        new(null!, "Plant/Station/Mode", SwivelSpeed, LimitKind.Allowed) { Allowed = values };

    private static async Task<(NodeSetServerHost Host, UaClient Client)> PlantAsync()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-limits-").FullName;
        var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        return (host, client);
    }

    private static InternalElementType Bound(InternalElementType parent, string name, UaNodeAddress? address, string type = "xs:double")
    {
        var element = parent.InternalElement.Append(name);
        if (address != null) AnnexANodeId.Write(element, address);
        element.Attribute.Append("Value").AttributeDataType = type;
        return element;
    }

    private static void MinMax(AttributeType attribute, string name, string? min, string? max, string? exactly = null)
    {
        var c = attribute.Constraint.Append();
        c.Name = name;
        var ordinal = c.New_OrdinalType();
        if (min != null) ordinal.RequiredMinValue = min;
        if (max != null) ordinal.RequiredMaxValue = max;
        if (exactly != null) ordinal.RequiredValue = exactly;
    }

    private static void Values(AttributeType attribute, string name, params string[] values)
    {
        var c = attribute.Constraint.Append();
        c.Name = name;
        var nominal = c.New_NominalType();
        foreach (var v in values) nominal.RequiredValue.Append(v);
    }

    [Fact]
    public void A_range_tells_a_number_outside_it_and_includes_its_ends()
    {
        var limit = Range(0, 3000);

        Assert.True(limit.Outside(3150.0));
        Assert.True(limit.Outside(-1));
        Assert.False(limit.Outside(3000.0));
        Assert.False(limit.Outside((short)0));
        Assert.False(limit.Outside("1500"));
        Assert.True(Range(null, 10).Outside(11u));
        Assert.False(Range(null, 10).Outside(-1000.0));
    }

    [Fact]
    public void A_value_that_is_no_number_cannot_tell_a_range()
    {
        var limit = Range(0, 3000);

        Assert.Null(limit.Outside("fast"));
        Assert.Null(limit.Outside(true));
        Assert.Null(limit.Outside(null));
        Assert.Null(limit.Outside(double.NaN));
        Assert.Null(limit.Outside(new[] { 1.0, 2.0 }));
    }

    [Fact]
    public void Allowed_values_compare_text_regardless_of_case_and_numbers_by_value()
    {
        Assert.False(Allowed("Auto", "Hand").Outside("auto"));
        Assert.True(Allowed("Auto", "Hand").Outside("Test"));
        Assert.False(Allowed("1", "2").Outside(2.0));
        Assert.True(Allowed("1", "2").Outside((short)3));
        Assert.False(Allowed("true").Outside(true));
        Assert.Null(Allowed("Auto").Outside(null));
    }

    [Fact]
    public void A_row_counts_each_time_out_and_tells_when_back()
    {
        var row = new LimitRow(Range(0, 3000));
        var at = new DateTime(2026, 11, 27, 14, 29, 51);

        Assert.Equal(LimitChange.Out, row.Take(Read(3150.0), at));
        Assert.Equal(LimitChange.None, row.Take(Read(3200.0), at.AddSeconds(1)));
        Assert.True(row.Out);
        Assert.Equal(at, row.Since);
        Assert.Null(row.Back);
        Assert.Equal("3200", row.Value);

        Assert.Equal(LimitChange.Back, row.Take(Read(1500.0), at.AddSeconds(11)));
        Assert.False(row.Out);
        Assert.Equal(at.AddSeconds(11), row.Back);

        Assert.Equal(LimitChange.Out, row.Take(Read(-5.0), at.AddMinutes(2)));
        Assert.Equal(2, row.Times);
        Assert.Equal(at.AddMinutes(2), row.Since);
        Assert.Null(row.Back);
    }

    [Fact]
    public void A_value_inside_at_first_is_no_change_and_the_row_has_not_been_out()
    {
        var row = new LimitRow(Range(0, 3000));

        Assert.Equal(LimitChange.None, row.Take(Read(1500.0), DateTime.Now));

        Assert.False(row.Out);
        Assert.Equal(0, row.Times);
        Assert.Null(row.Since);
    }

    [Fact]
    public void A_bad_value_or_one_that_cannot_tell_changes_nothing()
    {
        var row = new LimitRow(Range(0, 3000));
        row.Take(Read(3150.0), DateTime.Now);

        Assert.Equal(LimitChange.None, row.Take(Read(null, good: false), DateTime.Now));
        Assert.Equal(LimitChange.None, row.Take(Read("fast"), DateTime.Now));

        Assert.True(row.Out);
        Assert.Equal(1, row.Times);
    }

    [Fact]
    public void The_rule_reads_as_a_sentence_part()
    {
        Assert.Equal("allowed 0 to 3000", Range(0, 3000).Rule);
        Assert.Equal("at least 0.5", Range(0.5, null).Rule);
        Assert.Equal("at most 10", Range(null, 10).Rule);
        Assert.Equal("exactly 7", Range(7, 7).Rule);
        Assert.Equal("allowed Auto, Hand", Allowed("Auto", "Hand").Rule);
        Assert.Equal("alarm SpeedHigh above 1200",
            new Limit(null!, "P/S", SwivelSpeed, LimitKind.AlarmHigh) { Bound = 1200, Name = "SpeedHigh" }.Rule);
        Assert.Equal("alarm Empty when not false",
            new Limit(null!, "P/S", SwivelSpeed, LimitKind.AlarmState) { Normal = false, Name = "Empty" }.Rule);
    }

    [Fact]
    [Trait("Speed", "Slow")]
    public async Task The_constraints_of_bound_values_are_their_limits()
    {
        var (host, client) = await PlantAsync();
        await using var _ = host;
        await using var __ = client;
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
        var speed = Bound(station, "Speed", SwivelSpeed);
        MinMax(speed.Attribute["Value"]!, "Range", "0", "3000");
        var number = Bound(station, "Number", StationNumber, "xs:string");
        Values(number.Attribute["Value"]!, "Stations", "ST10", "ST30");
        number.Attribute["Value"]!.Constraint.Append().New_UnknownType().Requirements = "as the plant says";
        var loose = Bound(station, "Loose", null);
        MinMax(loose.Attribute["Value"]!, "Range", "0", "1");
        var odd = Bound(station, "Odd", Node(1054));
        MinMax(odd.Attribute["Value"]!, "Range", "low", "high");

        var limits = await LimitWatch.LimitsAsync(doc, client);

        Assert.Equal(2, limits.Count);
        Assert.Equal(("Plant/Station/Speed", LimitKind.Range, 0.0, 3000.0), (limits[0].Element, limits[0].Kind, limits[0].Min!.Value, limits[0].Max!.Value));
        Assert.Equal(SwivelSpeed, limits[0].Address);
        Assert.Same(speed.Node, limits[0].Owner.Node);
        Assert.Equal(("Plant/Station/Number", LimitKind.Allowed), (limits[1].Element, limits[1].Kind));
        Assert.Equal(["ST10", "ST30"], limits[1].Allowed);
    }

    [Fact]
    [Trait("Speed", "Slow")]
    public async Task An_alarm_on_a_bound_value_is_a_limit_and_one_on_an_unbound_value_none()
    {
        var (host, client) = await PlantAsync();
        await using var _ = host;
        await using var __ = client;
        var ih = di.Hierarchy("AlarmLimits");
        var drill = ih.InternalElement.Append("Drill");
        var speed = Bound(drill, "SpindleSpeed", SwivelSpeed);
        var empty = Bound(drill, "MagazineEmpty", null, "xs:boolean");
        AlarmElements.Create(speed, AlarmKind.High, 1200, null, 800, "Spindle overloaded", "SpindleSpeedHigh");
        AlarmElements.Create(empty, AlarmKind.State, null, false, 500, "Magazine empty", "MagazineEmptyAlarm");

        var limits = (await LimitWatch.LimitsAsync(di.Document, client)).Where(l => l.Element.StartsWith("AlarmLimits/", StringComparison.Ordinal)).ToList();

        var limit = Assert.Single(limits);
        Assert.Equal(("AlarmLimits/Drill/SpindleSpeed", LimitKind.AlarmHigh, 1200.0, "SpindleSpeedHigh", "Spindle overloaded"),
            (limit.Element, limit.Kind, limit.Bound!.Value, limit.Name, limit.Message));
        Assert.True(limit.Outside(1250.0));
        Assert.False(limit.Outside(1200.0));
        Assert.Same(speed.Node, limit.Owner.Node);
    }

    [Fact]
    public void A_state_alarm_is_out_away_from_its_normal_value()
    {
        var limit = new Limit(null!, "P/S", SwivelSpeed, LimitKind.AlarmState) { Normal = false, Name = "Empty" };

        Assert.True(limit.Outside(true));
        Assert.False(limit.Outside(false));
        Assert.Null(limit.Outside(1.0));
    }

    [Fact]
    public void The_definitions_change_with_a_limit_and_stay_otherwise()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
        var speed = Bound(station, "Speed", SwivelSpeed);
        MinMax(speed.Attribute["Value"]!, "Range", "0", "3000");
        var before = LimitWatch.Definitions(doc);

        speed.Attribute["Value"]!.Value = "1500";
        Assert.Equal(before, LimitWatch.Definitions(doc));

        speed.Attribute["Value"]!.Constraint.First().OrdinalScaledType!.RequiredMaxValue = "2500";
        Assert.NotEqual(before, LimitWatch.Definitions(doc));
    }

    [Fact]
    public void The_list_as_csv_names_the_server_and_each_limit_that_was_out()
    {
        var row = new LimitRow(Range(0, 3000));
        var at = new DateTime(2026, 11, 27, 14, 29, 51);
        row.Take(Read(3150.5), at);
        row.Take(Read(1500.0), at.AddSeconds(11));

        var lines = LimitWatch.ToCsv([row], ["opc.tcp://plant:4840"], at.AddMinutes(1), CultureInfo.GetCultureInfo("de-DE"))
            .Split(Environment.NewLine);

        Assert.Equal("Server;opc.tcp://plant:4840", lines[0]);
        Assert.Equal("Saved at;2026-11-27 14:30:51", lines[1]);
        Assert.Equal("", lines[2]);
        Assert.Equal("Since;Element;Value;Limit;State;Back at;Times;Server;Quality;Source timestamp (UTC)", lines[3]);
        Assert.Equal("2026-11-27 14:29:51;Plant/Station/Speed;1500;allowed 0 to 3000;back;2026-11-27 14:30:02;1;opc.tcp://plant:4840;good;", lines[4]);
    }

    // Review 2026-11-27: with several servers a row of the CSV could not be told to its server.
    [Fact]
    public void Each_line_of_the_csv_names_its_server_where_several_are_watched()
    {
        var a = new LimitRow(Range(0, 3000) with { Server = "Line A" });
        var b = new LimitRow(Range(0, 3000)) { Server = "Line B" };

        var c = new LimitRow(Range(0, 3000));

        var lines = LimitWatch.ToCsv([a, b, c], ["opc.tcp://a:4840", "opc.tcp://b:4840"], DateTime.Now, CultureInfo.InvariantCulture)
            .Split(Environment.NewLine);

        // The server is the third column from the end: Quality and Source timestamp (UTC) follow it (P1b).
        Assert.Equal("Line A", lines[4].Split(',')[^3]);
        Assert.Equal("Line B", lines[5].Split(',')[^3]);
        // Review 2026-12-02: a row of no server got the list of all of them.
        Assert.Equal("", lines[6].Split(',')[^3]);
    }

    // Review 2026-12-04 (P1b, minor): a limit never read was written "good", and a stale one too.
    [Fact]
    public void The_csv_writes_no_quality_for_a_limit_never_read_and_stale_for_a_stale_one()
    {
        var never = new LimitRow(Range(0, 3000));
        var stale = new LimitRow(Range(0, 3000));
        stale.Take(Read(1500.0), DateTime.Now);
        stale.MarkStale(DateTime.Now);
        var bad = new LimitRow(Range(0, 3000));
        bad.Take(new UaReadResult(SwivelSpeed, null, null, false, "BadSensorFailure"), DateTime.Now);

        var lines = LimitWatch.ToCsv([never, stale, bad], ["opc.tcp://plant:4840"], DateTime.Now, CultureInfo.InvariantCulture)
            .Split(Environment.NewLine);

        Assert.Equal("", lines[4].Split(',')[^2]);
        Assert.Equal("stale", lines[5].Split(',')[^2]);
        Assert.Equal("bad", lines[6].Split(',')[^2]);
    }

    // Review 2026-11-27: the value went through a double, "0012" became 12 and an integer above 2^53 was rounded.
    [Theory]
    [InlineData("0012", "0012")]
    [InlineData(9007199254740993UL, "9007199254740993")]
    [InlineData(3150.5, "3150,5")]
    public void The_csv_keeps_the_value_as_the_server_gave_it(object value, string cell)
    {
        var row = new LimitRow(Allowed("1"));
        row.Take(Read(value), DateTime.Now);

        var line = LimitWatch.ToCsv([row], ["opc.tcp://plant:4840"], DateTime.Now, CultureInfo.GetCultureInfo("de-DE")).Split(Environment.NewLine)[4];

        Assert.Equal(cell, line.Split(';')[2]);
    }

    // Review 2026-11-27: Opc2Aml lists an enumeration's names as allowed values; the server sends the number.
    [Fact]
    public void A_number_cannot_tell_values_allowed_by_name()
    {
        Assert.Null(Allowed("Running", "Failed").Outside(0));
        Assert.Null(Allowed("Running", "Failed").Outside(7u));
        Assert.False(Allowed("0", "1").Outside(0));
        Assert.True(Allowed("0", "1").Outside(2));
    }

    // Review 2026-11-27: an overflowing sensor reports infinity, which counted as "cannot tell" and was never out.
    [Fact]
    public void Infinity_beyond_a_limit_is_out_and_nan_cannot_tell()
    {
        Assert.True(Range(0, 3000).Outside(double.PositiveInfinity));
        Assert.True(Range(0, 3000).Outside(double.NegativeInfinity));
        Assert.True(Range(0, 3000).Outside(float.PositiveInfinity));
        Assert.True(Range(0, null).Outside("-Infinity"));
        Assert.False(Range(0, null).Outside(double.PositiveInfinity));
        Assert.False(Range(null, 10).Outside(double.NegativeInfinity));
        Assert.True(new Limit(null!, "P/S", SwivelSpeed, LimitKind.AlarmHigh) { Bound = 1200 }.Outside(double.PositiveInfinity));
        Assert.True(new Limit(null!, "P/S", SwivelSpeed, LimitKind.AlarmLow) { Bound = 10 }.Outside(double.NegativeInfinity));
        Assert.Null(Range(0, 3000).Outside(float.NaN));
        Assert.False(Allowed("1", "2").Outside(1.0));
        Assert.True(Allowed("1", "2").Outside(double.PositiveInfinity));

        var row = new LimitRow(Range(0, 3000));
        Assert.Equal(LimitChange.Out, row.Take(Read(double.PositiveInfinity), DateTime.Now));
    }

    // Review 2026-11-27: a Float widened to a double is a little above or below what it says.
    [Fact]
    public void A_float_at_a_limit_is_inside()
    {
        Assert.False(Range(null, 0.1).Outside(0.1f));
        Assert.False(Range(0.7, null).Outside(0.7f));
        Assert.True(Range(null, 0.1).Outside(0.2f));
    }
}
