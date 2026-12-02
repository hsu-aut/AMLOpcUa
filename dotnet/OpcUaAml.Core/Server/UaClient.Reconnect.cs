// The connection restores itself (2026-12-02). A PLC restarted, a download, a
// switch rebooted, a Wi-Fi gone for a minute: the client keeps trying, with the
// stack's SessionReconnectHandler, from one second up to thirty between
// attempts, until it is disposed. The handler reactivates the session on a new
// channel, or makes a new session and creates its subscriptions there. What the
// handler leaves to the client is done here once the server answers again: the
// namespace table read anew, each subscription asked whether the server still
// has it (a session can outlive its subscriptions: the "green dot, frozen
// values" case) and made again where not, and the alarms still open asked for
// again (ConditionRefresh) where events were lost. Whoever passed a callback
// to WatchAsync or SubscribeEventsAsync keeps receiving through it.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>Whether a connection is up, lost and being restored, or up again after a loss.</summary>
public enum UaConnectionKind
{
    /// <summary>Connected, and never lost since.</summary>
    Connected,

    /// <summary>Lost; the client is trying to restore it.</summary>
    Reconnecting,

    /// <summary>Connected again after a loss; values go on.</summary>
    Restored,
}

/// <summary>The state of a connection, as <see cref="UaClient.ConnectionStateChanged"/> reports it.</summary>
/// <param name="Kind">Up, being restored, or up again.</param>
/// <param name="SinceUtc">Since when: the connection made, lost, or restored.</param>
public sealed record UaConnectionState(UaConnectionKind Kind, DateTime SinceUtc)
{
    /// <summary>While reconnecting, the attempt under way or due (1 for the first); after it, the attempts it took.</summary>
    public int Attempt { get; init; }

    /// <summary>Restored with a new session (the server had forgotten the old one), rather than the old session kept.</summary>
    public bool NewSession { get; init; }

    /// <summary>Restored: how long the connection was lost.</summary>
    public TimeSpan Outage { get; init; }

    /// <summary>The status the loss was noticed by (BadSecureChannelClosed, BadTimeout …).</summary>
    public string? Reason { get; init; }

    /// <summary>Whether the server answers: not while reconnecting.</summary>
    public bool Reachable => Kind != UaConnectionKind.Reconnecting;
}

public sealed partial class UaClient
{
    private readonly object _stateLock = new();
    private UaConnectionState _state = new(UaConnectionKind.Connected, DateTime.UtcNow);
    private ReconnectHandler? _reconnect;
    private volatile bool _disposed;

    /// <summary>The handler was asked to reconnect and has not called back yet.</summary>
    private bool _handlerRunning;

    private Task _restoring = Task.CompletedTask;

    /// <summary>Creating, ending and checking subscriptions, one at a time.</summary>
    private readonly SemaphoreSlim _subscriptionGate = new(1, 1);

    /// <summary>The namespace table the subscriptions' NodeIds were made with.</summary>
    private string[] _tableBefore = [];

    /// <summary>Up, being restored, or up again.</summary>
    public UaConnectionState ConnectionState { get { lock (_stateLock) return _state; } }

    /// <summary>Raised, on a thread of the stack, when <see cref="ConnectionState"/> changes, also for each new attempt.</summary>
    public event Action<UaConnectionState>? ConnectionStateChanged;

    /// <summary>
    /// What the connection went through, for a log: keep-alive failures with their status,
    /// failed attempts, subscriptions made again, the restore. Raised on a thread of the stack.
    /// </summary>
    public event Action<string>? Diagnostic;

    /// <summary>
    /// Whether the server answers. A session whose server went away is not ended by the
    /// stack; the keep-alive says so within seconds, and the client restores it.
    /// </summary>
    public bool Reachable => ConnectionState.Reachable;

    /// <summary>Raised, on a thread of the stack, when <see cref="Reachable"/> changes.</summary>
    public event Action<bool>? ReachableChanged;

    private void Log(string message) => Diagnostic?.Invoke(message);

    private void SetState(Func<UaConnectionState, UaConnectionState> change)
    {
        UaConnectionState before, after;
        lock (_stateLock)
        {
            if (_disposed) return;
            before = _state;
            after = _state = change(before);
        }
        if (ReferenceEquals(before, after)) return;
        ConnectionStateChanged?.Invoke(after);
        if (before.Reachable != after.Reachable) ReachableChanged?.Invoke(after.Reachable);
    }

