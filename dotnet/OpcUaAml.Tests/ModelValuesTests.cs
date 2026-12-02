using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// The model's values against the plant's (2026-11-26): each bound value of
/// the model with the variable's value, whether it is to be written and why
/// not, and writing the chosen ones.
/// </summary>
[Trait("Speed", "Slow")]
public class ModelValuesTests : IAsyncLifetime
{
    private const string Ns = "http://example.org/WriteCall/";
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;

    private static UaNodeAddress Node(uint id) => new(Ns, UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static readonly UaNodeAddress Count = Node(1002), Speed = Node(1003), Label = Node(1004), Limits = Node(1006), SerialNumber = Node(1007);

    public async Task InitializeAsync()
    {
        var pki = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);
        _host = await NodeSetServerHost.StartAsync(new[] { Fixtures.Path("writecall", "WriteCall.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(pki, "client"),
        });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
    }

    private static CAEXDocument Document(out InternalElementType machine)
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        machine = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Machine");
        return doc;
    }

    private static InternalElementType Bound(InternalElementType parent, string name, UaNodeAddress address, string? value)
    {
        var element = parent.InternalElement.Append(name);
        AnnexANodeId.Write(element, address);
        var attribute = element.Attribute.Append("Value");
        if (value != null) attribute.Value = value;
        return element;
    }

    private async Task<ModelValueRow> Only(CAEXDocument doc) => Assert.Single(await ModelValues.CompareAsync(doc, _client, null));

    [Fact]
    public async Task A_value_that_differs_is_to_be_written()
    {
        var doc = Document(out var machine);
        var speed = Bound(machine, "Speed", Speed, "7.5");

        var row = await Only(doc);

        Assert.Equal((ModelValueState.Differs, "7.5", "1.5"), (row.State, row.ModelText, row.PlantText));
        Assert.Same(speed.Node, row.Element!.Node);
        Assert.Equal(Speed, row.Address);
        Assert.Equal("Machine/Speed", row.VariablePath);
        Assert.True(row.Writable);
    }

    [Theory]
    [InlineData(1003u, "1.50")]
    [InlineData(1006u, "0 10.0")]
    public async Task A_value_the_plant_holds_already_is_the_same_in_the_form_of_its_type(uint id, string model)
    {
        var doc = Document(out var machine);
        Bound(machine, "Value", Node(id), model);

        var row = await Only(doc);

        Assert.Equal(ModelValueState.Same, row.State);
        Assert.True(row.Writable);
    }

    // Review 2026-11-26: Read values into document stores arrays unquoted (and bytes as Base64),
    // so "Line 1 Line 2" parsed as four elements and was ticked to be written over the plant's two.
    [Theory]
    [InlineData(1009u, "\"Line 1\" \"Line 2\"")]
    [InlineData(1008u, "1 2 3")]
    public async Task A_value_read_into_the_document_is_the_same_as_the_plants(uint id, string plant)
    {
        Assert.True((await _client.WriteValueAsync(Node(id), plant)).Good);
        var doc = Document(out var machine);
        Bound(machine, "Value", Node(id), null);
        await ValueSnapshot.ApplyAsync(doc, _client);

        Assert.Equal(ModelValueState.Same, (await Only(doc)).State);
    }

    // Review 2026-11-26: a namespace the server lacks threw FormatException out of the whole comparison.
    [Fact]
    public async Task A_binding_to_a_namespace_the_server_lacks_is_told_and_the_others_still_compared()
    {
        var doc = Document(out var machine);
        Bound(machine, "Elsewhere", new UaNodeAddress("http://example.org/Missing/", UaIdType.Numeric, "1"), "1");
        Bound(machine, "Speed", Speed, "7.5");

        var rows = await ModelValues.CompareAsync(doc, _client, null);

        Assert.Equal(ModelValueState.Unreadable, rows.Single(r => r.What == "Elsewhere").State);
        Assert.Equal(ModelValueState.Differs, rows.Single(r => r.What == "Speed").State);
    }

    // Review 2026-11-26: a row that threw while writing lost the answers of the rows written before it.
    [Fact]
    public async Task A_row_that_cannot_be_written_does_not_hide_the_others()
    {
        var doc = Document(out var machine);
        Bound(machine, "Speed", Speed, "7.5");
        var speed = Assert.Single(await ModelValues.CompareAsync(doc, _client, null));
        var missing = speed with { What = "Missing", Address = Node(999999) };

        var results = await ModelValues.WriteAsync(_client, [speed, missing]);

        Assert.True(results[0].Result.Good);
        Assert.False(results[1].Result.Good);
        Assert.Equal(7.5, (await _client.ReadAsync(Speed)).Value);
    }

