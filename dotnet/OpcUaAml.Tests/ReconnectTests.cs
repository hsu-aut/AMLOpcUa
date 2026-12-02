using System.Diagnostics;
using System.Globalization;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using OpcUaAml.Testing;

namespace OpcUaAml.Tests;

/// <summary>
/// The client restores its connection by itself (2026-12-02): after a restarted
/// plant, a line cut for a while or dropped hard, values go on without anyone
/// connecting again. Each case proves that values move after the loss, not only
/// that the client says it is connected: a session that came back with its
/// subscriptions gone would look connected and send nothing ("green dot, frozen
/// values"). Timings are short so the cases take seconds: keep-alive every half
/// second, a session the plant forgets after six seconds, subscriptions after two.
/// </summary>
[Trait("Speed", "Slow")]
public class ReconnectTests
{
    private const string Ns = "http://example.org/WriteCall/";

    /// <summary>A Double the plant lets be written: what a test writes, the watch must see.</summary>
    private static readonly UaNodeAddress Speed = new(Ns, UaIdType.Numeric, "1003");

    private const int SessionTimeoutMs = 6000;

    private sealed class Line : IAsyncDisposable
    {
        public required string Pki { get; init; }
        public required int Port { get; init; }
        public NodeSetServerHost Host { get; set; } = null!;
        public TcpRelay Relay { get; init; } = null!;
        public UaClient Client { get; set; } = null!;
        public List<UaConnectionState> States { get; } = new();
        public List<string> Log { get; } = new();

        public async ValueTask DisposeAsync()
        {
            if (Client != null) await Client.DisposeAsync();
            await Relay.DisposeAsync();
            if (Host != null) await Host.DisposeAsync();
            try { Directory.Delete(Pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public UaConnectionState[] Seen() { lock (States) return States.ToArray(); }
    }

    private static Task<NodeSetServerHost> StartPlantAsync(string pki, int port, IReadOnlyList<AlarmDefinition>? alarms = null) =>
        NodeSetServerHost.StartAsync(new[] { alarms == null ? Fixtures.Path("writecall", "WriteCall.NodeSet2.xml") : AlarmPlantFixture.Mps500 },
            new NodeSetServerOptions
            {
                Port = port, PkiRoot = Path.Combine(pki, "server"),
                MinSessionTimeoutMs = 1000, MinSubscriptionLifetimeMs = 1000,
                Simulate = alarms != null, Alarms = alarms ?? [], WatchedPace = new SimulationPace(4, 1),
            });

    private static UaConnectOptions Options(string endpoint, string pki, int subscriptionLifetimeMs) => new()
    {
        EndpointUrl = endpoint, UseSecurity = false, AcceptUntrustedServerCertificates = true,
        PkiRoot = Path.Combine(pki, "client"), OperationTimeoutMs = 1500,
        KeepAliveIntervalMs = 500, SessionTimeoutMs = SessionTimeoutMs,
        ReconnectPeriodMs = 250, MaxReconnectPeriodMs = 1000, SubscriptionLifetimeMs = subscriptionLifetimeMs,
    };

    private static async Task<Line> OpenAsync(int subscriptionLifetimeMs = 2000, IReadOnlyList<AlarmDefinition>? alarms = null)
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-reconnect-").FullName;
        var port = NodeSetServerFixture.FreePort();
        var host = await StartPlantAsync(pki, port, alarms);
        var relay = TcpRelay.Start(port);
        var line = new Line { Pki = pki, Port = port, Host = host, Relay = relay };
        line.Client = await UaClient.ConnectAsync(Options(relay.Through(host.EndpointUrl), pki, subscriptionLifetimeMs));
        line.Client.ConnectionStateChanged += s => { lock (line.States) line.States.Add(s); };
        line.Client.Diagnostic += m => { lock (line.Log) line.Log.Add(m); };
        return line;
    }

    /// <summary>Writes through a connection of its own, straight to the plant, not through the relay.</summary>
    private static async Task WriteAsync(Line line, double value)
    {
        await using var writer = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = line.Host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(line.Pki, "client"),
        });
        Assert.True((await writer.WriteValueAsync(Speed, value.ToString(CultureInfo.InvariantCulture))).Good);
    }

    private static async Task<bool> Until(Func<bool> condition, int seconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    /// <summary>A watch of Speed whose values land in <paramref name="seen"/>.</summary>
    private static Task<IAsyncDisposable> WatchSpeedAsync(Line line, List<double> seen) =>
        line.Client.WatchAsync(new[] { Speed }, r =>
        {
            if (r.Good && r.Value is double d) lock (seen) seen.Add(d);
        }, publishingIntervalMs: 200);

    private static bool Saw(List<double> seen, double value) { lock (seen) return seen.Contains(value); }

    /// <summary>A value written now arrives through the watch.</summary>
    private static async Task AssertValuesFlowAsync(Line line, List<double> seen, double value, string when)
    {
        await WriteAsync(line, value);
        Assert.True(await Until(() => Saw(seen, value), 10),
            $"{value} did not arrive {when}; states: {string.Join(", ", line.Seen().Select(s => s.Kind))}; log: {string.Join(" | ", line.Log)}");
    }

    private static async Task<UaConnectionState> RestoredAsync(Line line, int seconds)
    {
        Assert.True(await Until(() => line.Seen().Any(s => s.Kind == UaConnectionKind.Restored), seconds),
            $"not restored within {seconds} s; states: {string.Join(", ", line.Seen().Select(s => s.Kind))}; log: {string.Join(" | ", line.Log)}");
        return line.Seen().First(s => s.Kind == UaConnectionKind.Restored);
    }

    [Fact]
    public async Task A_new_client_is_connected_and_reachable()
    {
        await using var line = await OpenAsync();

        Assert.Equal(UaConnectionKind.Connected, line.Client.ConnectionState.Kind);
        Assert.True(line.Client.Reachable);
    }

    [Fact]
    public async Task After_the_plant_restarts_a_new_session_is_made_and_the_watch_goes_on()
    {
        await using var line = await OpenAsync();
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 11.5, "before the restart");

        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the loss was not noticed");
        Assert.False(line.Client.Reachable);
        line.Host = await StartPlantAsync(line.Pki, line.Port);

        var restored = await RestoredAsync(line, 30);
        Assert.True(restored.NewSession);
        Assert.True(line.Client.Reachable);
        var kinds = line.Seen().Select(s => s.Kind).Distinct().ToList();
        Assert.Equal([UaConnectionKind.Reconnecting, UaConnectionKind.Restored], kinds);
        await AssertValuesFlowAsync(line, seen, 22.5, "after the restart");
    }

