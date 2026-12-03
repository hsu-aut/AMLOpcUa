// Watch limits: while connected, the values bound to this server are checked
// against the limits the document sets for them (constraints of their
// attributes, alarms made with Create alarm…). A value out of its limit puts
// its row first in the list Limits beside Watched, Events and Bindings and
// says so in the status line; a value back inside says when. It starts by
// itself and does nothing for a document without limits; it follows bindings
// and limits changed meanwhile. Nothing is written into the document or the plant.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Aml.Editor.Plugin.Contracts;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>A row of the list Limits: a limit that went out, in the plugin's language.</summary>
internal sealed class LimitListItem : INotifyPropertyChanged
{
    public LimitListItem(LimitRow row)
    {
        Row = row;
        Rule = OpcUaPlugin.RuleText(row.Limit);
        row.PropertyChanged += Forward;
    }

    public LimitRow Row { get; }
    public DateTime? Since => Row.Since;
    public string Element => Row.Limit.Element;
    public string Value => Row.Value;
    public string Rule { get; }
    public string Message => Row.Limit.Message;
    public string Server => Row.Server;
    public bool Out => Row.Out;
    public int Times => Row.Times;
    public string State => Row.StaleSince is { } since ? OpcUaPlugin.StaleText(since)
        : Row.NoValidValue is { } refusal && OpcUaPlugin.RefusedText(refusal) is { } refused ? refused
        : Row.NoValidValue is { } status ? L.T("no valid value ({0})", status)
        : (Row.Out ? L.T("out") : L.T("back at {0}", Row.Back?.ToString("HH:mm:ss") ?? "")) + (Row.Uncertain ? L.T(" (uncertain)") : "");

    /// <summary>The value is not current or not valid: shown greyed.</summary>
    public bool NotCurrent => Row.StaleSince != null || Row.NoValidValue != null;

    /// <summary>When the source gave the value, in this computer's time; empty where the server did not say.</summary>
    public string SourceTime => Row.SourceTimestamp?.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Detach() => Row.PropertyChanged -= Forward;

    private void Forward(object? sender, PropertyChangedEventArgs e) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    /// <summary>What a screen reader says of the row.</summary>
    public override string ToString() => $"{Element}: {Value}, {Rule}, {State}";
}

public partial class OpcUaPlugin
{
    /// <summary>The limits that went out since the watch began, the one that went out last first.</summary>
    private readonly RowCollection<LimitListItem> _limitItems = new();

    /// <summary>For tests: how many changes the list of limits told.</summary>
    internal int LimitListChanges => _limitItems.Changes;

    /// <summary>The rows in the list, so thousands are found without a search of it.</summary>
    private readonly HashSet<LimitRow> _limitListed = new();

    /// <summary>Every limit watched, out or not.</summary>
    private List<LimitRow> _limitAll = new();

    /// <summary>The server of each limit watched.</summary>
    private Dictionary<LimitRow, UaClient> _limitClientOf = new();

    private readonly SemaphoreSlim _limitGate = new(1, 1);
    private IAsyncDisposable? _limitWatch;
    private UaClient? _limitClient;
    private CAEXDocument? _limitDocument;
    private BindingSet? _limitBindings;
    private string? _limitDefinitions;

    /// <summary>The paths of the elements watched when the limits were read: a rename or a move reads them anew.</summary>
    private string? _limitPaths;

    private string LimitPaths() => string.Join("\n", _limitAll.Select(r => StationProfile.PathOf(r.Limit.Owner)));
    private DispatcherTimer? _limitFollow;
    private bool _limitFollowing, _movingLimitRow;

    /// <summary>The document changed since the watch last compared its limits and bindings.</summary>
    private bool _limitDirty = true;
    private DateTime _limitLookedAt;

    /// <summary>When the status line last named a limit out; a value going in and out takes it once in this time.</summary>
    private readonly Dictionary<LimitRow, DateTime> _limitTold = new();

    private static readonly TimeSpan TellAgainAfter = TimeSpan.FromSeconds(30);

    /// <summary>The subscription whose values count, the one being set up (0 for none), and how many were made.</summary>
    private int _limitVersion, _limitPending, _limitVersions;

