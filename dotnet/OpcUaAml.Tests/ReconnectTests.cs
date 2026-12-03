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

    private const int SessionTimeoutMs = 8000;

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

    private static string WriteCall => Fixtures.Path("writecall", "WriteCall.NodeSet2.xml");

    private static Task<NodeSetServerHost> StartPlantAsync(string pki, int port, IReadOnlyList<AlarmDefinition>? alarms = null,
        IReadOnlyList<string>? nodeSets = null, string? applicationUri = null, string serverFolder = "server", PlcProfile? like = null) =>
        NodeSetServerHost.StartAsync(nodeSets ?? new[] { alarms == null ? WriteCall : AlarmPlantFixture.Mps500 },
            new NodeSetServerOptions
            {
                Port = port, PkiRoot = Path.Combine(pki, serverFolder), ApplicationUri = applicationUri, Like = like,
                MinSessionTimeoutMs = 1000, MinSubscriptionLifetimeMs = 1000,
                Simulate = alarms != null, Alarms = alarms ?? [], WatchedPace = new SimulationPace(4, 1),
            });

    private static UaConnectOptions Options(string endpoint, string pki, int subscriptionLifetimeMs, bool secure = false, bool accept = true,
        int refusedRecheckMs = 30000, int operationTimeoutMs = 2500) => new()
    {
        AuditFolder = Path.Combine(pki, "audit"),
        EndpointUrl = endpoint, UseSecurity = secure, AcceptUntrustedServerCertificates = accept,
        PkiRoot = Path.Combine(pki, "client"), OperationTimeoutMs = operationTimeoutMs,
        KeepAliveIntervalMs = 1000, SessionTimeoutMs = SessionTimeoutMs,
        ReconnectPeriodMs = 250, MaxReconnectPeriodMs = 1000, SubscriptionLifetimeMs = subscriptionLifetimeMs,
        RefusedRecheckMs = refusedRecheckMs,
    };

    private static async Task<Line> OpenAsync(int subscriptionLifetimeMs = 2000, IReadOnlyList<AlarmDefinition>? alarms = null,
        bool secure = false, int refusedRecheckMs = 30000, PlcProfile? like = null, int operationTimeoutMs = 2500)
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-reconnect-").FullName;
        var port = NodeSetServerFixture.FreePort();
        var host = await StartPlantAsync(pki, port, alarms, like: like);
        var relay = TcpRelay.Start(port);
        var line = new Line { Pki = pki, Port = port, Host = host, Relay = relay };
        line.Client = await UaClient.ConnectAsync(Options(relay.Through(host.EndpointUrl), pki, subscriptionLifetimeMs, secure,
            refusedRecheckMs: refusedRecheckMs, operationTimeoutMs: operationTimeoutMs));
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
        await using var line = await OpenAsync(subscriptionLifetimeMs: 15000);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 1.25, "before the cut");

        line.Relay.Cut(TimeSpan.FromSeconds(5));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the cut was not noticed");

        var restored = await RestoredAsync(line, 20);
        Assert.False(restored.NewSession);
        Assert.DoesNotContain(line.Log, m => m.Contains("created again", StringComparison.Ordinal));
        await AssertValuesFlowAsync(line, seen, 2.25, "after the cut");
    }

    /// <summary>The monitored items the server keeps for the client's value subscriptions, as it says itself.</summary>
    private static async Task<int> ServerItemsAsync(Line line)
    {
        var count = 0;
        foreach (var s in line.Client.Session.Subscriptions.Where(s => s.Created).ToList())
        {
            var (answered, serverHandles, _) = await s.GetMonitoredItemsAsync(CancellationToken.None);
            if (answered) count += serverHandles.Count;
        }
        return count;
    }

    private static readonly UaNodeAddress Count = new(Ns, UaIdType.Numeric, "1002");

    [Fact]
    public async Task A_watch_ended_while_its_subscription_is_made_again_leaves_nothing_on_the_server()
    {
        // Review of P2b, I3: a watch ended while the restore ran kept its subscription on the server for good.
        await using var line = await OpenAsync(subscriptionLifetimeMs: 1500);
        var seen = new List<double>();
        var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 5.5, "before the cut");
        line.Client.BeforeSubscriptionCheck = async _ =>
        {
            line.Client.BeforeSubscriptionCheck = null;
            await watch.DisposeAsync();
        };

        line.Relay.Cut(TimeSpan.FromSeconds(6));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the cut was not noticed");
        await RestoredAsync(line, 20);

        Assert.Equal(0, line.Client.SharedItems);
        Assert.True(await Until(() => line.Client.Session.Subscriptions.All(s => !s.Created), 5),
            $"subscriptions left: {line.Client.Session.Subscriptions.Count()}; log: {string.Join(" | ", line.Log)}");
    }

    private static readonly UaNodeAddress Setpoint = new(Ns, UaIdType.Numeric, "1010");

    [Fact]
    public async Task Watches_ended_during_a_short_cut_keep_the_subscription_and_remove_their_items_on_the_server()
    {
        // Review of P2b, M1: after the items no one wants were let go, the subscription never counted as alive and
        // was made anew. I3: an item let go while the restore ran stayed on the server.
        await using var line = await OpenAsync(subscriptionLifetimeMs: 15000);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        var before = await line.Client.WatchAsync(new[] { Count }, _ => { }, publishingIntervalMs: 200);
        var during = await line.Client.WatchAsync(new[] { Setpoint }, _ => { }, publishingIntervalMs: 200);
        var ended = false;
        await AssertValuesFlowAsync(line, seen, 6.5, "before the cut");
        Assert.Equal(3, await ServerItemsAsync(line));

        line.Relay.Cut(TimeSpan.FromSeconds(5));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the cut was not noticed");
        // One ends while the connection is lost, one while its subscription is checked.
        await before.DisposeAsync();
        line.Client.BeforeSubscriptionCheck = async _ =>
        {
            line.Client.BeforeSubscriptionCheck = null;
            await during.DisposeAsync();
            ended = true;
        };
        var restored = await RestoredAsync(line, 20);

        Assert.True(ended);
        Assert.False(restored.NewSession);
        Assert.DoesNotContain(line.Log, m => m.Contains("created again", StringComparison.Ordinal));
        Assert.Equal(1, await ServerItemsAsync(line));
        await AssertValuesFlowAsync(line, seen, 7.5, "after the cut");
    }

    [Fact]
    public async Task Items_the_server_did_not_remove_are_removed_at_the_next_change()
    {
        // Review of P2b, M2: removing an item failing while connected left it on the server for good.
        await using var line = await OpenAsync(subscriptionLifetimeMs: 15000);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        var other = await line.Client.WatchAsync(new[] { Count }, _ => { }, publishingIntervalMs: 200);
        await AssertValuesFlowAsync(line, seen, 8.5, "before");
        line.Client.BeforeRemovingItems = () =>
        {
            line.Client.BeforeRemovingItems = null;
            throw new Opc.Ua.ServiceResultException(Opc.Ua.StatusCodes.BadTimeout);
        };

        await other.DisposeAsync();
        Assert.Equal(2, await ServerItemsAsync(line));
        // Another watch of the same interval comes and goes: the removal is tried again.
        var third = await line.Client.WatchAsync(new[] { Speed }, _ => { }, publishingIntervalMs: 200);
        await third.DisposeAsync();

        Assert.Equal(1, await ServerItemsAsync(line));
    }

    // Final review, I1: the ids of items whose removal failed were kept when the subscription was made anew; a server that
    // numbers its items from 1 again after a restart then had a live item removed by them, and its values froze.
    [Fact]
    public async Task Items_whose_removal_failed_before_a_restart_are_not_removed_from_the_subscription_made_anew()
    {
        await using var line = await OpenAsync(subscriptionLifetimeMs: 1500);
        // Count first: its item is the server's first; Speed's the second.
        var other = await line.Client.WatchAsync(new[] { Count }, _ => { }, publishingIntervalMs: 200);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 14.5, "before");
        line.Client.BeforeRemovingItems = () =>
        {
            line.Client.BeforeRemovingItems = null;
            throw new Opc.Ua.ServiceResultException(Opc.Ua.StatusCodes.BadTimeout);
        };
        await other.DisposeAsync();

        // The plant restarts: the subscription is made anew, and the server numbers its items from 1 again.
        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
        line.Host = await StartPlantAsync(line.Pki, line.Port);
        await RestoredAsync(line, 40);
        // A change of the subscription: what failed before would be removed now.
        var third = await line.Client.WatchAsync(new[] { Speed }, _ => { }, publishingIntervalMs: 200);
        await third.DisposeAsync();

        Assert.Equal(1, await ServerItemsAsync(line));
        await AssertValuesFlowAsync(line, seen, 15.5, "after the restart");
    }

    [Fact]
    public async Task The_last_value_of_a_node_is_not_given_to_a_new_watch_while_the_connection_is_lost()
    {
        // Review of P2b, M3: a watch coming after an outage got the value from before it as if current.
        await using var line = await OpenAsync(subscriptionLifetimeMs: 15000);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 9.5, "before the cut");
        Assert.NotNull(line.Client.LastOf(Speed));

        line.Relay.Cut(TimeSpan.FromSeconds(5));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the cut was not noticed");

        Assert.Null(line.Client.LastOf(Speed));
        await RestoredAsync(line, 20);
        Assert.True(await Until(() => line.Client.LastOf(Speed) != null, 10), "no value came again after the restore");
    }

    [Fact]
    public async Task A_cut_longer_than_the_subscriptions_live_brings_them_back()
    {
        await using var line = await OpenAsync(subscriptionLifetimeMs: 1500);
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 3.5, "before the cut");

        line.Relay.Cut(TimeSpan.FromSeconds(6));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the cut was not noticed");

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
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the drop was not noticed");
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
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));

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
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));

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

        line.Relay.Cut(TimeSpan.FromSeconds(6));
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10), "the cut was not noticed");
        var restored = await RestoredAsync(line, 20);

        // An alarm raised after the line came back arrives.
        Assert.True(await Until(() => { lock (events) return events.Any(e => e.ConditionId != null && e.Time > restored.SinceUtc); }, 30),
            $"no alarm after {restored.SinceUtc:HH:mm:ss.fff}; log: {string.Join(" | ", line.Log)}");
    }

    private static bool Saw(List<UaReadResult> seen, Func<UaReadResult, bool> what) { lock (seen) return seen.Any(what); }

    // Review 2026-12-02 (C1): a restore that failed went to Restored all the same: green dot, frozen values.
    [Fact]
    public async Task A_restore_that_fails_stays_reconnecting_and_is_tried_again_until_every_subscription_is_back()
    {
        await using var line = await OpenAsync(subscriptionLifetimeMs: 1500);
        var first = new List<double>();
        var second = new List<double>();
        await using var one = await WatchSpeedAsync(line, first);
        await using var two = await WatchSpeedAsync(line, second);
        await AssertValuesFlowAsync(line, first, 9.5, "before the cut");
        var calls = 0;
        var failing = (await Task.FromResult(line.Client.Session.Subscriptions.First())).Handle;
        // The first check of the first subscription fails, as an S7 starting up answers BadResourceUnavailable.
        line.Client.BeforeSubscriptionCheck = s =>
        {
            if (ReferenceEquals(s.Handle, failing) && Interlocked.Increment(ref calls) == 1)
                throw new Opc.Ua.ServiceResultException(Opc.Ua.StatusCodes.BadResourceUnavailable);
            return Task.CompletedTask;
        };
        var callsWhenRestored = -1;
        line.Client.ConnectionStateChanged += s => { if (s.Kind == UaConnectionKind.Restored) callsWhenRestored = calls; };

        line.Relay.Cut(TimeSpan.FromSeconds(6));
        await RestoredAsync(line, 30);

        // It stayed orange, with the reason, until the failed subscription was made again.
        Assert.Contains(line.Seen(), s => s.Kind == UaConnectionKind.Reconnecting && (s.Reason ?? "").Contains("BadResourceUnavailable"));
        Assert.True(callsWhenRestored >= 2, $"restored after {callsWhenRestored} check(s) of the failing subscription");
        await WriteAsync(line, 10.5);
        Assert.True(await Until(() => Saw(first, 10.5) && Saw(second, 10.5), 10), "a watch stayed frozen");
    }

    // Review 2026-12-02 (C2): with security off or --accept, another machine at the same address got a session silently.
    [Fact]
    public async Task Another_server_at_the_address_is_refused_for_good()
    {
        await using var line = await OpenAsync();
        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
        line.Host = await StartPlantAsync(line.Pki, line.Port, applicationUri: "urn:other:plc", serverFolder: "other");

        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Refused, 30),
            $"states: {string.Join(", ", line.Seen().Select(s => s.Kind))}; log: {string.Join(" | ", line.Log)}");
        var state = line.Client.ConnectionState;
        Assert.Equal(UaRefusal.OtherServer, state.Refusal);
        Assert.Contains("urn:other:plc", state.Reason);
        Assert.False(line.Client.Reachable);
        var ex = await Assert.ThrowsAsync<UaConnectionException>(() => line.Client.ReadAsync(Speed));
        Assert.Equal(UaRefusal.OtherServer, ex.Refusal);
        Assert.Contains("Another server answers", ex.Message);
        // No more attempts, and the other server's session was closed.
        await Task.Delay(3000);
        Assert.Equal(0, line.Relay.Connections);
    }

    [Fact]
    public async Task A_changed_server_certificate_is_refused_for_good()
    {
        await using var line = await OpenAsync(secure: true);
        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
        // The same server, its certificate made anew (another pki folder).
        line.Host = await StartPlantAsync(line.Pki, line.Port, serverFolder: "server-new");

        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Refused, 30),
            $"states: {string.Join(", ", line.Seen().Select(s => s.Kind))}; log: {string.Join(" | ", line.Log)}");
        Assert.Equal(UaRefusal.CertificateChanged, line.Client.ConnectionState.Refusal);
    }

    [Fact]
    public async Task A_server_certificate_no_longer_trusted_is_refused_with_its_status()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-reconnect-").FullName;
        var port = NodeSetServerFixture.FreePort();
        var host = await StartPlantAsync(pki, port);
        var relay = TcpRelay.Start(port);
        await using var line = new Line { Pki = pki, Port = port, Host = host, Relay = relay };
        var options = Options(relay.Through(host.EndpointUrl), pki, 2000, secure: true, accept: false);
        var refused = await Assert.ThrowsAsync<UaConnectionException>(() => UaClient.ConnectAsync(options));
        UaClient.TrustServer(refused.UntrustedCertificate!, Path.Combine(pki, "client"));
        line.Client = await UaClient.ConnectAsync(options);
        line.Client.ConnectionStateChanged += s => { lock (line.States) line.States.Add(s); };
        line.Client.Diagnostic += m => { lock (line.Log) line.Log.Add(m); };

        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
        line.Host = await StartPlantAsync(pki, port, serverFolder: "server-new");

        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Refused, 40),
            $"states: {string.Join(", ", line.Seen().Select(s => $"{s.Kind} {s.Reason}"))}; log: {string.Join(" | ", line.Log)}");
        var state = line.Client.ConnectionState;
        Assert.Equal(UaRefusal.CertificateNotTrusted, state.Refusal);
        Assert.StartsWith("BadCertificate", state.Reason);
    }

    // Review 2026-12-02 (I1): a session the stack made while the client was disposed stayed on the PLC.
    [Fact]
    public async Task A_session_made_while_the_client_is_disposed_is_closed_on_the_server()
    {
        var two = PlcProfile.S7 with { Limits = PlcLimits.S7.With("MaxSessions", 2) };
        await using var line = await OpenAsync(like: two, operationTimeoutMs: 8000);
        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
        line.Host = await StartPlantAsync(line.Pki, line.Port, like: two);
        // The next attempt reaches the relay and waits there: it is under way when the client is disposed.
        line.Relay.Cut();
        var before = line.Relay.Connections;
        Assert.True(await Until(() => line.Relay.Connections > before, 10), "no attempt reached the relay");
        await line.Client.DisposeAsync();
        line.Client = null!;
        line.Relay.Restore();
        await Task.Delay(4000);

        // Both of the plant's sessions are free: the one the attempt made was closed.
        var options = new UaConnectOptions
        {
            EndpointUrl = line.Host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(line.Pki, "client"),
        };
        await using var a = await UaClient.ConnectAsync(options);
        await using var b = await UaClient.ConnectAsync(options);
        Assert.True(a.Reachable && b.Reachable);
    }

    // Review 2026-12-02 (I2): a node whose namespace was missing was dropped for good.
    [Fact]
    public async Task A_node_whose_namespace_comes_later_is_watched_once_it_is_there()
    {
        await using var line = await OpenAsync(refusedRecheckMs: 500);
        var seen = new List<UaReadResult>();
        var late = new UaNodeAddress("urn:online-change", UaIdType.String, "Late");
        await using var watch = await line.Client.WatchAsync(new[] { late }, r => { lock (seen) seen.Add(r); }, publishingIntervalMs: 200);
        Assert.True(Saw(seen, r => !r.Good));

        line.Host.AddNamespace("urn:online-change", "Late");

        Assert.True(await Until(() => Saw(seen, r => r.Good && r.Value is 0.0), 15), string.Join(", ", seen.Select(r => r.Status)));
        // Told refused once, not at every look.
        lock (seen) Assert.Single(seen, r => !r.Good);
    }

    // Review 2026-12-02 (I3): after a restart with the namespaces in another order, the stack's copy watched other nodes.
    [Fact]
    public async Task No_value_of_another_node_arrives_after_a_restart_with_the_namespaces_moved()
    {
        await using var line = await OpenAsync();
        var seen = new List<double>();
        await using var watch = await WatchSpeedAsync(line, seen);
        await AssertValuesFlowAsync(line, seen, 12.5, "before the restart");

        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
        // A decoy first: it takes the namespace index Speed had, with a node of Speed's identifier.
        var decoy = Path.Combine(line.Pki, "Decoy.NodeSet2.xml");
        File.WriteAllText(decoy, File.ReadAllText(WriteCall).Replace("http://example.org/WriteCall/", "urn:decoy")
            .Replace("<uax:Double>1.5</uax:Double>", "<uax:Double>999.25</uax:Double>"));
        // A slow restore (a busy PLC answers late): what the stack's copy receives meanwhile must not be passed on.
        line.Client.BeforeSubscriptionCheck = _ => Task.Delay(3000);
        line.Host = await StartPlantAsync(line.Pki, line.Port, nodeSets: new[] { decoy, WriteCall });

        await RestoredAsync(line, 40);
        await AssertValuesFlowAsync(line, seen, 13.5, "after the restart");
        lock (seen) Assert.DoesNotContain(999.25, seen);
    }

    // Whole-branch review, M2: a node whose namespace was gone after a restart was told with the text of an exception as
    // its status; live values and the lists know the codes only.
    [Fact]
    public async Task A_node_whose_namespace_is_gone_after_a_restart_is_told_as_BadNodeIdUnknown()
    {
        await using var line = await OpenAsync();
        var seen = new List<UaReadResult>();
        await using var watch = await line.Client.WatchAsync(new[] { Speed }, r => { lock (seen) seen.Add(r); }, publishingIntervalMs: 200);
        Assert.True(await Until(() => Saw(seen, r => r.Good), 10));

        await line.Host.DisposeAsync();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
        var other = Path.Combine(line.Pki, "Other.NodeSet2.xml");
        File.WriteAllText(other, File.ReadAllText(WriteCall).Replace("http://example.org/WriteCall/", "urn:other-program"));
        line.Host = await StartPlantAsync(line.Pki, line.Port, nodeSets: new[] { other });
        await RestoredAsync(line, 40);

        Assert.True(await Until(() => Saw(seen, r => !r.Good), 10), string.Join(" | ", line.Log));
        lock (seen) Assert.Equal("BadNodeIdUnknown", seen.Last(r => !r.Good).Status);
    }

    // Review 2026-12-02 (I4): the server check and the namespace list kept the session of their start.
    [Fact]
    public async Task The_server_check_and_the_namespace_list_fail_at_once_while_reconnecting()
    {
        await using var line = await OpenAsync();
        line.Relay.Drop();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));

        var watch = Stopwatch.StartNew();
        var list = await Assert.ThrowsAsync<UaConnectionException>(() => ServerNodeSets.ListAsync(line.Client));
        var check = await Assert.ThrowsAsync<UaConnectionException>(() => OpcUaAml.Checks.ServerChecker.CheckAsync(line.Client));
        watch.Stop();

        Assert.True(list.Reconnecting && check.Reconnecting);
        Assert.True(watch.ElapsedMilliseconds < 1000, $"{watch.ElapsedMilliseconds} ms");
        line.Relay.Restore();
    }

    // Review 2026-12-02 (minor): uaaml watch said nothing while its connection was lost.
    [Fact]
    public void Watch_on_the_command_line_says_when_the_connection_is_lost_and_back()
    {
        var at = new DateTime(2026, 12, 2, 10, 42, 13, DateTimeKind.Local).ToUniversalTime();
        var lost = new UaConnectionState(UaConnectionKind.Reconnecting, at) { Attempt = 1, Reason = "BadTimeout" };

        Assert.Equal("10:42:13  connection lost (BadTimeout); reconnecting", OpcUaAml.Tool.Program.ConnectionLine(lost));
        Assert.Equal("10:42:13  still reconnecting, attempt 3 (BadTimeout)", OpcUaAml.Tool.Program.ConnectionLine(lost with { Attempt = 3 }));
        Assert.Equal("10:42:50  connection restored after 37 s (new session); values go on", OpcUaAml.Tool.Program.ConnectionLine(
            new UaConnectionState(UaConnectionKind.Restored, at.AddSeconds(37)) { Outage = TimeSpan.FromSeconds(37), NewSession = true }));
        Assert.Equal("10:42:13  connection not restored (OtherServer: urn:other:plc); connect again", OpcUaAml.Tool.Program.ConnectionLine(
            new UaConnectionState(UaConnectionKind.Refused, at) { Refusal = UaRefusal.OtherServer, Reason = "urn:other:plc" }));
        Assert.Null(OpcUaAml.Tool.Program.ConnectionLine(new UaConnectionState(UaConnectionKind.Connected, at)));
    }

    private static string[] AuditRows(Line line)
    {
        var folder = Path.Combine(line.Pki, "audit");
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "writes-*.csv").SelectMany(File.ReadAllLines).ToArray() : [];
    }

    // P4 merged with P1a: a write, a call or an acknowledgement while reconnecting fails at once and the write log says so.
    [Fact]
    public async Task Writing_calling_and_acknowledging_while_reconnecting_fail_at_once_and_are_logged_not_sent()
    {
        await using var line = await OpenAsync();
        line.Relay.Drop();
        Assert.True(await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));

        var watch = Stopwatch.StartNew();
        var write = await Assert.ThrowsAsync<UaConnectionException>(() => line.Client.WriteValueAsync(Speed, "3.25"));
        var many = await Assert.ThrowsAsync<UaConnectionException>(() => line.Client.WriteValuesAsync([(Speed, "4.25"), (Speed, "5.25")]));
        var call = await Assert.ThrowsAsync<UaConnectionException>(() =>
            line.Client.CallAsync(new UaNodeAddress(Ns, UaIdType.Numeric, "1000"), new UaNodeAddress(Ns, UaIdType.Numeric, "2001"), []));
        // An acknowledgement answers with a status, as when the server is gone.
        var ack = await line.Client.AcknowledgeAsync(new UaNodeAddress(Ns, UaIdType.Numeric, "1000"), [1, 2], "checked");
        watch.Stop();
        line.Relay.Restore();

        Assert.True(write.Reconnecting && many.Reconnecting && call.Reconnecting);
        Assert.Equal((false, "BadNotConnected"), (ack.Good, ack.Status));
        Assert.True(watch.ElapsedMilliseconds < 2000, $"{watch.ElapsedMilliseconds} ms");
        var notSent = AuditRows(line).Where(r => r.Contains("Not sent (the connection is being restored)", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, notSent.Count);
        Assert.Contains(notSent, r => r.Contains(",Write,", StringComparison.Ordinal) && r.Contains("3.25", StringComparison.Ordinal));
        Assert.Contains(notSent, r => r.Contains(",Call,", StringComparison.Ordinal));
        Assert.Contains(notSent, r => r.Contains(",Acknowledge,", StringComparison.Ordinal));
    }

    // P4 merged with P1a: a session made anew obeys the administrator's policy as the first did.
    [Fact]
    public void A_session_made_anew_is_judged_by_server_certificate_and_policy()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-policy-").FullName;
        File.WriteAllText(Path.Combine(folder, "policy.json"), """{ "allowInsecure": false }""");
        var locked = AdminPolicy.Load(Path.Combine(folder, "policy.json"));
        const string plc = "opc.tcp://10.0.0.5:4840";
        (UaRefusal, string)? Judge(string? serverUri, Opc.Ua.MessageSecurityMode mode, string? certificate, AdminPolicy policy, string url = plc) =>
            UaClient.Judge("urn:plc", "urn:plc", "AB", serverUri, "urn:plc", mode, certificate, url, url, policy);

        Assert.Null(Judge("urn:plc", Opc.Ua.MessageSecurityMode.SignAndEncrypt, "AB", locked));
        Assert.Equal(UaRefusal.OtherServer, Judge("urn:other", Opc.Ua.MessageSecurityMode.SignAndEncrypt, "AB", AdminPolicy.Open)?.Item1);
        Assert.Equal(UaRefusal.CertificateChanged, Judge("urn:plc", Opc.Ua.MessageSecurityMode.Sign, "CD", AdminPolicy.Open)?.Item1);
        // Unsecured to another computer: locked by the administrator, also for a session made anew.
        Assert.Equal(UaRefusal.Locked, Judge("urn:plc", Opc.Ua.MessageSecurityMode.None, null, locked)?.Item1);
        Assert.Null(Judge("urn:plc", Opc.Ua.MessageSecurityMode.None, null, AdminPolicy.Open));
        Assert.Null(Judge("urn:plc", Opc.Ua.MessageSecurityMode.None, null, locked, "opc.tcp://127.0.0.1:4840"));
    }
}