    [Fact]
    public async Task A_short_cut_keeps_session_and_subscriptions()
    {
        await using var line = await OpenAsync(subscriptionLifetimeMs: 8000);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 1.25, "before the cut");

        line.Relay.Cut(TimeSpan.FromSeconds(3));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 5), "the cut was not noticed");

        var restored = await RestoredAsync(line, 20);
        Assert.False(restored.NewSession);
        Assert.DoesNotContain(line.Log, m => m.Contains("created again", StringComparison.Ordinal));
        await AssertValuesFlowAsync(line, seen, 2.25, "after the cut");
    }

    [Fact]
    public async Task A_cut_longer_than_the_subscriptions_live_brings_them_back()
    {
        await using var line = await OpenAsync(subscriptionLifetimeMs: 1500);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 3.5, "before the cut");

        line.Relay.Cut(TimeSpan.FromSeconds(4));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 5), "the cut was not noticed");

        var restored = await RestoredAsync(line, 20);
        // The session outlived the cut; its subscriptions did not, and the client made them again.
        Assert.False(restored.NewSession);
        Assert.Contains(line.Log, m => m.Contains("created again", StringComparison.Ordinal));
        await AssertValuesFlowAsync(line, seen, 4.5, "after the cut");
    }

    [Fact]
    public async Task A_cut_longer_than_the_session_brings_a_new_session()
    {
        await using var line = await OpenAsync();
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 5.5, "before the cut");

        line.Relay.Cut(TimeSpan.FromMilliseconds(SessionTimeoutMs + 3000));

        var restored = await RestoredAsync(line, 30);
        Assert.True(restored.NewSession);
        Assert.True(restored.Outage >= TimeSpan.FromSeconds(5), restored.Outage.ToString());
        await AssertValuesFlowAsync(line, seen, 6.5, "after the cut");
    }

    [Fact]
    public async Task A_dropped_line_reconnects_once_it_is_restored()
    {
        await using var line = await OpenAsync();
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 7.5, "before the drop");

        line.Relay.Drop();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 5), "the drop was not noticed");
        // While the line is down the client keeps trying, each attempt counted.
        Assert.True(await Until(() => line.Client.ConnectionState.Attempt >= 2, 10), $"attempt {line.Client.ConnectionState.Attempt}");
        line.Relay.Restore();

        await RestoredAsync(line, 20);
        await AssertValuesFlowAsync(line, seen, 8.5, "after the drop");
        // The reason the line was lost is logged.
        Assert.Contains(line.Log, m => m.Contains("Bad", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_while_reconnecting_fails_at_once_and_says_why()
    {
        await using var line = await OpenAsync();
        line.Relay.Drop();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 5));

        var watch = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<UaConnectionException>(() => line.Client.ReadAsync(Speed));
        watch.Stop();

        Assert.True(ex.Reconnecting);
        Assert.Contains("restored", ex.Message, StringComparison.Ordinal);
        Assert.True(watch.ElapsedMilliseconds < 500, $"{watch.ElapsedMilliseconds} ms");
        line.Relay.Restore();
    }

    [Fact]
    public async Task Disposing_while_reconnecting_stops_the_attempts()
    {
        await using var line = await OpenAsync();
        line.Relay.Drop();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 5));

        var watch = Stopwatch.StartNew();
        await line.Client.DisposeAsync();
        watch.Stop();
        var states = line.Seen().Length;
        line.Relay.Restore();
        await Task.Delay(3000);

        Assert.True(watch.ElapsedMilliseconds < 3000, $"disposing took {watch.ElapsedMilliseconds} ms");
        // No attempt reached the plant after the line came back, and nothing was said after the end.
        Assert.Equal(0, line.Relay.Connections);
        Assert.Equal(states, line.Seen().Length);
        line.Client = null!;
    }

    [Fact]
    public async Task Events_go_on_after_the_subscriptions_were_lost()
    {
        await using var line = await OpenAsync(subscriptionLifetimeMs: 1500, alarms: PracticePlantAlarms.For());
        var events = new List<UaEvent>();
        await using var subscription = await line.Client.SubscribeEventsAsync(e => { lock (events) events.Add(e); });

        line.Relay.Cut(TimeSpan.FromSeconds(4));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 5), "the cut was not noticed");
        var restored = await RestoredAsync(line, 20);

        // An alarm raised after the line came back arrives.
        Assert.True(await Until(() => { lock (events) return events.Any(e => e.ConditionId != null && e.Time > restored.SinceUtc); }, 30),
            $"no alarm after {restored.SinceUtc:HH:mm:ss.fff}; log: {string.Join(" | ", line.Log)}");
    }
}
