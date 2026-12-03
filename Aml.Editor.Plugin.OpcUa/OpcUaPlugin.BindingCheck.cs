// Check bindings (More ▾): every value bound to this server, below the element
// selected in the editor or all, in the list Bindings beside Watched and
// Events. A row lights up for a moment when its value changes and moves to the
// top, so a signal triggered at the plant shows which element reacts. Only the
// person ticks a row. A binding changed meanwhile is followed; nothing is
// written into the document.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Aml.Editor.Plugin.Contracts;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>A row that changed more often since the check began stays where it is, so values that change all the time do not push away the one just triggered.</summary>
    internal const int MovesUpTo = 3;

    /// <summary>How long a row stays lit after a change.</summary>
    private static readonly TimeSpan LitFor = TimeSpan.FromSeconds(1.5);

    private readonly ObservableCollection<BindingCheckRow> _checkRows = new();
    private readonly Dictionary<BindingCheckRow, DateTime> _litSince = new();
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private IAsyncDisposable? _checkWatch;
    private UaClient? _checkClient;
    private CAEXDocument? _checkDocument;
    private InternalElementType? _checkUnder;
    private BindingSet? _checkBindings;
    private DispatcherTimer? _checkTimer, _checkFollow;
    private bool _checkFollowing, _movingCheckRow;

    /// <summary>The browse paths read during this check, by server, so following a binding reads only those new.</summary>
    private Dictionary<UaClient, Dictionary<OpcUaAml.Addressing.UaNodeAddress, string>> _checkPaths = new();

    /// <summary>The server of each row.</summary>
    private Dictionary<BindingCheckRow, UaClient> _checkClientOf = new();

    /// <summary>
    /// The subscription whose values count, and the one being set up while the bindings are read
    /// anew (0 for none): the old one goes on until the new one exists, so no change is missed.
    /// </summary>
    private int _checkVersion, _checkPending, _checkVersions;

    /// <summary>Raised when a check ends, so what was under way for it stops.</summary>
    private int _checkRun;

    /// <summary>For tests: runs before the bindings are read.</summary>
    internal Func<Task>? BeforeCheckRowsRead { get; set; }

    /// <summary>For tests: whether a check runs.</summary>
    internal bool Checking => _checkClient != null;

    /// <summary>The rows of the check as the list shows them, first the one that changed last.</summary>
    internal IReadOnlyList<BindingCheckRow> CheckRows => _checkRows;

    private void InitBindingCheck()
    {
        CheckList.ItemsSource = _checkRows;
        CollectionViewSource.GetDefaultView(_checkRows).Filter = o => UncheckedOnlyBox.IsChecked != true || o is BindingCheckRow { Checked: false };
    }

    private async void CheckBindingsButton_Click(object sender, RoutedEventArgs e) => await StartBindingCheckAsync();

    private async void RestartCheckButton_Click(object sender, RoutedEventArgs e) => await RestartBindingCheckAsync();

    private async void StopCheckButton_Click(object sender, RoutedEventArgs e) => await StopBindingCheckAsync();

    private void UncheckedOnlyBox_Changed(object sender, RoutedEventArgs e) => CollectionViewSource.GetDefaultView(_checkRows).Refresh();

    /// <summary>Check bindings: the bound values below the element selected in the editor (all without one) in the list Bindings.</summary>
    internal async Task StartBindingCheckAsync()
    {
        var document = _document;
        var client = Primary;
        if (document == null || client == null) return;
        var under = ElementSelectedInEditor(document);
        await StopBindingCheckAsync();
        _checkDocument = document;
        _checkClient = client;
        _checkUnder = under;
        if (!await LoadCheckAsync(restart: true))
        {
            // Failed: a list that watches nothing would look live. The status line says why.
            if (_checkClient != null) await StopBindingCheckAsync();
            return;
        }
        if (_checkRows.Count == 0)
        {
            await StopBindingCheckAsync();
            SetStatus(under == null ? L.T("No value of the document is bound to this server.") : L.T("No value below '{0}' is bound to this server.", under.Name));
            return;
        }
        LiveTabs.SelectedItem = BindingsTab;
        var scope = under == null ? L.T("all bound values") : L.T("below '{0}'", ElementPath(under));
        SetStatus(L.T("Checking {0} binding(s), {1}: trigger a signal at the plant and see which element reacts.", _checkRows.Count, scope));
        _checkFollow = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _checkFollow.Tick += async (_, _) => await FollowCheckBindingsAsync();
        _checkSeen = -1;
        _checkFollow.Start();
    }

    /// <summary>Start again: every change counted from zero, the bindings read anew, the ticks kept.</summary>
    internal async Task RestartBindingCheckAsync()
    {
        if (_checkClient == null) return;
        if (await LoadCheckAsync(restart: true)) SetStatus(L.T("Checking again: {0} binding(s), no change counted yet.", _checkRows.Count));
    }

    /// <summary>Ends the check and closes the list.</summary>
    internal async Task StopBindingCheckAsync()
    {
        _checkRun++;
        _checkVersion = _checkPending = 0;
        _checkPaths = new();
        _checkClientOf = new();
        _checkFollow?.Stop();
        _checkFollow = null;
        _checkTimer?.Stop();
        _litSince.Clear();
        _checkClient = null;
        _checkDocument = null;
        _checkUnder = null;
        _checkBindings = null;
        var watch = _checkWatch;
        _checkWatch = null;
        foreach (var row in _checkRows) row.PropertyChanged -= CheckRow_PropertyChanged;
        _checkRows.Clear();
        _checkIndex = null;
        UpdateLiveTabs();
        UpdateCheckSummary();
        if (watch != null) await watch.DisposeAsync();
    }

    /// <summary>
    /// Reads the bindings and watches their values. A row whose element and variable
    /// stay keeps what it heard, counted from zero on <paramref name="restart"/>; a
    /// binding that changed comes new, without a tick. The values of the subscription
    /// before go on until the new one exists; when that fails, the list before stays
    /// with it. False when it failed or the check ended meanwhile.
    /// </summary>
    private async Task<bool> LoadCheckAsync(bool restart)
    {
        var document = _checkDocument;
        var client = _checkClient;
        if (document == null || client == null) return false;
        var run = _checkRun;
        await _checkGate.WaitAsync();
        BindingSet? bindings = null;
        try
        {
            if (run != _checkRun) return false;
            bindings = BindingSet.Of(document);
            if (BeforeCheckRowsRead is { } hook) await hook();
            // Every server's bindings, each row named by its server where there are several.
            var found = new List<BindingCheckRow>();
            var clientOf = new Dictionary<BindingCheckRow, UaClient>();
            foreach (var connection in _connections.ToList())
            {
                if (!_checkPaths.TryGetValue(connection.Client, out var paths)) _checkPaths[connection.Client] = paths = new();
                foreach (var row in await BindingCheck.RowsAsync(document, connection.Client, _checkUnder, paths))
                {
                    if (_connections.Count > 1) row.Server = connection.Name;
                    found.Add(row);
                    clientOf[row] = connection.Client;
                }
                if (run != _checkRun) return false;
            }
            // A binding of no server connected (unresolved on every one) is listed once.
            found = found.Where(r => r.Address != null
                || found.First(o => o.Address == null && o.Element == r.Element && o.Problem == r.Problem && o.Owner?.Node == r.Owner?.Node) == r).ToList();
            // It belongs to none of them.
            foreach (var r in found.Where(r => r.Address == null)) r.Server = "";
            if (run != _checkRun) return false;
            var before = _checkRows.ToList();
            var kept = new HashSet<BindingCheckRow>();
            var previousClients = _checkClientOf;
            // A row of the same binding on the same server stays, with its tick and count, even when
            // the servers' names appear or go with a second server.
            // By variable and element: thousands of rows are matched without comparing each with each (industry round P3).
            var candidates = before.GroupBy(b => (b.Address, b.Element)).ToDictionary(g => g.Key, g => g.ToList());
            var rows = found.Select(r =>
            {
                var old = candidates.GetValueOrDefault((r.Address, r.Element), []).FirstOrDefault(b => !kept.Contains(b) && Same(b, r)
                    && (r.Address == null || (previousClients.TryGetValue(b, out var was) && ReferenceEquals(was, clientOf[r]))));
                if (old == null) return r;
                kept.Add(old);
                old.Server = r.Server;
                return old;
            }).ToList();
            var rowClients = new Dictionary<BindingCheckRow, UaClient>();
            for (var i = 0; i < rows.Count; i++) rowClients[rows[i]] = clientOf[found[i]];
            if (restart) foreach (var row in rows) row.Restart();
            var version = ++_checkVersions;
            // The rows first: the new subscription's first values arrive while it is set up.
            _checkPending = version;
            _checkClientOf = rowClients;
            // Started again: in document order, counted from zero (review 2026-12-01, R1); following: in place.
            ShowCheckRows(rows, anew: restart);
            IAsyncDisposable? watch = null;
            var parts = new List<IAsyncDisposable>();
            try
            {
                foreach (var group in rows.Where(r => r.Address != null).GroupBy(r => rowClients[r]).ToList())
                {
                    var server = group.Key;
                    var addresses = group.Select(r => r.Address!).Distinct().ToList();
                    parts.Add(await server.WatchAsync(addresses, r => QueueCheckValue(version, server, r)));
                }
                watch = parts.Count == 0 ? null : new Subscriptions(parts);
            }
            catch
            {
                await new Subscriptions(parts).DisposeAsync();
                if (run == _checkRun)
                {
                    _checkClientOf = previousClients;
                    ShowCheckRows(before);
                }
                throw;
            }
            // Ended, disconnected or begun again while the server answered: no one would end this one.
            if (_released || run != _checkRun)
            {
                if (watch != null) await watch.DisposeAsync();
                return false;
            }
            var previous = _checkWatch;
            _checkWatch = watch;
            _checkVersion = version;
            _checkPending = 0;
            _checkBindings = bindings;
            if (previous != null) await previous.DisposeAsync();
            return true;
        }
        catch (Exception) when (_released || run != _checkRun) { return false; }
        catch (Exception ex)
        {
            _checkPending = 0;
            // Not tried again every two seconds; Start again tries again.
            if (bindings != null) _checkBindings = bindings;
            PluginLog.Error("Checking the bindings failed", ex);
            SetStatus(L.T("Checking the bindings failed: {0}", Why(ex)));
            return false;
        }
        finally
        {
            _checkGate.Release();
        }
    }

    /// <summary>
    /// The rows now: those gone leave, new ones come last, those that stay keep their place, and with it the order of
    /// the signals seen, the selection and the scroll (cleanup 2026-12-01; the list was built anew before).
    /// </summary>
    private void ShowCheckRows(IReadOnlyList<BindingCheckRow> rows, bool anew = false)
    {
        _checkIndex = null;
        var keep = anew ? [] : rows.ToHashSet();
        foreach (var row in _checkRows.Where(r => !keep.Contains(r)).ToList())
        {
            row.PropertyChanged -= CheckRow_PropertyChanged;
            _checkRows.Remove(row);
        }
        var shown = _checkRows.ToHashSet();
        foreach (var row in rows.Where(r => !shown.Contains(r)))
        {
            row.PropertyChanged += CheckRow_PropertyChanged;
            _checkRows.Add(row);
        }
        UpdateLiveTabs();
        UpdateCheckSummary();
    }

    private static bool Same(BindingCheckRow a, BindingCheckRow b) =>
        a.Address == b.Address && a.Element == b.Element && a.Problem == b.Problem && a.Owner?.Node == b.Owner?.Node;

    // The values the check receives, gathered and taken in one call on the UI thread, not one call each (industry
    // round P3: 5000 bindings sent thousands of calls a second). In order, all of them: each change counts.
    private readonly List<(int Version, UaClient Server, UaReadResult Read)> _checkQueue = new();
    private int _checkFlushQueued;

    /// <summary>The rows of each variable, built when first asked after the rows or their servers changed.</summary>
    private Dictionary<OpcUaAml.Addressing.UaNodeAddress, List<BindingCheckRow>>? _checkIndex;
    private object? _checkIndexOf;

    private void QueueCheckValue(int version, UaClient server, UaReadResult read)
    {
        lock (_checkQueue) _checkQueue.Add((version, server, read));
        if (Interlocked.Exchange(ref _checkFlushQueued, 1) == 0) Dispatcher.BeginInvoke(FlushCheckValues);
    }

    private void FlushCheckValues()
    {
        Interlocked.Exchange(ref _checkFlushQueued, 0);
        List<(int Version, UaClient Server, UaReadResult Read)> batch;
        lock (_checkQueue)
        {
            batch = _checkQueue.ToList();
            _checkQueue.Clear();
        }
        foreach (var (version, server, read) in batch) TakeCheckValue(version, server, read);
    }

    private List<BindingCheckRow> CheckRowsOf(UaClient server, OpcUaAml.Addressing.UaNodeAddress address)
    {
        if (_checkIndex == null || !ReferenceEquals(_checkIndexOf, _checkClientOf))
        {
            _checkIndex = _checkRows.Where(r => r.Address != null).GroupBy(r => r.Address!).ToDictionary(g => g.Key, g => g.ToList());
            _checkIndexOf = _checkClientOf;
        }
        return _checkIndex.TryGetValue(address, out var rows)
            ? rows.Where(r => _checkClientOf.TryGetValue(r, out var c) && ReferenceEquals(c, server)).ToList()
            : [];
    }

    /// <summary>A value the check received: a change lights its row and, unless it changes all the time, puts it first.</summary>
    internal void TakeCheckValue(int version, UaClient server, UaReadResult read)
    {
        if (version == 0 || (version != _checkVersion && version != _checkPending)) return;
        var now = DateTime.Now;
        foreach (var row in CheckRowsOf(server, read.Address))
        {
            if (!row.Take(read, now)) continue;
            row.Lit = true;
            _litSince[row] = now;
            var at = _checkRows.IndexOf(row);
            if (row.Changes <= MovesUpTo && at > 0)
            {
                _movingCheckRow = true;
                try { _checkRows.Move(at, 0); }
                finally { _movingCheckRow = false; }
            }
        }
        if (_litSince.Count == 0) return;
        if (_checkTimer == null)
        {
            _checkTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _checkTimer.Tick += (_, _) => Unlight(DateTime.Now);
        }
        _checkTimer.Start();
    }

    private void Unlight(DateTime now)
    {
        foreach (var (row, since) in _litSince.ToList())
        {
            if (now - since < LitFor) continue;
            row.Lit = false;
            _litSince.Remove(row);
        }
        if (_litSince.Count == 0) _checkTimer?.Stop();
    }

    /// <summary>Bindings changed while checking (bound in the plugin or edited in the editor): the list follows.</summary>
    internal async Task FollowCheckBindingsAsync()
    {
        // A connection being restored would fail the check's new subscriptions, and a failed one is not tried again:
        // the change is followed once every server is back.
        if (_checkFollowing || _checkDocument is not { } document || _checkBindings is not { } bindings || AnyReconnecting) return;
        // Nothing but values written since the last look: no element to read (industry round P3).
        if (!BindingsMayHaveChanged(_checkSeen, ref _checkLookedAt, out var seen)) return;
        try
        {
            if (BindingSet.Of(document).SameAs(bindings)) { _checkSeen = seen; return; }
        }
        // Runs from a timer: what fails here must not reach the editor.
        catch (Exception ex)
        {
            PluginLog.Warn($"Looking for changed bindings failed: {ex.Message}");
            return;
        }
        _checkFollowing = true;
        try
        {
            await LoadCheckAsync(restart: false);
            // Failed too: the bindings it failed on are kept, and Start again tries again.
            _checkSeen = seen;
        }
        finally { _checkFollowing = false; }
    }

    private void CheckRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BindingCheckRow.Checked)) return;
        UpdateCheckSummary();
        if (UncheckedOnlyBox.IsChecked == true) CollectionViewSource.GetDefaultView(_checkRows).Refresh();
    }

    private void UpdateCheckSummary() =>
        BindingsSummary.Text = L.T("{0} of {1} checked", _checkRows.Count(r => r.Checked), _checkRows.Count);

    /// <summary>A row selects its element in the editor.</summary>
    private void CheckList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_movingCheckRow || CheckList.SelectedItem is not BindingCheckRow { Owner: { } element }) return;
        Selected?.Invoke(this, new SelectionEventArgs(element));
    }

    private void SaveCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_checkClient is not { } client || _checkRows.Count == 0) return;
        var dialog = new SaveFileDialog
        {
            Title = L.T("Save the binding check"),
            Filter = CsvFilter(System.Globalization.CultureInfo.CurrentCulture),
            FileName = $"binding-check-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, BindingCheck.ToCsv(_checkRows, _connections.Count > 1 ? _connections.Select(c => c.Url).ToList() : [client.EndpointUrl], DateTime.Now, null, (format, args) => L.T(format, args)), new System.Text.UTF8Encoding(true));
            var text = L.T("Saved the check of {0} binding(s) to {1}.", _checkRows.Count, dialog.FileName);
            PluginLog.Info(text);
            SetStatus(text);
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Saving the binding check to {dialog.FileName} failed", ex);
            SetStatus(L.T("Saving the binding check failed: {0}", Why(ex)));
        }
    }
}
