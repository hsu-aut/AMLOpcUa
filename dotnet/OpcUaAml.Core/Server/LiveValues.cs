// The document's bound values kept current: the same bindings a snapshot reads
// (NodeId with a Value attribute, BPR DataVariables, aml-opcua-variable), but
// subscribed, so every change the server reports is written into the document.
//
// Aml.Engine documents are not thread safe and the stack reports changes on
// its own threads, so every write goes through the caller's dispatcher (the
// editor's UI thread in the plugin).

using Aml.Engine.CAEX;

namespace OpcUaAml.Server;

/// <summary>Live values following the bindings anew: the new subscription and what changed by name.</summary>
public sealed record LiveChange(LiveValues Live, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

/// <summary>What a live update changed, for a status line.</summary>
public sealed record LiveUpdate(string What, string? Value, int Updates)
{
    /// <summary>The node whose value changed, so a view of that node can follow it too.</summary>
    public Addressing.UaNodeAddress? Address { get; init; }
}

/// <summary>
/// The quality of a bound value changed: Bad (the document keeps the value last written), Uncertain
/// (written, to be used with care), or Good again. <paramref name="Elements"/> are the elements bound to it.
/// </summary>
public sealed record LiveQuality(Addressing.UaNodeAddress Address, IReadOnlyList<string> Elements, UaQuality Quality, string Status,
    DateTime? SourceTimestamp);

public sealed class LiveValues : IAsyncDisposable
{
    private readonly Dictionary<Addressing.UaNodeAddress, LiveQuality> _notCurrent;
    private readonly IAsyncDisposable _watch;
    private readonly Counter _counter;
    private readonly Start _start;

    /// <summary>How many bound values are followed.</summary>
    public int Count { get; }

    /// <summary>Bindings to another server, left out.</summary>
    public int Skipped { get; }

    /// <summary>
    /// Bindings whose node this server refused to follow, mostly because it
    /// does not have it (BadNodeIdUnknown); not in <see cref="Count"/>, each
    /// named in <see cref="Problems"/> with the server's status.
    /// </summary>
    public int NotOnServer { get; }

    /// <summary>Bindings that could not be read (a malformed NodeId, for instance).</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>
    /// The bindings of <see cref="NotOnServer"/> by the status the server refused their node with:
    /// BadNodeIdUnknown (also for a namespace the server lacks), BadTooManyMonitoredItems (a PLC at
    /// its limit), BadUserAccessDenied … (industry round P2b).
    /// </summary>
    public IReadOnlyDictionary<string, int> Refusals { get; private init; } = new Dictionary<string, int>();

    /// <summary>Values written into the document so far, those of the subscriptions before it included.</summary>
    public int Updates => Volatile.Read(ref _counter.Value);

    /// <summary>The bindings it follows, as the document held them when it subscribed.</summary>
    public BindingSet Bindings => _start.Bindings;

    /// <summary>The bound values whose last value was not Good: Bad (not written) or Uncertain (written, marked).</summary>
    public IReadOnlyList<LiveQuality> NotCurrent { get { lock (_notCurrent) return _notCurrent.Values.ToList(); } }

    /// <summary>The elements followed, each with its variable, as the document held them when it subscribed.</summary>
    public IReadOnlyList<(string Element, Addressing.UaNodeAddress Address)> Followed { get; private init; } = [];

    private LiveValues(Start start, IAsyncDisposable watch, Counter counter, int count, int skipped, int notOnServer, IReadOnlyList<string> problems,
        Dictionary<Addressing.UaNodeAddress, LiveQuality>? notCurrent = null)
    {
        _notCurrent = notCurrent ?? new();
        _start = start;
        _watch = watch;
        _counter = counter;
        Count = count;
        Skipped = skipped;
        NotOnServer = notOnServer;
        Problems = problems;
    }

    /// <summary>
    /// Subscribes to every bound value the client's server serves.
    /// <paramref name="dispatch"/> runs a write where the document may be
    /// changed; <paramref name="changed"/> hears of each write, after it;
    /// <paramref name="quality"/>, through <paramref name="dispatch"/>, of the values
    /// that turned Bad or Uncertain, or back to Good: gathered, in the order they came,
    /// in the same call that writes the values, so thousands of them are one call. A Good
    /// or Uncertain value is written; a Bad one is not: the document keeps the last value it had.
    /// Every half second by default, as the watch, the binding check and the limit watch ask: a
    /// node watched by several of them is one monitored item on the server (industry round P2b).
    /// </summary>
    public static Task<LiveValues> FollowAsync(CAEXDocument doc, UaClient client, Action<Action> dispatch,
        Action<LiveUpdate>? changed = null, int publishingIntervalMs = 500, CancellationToken ct = default,
        Action<IReadOnlyList<LiveQuality>>? quality = null) =>
        SubscribeAsync(new Start(doc, client, dispatch, changed, publishingIntervalMs, BindingSet.Of(doc)) { Quality = quality }, new Counter(), ct);

    /// <summary>
    /// When the document's bindings differ from those it follows (an element bound, copied,
    /// rebound or deleted since), subscribes to what is bound now and stops this subscription;
    /// null, and this one goes on, when nothing changed. Runs where the document may be read,
    /// as <see cref="FollowAsync"/> does; the count of written values goes on.
    /// </summary>
    public async Task<LiveChange?> FollowChangesAsync(CancellationToken ct = default)
    {
        var now = BindingSet.Of(_start.Doc);
        if (now.SameAs(_start.Bindings)) return null;
        // The new one first, so no value is missed between the two; what was not current stays so until its value says
        // otherwise (review 2026-12-04, I2).
        Dictionary<Addressing.UaNodeAddress, LiveQuality> before;
        lock (_notCurrent) before = new(_notCurrent);
        var next = await SubscribeAsync(_start with { Bindings = now }, _counter, ct, before);
        await DisposeAsync();
        return new LiveChange(next, now.AddedSince(_start.Bindings), now.RemovedSince(_start.Bindings));
    }

    private static async Task<LiveValues> SubscribeAsync(Start start, Counter counter, CancellationToken ct,
        IReadOnlyDictionary<Addressing.UaNodeAddress, LiveQuality>? before = null)
    {
        var (doc, client, dispatch, changed, publishingIntervalMs, _) = start;
        var (targets, problems, skipped) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, ct);
        // Units once at the start: a unit does not move with the values.
        await ValueSnapshot.FillUnitsAsync(doc, client, targets.Select(t => (t.Address, t.Attribute)).ToList(), ct);
        // One monitored item per node, even when several elements are bound to it.
        var byAddress = targets.GroupBy(t => t.Address).ToDictionary(g => g.Key, g => g.ToList());
        // The first values arrive while the subscription is created, before this object exists.
        if (byAddress.Count == 0) return new LiveValues(start, new Nothing(), counter, 0, skipped, 0, problems);
        // What was not current before the bindings changed, as far as it is still bound.
        var notCurrent = (before ?? new Dictionary<Addressing.UaNodeAddress, LiveQuality>())
            .Where(b => byAddress.ContainsKey(b.Key)).ToDictionary(b => b.Key, b => b.Value);
        var heard = new HashSet<Addressing.UaNodeAddress>();
        // A server sends many values at once (a hundred every half second for the
        // MPS 500). Each one a call of its own on the editor's UI thread, through its
        // services one by one, made the editor hardly answer. They are gathered, the
        // newest per node, and written together in one call; the changes of quality
        // with them, all of them in order (review 2026-12-04, C1: a gateway dropping
        // 5000 tags was 5000 calls).
        var pending = new Dictionary<Addressing.UaNodeAddress, UaReadResult>();
        var qualities = new List<LiveQuality>();
        var flushQueued = 0;
        // Told when a value's quality changes, and the first value of each node always: what the list shows of a
        // subscription before (other elements, another quality) is set right by it.
        void Tell(UaReadResult result)
        {
            if (start.Quality is null) return;
            LiveQuality? told = null;
            lock (notCurrent)
            {
                var first = heard.Add(result.Address);
                var was = notCurrent.TryGetValue(result.Address, out var earlier) ? earlier : null;
                if (result.Quality == UaQuality.Good)
                {
                    if (was == null && !first) return;
                    notCurrent.Remove(result.Address);
                }
                else if (!first && was != null && was.Quality == result.Quality && was.Status == result.Status) return;
                told = new LiveQuality(result.Address, byAddress[result.Address].Select(t => t.What).ToList(), result.Quality,
                    result.Good ? "Good" : result.Status, result.SourceTimestamp);
                if (result.Quality != UaQuality.Good) notCurrent[result.Address] = told;
            }
            lock (pending) qualities.Add(told);
        }
        void Flush()
        {
            Interlocked.Exchange(ref flushQueued, 0);
            List<UaReadResult> batch;
            List<LiveQuality> told;
            lock (pending)
            {
                batch = pending.Values.ToList();
                pending.Clear();
                told = qualities.ToList();
                qualities.Clear();
            }
            if (told.Count > 0) start.Quality?.Invoke(told);
            if (batch.Count == 0) return;
            var written = new List<(string What, string? Value, int Count, Addressing.UaNodeAddress Address)>();
            Import.EditorServices.WithoutUndo(doc, () =>
            {
                foreach (var result in batch)
                {
                    var bound = byAddress[result.Address];
                    foreach (var target in bound) target.Write(result);
                    written.Add((bound[0].What, result.ValueText, bound.Count, result.Address));
                }
            });
            foreach (var (what, value, count, address) in written)
            {
                // Counted whether or not anyone listens.
                var updates = Interlocked.Add(ref counter.Value, count);
                changed?.Invoke(new LiveUpdate(what, value, updates) { Address = address });
            }
        }
        // The interval is the subscription's own: the binding check and the limit watch use 500 ms, so with 100 or 250 ms
        // a node they also watch is a second monitored item on the server, not a shared one. That costs a little, no more.
        var (watch, refused) = await client.WatchCoreAsync(byAddress.Keys.ToList(), result =>
        {
            if (!byAddress.ContainsKey(result.Address)) return;
            Tell(result);
            // A Bad value is no value: the document keeps the last one. An Uncertain one is written.
            var write = result.Quality != UaQuality.Bad && result.Value != null;
            bool any;
            lock (pending)
            {
                if (write) pending[result.Address] = result;
                any = pending.Count > 0 || qualities.Count > 0;
            }
            if (any && Interlocked.Exchange(ref flushQueued, 1) == 0) dispatch(Flush);
        }, publishingIntervalMs, ct);
        // A node the server refused is never heard of again: named here, not counted as followed.
        var notOnServer = 0;
        var refusals = new Dictionary<string, int>();
        foreach (var r in refused)
        {
            if (!byAddress.TryGetValue(r.Address, out var bound)) continue;
            notOnServer += bound.Count;
            // A namespace the server lacks is said in a sentence, not a status: the node is not on this server.
            var status = r.Status.StartsWith("Bad", StringComparison.Ordinal) ? r.Status : "BadNodeIdUnknown";
            refusals[status] = refusals.GetValueOrDefault(status) + bound.Count;
            problems.AddRange(bound.Select(t => $"{t.What}: not followed, {r.Status}"));
        }
        return new LiveValues(start, watch, counter, targets.Count - notOnServer, skipped, notOnServer, problems, notCurrent)
        {
            Followed = targets.Select(t => (t.What, t.Address)).ToList(),
            Refusals = refusals,
        };
    }

    /// <summary>What a subscription is made from, kept to subscribe anew.</summary>
    private sealed record Start(CAEXDocument Doc, UaClient Client, Action<Action> Dispatch, Action<LiveUpdate>? Changed,
        int PublishingIntervalMs, BindingSet Bindings)
    {
        public Action<IReadOnlyList<LiveQuality>>? Quality { get; init; }
    }

    public ValueTask DisposeAsync() => _watch.DisposeAsync();

    private sealed class Counter
    {
        public int Value;
    }

    private sealed class Nothing : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