    /// <summary>Raised when the watch ends, so what was under way for it stops.</summary>
    private int _limitRun;

    /// <summary>For tests: the rows of the list Limits, the one that went out last first.</summary>
    internal IReadOnlyList<LimitRow> LimitRows => _limitItems.Select(i => i.Row).ToList();

    /// <summary>For tests: every limit watched, out or not.</summary>
    internal IReadOnlyList<LimitRow> AllLimitRows => _limitAll;

    /// <summary>For tests: what the summary above the limits says.</summary>
    internal string LimitSummaryText => LimitsSummary.Text;

    /// <summary>For tests: whether values are watched for their limits.</summary>
    internal bool WatchingLimits => _limitWatch != null;

    /// <summary>For tests: how often following the document read its limits and bindings to compare.</summary>
    internal int LimitLooks { get; private set; }

    /// <summary>For tests: runs before the values are subscribed.</summary>
    internal Func<Task>? BeforeLimitSubscribe { get; set; }

    /// <summary>A limit's rule as part of a sentence in the plugin's language: "allowed 0 to 3000".</summary>
    internal static string RuleText(Limit limit) => L.T(limit.RuleParts.Format, limit.RuleParts.Args);

    private void InitLimitWatch()
    {
        LimitList.ItemsSource = _limitItems;
        NotCurrentList.ItemsSource = _notCurrentRows;
    }

    /// <summary>
    /// Whether a change of the document's XML can change its limits: anything but a value
    /// written (the text of a Value attribute's Value, as live values write it), unless that
    /// is the limit or the normal value of an alarm.
    /// </summary>
    internal static bool TouchesLimits(System.Xml.Linq.XObject changed)
    {
        // Text replaced comes as the old text removed, without its parent by then, and the new text added under it.
        if (changed is System.Xml.Linq.XText { Parent: null }) return false;
        var value = changed as System.Xml.Linq.XElement ?? changed.Parent;
        if (value?.Name.LocalName != "Value") return true;
        var attribute = value.Parent;
        if (attribute?.Name.LocalName != "Attribute" || (string?)attribute.Attribute("Name") != "Value") return true;
        var owner = attribute.Parent;
        return owner?.Name.LocalName == "InternalElement" && (string?)owner.Attribute("Name") is "HighLimit" or "LowLimit" or "NormalValue";
    }

    /// <summary>
    /// Watches the limits of the document's values bound to this server, and goes on looking
    /// for limits and bindings changed meanwhile. Nothing while watching is turned off.
    /// </summary>
    internal async Task StartLimitWatchAsync()
    {
        // Another start, a stop or another document while the old watch ends: that one counts.
        var stopping = StopLimitWatchAsync();
        var run = _limitRun;
        await stopping;
        var document = _document;
        var client = Primary;
        if (run != _limitRun || document == null || client == null || _released || !Shown(PluginFeature.Watch)) return;
        _limitDocument = document;
        _limitClient = client;
        _limitDirty = false;
        await LoadLimitsAsync();
        if (run != _limitRun || _released) return;
        _limitFollow?.Stop();
        _limitFollow = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _limitFollow.Tick += async (_, _) => await FollowLimitsAsync();
        _limitFollow.Start();
    }

    /// <summary>Ends the watch and closes the list.</summary>
    internal async Task StopLimitWatchAsync()
    {
        _limitRun++;
        _limitVersion = _limitPending = 0;
        _limitFollow?.Stop();
        _limitFollow = null;
        _limitClient = null;
        _limitDocument = null;
        _limitBindings = null;
        _limitDefinitions = null;
        var watch = _limitWatch;
        _limitWatch = null;
        foreach (var item in _limitItems) item.Detach();
        _limitItems.Clear();
        _limitListed.Clear();
        _limitAll = new();
        _limitClientOf = new();
        _limitIndex = null;
        _limitTold.Clear();
        UpdateLiveTabs();
        UpdateLimitSummary();
        if (watch != null) await watch.DisposeAsync();
    }

