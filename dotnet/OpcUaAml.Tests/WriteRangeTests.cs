using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// The range check before writing (industry round, P4): a value outside the EURange or the
/// InstrumentRange the server states (OPC 10000-8), or outside a limit the model sets for it,
/// is named with the range and the unit, so the user confirms it a second time.
/// </summary>
public class WriteRangeTests
{
    private static readonly EngineeringUnit Rpm = EngineeringUnit.Of(EngineeringUnit.UneceNamespace, 4405556, "1/min", "reciprocal minute");

    private static readonly UaValueRange Setpoint = new(new UaRange(0, 3000), new UaRange(-100, 3500), Rpm);

    private static Limit ModelLimit(double? min, double? max, string name = "Allowed speed")
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var owner = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Spindle");
        return new Limit(owner, "Plant/Spindle", new UaNodeAddress("urn:x", UaIdType.Numeric, "1"), LimitKind.Range) { Min = min, Max = max, Name = name };
    }

    [Fact]
    public void A_value_inside_every_range_passes()
    {
        Assert.Empty(WriteRanges.Check(1200.0, Setpoint, []));
        Assert.Empty(WriteRanges.Check(3000.0, Setpoint, []));
    }

    [Fact]
    public void A_value_beyond_the_EURange_names_it_with_the_unit()
    {
        var outside = Assert.Single(WriteRanges.Check(3200.0, Setpoint, []));

        Assert.Equal((RangeSource.EURange, 0.0, 3000.0, "1/min"), (outside.Source, outside.Low, outside.High, outside.Unit));
        Assert.Equal("EURange 0 to 3000 1/min", outside.Text);
    }

    [Fact]
    public void A_value_beyond_the_instrument_too_names_both()
    {
        var outside = WriteRanges.Check(-200, Setpoint, []);

        Assert.Equal([RangeSource.EURange, RangeSource.InstrumentRange], outside.Select(o => o.Source));
    }

    [Fact]
    public void A_limit_of_the_model_counts_as_well()
    {
        var outside = Assert.Single(WriteRanges.Check(2500.0, Setpoint, [ModelLimit(100, 2000)]));

        Assert.Equal((RangeSource.Model, "Allowed speed", 100.0, 2000.0), (outside.Source, outside.Name, outside.Low, outside.High));
        // In the unit of its attribute, which has none here; never the server's (review 2026-12-02).
        Assert.Equal("Allowed speed: allowed 100 to 2000", outside.Text);
    }

    [Fact]
    public void Each_element_of_an_array_is_checked()
    {
        Assert.Single(WriteRanges.Check(new[] { 10.0, 4000.0 }, new UaValueRange(new UaRange(0, 3000), null, null), []));
    }

    // Review 2026-12-02 (I2): NaN passed every range unasked, and Infinity every limit that has only one end.
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_value_that_is_no_finite_number_is_outside_every_range(double value)
    {
        var outside = WriteRanges.Check(value, Setpoint, [ModelLimit(100, null), ModelLimit(null, 2000, "Upper")]);

        Assert.Equal([RangeSource.EURange, RangeSource.InstrumentRange, RangeSource.Model, RangeSource.Model], outside.Select(o => o.Source));
    }

    [Fact]
    public void A_float_that_is_NaN_is_outside_as_well()
    {
        Assert.Single(WriteRanges.Check(float.NaN, new UaValueRange(new UaRange(0, 10), null, null), []));
    }

    // Review 2026-12-02 (I5): a limit of the model is in the unit of its own attribute, not in the server's.
    [Fact]
    public void A_limit_of_the_model_names_the_unit_of_its_attribute()
    {
        var limit = ModelLimit(null, 2000, "Allowed speed") with { Unit = "U/min" };

        var outside = Assert.Single(WriteRanges.Check(2500.0, new UaValueRange(null, null, Rpm), [limit]));

        Assert.Equal("U/min", outside.Unit);
        Assert.Equal("Allowed speed: at most 2000 U/min", outside.Text);
    }

    [Theory]
    [InlineData("1/min", true)]
    [InlineData("min-1", false)]
    [InlineData("mm", false)]
    public void A_unit_of_the_model_is_compared_with_the_servers_by_its_UNECE_code(string caex, bool same)
    {
        Assert.Equal(same, EngineeringUnit.Same(caex, Rpm));
    }

    [Fact]
    public void A_unit_without_a_code_is_compared_by_its_text()
    {
        var plain = EngineeringUnit.Of(null, -1, "Stk", "");

        Assert.True(EngineeringUnit.Same("Stk", plain));
        Assert.False(EngineeringUnit.Same("pcs", plain));
    }

    [Fact]
    public void Values_that_are_no_numbers_and_ranges_that_say_nothing_are_not_judged()
    {
        Assert.Empty(WriteRanges.Check("fast", Setpoint, []));
        Assert.Empty(WriteRanges.Check(true, Setpoint, []));
        Assert.Empty(WriteRanges.Check(5000.0, null, []));
        // A PLC that leaves the range unset reports 0 to 0, or a low above the high.
        Assert.Empty(WriteRanges.Check(5000.0, new UaValueRange(new UaRange(0, 0), new UaRange(10, 1), null), []));
        Assert.Empty(WriteRanges.Check(5000.0, new UaValueRange(new UaRange(double.NaN, double.NaN), null, null), []));
    }
}

