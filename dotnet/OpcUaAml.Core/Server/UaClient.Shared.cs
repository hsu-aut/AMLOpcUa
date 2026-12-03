// Monitored items shared by every watch of a client (industry round P2b). Live
// values, the binding check, the limit watch and the watch list each watched
// the same nodes with items of their own, up to four times; an S7-1500 allows
// about 1000 monitored items in all and refuses the rest. A client keeps one
// subscription per publishing interval and in it one monitored item per node
// (sampling at that interval, no filter), counted by the watches that want it:
// a watch adds the items no other watch has, and ending it removes those no
// other watch wants. A watch following changed bindings (the new one made
// before the old one ends) so adds and removes the difference, instead of
// making a second subscription beside the first.
//
// The shared subscription is one of the client's tracked subscriptions: a lost
// connection restores it, nodes refused are asked for again, and nothing is
// passed on until it is verified (UaClient.Reconnect.cs). What it receives is
// passed to every watch of the node; a watch that comes to an item another one
// has gets the item's last value at once, as a subscription of its own would
// have sent it first.

using Opc.Ua;
using Opc.Ua.Client;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public sealed partial class UaClient
{
    /// <summary>The shared subscriptions, by publishing interval; changed under the subscription gate.</summary>
    private readonly Dictionary<int, Shared> _shared = new();

    /// <summary>For tests: the monitored items this client keeps on its server for values, over all shared subscriptions.</summary>
    internal int SharedItems
    {
        get
        {
            lock (_shared) return _shared.Values.Sum(s => { lock (s.Sync) return s.Entries.Count; });
        }
    }

    /// <summary>For tests: runs before items no watch wants are removed on the server; one that throws makes the removal fail.</summary>
    internal Action? BeforeRemovingItems { get; set; }

    /// <summary>For tests: the last value a shared item received for <paramref name="address"/>, given to a watch that comes later.</summary>
    internal UaReadResult? LastOf(UaNodeAddress address)
    {
        lock (_shared)
            foreach (var shared in _shared.Values)
                lock (shared.Sync)
                    if (shared.Entries.TryGetValue(address, out var entry) && entry.Last != null) return entry.Last;
        return null;
    }

    /// <summary>
    /// <see cref="WatchAsync"/>, with the nodes the server refused handed back
    /// instead of reported through <paramref name="onChange"/>.
    /// </summary>
    internal async Task<(IAsyncDisposable Watch, IReadOnlyList<UaReadResult> Refused)> WatchCoreAsync(IReadOnlyList<UaNodeAddress> addresses,
        Action<UaReadResult> onChange, int publishingIntervalMs, CancellationToken ct)
    {
        var wanted = addresses.Distinct().ToList();
        var listener = new Listener(onChange);
        var added = new List<UaNodeAddress>();
        var refused = new List<UaReadResult>();
        // A namespace an online change added is learnt before its nodes wait for it (P2b).
        await KnowNamespacesAsync(wanted, ct).ConfigureAwait(false);
        await _subscriptionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var session = Online;
            Shared shared;
            while (true)
            {
                shared = SharedFor(publishingIntervalMs);
                lock (shared.Sync)
                {
                    // Ended meanwhile by the last watch of it, while the connection was lost: a new one is made.
                    if (shared.Closed) continue;
                    foreach (var address in wanted)
                    {
                        if (!shared.Entries.TryGetValue(address, out var entry))
                        {
                            shared.Entries[address] = entry = new Entry();
                            added.Add(address);
                        }
                        entry.Listeners.Add(listener);
                    }
                }
                break;
            }
            var tracked = shared.Tracked;
            var subscription = tracked.Current;
            try
            {
                // Items whose removal failed before are tried again with this change (review of P2b, M2).
                bool strays;
                lock (tracked.Strays) strays = tracked.Strays.Count > 0;
                if (strays && subscription.Created) await RemoveStraysAsync(session, tracked, subscription, [], ct).ConfigureAwait(false);
                foreach (var address in added)
                {
                    var item = NewItem(shared, address);
                    try
                    {
                        item.StartNodeId = ToNodeId(address);
                    }
                    catch (FormatException ex)
                    {
                        // A namespace the server lacks now: kept aside, and made once the server has it.
                        lock (tracked.Pending) tracked.Pending.Add(item);
                        Log($"{EndpointUrl}: {address} is not watched now: {ex.Message}");
                        lock (shared.Sync) shared.Entries[address].Refusal = "BadNodeIdUnknown";
                        continue;
                    }
                    subscription.AddItem(item);
                }
                if (!subscription.Created)
                {
                    if (!session.Subscriptions.Contains(subscription)) session.AddSubscription(subscription);
                    await subscription.CreateAsync(ct).ConfigureAwait(false);
                    lock (_tracked) if (!_tracked.Contains(tracked)) _tracked.Add(tracked);
                }
                // Items refused before are asked for again with the new ones.
                else if (subscription.MonitoredItems.Any(i => !i.Created)) await subscription.CreateItemsAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await LetGoAsync(shared, listener, wanted, session, gated: true).ConfigureAwait(false);
                throw;
            }

            // What the new watch learns at once: the nodes refused, and the last value of an item another watch had.
            var items = subscription.MonitoredItems.Where(i => i.Handle is UaNodeAddress).GroupBy(i => (UaNodeAddress)i.Handle)
                .ToDictionary(g => g.Key, g => g.First());
            lock (shared.Sync)
            {
                foreach (var address in wanted)
                {
                    if (!shared.Entries.TryGetValue(address, out var entry)) continue;
                    if (!items.TryGetValue(address, out var item))
                    {
                        tracked.Told.Add(address);
                        refused.Add(new UaReadResult(address, null, null, false, entry.Refusal ?? "BadNodeIdUnknown"));
                        continue;
                    }
                    if (!item.Created)
                    {
                        // An item the server did not create sends nothing until it is asked for again and created
                        // (now and then while connected, RefusedRecheckMs).
                        tracked.Told.Add(address);
                        var status = item.Status.Error is { } error && ServiceResult.IsBad(error) ? Symbol(error.StatusCode) : "BadNodeIdUnknown";
                        refused.Add(new UaReadResult(address, null, null, false, status));
                        continue;
                    }
                    tracked.Told.Remove(address);
                    if (entry.Last is { } last && !listener.Heard!.Contains(address)) listener.Take(last);
                }
                listener.Heard = null;
            }
            return (new SharedWatch(this, shared, listener, wanted), refused);
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    /// <summary>The shared subscription of an interval, made (not yet created on the server) where there is none; under the gate.</summary>
    private Shared SharedFor(int publishingIntervalMs)
    {
        lock (_shared)
            if (_shared.TryGetValue(publishingIntervalMs, out var existing) && !existing.Closed)
                return existing;
        var telemetry = Online.MessageContext.Telemetry;
        var (keepAlive, lifetime) = Counts(publishingIntervalMs);
        var subscription = new Subscription(telemetry, new SubscriptionOptions
        {
            DisplayName = $"AMLOpcUa values {publishingIntervalMs} ms",
            PublishingInterval = publishingIntervalMs,
            PublishingEnabled = true,
            KeepAliveCount = keepAlive,
            LifetimeCount = lifetime,
        });
        Shared? shared = null;
        // Made again after a lost connection, a node the server refuses then is reported to every watch of it.
        var tracked = new Tracked { OnRefused = r => shared!.Refused(r) };
        shared = new Shared(publishingIntervalMs, tracked);
        tracked.Wanted = shared.Wants;
        subscription.Handle = tracked;
        tracked.Current = subscription;
        tracked.Verified = subscription;
        lock (_shared) _shared[publishingIntervalMs] = shared;
        return shared;
    }

    /// <summary>The monitored item of a node in a shared subscription: what it receives goes to every watch of the node.</summary>
    private MonitoredItem NewItem(Shared shared, UaNodeAddress address)
    {
        var item = new MonitoredItem(Online.MessageContext.Telemetry, new MonitoredItemOptions
        {
            StartNodeId = NodeId.Null,
            AttributeId = Attributes.Value,
            SamplingInterval = shared.Interval,
            QueueSize = 1,
            DiscardOldest = true,
            DisplayName = address.Identifier,
        })
        {
            // Its address, so the item can be made again with another namespace table.
            Handle = address,
        };
        var tracked = shared.Tracked;
        item.Notification += (monitored, e) =>
        {
            // Only from the subscription verified: none while the connection is being restored.
            if (!tracked.Accepts(monitored) || e.NotificationValue is not MonitoredItemNotification n) return;
            // A structure the session cannot decode yet comes once the server's types are loaded (UaClient.Structures.cs).
            if (Undecoded(n.Value.Value) && !TypesSettled(_session))
            {
                AwaitTypes(shared, address, n.Value);
                return;
            }
            shared.Received(ResultOf(address, n.Value));
        };
        return item;
    }

    /// <summary>
    /// A watch ends: the nodes no other watch wants lose their item, and a subscription no watch
    /// wants any more ends. While the connection is lost nothing is asked of the server: the
    /// restore leaves out what no one wants.
    /// </summary>
    private async ValueTask EndWatchAsync(Shared shared, Listener listener, IReadOnlyList<UaNodeAddress> addresses)
    {
        if (listener.Ended) return;
        listener.Ended = true;
        if (_disposed || !Reachable)
        {
            await LetGoAsync(shared, listener, addresses, null, gated: false).ConfigureAwait(false);
            // Restored meanwhile, after the restore let go of what had ended: it is let go on the server now (review of P2b, I3).
            if (_disposed || !Reachable) return;
            await _subscriptionGate.WaitAsync().ConfigureAwait(false);
            try { await LetEndedGoAsync(_session, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (!_disposed) { Log($"{EndpointUrl}: letting an ended watch go failed: {Describe(ex)}"); }
            finally { _subscriptionGate.Release(); }
            return;
        }
        await _subscriptionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LetGoAsync(shared, listener, addresses, _session, gated: true).ConfigureAwait(false);
        }
        finally
        {
            _subscriptionGate.Release();
        }
    }

    /// <summary>
    /// Takes the watch's wishes back; with <paramref name="gated"/> (under the subscription gate) the items no
    /// one wants are removed from the subscription, and from the server where <paramref name="session"/> is given.
    /// </summary>
    private async Task LetGoAsync(Shared shared, Listener listener, IReadOnlyList<UaNodeAddress> addresses, ISession? session, bool gated)
    {
        listener.Ended = true;
        var gone = new HashSet<UaNodeAddress>();
        bool empty;
        lock (shared.Sync)
        {
            foreach (var address in addresses)
            {
                if (!shared.Entries.TryGetValue(address, out var entry)) continue;
                entry.Listeners.Remove(listener);
                if (entry.Listeners.Count > 0) continue;
                shared.Entries.Remove(address);
                gone.Add(address);
            }
            empty = shared.Entries.Count == 0;
            if (empty) shared.Closed = true;
        }
        var tracked = shared.Tracked;
        if (empty)
        {
            lock (_shared)
                if (_shared.TryGetValue(shared.Interval, out var now) && ReferenceEquals(now, shared)) _shared.Remove(shared.Interval);
            if (tracked.Ended) return;
            tracked.Ended = true;
            lock (_tracked) _tracked.Remove(tracked);
            // Not gated (being restored, or disposed): the restore lets it go, or the session ends with it.
            if (!gated || session == null) return;
            if (session.Subscriptions.FirstOrDefault(s => ReferenceEquals(s.Handle, tracked)) is { } ended)
                await RemoveAsync(session, ended).ConfigureAwait(false);
            else
            {
                try { tracked.Current.Dispose(); } catch (Exception) { }
            }
            return;
        }
        if (!gated || gone.Count == 0) return;
        lock (tracked.Pending) tracked.Pending.RemoveAll(i => i.Handle is UaNodeAddress a && gone.Contains(a));
        foreach (var address in gone) tracked.Told.Remove(address);
        var subscription = tracked.Current;
        var unwanted = subscription.MonitoredItems.Where(i => i.Handle is UaNodeAddress a && gone.Contains(a)).ToList();
        if (unwanted.Count == 0) return;
        var ids = unwanted.Where(i => i.Created).Select(i => i.Status.Id).ToList();
        subscription.RemoveItems(unwanted);
        if (!subscription.Created) return;
        if (session == null)
        {
            // Not asked of the server now: removed at the next change or check (review of P2b, I3).
            lock (tracked.Strays) foreach (var id in ids) tracked.Strays.Add(id);
            return;
        }
        // By their ids, so a removal that fails is tried again at the next change (review of P2b, M2).
        await RemoveStraysAsync(session, tracked, subscription, ids, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Items no watch wants any more, left behind while the connection was lost: removed before the subscription is checked.</summary>
    /// <returns>The server ids of those the server has: they are to be removed there.</returns>
    private static List<uint> Prune(Tracked tracked, Subscription subscription)
    {
        if (tracked.Wanted is not { } wanted) return [];
        var unwanted = subscription.MonitoredItems.Where(i => i.Handle is UaNodeAddress a && !wanted(a)).ToList();
        var created = unwanted.Where(i => i.Created).Select(i => i.Status.Id).ToList();
        if (unwanted.Count > 0) subscription.RemoveItems(unwanted);
        lock (tracked.Pending) tracked.Pending.RemoveAll(i => i.Handle is UaNodeAddress a && !wanted(a));
        foreach (var item in unwanted) tracked.Told.Remove((UaNodeAddress)item.Handle);
        return created;
    }

    /// <summary>The last values of the shared items are forgotten: none is given to a later watch as current.</summary>
    private void ForgetLastValues()
    {
        Shared[] all;
        lock (_shared) all = _shared.Values.ToArray();
        foreach (var shared in all)
            lock (shared.Sync)
                foreach (var entry in shared.Entries.Values) entry.Last = null;
    }

    /// <summary>One subscription of the client's, shared by every watch at its interval.</summary>
    private sealed class Shared(int interval, Tracked tracked)
    {
        public int Interval { get; } = interval;
        public Tracked Tracked { get; } = tracked;

        /// <summary>Guards <see cref="Entries"/> and the listeners; what is passed on is passed on under it, in order.</summary>
        public readonly object Sync = new();

        /// <summary>The nodes watched, each with the watches that want it.</summary>
        public readonly Dictionary<UaNodeAddress, Entry> Entries = new();

        /// <summary>No watch wants it any more: a new watch makes a new one.</summary>
        public bool Closed;

        public bool Wants(UaNodeAddress address)
        {
            lock (Sync) return Entries.ContainsKey(address);
        }

        /// <summary>Passes <paramref name="result"/> on; with <paramref name="unlessOlder"/> not where a newer value was received already.</summary>
        public void Received(UaReadResult result, bool unlessOlder = false)
        {
            lock (Sync)
            {
                if (!Entries.TryGetValue(result.Address, out var entry)) return;
                if (unlessOlder && Older(result, entry.Last)) return;
                entry.Last = result;
                entry.Refusal = null;
                foreach (var listener in entry.Listeners) listener.Take(result);
            }
        }

        public void Refused(UaReadResult result)
        {
            lock (Sync)
            {
                if (!Entries.TryGetValue(result.Address, out var entry)) return;
                entry.Last = null;
                entry.Refusal = result.Status;
                foreach (var listener in entry.Listeners) listener.Take(result);
            }
        }
    }

    /// <summary>A node of a shared subscription: the watches that want it, and the last thing heard of it.</summary>
    private sealed class Entry
    {
        public readonly List<Listener> Listeners = new();

        /// <summary>The last value received, for a watch that comes later; null before the first and after a refusal.</summary>
        public UaReadResult? Last;

        /// <summary>Why the node is not watched (its namespace is missing), where no status of the server says it.</summary>
        public string? Refusal;
    }

    /// <summary>One watch: where its values go.</summary>
    private sealed class Listener(Action<UaReadResult> onChange)
    {
        public Action<UaReadResult> OnChange { get; } = onChange;
        public volatile bool Ended;

        /// <summary>The nodes it heard of while it was being set up: their last value is not sent to it again; null after.</summary>
        public HashSet<UaNodeAddress>? Heard = new();

        public void Take(UaReadResult result)
        {
            if (Ended) return;
            Heard?.Add(result.Address);
            OnChange(result);
        }
    }

    private sealed class SharedWatch(UaClient client, Shared shared, Listener listener, IReadOnlyList<UaNodeAddress> addresses) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => client.EndWatchAsync(shared, listener, addresses);
    }
}
