using System.Globalization;
using Aml.Engine.CAEX;
using Opc.Ua;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Honest values (industry round P1b, 2026-12-03): a value comes with its quality (Good,
/// Uncertain, Bad) and the times the source and the server gave it. Uncertain values are
/// values and are written, marked; Bad ones leave the value last written in the document and are
/// told. The practice plant makes a value Bad or Uncertain as a PLC with a broken sensor does.
/// </summary>
[Trait("Speed", "Slow")]
public class HonestValuesTests : IAsyncLifetime
{
    private const string Ns = "http://example.org/WriteCall/";
    private static readonly UaNodeAddress Speed = new(Ns, UaIdType.Numeric, "1003");
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;
    private string _pki = "";

    public async Task InitializeAsync()
    {
        _pki = Directory.CreateTempSubdirectory("opcuaaml-honest-").FullName;
        _host = await NodeSetServerHost.StartAsync(new[] { Fixtures.Path("writecall", "WriteCall.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_pki, "server") });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(_pki, "client"), AuditFolder = Path.Combine(_pki, "audit"),
        });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
        try { Directory.Delete(_pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static async Task<bool> Until(Func<bool> condition, int seconds = 10)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    [Fact]
    public async Task A_read_gives_the_quality_and_the_times_of_source_and_server()
    {
        var before = DateTime.UtcNow.AddMinutes(-1);

        var read = await _client.ReadAsync(Speed);

        Assert.Equal(UaQuality.Good, read.Quality);
        Assert.True(read.SourceTimestamp > before, read.SourceTimestamp?.ToString("O"));
        Assert.True(read.ServerTimestamp > before, read.ServerTimestamp?.ToString("O"));
        Assert.Equal(DateTimeKind.Utc, read.SourceTimestamp!.Value.Kind);
    }

    [Fact]
    public async Task A_value_the_plant_reports_uncertain_or_bad_is_read_with_that_quality()
    {
        _host.SetStatus(Speed, StatusCodes.UncertainLastUsableValue);
        var uncertain = await _client.ReadAsync(Speed);
        _host.SetStatus(Speed, StatusCodes.BadSensorFailure);
        var bad = await _client.ReadAsync(Speed);

        Assert.Equal((UaQuality.Uncertain, false, "UncertainLastUsableValue"), (uncertain.Quality, uncertain.Good, uncertain.Status));
        Assert.Equal(1.5, uncertain.Value);
        Assert.Equal((UaQuality.Bad, "BadSensorFailure"), (bad.Quality, bad.Status));
    }

    // Review 2026-12-04 (P1b, I5): UncertainInitialValue (0x40920000) is what many servers report before the first real
    // value, often 0 at their start; it was written into the document and judged by limits (a false "Limit out").
    [Fact]
    public async Task An_initial_value_the_server_has_not_yet_measured_counts_as_no_value()
    {
        _host.SetStatus(Speed, StatusCodes.UncertainInitialValue);
        var read = await _client.ReadAsync(Speed);
        var given = new UaReadResult(Speed, 0.0, "Double", false, "UncertainInitialValue");
        var owner = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0).CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Tank");
        var row = new LimitRow(new Limit(owner, "Plant/Tank", Speed, LimitKind.Range) { Min = 10, Max = 100 });

        Assert.Equal((UaQuality.Bad, "UncertainInitialValue"), (read.Quality, read.Status));
        Assert.Equal(UaQuality.Bad, given.Quality);
        Assert.Equal(LimitChange.None, row.Take(read with { Value = 0.0 }, DateTime.Now));
        Assert.False(row.Out);
        Assert.Equal("UncertainInitialValue", row.NoValidValue);
    }

    [Fact]
    public async Task A_watched_value_tells_its_quality_and_source_time()
    {
        var seen = new List<UaReadResult>();
        await using var watch = await _client.WatchAsync(new[] { Speed }, r => { lock (seen) seen.Add(r); }, publishingIntervalMs: 100);
        Assert.True(await Until(() => { lock (seen) return seen.Count > 0; }));

        _host.SetStatus(Speed, StatusCodes.UncertainEngineeringUnitsExceeded);

        Assert.True(await Until(() => { lock (seen) return seen.Any(r => r.Quality == UaQuality.Uncertain); }));
        UaReadResult last;
        lock (seen) last = seen.Last(r => r.Quality == UaQuality.Uncertain);
        Assert.Equal("UncertainEngineeringUnitsExceeded", last.Status);
        Assert.NotNull(last.SourceTimestamp);
    }

    [Fact]
    public async Task Live_values_write_uncertain_ones_keep_the_last_good_one_for_bad_and_tell_each()
    {
        // The simulated MPS 500: its spindle speed moves, Uncertain as Good; a Bad value stays where it was.
        var spindle = new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1167");
        var pki = Directory.CreateTempSubdirectory("opcuaaml-honest-live-").FullName;
        await using var plant = await NodeSetServerHost.StartAsync(new[] { AlarmPlantFixture.Mps500 },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server"), Simulate = true, WatchedPace = new SimulationPace(1, 1) });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = plant.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var element = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Spindle");
        AnnexANodeId.Write(element, spindle);
        var value = element.Attribute.Append("Value");
        var told = new List<LiveQuality>();
        await using var live = await LiveValues.FollowAsync(doc, client, write => { lock (doc) write(); },
            quality: q => { lock (told) told.AddRange(q); }, publishingIntervalMs: 100);
        string? Value() { lock (doc) return value.Value; }
        Assert.True(await Until(() => Value() is { Length: > 0 }));

        // Uncertain is a value: written as it moves, and told.
        plant.SetStatus(spindle, StatusCodes.UncertainEngineeringUnitsExceeded);
        Assert.True(await Until(() => { lock (told) return told.Any(q => q.Quality == UaQuality.Uncertain); }));
        var first = Value();
        Assert.True(await Until(() => Value() != first, 15), "an Uncertain value was not written");

        // Bad: told with the element and the status; the document keeps its last value.
        plant.SetStatus(spindle, StatusCodes.BadSensorFailure);
        Assert.True(await Until(() => { lock (told) return told.Any(q => q.Quality == UaQuality.Bad); }));
        LiveQuality bad;
        lock (told) bad = told.Last(q => q.Quality == UaQuality.Bad);
        Assert.Equal(("BadSensorFailure", "Spindle"), (bad.Status, bad.Elements.Single()));
        Assert.Contains(live.NotCurrent, q => q.Quality == UaQuality.Bad);
        var kept = Value();
        await Task.Delay(2500);
        Assert.Equal(kept, Value());

        plant.SetStatus(spindle, StatusCodes.Good);
        Assert.True(await Until(() => { lock (told) return told.Last().Quality == UaQuality.Good; }),
            string.Join(", ", told.Select(q => $"{q.Quality} {q.Status}")));
        Assert.Empty(live.NotCurrent);
        try { Directory.Delete(pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // Review 2026-12-04 (P1b, I2): following changed bindings began with nothing not current; a value Bad before the
    // switch whose first value after it was Good was never told Good again, so its element stayed "bad" for good.
    [Fact]
    public async Task Following_changed_bindings_keeps_what_was_not_current_and_tells_the_first_value_after_the_switch()
    {
        var spindle = new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1167");
        var swivel = new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1074");
        var pki = Directory.CreateTempSubdirectory("opcuaaml-honest-switch-").FullName;
        await using var plant = await NodeSetServerHost.StartAsync(new[] { AlarmPlantFixture.Mps500 },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server"), Simulate = true });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = plant.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
        var element = station.InternalElement.Append("Spindle");
        AnnexANodeId.Write(element, spindle);
        element.Attribute.Append("Value");
        var told = new List<LiveQuality>();
        var open = true;
        // The editor's thread: closed for a while, as when a change comes while the old subscription ends.
        void Dispatch(Action a) { lock (doc) { if (open) a(); } }
        LiveValues live = await LiveValues.FollowAsync(doc, client, Dispatch, quality: q => { lock (told) told.AddRange(q); }, publishingIntervalMs: 100);
        try
        {
            plant.SetStatus(spindle, StatusCodes.BadSensorFailure);
            Assert.True(await Until(() => { lock (told) return told.Any(q => q.Quality == UaQuality.Bad); }));

            lock (doc) open = false;
            plant.SetStatus(spindle, StatusCodes.Good);
            await Task.Delay(1000);
            LiveChange? change;
            lock (doc)
            {
                var added = station.InternalElement.Append("Swivel");
                AnnexANodeId.Write(added, swivel);
                added.Attribute.Append("Value");
            }
            lock (told) told.Clear();
            // The thread is open again before the switch: the new subscription shares the monitored item of the old one
            // (industry round P2b) and gets its value at once, while it is set up, not later from the server.
            lock (doc) open = true;
            change = await live.FollowChangesAsync();
            Assert.NotNull(change);
            live = change.Live;

            Assert.True(await Until(() => { lock (told) return told.Any(q => q.Address == spindle && q.Quality == UaQuality.Good); }),
                "the first value after the switch, Good, was not told");
            Assert.True(await Until(() => live.NotCurrent.Count == 0), "still not current: " + string.Join(", ", live.NotCurrent.Select(q => q.Address)));
        }
        finally
        {
            await live.DisposeAsync();
            try { Directory.Delete(pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // Review 2026-12-04 (P1b, minor): a server whose clock is not set answers DateTime.MinValue; the history then
    // counted "the last ten minutes" two thousand years back.
    [Fact]
    public async Task A_server_clock_that_is_not_set_gives_no_time()
    {
        var unset = UaClient.Over(ClockSession.Over(_client.Session, DateTime.MinValue), _client.EndpointUrl);

        await Assert.ThrowsAsync<UaConnectionException>(() => unset.ServerTimeAsync());
    }

    [Fact]
    public async Task The_client_names_the_nodes_its_server_refuses_to_follow()
    {
        var unknown = new UaNodeAddress(Ns, UaIdType.Numeric, "999999");
        await using var watch = await _client.WatchAsync(new[] { Speed, unknown }, _ => { }, publishingIntervalMs: 100);

        var refused = _client.RefusedNodes();

        Assert.Equal("BadNodeIdUnknown", Assert.Single(refused, r => r.Key == unknown).Value);
        Assert.DoesNotContain(Speed, refused.Keys);
    }

    [Fact]
    public async Task The_server_clock_is_read_for_the_history()
    {
        var server = await _client.ServerTimeAsync();

        Assert.Equal(DateTimeKind.Utc, server.Kind);
        Assert.InRange((server - DateTime.UtcNow).Duration().TotalSeconds, 0, 30);
        Assert.False(UaClient.ClocksDiffer(TimeSpan.FromSeconds(59)));
        Assert.True(UaClient.ClocksDiffer(TimeSpan.FromSeconds(-61)));
    }
}

/// <summary>The rows of watch, check and limits with quality, source time and stale; their CSV files.</summary>
public class HonestRowsTests
{
    private static readonly UaNodeAddress Node = new("urn:plant", UaIdType.Numeric, "7");
    private static readonly DateTime Source = new(2026, 12, 3, 9, 15, 30, 250, DateTimeKind.Utc);

    private static UaReadResult Read(object? value, UaQuality quality, string status) =>
        new(Node, value, "Double", quality == UaQuality.Good, status) { Quality = quality, SourceTimestamp = Source };

    private static Limit RangeLimit()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var owner = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Tank");
        return new Limit(owner, "Plant/Tank", Node, LimitKind.Range) { Min = 0, Max = 100 };
    }

    [Fact]
    public void A_result_made_without_a_quality_takes_it_from_its_status()
    {
        Assert.Equal(UaQuality.Good, new UaReadResult(Node, 1.0, null, true, "Good").Quality);
        Assert.Equal(UaQuality.Uncertain, new UaReadResult(Node, 1.0, null, false, "UncertainLastUsableValue").Quality);
        Assert.Equal(UaQuality.Bad, new UaReadResult(Node, null, null, false, "BadNodeIdUnknown").Quality);
    }

    [Fact]
    public void A_limit_judges_an_uncertain_value_and_marks_it()
    {
        var row = new LimitRow(RangeLimit());

        var change = row.Take(Read(120.0, UaQuality.Uncertain, "UncertainEngineeringUnitsExceeded"), DateTime.Now);

        Assert.Equal(LimitChange.Out, change);
        Assert.True(row.Uncertain);
        Assert.Equal("120", row.Value);
        row.Take(Read(50.0, UaQuality.Good, "Good"), DateTime.Now);
        Assert.False(row.Uncertain);
    }

    [Fact]
    public void A_bad_value_leaves_a_limit_without_a_valid_value_and_judges_nothing()
    {
        var row = new LimitRow(RangeLimit());
        row.Take(Read(50.0, UaQuality.Good, "Good"), DateTime.Now);

        var change = row.Take(Read(null, UaQuality.Bad, "BadSensorFailure"), DateTime.Now);

        Assert.Equal(LimitChange.None, change);
        Assert.Equal("BadSensorFailure", row.NoValidValue);
        Assert.False(row.Out);
        row.Take(Read(60.0, UaQuality.Good, "Good"), DateTime.Now);
        Assert.Null(row.NoValidValue);
    }

    [Fact]
    public void Rows_turn_stale_when_the_connection_is_lost_and_fresh_with_the_next_value()
    {
        var since = new DateTime(2026, 12, 3, 10, 42, 13);
        var check = new BindingCheckRow(null, "Plant/Tank", Node, "/Plant/Tank");
        var limit = new LimitRow(RangeLimit());
        check.Take(Read(5.0, UaQuality.Good, "Good"), DateTime.Now);
        limit.Take(Read(5.0, UaQuality.Good, "Good"), DateTime.Now);

        check.MarkStale(since);
        limit.MarkStale(since);

        Assert.Equal((since, since), (check.StaleSince, limit.StaleSince));
        Assert.Equal("5", check.Value);
        check.Take(Read(6.0, UaQuality.Good, "Good"), DateTime.Now);
        limit.Take(Read(6.0, UaQuality.Good, "Good"), DateTime.Now);
        Assert.Equal((null, null), (check.StaleSince, limit.StaleSince));
        Assert.Equal((UaQuality.Good, Source), (check.Quality, check.SourceTimestamp));
    }

    [Fact]
    public void An_uncertain_value_is_shown_in_the_check_with_its_status()
    {
        var check = new BindingCheckRow(null, "Plant/Tank", Node, "/Plant/Tank");

        check.Take(Read(7.5, UaQuality.Uncertain, "UncertainSensorNotAccurate"), DateTime.Now);

        Assert.Equal(("7.5", UaQuality.Uncertain, "UncertainSensorNotAccurate"), (check.Value, check.Quality, check.Status));
    }

    [Fact]
    public void The_csv_files_end_with_quality_and_source_time_in_utc()
    {
        var culture = CultureInfo.InvariantCulture;
        var recording = new WatchRecording();
        recording.Add(DateTimeOffset.Now, "Tank", "", Read(7.5, UaQuality.Uncertain, "UncertainSensorNotAccurate"));
        var check = new BindingCheckRow(null, "Plant/Tank", Node, "/Plant/Tank");
        check.Take(Read(7.5, UaQuality.Good, "Good"), DateTime.Now);
        var limit = new LimitRow(RangeLimit());
        limit.Take(Read(120.0, UaQuality.Bad, "BadSensorFailure"), DateTime.Now);

        static string[] Lines(string csv) => csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var watch = Lines(recording.ToCsv(culture));
        var checks = Lines(BindingCheck.ToCsv([check], ["opc.tcp://plc"], DateTime.Now, culture));
        var limits = Lines(LimitWatch.ToCsv([limit], ["opc.tcp://plc"], DateTime.Now, culture));

        Assert.EndsWith(",Quality,Source timestamp (UTC)", watch[0]);
        Assert.EndsWith(",uncertain,2026-12-03T09:15:30.250Z", watch[1]);
        Assert.EndsWith(",Quality,Source timestamp (UTC)", checks[2]);
        Assert.EndsWith(",good,2026-12-03T09:15:30.250Z", checks[3]);
        Assert.EndsWith(",Quality,Source timestamp (UTC)", limits[2]);
        Assert.EndsWith(",bad,2026-12-03T09:15:30.250Z", limits[3]);
    }
}