    private void StartFollowing(ISession session, UaConnectOptions options)
    {
        _tableBefore = session.NamespaceUris.ToArray();
        session.KeepAliveInterval = options.KeepAliveIntervalMs;
        session.KeepAlive += OnKeepAlive;
        _reconnect = new ReconnectHandler(new ForwardingTelemetry(session.MessageContext.Telemetry, Log),
            options.MaxReconnectPeriodMs, OnAttemptScheduled);
    }

    /// <summary>
    /// The current session, for a request. While the connection is being restored a request
    /// would wait for the stack's timeout and fail all the same: it fails at once, saying so.
    /// </summary>
    private ISession Online
    {
        get
        {
            var state = ConnectionState;
            if (state.Kind == UaConnectionKind.Reconnecting)
                throw new UaConnectionException(
                    $"The connection to {EndpointUrl} was lost at {state.SinceUtc.ToLocalTime():HH:mm:ss}; it is being restored " +
                    $"(attempt {Math.Max(1, state.Attempt)}). Try again once it is back.") { Reconnecting = true };
            return _session;
        }
    }

    private void OnKeepAlive(ISession session, KeepAliveEventArgs e)
    {
        if (_disposed || !ReferenceEquals(session, _session) || ServiceResult.IsGood(e.Status)) return;
        var reason = e.Status == null ? "Bad" : Symbol(e.Status.StatusCode);
        var handler = _reconnect;
        lock (_stateLock)
        {
            if (_disposed || handler == null || _handlerRunning) return;
            _handlerRunning = true;
        }
        Log($"{EndpointUrl}: keep-alive failed ({reason}); restoring the connection.");
        // The loss is told now, as the first attempt; the handler's scheduling of that attempt then says
        // nothing more. A loss during the restore of the last one is the same outage: since and attempts go on.
        SetState(s =>
        {
            if (s.Kind == UaConnectionKind.Reconnecting) return s;
            _firstAttemptTold = true;
            return new UaConnectionState(UaConnectionKind.Reconnecting, DateTime.UtcNow) { Attempt = 1, Reason = reason };
        });
        try
        {
            handler.BeginReconnect(session, _options.ReconnectPeriodMs, OnReconnected);
            e.CancelKeepAlive = true;
        }
        catch (ServiceResultException) when (_disposed)
        {
            // Disposed meanwhile: nothing to restore.
        }
    }

    /// <summary>The handler scheduled an attempt: the first after the loss, or the next after one failed.</summary>
    private void OnAttemptScheduled()
    {
        lock (_stateLock)
        {
            if (_firstAttemptTold)
            {
                _firstAttemptTold = false;
                return;
            }
        }
        SetState(s => s.Kind == UaConnectionKind.Reconnecting ? s with { Attempt = s.Attempt + 1 } : s);
    }

    /// <summary>The loss was told with attempt 1: the handler scheduling that attempt is not counted again.</summary>
    private bool _firstAttemptTold;

    private void OnReconnected(object? sender, EventArgs e)
    {
        var handler = _reconnect;
        var fresh = handler?.Session;
        lock (_stateLock) _handlerRunning = false;
        if (fresh == null) return;
        if (_disposed)
        {
            if (!ReferenceEquals(fresh, _session)) DisposeQuietly(fresh);
            return;
        }
        var newSession = !ReferenceEquals(fresh, _session);
        if (newSession) TakeRecreatedSession(fresh);
        _restoring = RestoreAsync(newSession);
    }

    /// <summary>
    /// The one place a session the stack made anew (not the old one reactivated) becomes this
    /// client's: whatever a new session must pass before it is used belongs here.
    /// </summary>
    private void TakeRecreatedSession(ISession fresh)
    {
        var old = _session;
        // The new session has the old one's handlers, ours among them, and copies of its subscriptions.
        _session = fresh;
        old.KeepAlive -= OnKeepAlive;
        DisposeQuietly(old);
    }

    private static void DisposeQuietly(ISession session)
    {
        try { session.Dispose(); }
        catch (Exception) { /* a session of a lost connection */ }
    }