    [Fact]
    public async Task A_value_the_plant_lets_only_be_read_is_not_to_be_written()
    {
        var doc = Document(out var machine);
        Bound(machine, "SerialNumber", SerialNumber, "SN-2");

        var row = await Only(doc);

        Assert.Equal((ModelValueState.ReadOnly, "SN-1"), (row.State, row.PlantText));
        Assert.False(row.Writable);
    }

    [Fact]
    public async Task An_element_without_a_value_has_nothing_to_write()
    {
        var doc = Document(out var machine);
        Bound(machine, "Label", Label, null);

        Assert.Equal(ModelValueState.NoModelValue, (await Only(doc)).State);
    }

    [Fact]
    public async Task A_value_that_is_no_value_of_the_variables_type_says_why()
    {
        var doc = Document(out var machine);
        Bound(machine, "Count", Count, "many");

        var row = await Only(doc);

        Assert.Equal(ModelValueState.NotAValue, row.State);
        Assert.Equal(ValueProblem.NotWholeNumber, row.Problem?.Problem);
    }

    [Fact]
    public async Task A_variable_the_server_does_not_have_is_told_and_the_others_still_compared()
    {
        var doc = Document(out var machine);
        Bound(machine, "Missing", Node(999999), "1");
        Bound(machine, "Speed", Speed, "7.5");

        var rows = await ModelValues.CompareAsync(doc, _client, null);

        Assert.Equal(ModelValueState.Unreadable, rows.Single(r => r.What == "Missing").State);
        Assert.False(string.IsNullOrEmpty(rows.Single(r => r.What == "Missing").Status));
        Assert.Equal(ModelValueState.Differs, rows.Single(r => r.What == "Speed").State);
    }

    [Fact]
    public async Task Two_elements_with_different_values_for_one_variable_contradict_each_other()
    {
        var doc = Document(out var machine);
        Bound(machine, "SpeedA", Speed, "7.5");
        Bound(machine, "SpeedB", Speed, "8");

        var rows = await ModelValues.CompareAsync(doc, _client, null);

        Assert.All(rows, r => Assert.Equal(ModelValueState.Conflict, r.State));
        Assert.All(rows, r => Assert.False(r.Writable));
    }

    // Review 2026-11-26: a text that is no value was left out of the conflict, so the other element's value was written.
    [Fact]
    public async Task Two_elements_for_one_variable_contradict_each_other_even_when_one_text_is_no_value()
    {
        var doc = Document(out var machine);
        Bound(machine, "SpeedA", Speed, "7.5");
        Bound(machine, "SpeedB", Speed, "fast");

        var rows = await ModelValues.CompareAsync(doc, _client, null);

        Assert.All(rows, r => Assert.Equal(ModelValueState.Conflict, r.State));
        Assert.All(rows, r => Assert.False(r.Writable));
        Assert.NotNull(rows.Single(r => r.What == "SpeedB").Problem);
    }

    [Fact]
    public async Task Two_elements_with_the_same_text_that_is_no_value_do_not_contradict()
    {
        var doc = Document(out var machine);
        Bound(machine, "SpeedA", Speed, "fast");
        Bound(machine, "SpeedB", Speed, "fast");

        var rows = await ModelValues.CompareAsync(doc, _client, null);

        Assert.All(rows, r => Assert.Equal(ModelValueState.NotAValue, r.State));
    }

    [Fact]
    public async Task Two_elements_with_the_same_value_for_one_variable_agree()
    {
        var doc = Document(out var machine);
        Bound(machine, "SpeedA", Speed, "7.5");
        Bound(machine, "SpeedB", Speed, "7.50");

        var rows = await ModelValues.CompareAsync(doc, _client, null);

        Assert.All(rows, r => Assert.Equal(ModelValueState.Differs, r.State));
    }

    [Fact]
    public async Task Only_the_values_below_the_given_element_are_compared()
    {
        var doc = Document(out var machine);
        var drive = machine.InternalElement.Append("Drive");
        Bound(drive, "Speed", Speed, "7.5");
        Bound(machine, "Count", Count, "3");

        var rows = await ModelValues.CompareAsync(doc, _client, drive);

        Assert.Equal("Speed", Assert.Single(rows).What);
        Assert.Equal("Speed", Assert.Single(await ModelValues.CompareAsync(doc, _client, (InternalElementType)drive.InternalElement["Speed"]!)).What);
    }

