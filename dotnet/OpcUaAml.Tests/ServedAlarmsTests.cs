using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>The practice plant with its fixed alarms, its watched values moving fast so a test does not wait minutes.</summary>
public class AlarmPlantFixture : IAsyncLifetime
{
    /// <summary>How fast the watched values move: fast enough that a test sees an alarm come and go.</summary>
    protected virtual SimulationPace Pace => new(4, 1);

    public NodeSetServerHost Host { get; private set; } = null!;
    public string PkiRoot { get; } = Path.Combine(Path.GetTempPath(), "amlopcua-alarm-pki-" + Guid.NewGuid().ToString("N")[..8]);

    public static string Mps500 => Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml");

    public async Task InitializeAsync() =>
        Host = await NodeSetServerHost.StartAsync(new[] { Mps500 }, new NodeSetServerOptions
        {
            Port = NodeSetServerFixture.FreePort(),
            PkiRoot = Path.Combine(PkiRoot, "server"),
            Simulate = true,
            Alarms = PracticePlantAlarms.For(),
            WatchedPace = Pace,
        });

    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        try { Directory.Delete(PkiRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public Task<UaClient> ConnectAsync() => UaClient.ConnectAsync(new UaConnectOptions
    {
        EndpointUrl = Host.EndpointUrl,
        UseSecurity = false,
        AcceptUntrustedServerCertificates = true,
        PkiRoot = Path.Combine(PkiRoot, "client"),
    });
}

/// <summary>The practice plant with alarms that stay ten seconds: long enough to acknowledge the newest state.</summary>
public sealed class SlowAlarmPlantFixture : AlarmPlantFixture
{
    protected override SimulationPace Pace => new(20, 10);
}

/// <summary>The practice plant with watched values that do not move during a test: every event of an alarm comes from the alarm itself.</summary>
public sealed class StillAlarmPlantFixture : AlarmPlantFixture
{
    protected override SimulationPace Pace => new(3600, 3600);
}

[Trait("Speed", "Slow")]
public class ServedAlarmsTests(AlarmPlantFixture plant) : IClassFixture<AlarmPlantFixture>
{
    private const string Mps500Uri = "http://hsu-hh.de/UA/MPS500/";

    private static async Task<bool> Until(Func<bool> condition, int seconds)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    [Fact]
    public void The_plant_serves_its_four_alarms() => Assert.Equal(4, plant.Host.Alarms);

    [Fact]
    public async Task The_practice_plant_raises_its_alarms()
    {
        await using var client = await plant.ConnectAsync();
        var events = new List<UaEvent>();
        await using var subscription = await client.SubscribeEventsAsync(e => { lock (events) events.Add(e); });

        List<UaEvent> Spindle() { lock (events) return events.Where(e => e.ConditionName == "SpindleOverload").ToList(); }
        Assert.True(await Until(() => Spindle().Any(e => e.Active == true) && Spindle().SkipWhile(e => e.Active != true).Any(e => e.Active == false), 30),
            "SpindleOverload did not come and go: " + string.Join(", ", Spindle().Select(e => e.Active)));

        var raised = Spindle().First(e => e.Active == true);
        Assert.Equal(800, raised.Severity);
        Assert.False(raised.Acked);
        Assert.Equal("DV_Drill_spindle", raised.SourceName);
        Assert.Equal("Drill spindle overloaded", raised.Message);
        Assert.Equal(new UaNodeAddress(Mps500Uri, UaIdType.Numeric, "1164"), raised.SourceNode);
    }

    [Fact]
    public async Task A_state_alarm_comes_when_its_value_leaves_normal()
    {
        await using var client = await plant.ConnectAsync();
        var events = new List<UaEvent>();
        await using var subscription = await client.SubscribeEventsAsync(e => { lock (events) events.Add(e); });

        Assert.True(await Until(() => { lock (events) return events.Any(e => e.ConditionName == "MagazineEmpty" && e.Active == true); }, 20));
    }

    [Fact]
    public async Task Condition_refresh_lists_the_alarms_still_open()
    {
        await using var first = await plant.ConnectAsync();
        var seen = new List<UaEvent>();
        await using var watching = await first.SubscribeEventsAsync(e => { lock (seen) seen.Add(e); });
        Assert.True(await Until(() => { lock (seen) return seen.Any(e => e.ConditionId != null); }, 20));

        // Never acknowledged, the alarms that came stay open (Retain): a new client gets their last state at once.
        await using var second = await plant.ConnectAsync();
        var refreshed = new List<UaEvent>();
        await using var late = await second.SubscribeEventsAsync(e => { lock (refreshed) refreshed.Add(e); });

        Assert.True(await Until(() =>
        {
            HashSet<string> known;
            lock (seen) known = seen.Select(e => e.EventIdHex).ToHashSet();
            lock (refreshed) return refreshed.Any(e => e.ConditionId != null && known.Contains(e.EventIdHex));
        }, 10), "no event of the refresh repeated a state the first client had seen");
    }

    [Fact]
    public async Task The_plant_keeps_its_hierarchy()
    {
        await using var client = await plant.ConnectAsync();
        var spindle = new UaNodeAddress(Mps500Uri, UaIdType.Numeric, "1164");

        var children = await client.BrowseAsync(spindle);

        Assert.Contains(children, c => c.BrowseName == "Speed");
        Assert.DoesNotContain(children, c => c.BrowseName == "SpindleOverload");
    }
}

/// <summary>
/// Industry round P2b (note of P4): asking whether an alarm is acknowledged, the client's path to AckedState/Id found
/// nothing on the practice plant and it browsed instead. The plant was right: the path's elements did not say
/// IsInverse = false, and a RelativePathElement of the stack is inverse unless told otherwise.
/// </summary>
[Trait("Speed", "Slow")]
public class AlarmPathTests(StillAlarmPlantFixture plant) : IClassFixture<StillAlarmPlantFixture>
{
    [Fact]
    public async Task Whether_an_alarm_is_acknowledged_is_found_by_its_browse_path_without_browsing()
    {
        await using var client = await plant.ConnectAsync();
        var alarm = new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.String, "Alarms/SpindleOverload");
        // A session that refuses to browse: only the path may find AckedState/Id.
        var noBrowsing = UaClient.Over(NoBrowseSession.Over(client.Session), client.EndpointUrl);

        Assert.True(await noBrowsing.ReadAckedAsync(alarm));
    }

    [Fact]
    public async Task A_browse_path_to_a_child_of_an_alarm_is_resolved()
    {
        await using var client = await plant.ConnectAsync();
        var alarm = new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.String, "Alarms/SpindleOverload");
        var path = new Opc.Ua.BrowsePathCollection
        {
            new Opc.Ua.BrowsePath
            {
                StartingNode = client.ToNodeId(alarm),
                RelativePath = new Opc.Ua.RelativePath
                {
                    Elements = new Opc.Ua.RelativePathElementCollection
                    {
                        new Opc.Ua.RelativePathElement { ReferenceTypeId = Opc.Ua.ReferenceTypeIds.HasComponent, IsInverse = false, IncludeSubtypes = true, TargetName = new Opc.Ua.QualifiedName(Opc.Ua.BrowseNames.AckedState) },
                        new Opc.Ua.RelativePathElement { ReferenceTypeId = Opc.Ua.ReferenceTypeIds.HasProperty, IsInverse = false, IncludeSubtypes = true, TargetName = new Opc.Ua.QualifiedName(Opc.Ua.BrowseNames.Id) },
                    },
                },
            },
        };

        var found = (await client.Session.TranslateBrowsePathsToNodeIdsAsync(null, path, CancellationToken.None)).Results[0];

        Assert.True(Opc.Ua.StatusCode.IsGood(found.StatusCode), Opc.Ua.StatusCode.LookupSymbolicId(found.StatusCode.Code));
        var target = Assert.Single(found.Targets);
        Assert.Equal("Alarms/SpindleOverload/AckedState/Id", Opc.Ua.ExpandedNodeId.ToNodeId(target.TargetId, client.Session.NamespaceUris).Identifier);
    }
}

