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

    /// <summary>Raised for every value the check received, so a stale subscription is told from the current one.</summary>
    private int _checkVersion;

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
        var client = _client;
        if (document == null || client == null) return;
        var under = ElementSelectedInEditor(document);
        await StopBindingCheckAsync();
        _checkDocument = document;
        _checkClient = client;
        _checkUnder = under;
        if (!await LoadCheckAsync(restart: true)) return;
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
        _checkVersion++;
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
        UpdateLiveTabs();
        UpdateCheckSummary();
        if (watch != null) await watch.DisposeAsync();
    }

    /// <summary>
    /// Reads the bindings and watches their values. A row whose element and variable
    /// stay keeps what it heard, counted from zero on <paramref name="restart"/>; a
    /// binding that changed comes new, without a tick. False when the check ended meanwhile.
    /// </summary>
    private async Task<bool> LoadCheckAsync(bool restart)
    {
        var document = _checkDocument;
        var client = _checkClient;
        if (document == null || client == null) return false;
        await _checkGate.WaitAsync();
        try
        {
            var version = ++_checkVersion;
            if (_checkWatch != null) { await _checkWatch.DisposeAsync(); _checkWatch = null; }
            var bindings = BindingSet.Of(document);
            var found = await BindingCheck.RowsAsync(document, client, _checkUnder);
            if (version != _checkVersion || !ReferenceEquals(_checkClient, client)) return false;
            var before = _checkRows.ToList();
            var rows = found.Select(r => before.FirstOrDefault(b => Same(b, r)) ?? r).ToList();
            if (restart) foreach (var row in rows) row.Restart();
            foreach (var row in before) row.PropertyChanged -= CheckRow_PropertyChanged;
            _checkRows.Clear();
            foreach (var row in rows)
            {
                row.PropertyChanged += CheckRow_PropertyChanged;
                _checkRows.Add(row);
            }
            _checkBindings = bindings;
            UpdateLiveTabs();
            UpdateCheckSummary();
            if (rows.Count == 0) return true;
            var watch = await client.WatchAsync(rows.Select(r => r.Address).Distinct().ToList(),
                r => Dispatcher.BeginInvoke(() => TakeCheckValue(version, r)));
            // Ended, disconnected or begun again while the server answered: no one would end this one.
            if (_released || version != _checkVersion || !ReferenceEquals(_checkClient, client))
            {
                await watch.DisposeAsync();
                return false;
            }
            _checkWatch = watch;
            return true;
        }
        catch (Exception) when (_released) { return false; }
        catch (Exception ex)
        {
            PluginLog.Error("Checking the bindings failed", ex);
            SetStatus(L.T("Checking the bindings failed: {0}", ex.Message));
            return false;
        }
        finally
        {
            _checkGate.Release();
        }
    }

    private static bool Same(BindingCheckRow a, BindingCheckRow b) =>
        a.Address == b.Address && a.Element == b.Element && a.Owner?.Node == b.Owner?.Node;

    /// <summary>A value the check received: a change lights its row and, unless it changes all the time, puts it first.</summary>
    internal void TakeCheckValue(int version, UaReadResult read)
    {
        if (version != _checkVersion) return;
        var now = DateTime.Now;
        foreach (var row in _checkRows.Where(r => r.Address == read.Address).ToList())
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
        if (_checkFollowing || _checkDocument is not { } document || _checkBindings is not { } bindings || BindingSet.Of(document).SameAs(bindings)) return;
        _checkFollowing = true;
        try { await LoadCheckAsync(restart: false); }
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
            Filter = L.T("CSV, semicolons (*.csv)|*.csv"),
            FileName = $"binding-check-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, BindingCheck.ToCsv(_checkRows, client.EndpointUrl, DateTime.Now), new System.Text.UTF8Encoding(true));
            var text = L.T("Saved the check of {0} binding(s) to {1}.", _checkRows.Count, dialog.FileName);
            PluginLog.Info(text);
            SetStatus(text);
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Saving the binding check to {dialog.FileName} failed", ex);
            SetStatus(L.T("Saving the binding check failed: {0}", ex.Message));
        }
    }
}