/// <summary>The ranges as a server states them, and the model's values against them.</summary>
[Trait("Speed", "Slow")]
public class ServerRangeTests : IAsyncLifetime
{
    private const string Ns = "http://example.org/WriteCall/";
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;

    private static UaNodeAddress Node(uint id) => new(Ns, UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static readonly UaNodeAddress Speed = Node(1003), Setpoint = Node(1010);

    public async Task InitializeAsync()
    {
        var pki = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);
        _host = await NodeSetServerHost.StartAsync(new[] { Fixtures.Path("writecall", "WriteCall.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task The_ranges_and_the_unit_of_a_variable_are_read_in_one_go()
    {
        var ranges = await _client.ReadRangesAsync([Setpoint, Speed]);

        Assert.Equal(new UaRange(0, 3000), ranges[0].EURange);
        Assert.Equal(new UaRange(-100, 3500), ranges[0].InstrumentRange);
        Assert.Equal("1/min", ranges[0].Unit?.DisplayName);
        Assert.Equal(UaValueRange.None, ranges[1]);
    }

    private static CAEXDocument Document(out InternalElementType machine)
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        machine = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Machine");
        return doc;
    }

    private static AttributeType Bound(InternalElementType parent, string name, UaNodeAddress address, string value)
    {
        var element = parent.InternalElement.Append(name);
        AnnexANodeId.Write(element, address);
        var attribute = element.Attribute.Append("Value");
        attribute.Value = value;
        return attribute;
    }

    [Fact]
    public async Task A_model_value_outside_the_servers_range_is_marked()
    {
        var doc = Document(out var machine);
        Bound(machine, "Setpoint", Setpoint, "5000");
        Bound(machine, "Speed", Speed, "7.5");

        var rows = await ModelValues.CompareAsync(doc, _client, null);

        var setpoint = rows.Single(r => r.What == "Setpoint");
        Assert.Equal(ModelValueState.Differs, setpoint.State);
        Assert.Equal([RangeSource.EURange, RangeSource.InstrumentRange], setpoint.Outside.Select(o => o.Source));
        Assert.Empty(rows.Single(r => r.What == "Speed").Outside);
    }

    // Review 2026-12-02 (I5): the model in mm, the plant in 1/min; the value written as if both meant the same.
    [Theory]
    [InlineData("mm", true)]
    [InlineData("1/min", false)]
    [InlineData(null, false)]
    public async Task A_model_value_in_another_unit_than_the_plants_is_marked(string? unit, bool differs)
    {
        var doc = Document(out var machine);
        var value = Bound(machine, "Setpoint", Setpoint, "1000");
        if (unit != null) value.Unit = unit;

        var row = Assert.Single(await ModelValues.CompareAsync(doc, _client, null));

        Assert.Equal(differs, row.UnitDiffers);
        Assert.Equal(unit, row.ModelUnit);
        Assert.Equal("1/min", row.PlantUnit?.DisplayName);
    }

    [Fact]
    public async Task The_units_the_model_gives_a_variable_are_found_for_the_write_dialog()
    {
        var doc = Document(out var machine);
        Bound(machine, "Setpoint", Setpoint, "1000").Unit = "1/s";
        Bound(machine, "Speed", Speed, "1");

        Assert.Equal(["1/s"], await ModelValues.ModelUnitsAsync(doc, _client, Setpoint));
        Assert.Empty(await ModelValues.ModelUnitsAsync(doc, _client, Speed));
    }

    [Fact]
    public async Task A_model_value_outside_its_own_constraint_is_marked()
    {
        var doc = Document(out var machine);
        var value = Bound(machine, "Setpoint", Setpoint, "2500");
        var c = value.Constraint.Append();
        c.Name = "Allowed speed";
        c.New_OrdinalType().RequiredMaxValue = "2000";

        var row = Assert.Single(await ModelValues.CompareAsync(doc, _client, null));

        var outside = Assert.Single(row.Outside);
        Assert.Equal((RangeSource.Model, "Allowed speed", 2000.0), (outside.Source, outside.Name, outside.High));
    }
}