/// <summary>
/// Cleanup 2026-12-01 (model-to-plant M6): a value a client writes is judged by the alarms at once, the new value,
/// not the one before it (the write handler ran before the value was taken).
/// </summary>
[Trait("Speed", "Slow")]
public class WrittenAlarmTests(StillAlarmPlantFixture plant) : IClassFixture<StillAlarmPlantFixture>
{
    [Fact]
    public async Task A_spindle_speed_written_above_its_limit_raises_the_alarm_and_one_below_clears_it()
    {
        await using var client = await plant.ConnectAsync();
        var events = new List<UaEvent>();
        await using var subscription = await client.SubscribeEventsAsync(e => { lock (events) events.Add(e); });
        var speed = new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1167");
        List<bool?> Spindle() { lock (events) return events.Where(e => e.ConditionName == "SpindleOverload").Select(e => e.Active).ToList(); }

        Assert.True((await client.WriteValueAsync(speed, "800")).Good);
        await Task.Delay(1500);
        var before = Spindle().Count;
        Assert.True((await client.WriteValueAsync(speed, "1500")).Good);
        for (var i = 0; i < 50 && !Spindle().Skip(before).Contains(true); i++) await Task.Delay(100);
        Assert.Contains(true, Spindle().Skip(before));

        var raised = Spindle().Count;
        Assert.True((await client.WriteValueAsync(speed, "900")).Good);
        for (var i = 0; i < 50 && !Spindle().Skip(raised).Contains(false); i++) await Task.Delay(100);
        Assert.Contains(false, Spindle().Skip(raised));
    }
}

/// <summary>A session that passes everything on but Browse and BrowseNext, which fail.</summary>
public class NoBrowseSession : System.Reflection.DispatchProxy
{
    public Opc.Ua.Client.ISession Inner { get; set; } = null!;

    public static Opc.Ua.Client.ISession Over(Opc.Ua.Client.ISession inner)
    {
        var proxy = Create<Opc.Ua.Client.ISession, NoBrowseSession>();
        ((NoBrowseSession)(object)proxy).Inner = inner;
        return proxy;
    }

    protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name is "BrowseAsync" or "BrowseNextAsync") throw new InvalidOperationException("browsed");
        try { return targetMethod.Invoke(Inner, args); }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }
}
