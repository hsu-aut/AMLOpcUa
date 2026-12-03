// The connection restores itself (2026-12-02). A PLC restarted, a download, a
// switch rebooted, a Wi-Fi gone for a minute: the client keeps trying, with the
// stack's SessionReconnectHandler, from one second up to thirty between
// attempts, until it is disposed. The handler reactivates the session on a new
// channel, or makes a new session and creates its subscriptions there. A new
// session is checked before it is used: the same server (its ApplicationUri)
// with the same certificate, else the connection is refused for good. What the
// handler leaves to the client is done here once the server answers again: the
// namespace table read anew, each subscription asked whether the server still
// has it (a session can outlive its subscriptions: the "green dot, frozen
// values" case) and made again where not, values sent anew, and the alarms still
// open asked for again (ConditionRefresh). Only when every subscription is
// verified is the connection restored; a restore that fails is tried again.
// Until then nothing a subscription receives is passed on: a subscription the
// stack made anew may watch other nodes when the namespace indexes moved.
// Whoever passed a callback to WatchAsync or SubscribeEventsAsync keeps
// receiving through it.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>Whether a connection is up, lost and being restored, up again after a loss, or refused for good.</summary>
public enum UaConnectionKind
{
    /// <summary>Connected, and never lost since.</summary>
    Connected,

    /// <summary>Lost; the client is trying to restore it.</summary>
    Reconnecting,

    /// <summary>Connected again after a loss; values go on.</summary>
    Restored,

    /// <summary>
    /// Not restored, and not tried any more: another server answers at the address, or the
    /// server's certificate changed or is not trusted (<see cref="UaConnectionState.Refusal"/>).
    /// Connecting again is up to the user.
    /// </summary>
    Refused,
}

/// <summary>Why a connection was refused when it was to be restored.</summary>
public enum UaRefusal
{
    None,

    /// <summary>Another server (another ApplicationUri) answers at the address.</summary>
    OtherServer,

    /// <summary>The server shows another certificate than when it was connected.</summary>
    CertificateChanged,

    /// <summary>The server's certificate is not trusted (any more).</summary>
    CertificateNotTrusted,

    /// <summary>The administrator's policy does not allow this connection (one without security to another computer).</summary>
    Locked,
}

/// <summary>The state of a connection, as <see cref="UaClient.ConnectionStateChanged"/> reports it.</summary>
/// <param name="Kind">Up, being restored, up again, or refused.</param>
/// <param name="SinceUtc">Since when: the connection made, lost, restored or refused.</param>
public sealed record UaConnectionState(UaConnectionKind Kind, DateTime SinceUtc)
{
    /// <summary>While reconnecting, the attempt under way or due (1 for the first); after it, the attempts it took.</summary>
    public int Attempt { get; init; }

    /// <summary>Restored with a new session (the server had forgotten the old one), rather than the old session kept.</summary>
    public bool NewSession { get; init; }

    /// <summary>Restored: how long the connection was lost.</summary>
    public TimeSpan Outage { get; init; }

    /// <summary>
    /// The status the loss was noticed by (BadSecureChannelClosed, BadTimeout …), the last attempt to restore
    /// failed with, or, refused, what was found (the other server's ApplicationUri, the certificate's status).
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>Refused: why.</summary>
    public UaRefusal Refusal { get; init; }

    /// <summary>Refused for the server's certificate: what is wrong with it beyond its not being trusted (P2b).</summary>
    public CertificateProblem CertificateProblem { get; init; }

    /// <summary>Refused for the server's certificate: the certificate it showed when connected, for the text.</summary>
    public ServerCertificate? ProblemCertificate { get; init; }

    /// <summary>Whether the server answers: not while reconnecting, nor once refused.</summary>
    public bool Reachable => Kind is UaConnectionKind.Connected or UaConnectionKind.Restored;
}

public sealed partial class UaClient
{
    private readonly object _stateLock = new();
    private UaConnectionState _state = new(UaConnectionKind.Connected, DateTime.UtcNow);
    private ReconnectHandler? _reconnect;
    private volatile bool _disposed;
    private readonly CancellationTokenSource _disposing = new();

    /// <summary>The handler was asked to reconnect and has not called back yet.</summary>
    private bool _handlerRunning;

    /// <summary>Counts the restores begun: a restore that is not the newest ends.</summary>
    private int _restoreGeneration;

    private Task _restoring = Task.CompletedTask;

    /// <summary>One restore at a time.</summary>
    private readonly SemaphoreSlim _restoreGate = new(1, 1);