    /// <summary>
    /// Reads the limits and watches their values. A limit that stays keeps what it heard; one
    /// that changed comes new. The subscription before goes on until the new one exists; when
    /// that fails, the limits before stay with it. False when it failed or the watch ended meanwhile.
    /// </summary>
    private async Task<bool> LoadLimitsAsync()
    {
        var document = _limitDocument;
        var client = _limitClient;
        if (document == null || client == null) return false;
        var run = _limitRun;
        await _limitGate.WaitAsync();
        string? definitions = null;
        BindingSet? bindings = null;
        try
        {
            if (run != _limitRun) return false;
            definitions = LimitWatch.Definitions(document);
            bindings = BindingSet.Of(document);
            // Every server's limits, each named by its server where there are several.
            var limits = new List<(Limit Limit, UaClient Client)>();
            foreach (var connection in _connections.ToList())
            {
                foreach (var l in await LimitWatch.LimitsAsync(document, connection.Client))
                    limits.Add((_connections.Count > 1 ? l with { Server = connection.Name } : l, connection.Client));
                if (run != _limitRun) return false;
            }
            var before = _limitAll;
            var kept = new HashSet<LimitRow>();
            var previousClients = _limitClientOf;
            // A limit of the same value on the same server stays, out or not, even when the servers'
            // names appear or go with a second server.
            var rows = limits.Select(l =>
            {
                // The same limit at the same path first; a row whose element was renamed or moved only when none
                // (review 2026-12-01, R2: two bindings of one element and node keep their own histories).
                bool Of(LimitRow b) => !kept.Contains(b) && previousClients.TryGetValue(b, out var was) && ReferenceEquals(was, l.Client);
                var old = before.FirstOrDefault(b => Of(b) && Same(b.Limit, l.Limit) && b.Limit.Element == l.Limit.Element)
                          ?? before.FirstOrDefault(b => Of(b) && Same(b.Limit, l.Limit) && !limits.Any(o => o.Limit.Element == b.Limit.Element && Same(o.Limit, b.Limit)));
                if (old == null) return new LimitRow(l.Limit);
                kept.Add(old);
                old.Follow(l.Limit);
                old.Server = l.Limit.Server;
                return old;
            }).ToList();
            var rowClients = new Dictionary<LimitRow, UaClient>();
            for (var i = 0; i < rows.Count; i++) rowClients[rows[i]] = limits[i].Client;
            var version = ++_limitVersions;
            // The rows first: the new subscription's first values arrive while it is set up. The
            // list keeps those of the limits before until it exists.
            _limitPending = version;
            _limitAll = rows;
            _limitClientOf = rowClients;
            _limitIndex = null;
            IAsyncDisposable? watch = null;
            var parts = new List<IAsyncDisposable>();
            try
            {
                if (rows.Count > 0 && BeforeLimitSubscribe is { } hook) await hook();
                foreach (var group in rows.GroupBy(r => rowClients[r]).ToList())
                {
                    var server = group.Key;
                    var addresses = group.Select(r => r.Limit.Address).Distinct().ToList();
                    parts.Add(await server.WatchAsync(addresses, r => QueueLimitValue(version, server, r)));
                }
                watch = parts.Count == 0 ? null : new Subscriptions(parts);
            }
            catch
            {
                await new Subscriptions(parts).DisposeAsync();
                if (run == _limitRun)
                {
                    _limitClientOf = previousClients;
                    ShowLimits(before);
                }
                throw;
            }
            // Ended, disconnected or begun again while the server answered: no one would end this one.
            if (_released || run != _limitRun)
            {
                if (watch != null) await watch.DisposeAsync();
                return false;
            }
            var previous = _limitWatch;
            _limitWatch = watch;
            _limitVersion = version;
            _limitPending = 0;
            _limitBindings = bindings;
            _limitDefinitions = definitions;
            ShowLimits(rows);
            _limitPaths = LimitPaths();
            if (previous != null) await previous.DisposeAsync();
            return true;
        }
        catch (Exception) when (_released || run != _limitRun) { return false; }
        catch (Exception ex)
        {
            _limitPending = 0;
            // Not tried again every two seconds; the next change of limits or bindings tries again.
            _limitBindings = bindings;
            _limitDefinitions = definitions;
            _limitPaths = LimitPaths();
            PluginLog.Error("Watching the limits failed", ex);
            SetStatus(L.T("Watching the limits failed: {0}", Why(ex)));
            return false;
        }
        finally
        {
            _limitGate.Release();
        }
    }