    [Fact]
    public async Task A_binding_to_another_server_is_not_listed()
    {
        var doc = Document(out var machine);
        Bound(machine, "Elsewhere", Speed with { ServerUri = "urn:another:server" }, "7.5");

        Assert.Empty(await ModelValues.CompareAsync(doc, _client, null));
    }

    [Fact]
    public async Task Writing_puts_the_models_values_into_the_plant()
    {
        var doc = Document(out var machine);
        Bound(machine, "Speed", Speed, "7.5");
        Bound(machine, "Count", Count, "42");
        var rows = await ModelValues.CompareAsync(doc, _client, null);

        var results = await ModelValues.WriteAsync(_client, rows);

        Assert.All(results, r => Assert.True(r.Result.Good, r.Result.Status));
        Assert.Equal(7.5, (await _client.ReadAsync(Speed)).Value);
        Assert.Equal(42, (await _client.ReadAsync(Count)).Value);
        Assert.All(await ModelValues.CompareAsync(doc, _client, null), r => Assert.Equal(ModelValueState.Same, r.State));
    }

    [Fact]
    public async Task A_row_the_plant_refuses_is_reported_with_the_servers_answer()
    {
        var doc = Document(out var machine);
        Bound(machine, "SerialNumber", SerialNumber, "SN-2");
        var rows = await ModelValues.CompareAsync(doc, _client, null);

        var (_, result) = Assert.Single(await ModelValues.WriteAsync(_client, rows));

        Assert.False(result.Good);
        Assert.Equal("BadNotWritable", result.Status);
    }

    private static ModelValueRow Differs(string what, UaNodeAddress address, string model) =>
        new(null, what, address, "Machine/" + what, model, "?", ModelValueState.Differs, null, null);

    // Industry round P4: a refusal stops the rest by default, and what was not attempted is said.
    [Fact]
    public async Task Writing_stops_at_the_first_refusal_and_names_what_was_not_attempted()
    {
        var rows = new[] { Differs("Speed", Speed, "4"), Differs("SerialNumber", SerialNumber, "SN-2"), Differs("Count", Count, "3") };

        var report = await ModelValues.WriteEachAsync(_client, rows, stopAtFirstRefusal: true);

        Assert.Equal(["Speed", "SerialNumber"], report.Results.Select(r => r.Row.What));
        Assert.Equal((1, 1), (report.Written, report.Refused));
        Assert.Equal(["Count"], report.NotAttempted.Select(r => r.What));
        Assert.Equal(ModelValueStop.Refused, report.Stopped);
        Assert.Equal(0, (await _client.ReadAsync(Count)).Value);
    }

    [Fact]
    public async Task Without_stopping_every_row_is_attempted()
    {
        var rows = new[] { Differs("SerialNumber", SerialNumber, "SN-2"), Differs("Count", Count, "3") };

        var report = await ModelValues.WriteEachAsync(_client, rows, stopAtFirstRefusal: false);

        Assert.Equal((1, 1, 0), (report.Written, report.Refused, report.NotAttempted.Count));
        Assert.Equal(ModelValueStop.None, report.Stopped);
        Assert.Equal(3, (await _client.ReadAsync(Count)).Value);
    }

    [Fact]
    public async Task Cancelling_stops_between_two_values_and_keeps_what_was_written()
    {
        using var stop = new CancellationTokenSource();
        var rows = new[] { Differs("Speed", Speed, "4"), Differs("Count", Count, "3") };

        var report = await ModelValues.WriteEachAsync(_client, rows, stopAtFirstRefusal: true, (_, _) => stop.Cancel(), stop.Token);

        Assert.Equal(["Speed"], report.Results.Select(r => r.Row.What));
        Assert.True(report.Results[0].Result.Good);
        Assert.Equal(["Count"], report.NotAttempted.Select(r => r.What));
        Assert.Equal(ModelValueStop.Cancelled, report.Stopped);
        Assert.Equal(4.0, (await _client.ReadAsync(Speed)).Value);
        Assert.Equal(0, (await _client.ReadAsync(Count)).Value);
    }

    [Fact]
    public async Task Without_a_write_log_nothing_more_is_attempted()
    {
        var blocked = Path.Combine(Directory.CreateTempSubdirectory("amlopcua-blocked-").FullName, "audit");
        File.WriteAllText(blocked, "a file where the folder should be");
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]), AuditFolder = blocked,
        });

        var report = await ModelValues.WriteEachAsync(client, [Differs("Speed", Speed, "4"), Differs("Count", Count, "3")], stopAtFirstRefusal: false);

        Assert.Empty(report.Results);
        Assert.Equal(2, report.NotAttempted.Count);
        Assert.Equal(ModelValueStop.LogUnavailable, report.Stopped);
    }
}