    /// <summary>What the handler leaves to the client once the server answers again.</summary>
    private async Task RestoreAsync(bool newSession)
    {
        var session = _session;
        var reports = new List<(Tracked Tracked, UaReadResult Result)>();
        using var timeout = new CancellationTokenSource(Math.Max(10_000, 4 * _options.OperationTimeoutMs));
        try
        {
            await session.FetchNamespaceTablesAsync(timeout.Token).ConfigureAwait(false);
            var table = session.NamespaceUris.ToArray();
            var moved = _tableBefore.Where((uri, i) => i >= table.Length || table[i] != uri).Any();
            if (moved) Log($"{EndpointUrl}: the server's namespace table changed while it was away; its subscriptions are made anew.");
            await _subscriptionGate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                foreach (var subscription in session.Subscriptions.ToList())
                {
                    if (_disposed) return;
                    if (subscription.Handle is Tracked tracked)
                        await CheckAsync(session, subscription, tracked, newSession, moved, reports, timeout.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                _subscriptionGate.Release();
            }
            _tableBefore = table;
        }
        catch (Exception ex) when (!_disposed)
        {
            Log($"{EndpointUrl}: restoring the subscriptions failed: {ex.Message}");
        }
        catch (Exception)
        {
            return;
        }
        foreach (var (tracked, result) in reports)
            if (!tracked.Ended) tracked.OnRefused?.Invoke(result);

        bool lostAgain;
        lock (_stateLock) lostAgain = _handlerRunning;
        // Lost again meanwhile: the next restore says so.
        if (lostAgain || _disposed) return;
        var now = DateTime.UtcNow;
        UaConnectionState? restored = null;
        SetState(s => restored = new UaConnectionState(UaConnectionKind.Restored, now)
        {
            Attempt = s.Attempt, NewSession = newSession, Reason = s.Reason,
            Outage = s.Kind == UaConnectionKind.Reconnecting ? now - s.SinceUtc : TimeSpan.Zero,
        });
        if (restored != null)
            Log($"{EndpointUrl}: connection restored after {restored.Outage.TotalSeconds:0} s, " +
                (newSession ? "with a new session." : "the session kept."));
    }

    /// <summary>
    /// Whether the server still has <paramref name="subscription"/> with all its items;
    /// made again where not. Events lost meanwhile are asked for again.
    /// </summary>
    private async Task CheckAsync(ISession session, Subscription subscription, Tracked tracked, bool newSession, bool moved,
        List<(Tracked, UaReadResult)> reports, CancellationToken ct)
    {
        if (tracked.Ended)
        {
            await RemoveAsync(session, subscription).ConfigureAwait(false);
            return;
        }
        var alive = false;
        if (subscription.Created && !moved)
        {
            var (answered, serverHandles, _) = await subscription.GetMonitoredItemsAsync(ct).ConfigureAwait(false);
            alive = answered && serverHandles.Count == subscription.MonitoredItems.Count(i => i.Created);
        }
        if (alive)
        {
            // A subscription the stack made anew on the new session missed the alarms of the outage.
            if (tracked.Events && newSession) await RefreshConditionsAsync(session, subscription.Id, ct).ConfigureAwait(false);
            return;
        }

        var again = subscription.CloneSubscription(copyEventHandlers: true);
        await RemoveAsync(session, subscription).ConfigureAwait(false);
        foreach (var item in again.MonitoredItems.ToList())
        {
            if (item.Handle is not UaNodeAddress address) continue;
            try { item.StartNodeId = ToNodeId(address); }
            catch (FormatException ex)
            {
                // Its namespace is gone from the server.
                again.RemoveItem(item);
                reports.Add((tracked, new UaReadResult(address, null, null, false, ex.Message)));
            }
        }
        session.AddSubscription(again);
        await again.CreateAsync(ct).ConfigureAwait(false);
        foreach (var item in again.MonitoredItems)
            if (item.Handle is UaNodeAddress address && item.Status.Error is { } error && ServiceResult.IsBad(error))
                reports.Add((tracked, new UaReadResult(address, null, null, false, Symbol(error.StatusCode))));
        Log($"{EndpointUrl}: the subscription '{again.DisplayName}' did not survive the outage; created again.");
        if (tracked.Events) await RefreshConditionsAsync(session, again.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Ends a subscription on the server where it still has it, and lets it go here.</summary>
    private static async Task RemoveAsync(ISession session, Subscription subscription)
    {
        try { await session.RemoveSubscriptionAsync(subscription, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception)
        {
            // The server has it no more, or does not answer: it is let go here all the same.
            try { await subscription.DeleteAsync(silent: true, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            try { await session.RemoveSubscriptionAsync(subscription, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
        }
        subscription.Dispose();
    }

    /// <summary>
    /// Asks the server for the conditions still of interest (OPC 10000-9 ConditionRefresh). A
    /// server without conditions may refuse; its events come all the same.
    /// </summary>
    private static async Task RefreshConditionsAsync(ISession session, uint subscriptionId, CancellationToken ct)
    {
        try
        {
            var refresh = new CallMethodRequestCollection
            {
                new CallMethodRequest
                {
                    ObjectId = ObjectTypeIds.ConditionType,
                    MethodId = MethodIds.ConditionType_ConditionRefresh,
                    InputArguments = new VariantCollection { new Variant(subscriptionId) },
                },
            };
            await session.CallAsync(null, refresh, ct).ConfigureAwait(false);
        }
        catch (ServiceResultException) { /* no conditions to refresh */ }
    }

    /// <summary>A subscription of this client: what is needed to keep it across a lost connection.</summary>
    internal sealed class Tracked
    {
        /// <summary>The server's events, not values: alarms are asked for again when it is made anew.</summary>
        public bool Events { get; init; }

        /// <summary>Where nodes the server refuses when the subscription is made anew are reported.</summary>
        public Action<UaReadResult>? OnRefused { get; init; }

        /// <summary>Its owner ended it: nothing more is passed on, and it is not made anew.</summary>
        public volatile bool Ended;
    }

    /// <summary>Adds <paramref name="subscription"/> to the session and creates it on the server, one at a time with the restore.</summary>
    private async Task<(ISession Session, IAsyncDisposable Watch)> CreateTrackedAsync(Subscription subscription, Tracked tracked, CancellationToken ct)
    {
        subscription.Handle = tracked;
        var watch = new Watch(this, tracked);
        await _subscriptionGate.WaitAsync(ct).ConfigureAwait(false);
        ISession session;
        try
        {
            session = Online;
            session.AddSubscription(subscription);
            try
            {
                await subscription.CreateAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                tracked.Ended = true;
                await RemoveAsync(session, subscription).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _subscriptionGate.Release();
        }
        return (session, watch);
    }

    /// <summary>Ends a subscription of this client, wherever the restore has put it.</summary>
    private async ValueTask EndAsync(Tracked tracked)
    {
        if (tracked.Ended) return;
        tracked.Ended = true;
        // Disposed: the session is closed with its subscriptions. Being restored: the
        // restore lets it go, rather than this waiting for a server that does not answer.
        if (_disposed || !Reachable) return;
        await _subscriptionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var session = _session;
            if (session.Subscriptions.FirstOrDefault(s => ReferenceEquals(s.Handle, tracked)) is { } subscription)
                await RemoveAsync(session, subscription).ConfigureAwait(false);
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    private sealed class Watch(UaClient client, Tracked tracked) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => client.EndAsync(tracked);
    }

    /// <summary>The lifetime and keep-alive counts of a subscription publishing every <paramref name="publishingIntervalMs"/>.</summary>
    private (uint KeepAlive, uint Lifetime) Counts(int publishingIntervalMs)
    {
        if (_options.SubscriptionLifetimeMs is not { } lifetimeMs || publishingIntervalMs <= 0) return (10, 100);
        var lifetime = (uint)Math.Max(3, Math.Ceiling(lifetimeMs / (double)publishingIntervalMs));
        return (Math.Clamp(lifetime / 3, 1, 10), lifetime);
    }

    /// <summary>
    /// The stack's handler, counting its attempts: it schedules each with a jittered
    /// period, the first when asked to reconnect and the next after each that failed.
    /// </summary>
    private sealed class ReconnectHandler(ITelemetryContext telemetry, int maxReconnectPeriodMs, Action scheduled)
        : SessionReconnectHandler(telemetry, reconnectAbort: false, maxReconnectPeriod: maxReconnectPeriodMs)
    {
        public override int JitteredReconnectPeriod(int reconnectPeriod)
        {
            scheduled();
            return base.JitteredReconnectPeriod(reconnectPeriod);
        }
    }

    /// <summary>The stack's telemetry, with the reconnect handler's warnings passed to <see cref="Diagnostic"/>.</summary>
    private sealed class ForwardingTelemetry(ITelemetryContext? inner, Action<string> log) : ITelemetryContext
    {
        private static readonly ActivitySource Own = new("AMLOpcUa");

        public ILoggerFactory LoggerFactory { get; } = new Factory(log);
        public ActivitySource ActivitySource => inner?.ActivitySource ?? Own;
        public Meter CreateMeter() => inner?.CreateMeter() ?? new Meter("AMLOpcUa");

        private sealed class Factory(Action<string> log) : ILoggerFactory
        {
            public ILogger CreateLogger(string categoryName) => new Forward(log);
            public void AddProvider(ILoggerProvider provider) { }
            public void Dispose() { }
        }

        private sealed class Forward(Action<string> log) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel)) log(formatter(state, exception));
            }
        }
    }
}