    // The element's path aside: renamed or moved, it is the same limit (cleanup 2026-12-01).
    private static bool Same(Limit a, Limit b) =>
        a.Owner.Node == b.Owner.Node && a.Address == b.Address && a.Kind == b.Kind && a.Rule == b.Rule && a.Message == b.Message;

    /// <summary>The limits watched now; the list keeps the rows of those that stay.</summary>
    private void ShowLimits(List<LimitRow> rows)
    {
        _limitAll = rows;
        _limitIndex = null;
        var keep = rows.ToHashSet();
        foreach (var item in _limitItems.Where(i => !keep.Contains(i.Row)).ToList())
        {
            item.Detach();
            _limitItems.Remove(item);
            _limitListed.Remove(item.Row);
        }
        foreach (var gone in _limitTold.Keys.Where(r => !keep.Contains(r)).ToList()) _limitTold.Remove(gone);
        UpdateLiveTabs();
        UpdateLimitSummary();
    }

    /// <summary>A value the watch received: a limit it went out of comes first and is named in the status line.</summary>
    // The values the watch receives, gathered and taken in one call on the UI thread, in order (industry round P3).
    private readonly List<(int Version, UaClient Server, UaReadResult Read)> _limitQueue = new();
    private int _limitFlushQueued;

    /// <summary>The limits of each variable, built when first asked after the limits or their servers changed.</summary>
    private Dictionary<OpcUaAml.Addressing.UaNodeAddress, List<LimitRow>>? _limitIndex;
    private object? _limitIndexOf;

    private void QueueLimitValue(int version, UaClient server, UaReadResult read)
    {
        lock (_limitQueue) _limitQueue.Add((version, server, read));
        if (Interlocked.Exchange(ref _limitFlushQueued, 1) == 0) Dispatcher.BeginInvoke(FlushLimitValues);
    }

    private void FlushLimitValues()
    {
        Interlocked.Exchange(ref _limitFlushQueued, 0);
        List<(int Version, UaClient Server, UaReadResult Read)> batch;
        lock (_limitQueue)
        {
            batch = _limitQueue.ToList();
            _limitQueue.Clear();
        }
        foreach (var (version, server, read) in batch) TakeLimitValue(version, server, read);
    }

    private List<LimitRow> LimitRowsOf(UaClient server, OpcUaAml.Addressing.UaNodeAddress address)
    {
        // The rows and their servers change together (LoadLimitsAsync, StopLimitWatchAsync): the map of servers tells.
        if (_limitIndex == null || !ReferenceEquals(_limitIndexOf, _limitClientOf))
        {
            _limitIndex = _limitAll.GroupBy(r => r.Limit.Address).ToDictionary(g => g.Key, g => g.ToList());
            _limitIndexOf = _limitClientOf;
        }
        return _limitIndex.TryGetValue(address, out var rows)
            ? rows.Where(r => _limitClientOf.TryGetValue(r, out var c) && ReferenceEquals(c, server)).ToList()
            : [];
    }

    internal void TakeLimitValue(int version, UaClient server, UaReadResult read)
    {
        if (version == 0 || (version != _limitVersion && version != _limitPending)) return;
        var now = DateTime.Now;
        var changed = false;
        foreach (var row in LimitRowsOf(server, read.Address))
        {
            var wasValid = row.NoValidValue == null && row.StaleSince == null;
            var change = row.Take(read, now);
            // A value without a valid value is listed too, though it tells nothing of its limit (review 2026-12-04, I4).
            if (row.NoValidValue != null) ListLimit(row);
            if (wasValid != (row.NoValidValue == null)) changed = true;
            if (change == LimitChange.None) continue;
            changed = true;
            if (change == LimitChange.Back)
            {
                PluginLog.Info($"Limit back: {row.Limit.Element} = {row.Value}, {row.Limit.Rule}.");
                continue;
            }
            if (_limitListed.Add(row)) _limitItems.Insert(0, new LimitListItem(row));
            else if (_limitItems.IndexOf(_limitItems.First(i => i.Row == row)) is var at and > 0)
            {
                _movingLimitRow = true;
                try { _limitItems.Move(at, 0); }
                finally { _movingLimitRow = false; }
            }
            if (_limitTold.TryGetValue(row, out var told) && now - told < TellAgainAfter) continue;
            _limitTold[row] = now;
            PluginLog.Warn($"Limit out: {row.Limit.Element} = {row.Value}, {row.Limit.Rule}.");
            SetStatus(L.T("Limit out: {0} = {1}, {2}.", row.Limit.Element, row.Value, RuleText(row.Limit)));
        }
        if (!changed) return;
        UpdateLiveTabs();
        UpdateLimitSummary();
    }