    /// <summary>Creating, ending and checking subscriptions, one at a time.</summary>
    private readonly SemaphoreSlim _subscriptionGate = new(1, 1);

    /// <summary>The subscriptions of this client, whatever subscription object of the stack stands for each now.</summary>
    private readonly List<Tracked> _tracked = new();

    /// <summary>The namespace table the subscriptions' NodeIds were made with.</summary>
    private string[] _tableBefore = [];

    /// <summary>Who answered when the client connected: a new session must be with the same server.</summary>
    private string? _serverUriAtConnect, _applicationUriAtConnect, _certificateAtConnect;

    /// <summary>The server's certificate when connected, for what a refusal of it says.</summary>
    private byte[]? _certificateRawAtConnect;

    private Timer? _recheck;

    /// <summary>For tests: runs before each subscription is checked in a restore; what it throws fails that subscription.</summary>
    internal Func<Subscription, Task>? BeforeSubscriptionCheck { get; set; }

    /// <summary>Up, being restored, up again, or refused.</summary>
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
            // Refused is for good.
            if (before.Kind == UaConnectionKind.Refused) return;
            after = _state = change(before);
        }
        if (ReferenceEquals(before, after)) return;
        ConnectionStateChanged?.Invoke(after);
        if (before.Reachable != after.Reachable) ReachableChanged?.Invoke(after.Reachable);
    }

    private void StartFollowing(ISession session, UaConnectOptions options)
    {
        _tableBefore = session.NamespaceUris.ToArray();
        _serverUriAtConnect = session.ServerUris.Count > 0 ? session.ServerUris.GetString(0) : null;
        _applicationUriAtConnect = session.Endpoint?.Server?.ApplicationUri;
        _certificateAtConnect = Thumbprint(session.Endpoint?.ServerCertificate);
        _certificateRawAtConnect = session.Endpoint?.ServerCertificate is { Length: > 0 } raw ? raw : null;
        session.KeepAliveInterval = options.KeepAliveIntervalMs;
        session.KeepAlive += OnKeepAlive;
        // Every session the stack makes anew is made by this factory: it is checked there before it is used.
        if (session is Session own) own.SessionFactory = new GuardedSessionFactory(this, session.MessageContext.Telemetry);
        _reconnect = new ReconnectHandler(new ForwardingTelemetry(session.MessageContext.Telemetry, Log),
            options.MaxReconnectPeriodMs, OnAttemptScheduled);
        _recheck = new Timer(_ => _ = RecheckRefusedAsync(), null, options.RefusedRecheckMs, options.RefusedRecheckMs);
    }

    private static string? Thumbprint(byte[]? certificate) =>
        certificate is { Length: > 0 } raw ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw)) : null;

    /// <summary>The current session, for the classes of this library: a request while the connection is not up fails at once.</summary>
    internal ISession OnlineSession => Online;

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
            if (state.Kind == UaConnectionKind.Refused)
                throw new UaConnectionException(RefusalText(state)) { Refusal = state.Refusal };
            return _session;
        }
    }

    private string RefusalText(UaConnectionState state) => state.Refusal switch
    {
        UaRefusal.OtherServer => $"Another server answers at {EndpointUrl} ({state.Reason}); the connection was not restored. Connect again to use it.",
        UaRefusal.CertificateChanged => $"The certificate of the server at {EndpointUrl} changed; the connection was not restored. Connect again to check the new one.",
        UaRefusal.Locked => $"Connections without security to {EndpointUrl} are locked by your administrator; the connection was not restored.",
        // What is wrong with the certificate, where trusting it would not help (P2b).
        UaRefusal.CertificateNotTrusted when state.CertificateProblem != CertificateProblem.None =>
            CertificateProblems.Text(state.CertificateProblem, EndpointUrl, state.ProblemCertificate, _options.PkiRoot, DateTime.UtcNow) +
            " The connection was not restored; connect again once that is done.",
        _ => $"The certificate of the server at {EndpointUrl} is not trusted ({state.Reason}); the connection was not restored. Connect again to check it.",
    };

    private void OnKeepAlive(ISession session, KeepAliveEventArgs e)
    {
        if (_disposed || !ReferenceEquals(session, _session) || ServiceResult.IsGood(e.Status)) return;
        var reason = e.Status == null ? "Bad" : Symbol(e.Status.StatusCode);
        ReconnectHandler? handler;
        lock (_stateLock)
        {
            handler = _reconnect;
            if (_disposed || handler == null || _handlerRunning || _state.Kind == UaConnectionKind.Refused) return;
            _handlerRunning = true;
            _restoreGeneration++;
        }
        // Nothing received is passed on until the restore has verified where it comes from.
        foreach (var tracked in TrackedNow()) tracked.Verified = null;
        // A value from before the loss is not given to a watch that comes now as if it were current (review of P2b, M3).
        ForgetLastValues();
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
        catch (ServiceResultException) when (_disposed || ConnectionState.Kind == UaConnectionKind.Refused)
        {
            // Disposed or refused meanwhile: nothing to restore.
        }
    }

    private Tracked[] TrackedNow()
    {
        lock (_tracked) return _tracked.ToArray();
    }

    /// <summary>
    /// The nodes of this client's value subscriptions the server does not follow now, each with the
    /// status it refused them with (BadNodeIdUnknown where their namespace is missing). They send no
    /// value, after a restore neither: a list showing them stale learns here that they are refused
    /// (review 2026-12-04).
    /// </summary>
    public IReadOnlyDictionary<UaNodeAddress, string> RefusedNodes()
    {
        var refused = new Dictionary<UaNodeAddress, string>();
        foreach (var tracked in TrackedNow())
        {
            if (tracked.Ended || tracked.Events) continue;
            lock (tracked.Pending)
                foreach (var item in tracked.Pending)
                    if (item.Handle is UaNodeAddress address) refused[address] = "BadNodeIdUnknown";
            try
            {
                foreach (var item in tracked.Current.MonitoredItems.ToList())
                    if (item.Handle is UaNodeAddress address && !item.Created && item.Status.Error is { } error && ServiceResult.IsBad(error))
                        refused[address] = Symbol(error.StatusCode);
            }
            // Made anew meanwhile: what it is now is asked again later.
            catch (InvalidOperationException) { }
        }
        return refused;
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
        // The session the handler holds, even when this client was disposed meanwhile: a session made
        // anew by an attempt that was under way then is closed, not left on the server.
        var fresh = (sender as SessionReconnectHandler)?.Session;
        if (fresh == null) return;
        ISession? old = null, orphan = null;
        bool newSession;
        int generation;
        lock (_stateLock)
        {
            _handlerRunning = false;
            newSession = !ReferenceEquals(fresh, _session);
            if (_disposed || _state.Kind == UaConnectionKind.Refused)
            {
                if (newSession) orphan = fresh;
            }
            else if (newSession)
            {
                old = _session;
                TakeRecreatedSession(fresh);
            }
            generation = _restoreGeneration;
        }
        if (orphan != null)
        {
            _ = CloseQuietlyAsync(orphan);
            return;
        }
        if (_disposed || ConnectionState.Kind == UaConnectionKind.Refused) return;
        if (old != null)
        {
            old.KeepAlive -= OnKeepAlive;
            DisposeQuietly(old);
        }
        _restoring = RestoreLoopAsync(newSession, generation);
    }

    /// <summary>
    /// The one place a session the stack made anew (not the old one reactivated) becomes this
    /// client's; it was checked by <see cref="CheckRecreatedSessionAsync"/> before. Called under the state lock.
    /// </summary>
    private void TakeRecreatedSession(ISession fresh)
    {
        // The new session has the old one's handlers, ours among them, and copies of its subscriptions.
        _session = fresh;
    }

    /// <summary>
    /// Whether a session the stack made anew may be used: the server that answers is the one
    /// connected to (its ApplicationUri, as the server says it and as its endpoint does) and shows
    /// the certificate it showed then, where the connection is secured. The stack makes a new
    /// session with whatever answers at the address, after it read the endpoints there anew.
    /// Every new session the stack makes passes here (<see cref="GuardedSessionFactory"/>), before
    /// anything is read or received through it.
    /// </summary>
    /// <returns>Null when it may be used; else why not and what was found.</returns>
    // The safety of P4 holds for a session made anew as for the first: the administrator's policy is asked
    // again (a connection without security to another computer may have been locked meanwhile), and the
    // pinned certificate (AcceptCertificateSha256) is the configuration's validator's, which the stack's new
    // session uses too; on a secured connection a certificate other than the one connected with is refused here
    // (a connection without security checks no certificate: there the ApplicationUri tells the server). The
    // user is not asked again whether to connect without security (ConfirmUnsecured): the new session uses
    // the endpoint and security mode the user agreed to when connecting.
    private Task<(UaRefusal Refusal, string Found)?> CheckRecreatedSessionAsync(ISession fresh) =>
        Task.FromResult(Judge(_serverUriAtConnect, _applicationUriAtConnect, _certificateAtConnect,
            fresh.ServerUris.Count > 0 ? fresh.ServerUris.GetString(0) : null, fresh.Endpoint?.Server?.ApplicationUri,
            fresh.Endpoint?.SecurityMode ?? MessageSecurityMode.None, Thumbprint(fresh.Endpoint?.ServerCertificate),
            fresh.Endpoint?.EndpointUrl ?? EndpointUrl, EndpointUrl, AdminPolicy.Effective(_options.Policy)));

    /// <summary>What <see cref="CheckRecreatedSessionAsync"/> decides, from what was found at connect time and now.</summary>
    internal static (UaRefusal Refusal, string Found)? Judge(string? serverUriAtConnect, string? applicationUriAtConnect, string? certificateAtConnect,
        string? serverUri, string? applicationUri, MessageSecurityMode mode, string? certificate, string endpointUrlNow, string endpointUrl,
        AdminPolicy policy)
    {
        if (serverUriAtConnect != null && serverUri != null && !OwnApplicationUris.Same(serverUriAtConnect, serverUri))
            return (UaRefusal.OtherServer, serverUri);
        if (applicationUriAtConnect != null && applicationUri != null && !OwnApplicationUris.Same(applicationUriAtConnect, applicationUri))
            return (UaRefusal.OtherServer, applicationUri);
        if (mode is MessageSecurityMode.Sign or MessageSecurityMode.SignAndEncrypt
            && certificateAtConnect != null && certificate != null && certificate != certificateAtConnect)
            return (UaRefusal.CertificateChanged, certificate);
        if (mode == MessageSecurityMode.None && (!policy.AllowsUnsecured(endpointUrl) || !policy.AllowsUnsecured(endpointUrlNow)))
            return (UaRefusal.Locked, AdminPolicy.Reason);
        return null;
    }

    /// <summary>The connection is not restored, for good: the handler stops, requests fail saying why.</summary>
    private void Refuse(UaRefusal refusal, string found, CertificateProblem problem = CertificateProblem.None)
    {
        ReconnectHandler? handler;
        lock (_stateLock)
        {
            if (_disposed || _state.Kind == UaConnectionKind.Refused) return;
            handler = _reconnect;
            _reconnect = null;
            _handlerRunning = false;
        }
        handler?.CancelReconnect();
        handler?.Dispose();
        // The old session's channel may lead to the server refused: nothing is left open to it.
        var current = _session;
        current.KeepAlive -= OnKeepAlive;
        _ = Task.Run(() => DisposeQuietly(current));
        UaConnectionState? refused = null;
        // The certificate shown when connected names the issuer, which a PLC keeps; its dates are not those of the one refused now.
        var shown = problem is CertificateProblem.None or CertificateProblem.TimeInvalid || _certificateRawAtConnect == null
            ? null : ServerCertificate.From(_certificateRawAtConnect);
        SetState(s => refused = new UaConnectionState(UaConnectionKind.Refused, DateTime.UtcNow)
        {
            Attempt = s.Attempt, Reason = found, Refusal = refusal, CertificateProblem = problem, ProblemCertificate = shown,
        });
        if (refused != null) Log($"{EndpointUrl}: {RefusalText(refused)}");
    }

    private static void DisposeQuietly(ISession session)
    {
        try { session.Dispose(); }
        catch (Exception) { /* a session of a lost connection */ }
    }

    /// <summary>Ends a session on its server too, so it does not hold one of the server's sessions until its timeout.</summary>
    private static async Task CloseQuietlyAsync(ISession session)
    {
        await Task.Yield();
        try { await session.CloseAsync(2000, true, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { /* the server may be gone again */ }
        DisposeQuietly(session);
    }

    /// <summary>
    /// What the handler leaves to the client once the server answers again, tried until every
    /// subscription is verified (from one second, doubling, up to the longest reconnect period):
    /// the connection is restored only then. A new loss, a newer restore or disposing ends it.
    /// </summary>
    private async Task RestoreLoopAsync(bool newSession, int generation)
    {
        try { await _restoreGate.WaitAsync(_disposing.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        try
        {
            var delay = _options.ReconnectPeriodMs;
            while (true)
            {
                if (!StillRestoring(generation)) return;
                string? failure;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_disposing.Token))
                {
                    timeout.CancelAfter(Math.Max(10_000, 4 * _options.OperationTimeoutMs));
                    try { failure = await RestoreOnceAsync(_session, timeout.Token).ConfigureAwait(false); }
                    catch (Exception ex) when (!_disposed) { failure = Describe(ex); }
                    catch (Exception) { return; }
                }
                if (!StillRestoring(generation)) return;
                if (failure == null)
                {
                    Restored(newSession);
                    return;
                }
                Log($"{EndpointUrl}: restoring the subscriptions failed ({failure}); trying again in {delay / 1000.0:0.#} s.");
                SetState(s => s.Kind == UaConnectionKind.Reconnecting ? s with { Attempt = s.Attempt + 1, Reason = failure } : s);
                try { await Task.Delay(delay, _disposing.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                delay = Math.Min(delay * 2, Math.Max(_options.ReconnectPeriodMs, _options.MaxReconnectPeriodMs));
            }
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    private bool StillRestoring(int generation)
    {
        lock (_stateLock)
            return !_disposed && !_handlerRunning && generation == _restoreGeneration && _state.Kind == UaConnectionKind.Reconnecting;
    }

    private static string Describe(Exception ex) => ex switch
    {
        ServiceResultException s => Symbol(s.StatusCode),
        OperationCanceledException => "BadTimeout",
        _ => ex.Message,
    };

    private void Restored(bool newSession)
    {
        var now = DateTime.UtcNow;
        UaConnectionState? restored = null;
        SetState(s => s.Kind != UaConnectionKind.Reconnecting ? s : restored = new UaConnectionState(UaConnectionKind.Restored, now)
        {
            Attempt = s.Attempt, NewSession = newSession, Reason = s.Reason, Outage = now - s.SinceUtc,
        });
        if (restored != null)
            Log($"{EndpointUrl}: connection restored after {restored.Outage.TotalSeconds:0} s, " +
                (newSession ? "with a new session." : "the session kept."));
    }

    /// <summary>One attempt to restore every subscription; null when each is verified, else what failed.</summary>
    private async Task<string?> RestoreOnceAsync(ISession session, CancellationToken ct)
    {
        await session.FetchNamespaceTablesAsync(ct).ConfigureAwait(false);
        var table = session.NamespaceUris.ToArray();
        var moved = _tableBefore.Where((uri, i) => i >= table.Length || table[i] != uri).Any();
        if (moved) Log($"{EndpointUrl}: the server's namespace table changed while it was away; its subscriptions are made anew.");
        var failures = new List<string>();
        var reports = new List<(Tracked Tracked, UaReadResult Result)>();
        await _subscriptionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // The subscription objects of the session (the stack's copies on a new session) stand for the tracked ones now.
            foreach (var subscription in session.Subscriptions.ToList())
                if (subscription.Handle is Tracked owner)
                {
                    if (owner.Ended) await RemoveAsync(session, subscription).ConfigureAwait(false);
                    else owner.Current = subscription;
                }
            foreach (var tracked in TrackedNow())
            {
                if (_disposed) return null;
                if (tracked.Ended) continue;
                // One that fails does not keep the others from being checked.
                try { await CheckAsync(session, tracked, moved, reports, ct).ConfigureAwait(false); }
                catch (Exception ex) when (!_disposed)
                {
                    failures.Add($"{tracked.Current.DisplayName}: {Describe(ex)}");
                }
            }
            if (failures.Count == 0) _tableBefore = table;
            // Watches ended while this ran: their subscriptions and items go, on the server too (review of P2b, I3).
            await LetEndedGoAsync(session, ct).ConfigureAwait(false);
        }
        finally
        {
            _subscriptionGate.Release();
        }
        Tell(reports);
        return failures.Count == 0 ? null : string.Join("; ", failures);
    }

    /// <summary>Nodes refused, each told once until it is created.</summary>
    private static void Tell(List<(Tracked Tracked, UaReadResult Result)> reports)
    {
        foreach (var (tracked, result) in reports)
            if (!tracked.Ended) tracked.OnRefused?.Invoke(result);
    }

    /// <summary>
    /// Whether the server still has the subscription of <paramref name="tracked"/> with all its
    /// items; made again where not. Values are sent anew, alarms still open asked for again.
    /// </summary>
    private async Task CheckAsync(ISession session, Tracked tracked, bool moved, List<(Tracked, UaReadResult)> reports, CancellationToken ct)
    {
        var subscription = tracked.Current;
        // Items no watch wants any more, let go of while the connection was lost (UaClient.Shared.cs).
        Prune(tracked, subscription);
        var onSession = session.Subscriptions.Contains(subscription);
        if (BeforeSubscriptionCheck is { } hook) await hook(subscription).ConfigureAwait(false);
        var alive = false;
        var strays = new List<uint>();
        if (onSession && subscription.Created && !moved)
        {
            var (answered, serverHandles, _) = await subscription.GetMonitoredItemsAsync(ct).ConfigureAwait(false);
            // Alive when the server has every item wanted; items it has beyond them were let go here and are removed
            // there (review of P2b, M1: comparing counts made a subscription with items let go anew every time).
            var onServer = answered ? serverHandles.ToHashSet() : new HashSet<uint>();
            var wanted = subscription.MonitoredItems.Where(i => i.Created).Select(i => i.Status.Id).ToHashSet();
            alive = answered && wanted.All(onServer.Contains);
            strays = onServer.Where(id => !wanted.Contains(id)).ToList();
        }
        if (alive)
        {
            if (strays.Count > 0) await RemoveStraysAsync(session, tracked, subscription, strays, ct).ConfigureAwait(false);
            await TakePendingAsync(session, tracked, subscription, reports, ct).ConfigureAwait(false);
            tracked.Verified = subscription;
            // What changed while nothing was passed on, and what the stack's copy sent first, comes again.
            if (tracked.Events) await RefreshConditionsAsync(session, subscription.Id, ct).ConfigureAwait(false);
            else await subscription.ResendDataAsync(ct).ConfigureAwait(false);
            return;
        }

        // Made anew from a copy: the subscription stays tracked by its copy whatever fails from here on.
        var again = subscription.CloneSubscription(copyEventHandlers: true);
        tracked.Current = again;
        // Items of the old subscription: the new one has none of them (final review, I1).
        lock (tracked.Strays) tracked.Strays.Clear();
        if (onSession) await RemoveAsync(session, subscription).ConfigureAwait(false);
        else
        {
            try { subscription.Dispose(); } catch (Exception) { }
        }
        foreach (var item in again.MonitoredItems.ToList())
        {
            if (item.Handle is not UaNodeAddress address) continue;
            try { item.StartNodeId = ToNodeId(address); }
            catch (FormatException ex)
            {
                // Its namespace is not on the server now: kept aside, made once it is.
                again.RemoveItem(item);
                lock (tracked.Pending) tracked.Pending.Add(item);
                // As the server says of a node it does not have: the lists and live values know the codes (whole-branch review, M2).
                Log($"{EndpointUrl}: {address} is not watched now: {ex.Message}");
                if (tracked.Told.Add(address)) reports.Add((tracked, new UaReadResult(address, null, null, false, "BadNodeIdUnknown")));
            }
        }
        session.AddSubscription(again);
        // What the new one sends is right: its items were made with the server's namespace table now.
        tracked.Verified = again;
        await again.CreateAsync(ct).ConfigureAwait(false);
        await TakePendingAsync(session, tracked, again, reports, ct).ConfigureAwait(false);
        ToldRefused(tracked, again, reports);
        Log($"{EndpointUrl}: the subscription '{again.DisplayName}' did not survive the outage; created again.");
        if (tracked.Events) await RefreshConditionsAsync(session, again.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Items kept aside for a namespace the server lacked, made where it has it now; items it refused, asked for again.</summary>
    private async Task TakePendingAsync(ISession session, Tracked tracked, Subscription subscription,
        List<(Tracked, UaReadResult)> reports, CancellationToken ct)
    {
        List<MonitoredItem> taken = new();
        lock (tracked.Pending)
        {
            foreach (var item in tracked.Pending.ToList())
            {
                if (item.Handle is not UaNodeAddress address) continue;
                try { item.StartNodeId = ToNodeId(address); }
                catch (FormatException) { continue; }
                tracked.Pending.Remove(item);
                taken.Add(item);
            }
        }
        foreach (var item in taken) subscription.AddItem(item);
        if (subscription.Created && subscription.MonitoredItems.Any(i => !i.Created))
            await subscription.CreateItemsAsync(ct).ConfigureAwait(false);
        ToldRefused(tracked, subscription, reports);
    }

    /// <summary>Items of a subscription the server did not create are told once; one created now may be told again later.</summary>
    private static void ToldRefused(Tracked tracked, Subscription subscription, List<(Tracked, UaReadResult)> reports)
    {
        foreach (var item in subscription.MonitoredItems)
        {
            if (item.Handle is not UaNodeAddress address) continue;
            if (item.Created) tracked.Told.Remove(address);
            else if (item.Status.Error is { } error && ServiceResult.IsBad(error) && tracked.Told.Add(address))
                reports.Add((tracked, new UaReadResult(address, null, null, false, Symbol(error.StatusCode))));
        }
    }

    /// <summary>
    /// Now and then, while connected: items the server refused or that waited for their namespace
    /// are asked for again (a download added the node, an online change the namespace).
    /// </summary>
    private async Task RecheckRefusedAsync()
    {
        if (_disposed || !Reachable) return;
        var waiting = TrackedNow().Where(t => !t.Ended && (t.Pending.Count > 0 || t.Current.MonitoredItems.Any(i => !i.Created))).ToList();
        if (waiting.Count == 0) return;
        if (!await _subscriptionGate.WaitAsync(0).ConfigureAwait(false)) return;
        var reports = new List<(Tracked Tracked, UaReadResult Result)>();
        try
        {
            var session = _session;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_disposing.Token);
            timeout.CancelAfter(Math.Max(10_000, 2 * _options.OperationTimeoutMs));
            if (waiting.Any(t => t.Pending.Count > 0)) await session.FetchNamespaceTablesAsync(timeout.Token).ConfigureAwait(false);
            foreach (var tracked in waiting)
            {
                if (tracked.Ended || !tracked.Current.Created || !Reachable) continue;
                if (Prune(tracked, tracked.Current) is { Count: > 0 } gone)
                    await RemoveStraysAsync(session, tracked, tracked.Current, gone, timeout.Token).ConfigureAwait(false);
                await TakePendingAsync(session, tracked, tracked.Current, reports, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!_disposed)
        {
            Log($"{EndpointUrl}: asking again for refused nodes failed: {Describe(ex)}");
        }
        catch (Exception)
        {
        }
        finally
        {
            _subscriptionGate.Release();
        }
        Tell(reports);
    }

    /// <summary>Ends a subscription on the server where it still has it, and lets it go here.</summary>
    /// <summary>
    /// After a restore, still under the subscription gate: subscriptions whose watches all ended go, on the server too,
    /// and items no watch wants any more are removed from the others (review of P2b, I3).
    /// </summary>
    private async Task LetEndedGoAsync(ISession session, CancellationToken ct)
    {
        foreach (var subscription in session.Subscriptions.ToList())
            if (subscription.Handle is Tracked { Ended: true }) await RemoveAsync(session, subscription).ConfigureAwait(false);
        foreach (var tracked in TrackedNow())
        {
            if (tracked.Ended) continue;
            var subscription = tracked.Current;
            var gone = Prune(tracked, subscription);
            if (gone.Count == 0 || !subscription.Created || !session.Subscriptions.Contains(subscription)) continue;
            await RemoveStraysAsync(session, tracked, subscription, gone, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Removes items on the server by their ids; those it could not remove are kept to be tried again.</summary>
    private async Task RemoveStraysAsync(ISession session, Tracked tracked, Subscription subscription, IReadOnlyCollection<uint> ids, CancellationToken ct)
    {
        uint[] all;
        tracked.AddStrays(subscription.Id, ids);
        lock (tracked.Strays) all = tracked.Strays.ToArray();
        if (all.Length == 0 || !subscription.Created) return;
        try
        {
            BeforeRemovingItems?.Invoke();
            await session.DeleteMonitoredItemsAsync(null, subscription.Id, new UInt32Collection(all), ct).ConfigureAwait(false);
            // Removed, or not there any more (BadMonitoredItemIdInvalid): either way not on the server now.
            lock (tracked.Strays) tracked.Strays.ExceptWith(all);
        }
        catch (Exception ex) when (!_disposed)
        {
            Log($"{EndpointUrl}: removing {all.Length} monitored item(s) failed: {Describe(ex)}; tried again at the next change.");
        }
    }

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

        /// <summary>The stack's subscription object that stands for it now (another one after it was made anew).</summary>
        public Subscription Current = null!;

        /// <summary>The subscription whose notifications are passed on; none while the connection is being restored.</summary>
        public volatile Subscription? Verified;

        /// <summary>Items whose namespace the server lacks: made once it has it.</summary>
        public readonly List<MonitoredItem> Pending = new();

        /// <summary>The nodes told as refused, not told again until they were created.</summary>
        public readonly HashSet<UaNodeAddress> Told = new();

        /// <summary>
        /// Server ids of items let go whose removal on the server failed: removed at the next change of the
        /// subscription, or when it is checked after a lost connection (review of P2b, M2).
        /// </summary>
        public readonly HashSet<uint> Strays = new();

        /// <summary>
        /// The server's id of the subscription the <see cref="Strays"/> are items of: ids of another subscription (one made
        /// anew after a restart, whose server may number its items from 1 again) are never sent (final review, I1).
        /// </summary>
        public uint StraysOf;

        /// <summary>Keeps <paramref name="ids"/> as items of <paramref name="subscriptionId"/> to remove; those of another subscription are dropped.</summary>
        public void AddStrays(uint subscriptionId, IEnumerable<uint> ids)
        {
            lock (Strays)
            {
                if (StraysOf != subscriptionId) Strays.Clear();
                StraysOf = subscriptionId;
                foreach (var id in ids) Strays.Add(id);
            }
        }

        /// <summary>For a shared subscription: whether a watch still wants a node; items of nodes no one wants are let go.</summary>
        public Func<UaNodeAddress, bool>? Wanted { get; set; }

        /// <summary>Whether a notification of <paramref name="item"/> is passed on.</summary>
        public bool Accepts(MonitoredItem item) => !Ended && item.Subscription is { } s && ReferenceEquals(s, Verified);
    }

    /// <summary>Adds <paramref name="subscription"/> to the session and creates it on the server, one at a time with the restore.</summary>
    private async Task<(ISession Session, IAsyncDisposable Watch)> CreateTrackedAsync(Subscription subscription, Tracked tracked, CancellationToken ct)
    {
        subscription.Handle = tracked;
        tracked.Current = subscription;
        tracked.Verified = subscription;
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
            lock (_tracked) _tracked.Add(tracked);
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
        lock (_tracked) _tracked.Remove(tracked);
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

    /// <summary>
    /// The stack's session factory, with every session it makes anew for a reconnect checked
    /// (<see cref="CheckRecreatedSessionAsync"/>) before the handler hands it over: another
    /// server, a changed or an untrusted certificate refuse the connection for good.
    /// </summary>
    private sealed class GuardedSessionFactory(UaClient client, ITelemetryContext? telemetry) : DefaultSessionFactory(telemetry!)
    {
        public override Task<ISession> RecreateAsync(ISession sessionTemplate, CancellationToken ct = default) =>
            GuardAsync(() => base.RecreateAsync(sessionTemplate, ct));

        public override Task<ISession> RecreateAsync(ISession sessionTemplate, ITransportWaitingConnection connection, CancellationToken ct = default) =>
            GuardAsync(() => base.RecreateAsync(sessionTemplate, connection, ct));

        public override Task<ISession> RecreateAsync(ISession sessionTemplate, ITransportChannel transportChannel, CancellationToken ct = default) =>
            GuardAsync(() => base.RecreateAsync(sessionTemplate, transportChannel, ct));

        private async Task<ISession> GuardAsync(Func<Task<ISession>> make)
        {
            ISession fresh;
            try
            {
                fresh = await make().ConfigureAwait(false);
            }
            catch (Exception ex) when (CertificateStatus(ex) is { } status)
            {
                client.Refuse(UaRefusal.CertificateNotTrusted, status, CertificateProblems.Of(CertificateProblems.Statuses(ex)));
                throw;
            }
            if (await client.CheckRecreatedSessionAsync(fresh).ConfigureAwait(false) is { } refusal)
            {
                await CloseQuietlyAsync(fresh).ConfigureAwait(false);
                client.Refuse(refusal.Refusal, refusal.Found);
                throw new ServiceResultException(StatusCodes.BadServerUriInvalid, $"Not the server connected to: {refusal.Found}.");
            }
            return fresh;
        }

        private static readonly StatusCode[] Refusing =
        [
            StatusCodes.BadCertificateUntrusted, StatusCodes.BadCertificateChainIncomplete, StatusCodes.BadCertificateRevoked,
            StatusCodes.BadCertificateIssuerRevoked, StatusCodes.BadCertificateRevocationUnknown, StatusCodes.BadCertificateIssuerRevocationUnknown,
            StatusCodes.BadCertificateHostNameInvalid, StatusCodes.BadCertificateUriInvalid, StatusCodes.BadCertificateTimeInvalid,
            StatusCodes.BadCertificateIssuerTimeInvalid, StatusCodes.BadCertificateInvalid, StatusCodes.BadCertificateUseNotAllowed,
        ];

        /// <summary>The status of a certificate the client refuses, anywhere in the exception; null for other failures.</summary>
        private static string? CertificateStatus(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is not ServiceResultException s) continue;
                for (ServiceResult? r = s.Result; r != null; r = r.InnerResult)
                    if (Refusing.Contains(r.StatusCode)) return Symbol(r.StatusCode);
            }
            return null;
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
