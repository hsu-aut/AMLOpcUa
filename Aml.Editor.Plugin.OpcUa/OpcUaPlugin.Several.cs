// Several servers, the values: live values, watching, checking bindings, limits
// and events run on every server connected, each binding on the server it names.
// A connection made or ended while they run is followed: live values start anew
// (the bindings naming no server change hands between one and several servers),
// the check and the limits read their bindings anew, a server's watched values
// and events go with it. From the second server on, the lists name the server.

using System.Windows.Controls;
using System.Windows.Data;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>Live values of several servers, one subscription each, counted together.</summary>
internal sealed class LiveSet(IReadOnlyDictionary<UaClient, LiveValues> lives) : IAsyncDisposable
{
    public IReadOnlyDictionary<UaClient, LiveValues> Lives { get; } = lives;

    public int Count => Lives.Values.Sum(l => l.Count);
    public int NotOnServer => Lives.Values.Sum(l => l.NotOnServer);

    /// <summary>The bindings no server follows, by the status it refused them with.</summary>
    public IReadOnlyDictionary<string, int> Refusals => Lives.Values.SelectMany(l => l.Refusals)
        .GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Sum(r => r.Value));
    public int Updates => Lives.Values.Sum(l => l.Updates);
    public IEnumerable<string> Problems => Lives.Values.SelectMany(l => l.Problems);

    /// <summary>
    /// The bindings no server connected follows. Each live value skips what the others follow,
    /// so the sum over n servers counts every followed binding n - 1 times and every one left
    /// out n times.
    /// </summary>
    public int Skipped
    {
        get
        {
            var n = Lives.Count;
            if (n == 0) return 0;
            var followed = Count + NotOnServer;
            return Math.Max(0, (Lives.Values.Sum(l => l.Skipped) - (n - 1) * followed) / n);
        }
    }

    /// <summary>
    /// Bindings changed since: each server's live values follow them. Null when nothing changed;
    /// else the set now, the subscriptions made anew (the ones before are ended) and the names.
    /// </summary>
    public async Task<(LiveSet Set, List<LiveValues> Fresh, List<string> Added, List<string> Removed)?> FollowChangesAsync(
        Func<UaClient, LiveValues, Task<LiveChange?>>? follow = null)
    {
        follow ??= (_, live) => live.FollowChangesAsync();
        Dictionary<UaClient, LiveValues>? next = null;
        var fresh = new List<LiveValues>();
        var added = new List<string>();
        var removed = new List<string>();
        foreach (var (client, live) in Lives)
        {
            LiveChange? change;
            try { change = await follow(client, live); }
            // A connection being restored or refused: the status line and the log said so once; not every two seconds again.
            catch (UaConnectionException ex) when ((ex.Reconnecting || ex.Refusal != UaRefusal.None))
            {
                continue;
            }
            // A server not answering keeps its subscription; the others follow, and it is tried again next time.
            catch (Exception ex)
            {
                PluginLog.Warn($"Following changed bindings on {client.EndpointUrl} failed: {ex.Message}");
                continue;
            }
            if (change == null) continue;
            next ??= new Dictionary<UaClient, LiveValues>(Lives);
            next[client] = change.Live;
            fresh.Add(change.Live);
            added.AddRange(change.Added);
            removed.AddRange(change.Removed);
        }
        return next == null ? null : (new LiveSet(next), fresh, added, removed);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var live in Lives.Values) await live.DisposeAsync();
    }
}

/// <summary>Subscriptions on several servers ended together.</summary>
internal sealed class Subscriptions(IReadOnlyList<IAsyncDisposable> parts) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        foreach (var part in parts)
        {
            try { await part.DisposeAsync(); }
            catch (Exception ex) { PluginLog.Debug($"Ending a subscription: {ex.Message}"); }
        }
    }
}

public partial class OpcUaPlugin
{
    /// <summary>A server came or went while live values started: they start anew once started.</summary>
    private bool _liveRestartPending;

    /// <summary>For tests: runs while live values start, after the first server's.</summary>
    internal Func<Task>? DuringLiveStart { get; set; }

    /// <summary>For tests: runs before a server's watched values are subscribed.</summary>
    internal Func<UaClient, Task>? BeforeWatchSubscribe { get; set; }

    /// <summary>For tests: the watched values.</summary>
    internal IReadOnlyList<WatchRow> WatchRows => _watchRows;

    /// <summary>The name a server shows by in the lists.</summary>
    private string NameOfServer(UaClient client) => _connections.FirstOrDefault(c => ReferenceEquals(c.Client, client))?.Name ?? client.ServerName;

    /// <summary>
    /// A server connected or disconnected: live values start anew on every server, the check and
    /// the limits read their bindings anew, events come from every server now connected.
    /// </summary>
    private async Task FollowConnectionsAsync()
    {
        RefreshServerColumns();
        if (_live != null) await RestartLiveAsync();
        // Starting now: what started takes the servers of before; started anew at the end.
        else if (_liveStarting) _liveRestartPending = true;
        if (_checkClient != null)
        {
            _checkClient = Primary;
            if (_checkClient == null) await StopBindingCheckAsync();
            else await LoadCheckAsync(restart: false);
        }
        if (_limitDocument != null)
        {
            _limitClient = Primary;
            if (_limitClient == null) await StopLimitWatchAsync();
            else await LoadLimitsAsync();
        }
        if (_settings.ReceiveEvents && Shown(PluginFeature.Events) && _connections.Count > 0) await StartEventsAsync();
    }

    /// <summary>What of the values belonged to a server now disconnected goes with it: its watched values and events.</summary>
    private async Task LeaveValuesOfAsync(UaClient client)
    {
        if (_watchRows.Any(r => ReferenceEquals(r.Client, client)))
        {
            foreach (var row in _watchRows.Where(r => ReferenceEquals(r.Client, client)).ToList()) _watchRows.Remove(row);
            await RestartWatchAsync();
        }
        await StopEventsAsync(client);
    }

    /// <summary>Live values of every server, started anew; quiet, the status line says what live values started with.</summary>
    private async Task RestartLiveAsync()
    {
        var live = _live;
        if (live == null) return;
        _live = null;
        _liveCheck?.Stop();
        await live.DisposeAsync();
        await StartLiveAsync(quiet: true);
    }

    /// <summary>The column Server of the lists of values, shown from the second server on.</summary>
    private readonly Dictionary<ListView, GridViewColumn> _serverColumns = new();

    private void RefreshServerColumns()
    {
        var show = _connections.Count > 1;
        foreach (var (list, path) in new[] { (WatchList, "Server"), (CheckList, "Server"), (LimitList, "Server"), (EventList, "Server") })
        {
            if (list.View is not GridView grid) continue;
            if (!_serverColumns.TryGetValue(list, out var column))
                _serverColumns[list] = column = new GridViewColumn { Header = L.T("Server"), Width = 130, DisplayMemberBinding = new Binding(path) };
            var shown = grid.Columns.Contains(column);
            if (show && !shown) grid.Columns.Insert(0, column);
            else if (!show && shown) grid.Columns.Remove(column);
        }
    }
}