    /// <summary>A row that has no valid value or is stale, listed at the end where it is not yet.</summary>
    private void ListLimit(LimitRow row)
    {
        if (_limitListed.Add(row)) _limitItems.Add(new LimitListItem(row));
    }

    /// <summary>Limits or bindings changed while watching (in the plugin or in the editor): the watch follows.</summary>
    internal async Task FollowLimitsAsync()
    {
        // Not while a connection is being restored: the change is followed once every server is back.
        if (_limitFollowing || _limitDocument is not { } document || _limitClient == null || AnyReconnecting) return;
        // Unchanged, or only values written: nothing to compare.
        // Now and then the whole document all the same: a change the XML events do not tell (review 2026-12-03, M6).
        if (!_limitDirty && _limitBindings != null && DateTime.UtcNow - _limitLookedAt < FullLook) return;
        _limitDirty = false;
        _limitLookedAt = DateTime.UtcNow;
        try
        {
            LimitLooks++;
            if (_limitBindings != null && _limitDefinitions != null
                && BindingSet.Of(document).SameAs(_limitBindings) && LimitWatch.Definitions(document) == _limitDefinitions
                && LimitPaths() == _limitPaths) return;
        }
        // Runs from a timer: what fails here must not reach the editor.
        catch (Exception ex)
        {
            PluginLog.Warn($"Looking for changed limits failed: {ex.Message}");
            return;
        }
        _limitFollowing = true;
        try { await LoadLimitsAsync(); }
        finally { _limitFollowing = false; }
    }

    private void UpdateLimitSummary()
    {
        var outNow = _limitAll.Count(r => r.Out);
        // What is not judged now is said: a limit without a valid value or stale may be out (review 2026-12-04, I4).
        var stale = _limitAll.Count(r => r.StaleSince != null);
        var invalid = _limitAll.Count(r => r.StaleSince == null && r.NoValidValue != null);
        LimitsSummary.Text = stale + invalid > 0
            ? L.T("{0} limit(s) watched, {1} out now, {2} without a valid value, {3} stale.", _limitAll.Count, outNow, invalid, stale)
            : _limitItems.Count == 0
            ? L.T("{0} limit(s) watched, none out so far.", _limitAll.Count)
            : L.T("{0} limit(s) watched, {1} out now.", _limitAll.Count, outNow);
    }

    /// <summary>A row selects its element in the editor.</summary>
    private void LimitList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_movingLimitRow || LimitList.SelectedItem is not LimitListItem item) return;
        Selected?.Invoke(this, new SelectionEventArgs(item.Row.Limit.Owner));
    }

    private void SaveLimitsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_limitClient is not { } client || _limitItems.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Title = L.T("Save the limits"),
            Filter = CsvFilter(System.Globalization.CultureInfo.CurrentCulture),
            FileName = $"limits-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, LimitWatch.ToCsv(_limitItems.Select(i => i.Row), _connections.Count > 1 ? _connections.Select(c => c.Url).ToList() : [client.EndpointUrl], DateTime.Now, null, (format, args) => L.T(format, args)), new System.Text.UTF8Encoding(true));
            var text = L.T("Saved {0} limit(s) that were out to {1}.", _limitItems.Count, dialog.FileName);
            PluginLog.Info(text);
            SetStatus(text);
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Saving the limits to {dialog.FileName} failed", ex);
            SetStatus(L.T("Saving the limits failed: {0}", Why(ex)));
        }
    }
}
