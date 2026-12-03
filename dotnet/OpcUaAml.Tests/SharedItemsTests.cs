using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Industry round P2b: live values, the binding check, the limit watch and the watch list
/// watched the same nodes each with monitored items of their own, up to four times; an
/// S7-1500 allows about 1000 monitored items in all. A client keeps one monitored item per
/// node and interval, shared by every watch of it, and adds or removes items as watches come
/// and go instead of making a subscription anew.
/// </summary>
[Trait("Speed", "Slow")]
public class SharedItemsTests : IAsyncLifetime
{
    private const int Stations = 6, PerStation = 100;
    private string _folder = "";
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;

    private static IReadOnlyList<UaNodeAddress> Nodes(int from, int count) =>
        Enumerable.Range(from, count).Select(i => LargePlant.Variable(1 + i / PerStation, 1 + i % PerStation, PerStation)).ToList();

    public async Task InitializeAsync()
    {
        _folder = Directory.CreateTempSubdirectory("opcuaaml-shared-").FullName;
        var nodeSet = LargePlant.WriteNodeSet(_folder, Stations, PerStation);
        _host = await NodeSetServerHost.StartAsync(new[] { nodeSet }, new NodeSetServerOptions
        {
            Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_folder, "server"), Like = PlcProfile.S7,
        });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(_folder, "client"), AuditFolder = Path.Combine(_folder, "audit"),
        });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
        try { Directory.Delete(_folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static async Task<bool> Until(Func<bool> condition, int seconds = 20)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    /// <summary>What a watch heard: the last result of each node.</summary>
    private sealed class Heard
    {
        private readonly Dictionary<UaNodeAddress, UaReadResult> _last = new();
        public void Take(UaReadResult r) { lock (_last) _last[r.Address] = r; }
        public int Good { get { lock (_last) return _last.Values.Count(r => r.Good); } }
        public IReadOnlyList<string> Refused { get { lock (_last) return _last.Values.Where(r => !r.Good).Select(r => r.Status).Distinct().ToList(); } }
        public int Count { get { lock (_last) return _last.Count; } }
        public object? Value(UaNodeAddress node) { lock (_last) return _last.TryGetValue(node, out var r) ? r.Value : null; }
    }

    [Fact]
    public async Task Live_values_check_and_limits_on_the_same_600_nodes_fit_under_a_limit_of_1000_items()
    {
        var nodes = Nodes(0, 600);
        var live = new Heard();
        var check = new Heard();
        var limits = new Heard();

        // Live values, the check and the limits all at the watch's interval: one item per node serves the three.
        await using var a = await _client.WatchAsync(nodes, live.Take);
        await using var b = await _client.WatchAsync(nodes, check.Take);
        await using var c = await _client.WatchAsync(nodes, limits.Take);

        Assert.True(await Until(() => live.Good == 600 && check.Good == 600 && limits.Good == 600),
            $"live {live.Good}, check {check.Good}, limits {limits.Good}; refused: {string.Join(", ", live.Refused.Concat(check.Refused).Concat(limits.Refused).Distinct())}");
        Assert.Equal(600, _host.MonitoredItems);
    }

    [Fact]
    public async Task A_watch_that_follows_other_bindings_adds_and_removes_items_and_keeps_the_others()
    {
        var first = new Heard();
        var other = new Heard();
        await using var kept = await _client.WatchAsync(Nodes(0, 300), other.Take);
        var before = await _client.WatchAsync(Nodes(0, 300), first.Take);
        Assert.True(await Until(() => first.Good == 300 && other.Good == 300));
        Assert.Equal(300, _host.MonitoredItems);

        // The bindings changed: the new watch first, then the old one ends.
        var next = new Heard();
        await using var after = await _client.WatchAsync(Nodes(200, 200), next.Take);
        await before.DisposeAsync();

        Assert.True(await Until(() => next.Good == 200), $"{next.Good} of 200");
        Assert.Equal(400, _host.MonitoredItems);
        Assert.Equal(1, _host.Subscriptions);
    }

    [Fact]
    public async Task A_second_watch_of_a_node_gets_its_value_at_once_and_the_first_goes_on_after_the_second_ended()
    {
        var node = Nodes(5, 1);
        var first = new Heard();
        var second = new Heard();
        await using var one = await _client.WatchAsync(node, first.Take);
        Assert.True(await Until(() => first.Good == 1));

        // The plant does not simulate: the value does not change, and the server sends it only once.
        var two = await _client.WatchAsync(node, second.Take);
        Assert.Equal(1, second.Good);
        await two.DisposeAsync();

        Assert.True((await _client.WriteValueAsync(node[0], "42")).Good);
        Assert.True(await Until(() => Equals(first.Value(node[0]), 42.0)), $"{first.Value(node[0])}");
        Assert.Equal(1, _host.MonitoredItems);
    }

    [Fact]
    public async Task Items_the_server_refuses_are_told_to_every_watch_with_the_server_status()
    {
        var limited = await NodeSetServerHost.StartAsync(new[] { Directory.GetFiles(_folder, "*.NodeSet2.xml")[0] }, new NodeSetServerOptions
        {
            Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_folder, "limited"),
            Like = PlcProfile.S7 with { Limits = PlcLimits.S7.With("MaxMonitoredItems", 100) },
        });
        await using var _ = limited;
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = limited.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(_folder, "client"),
        });
        var first = new Heard();
        var second = new Heard();

        await using var one = await client.WatchAsync(Nodes(0, 150), first.Take);
        await using var two = await client.WatchAsync(Nodes(0, 150), second.Take);

        Assert.True(await Until(() => first.Good == 100 && second.Good == 100));
        Assert.Equal(["BadTooManyMonitoredItems"], first.Refused);
        Assert.Equal(["BadTooManyMonitoredItems"], second.Refused);
        Assert.Equal(50, client.RefusedNodes().Count);
    }
}
