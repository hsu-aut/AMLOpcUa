// Honest values (industry round P1b): what the plugin shows of a value that is not
// current. A Bad value keeps the value last written into the document, an Uncertain one is written;
// both are named, with their element and status, in the list "Not current", the status
// line and the log. While a server's connection is lost, its values (watched, checked,
// watched for limits, kept live) turn "stale since …"; once restored, they are current again.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>A value kept live that is not current: Bad, Uncertain, or stale while its server's connection is lost.</summary>
internal sealed class NotCurrentRow(UaClient client, UaNodeAddress address, string element, string server) : INotifyPropertyChanged
{
    public UaClient Client { get; } = client;
    public UaNodeAddress Address { get; } = address;
    public string Element { get; } = element;
    public string Server { get; } = server;

    /// <summary>"bad (BadSensorFailure)" or "uncertain (…)"; null while the last value was Good.</summary>
    public string? Quality { get; private set; }

    /// <summary>Since when its server's connection is lost; null while it is not.</summary>
    public DateTime? StaleSince { get; private set; }

    /// <summary>"stale since 10:42:13" while the connection is lost, else the quality.</summary>
    public string State => StaleSince is { } since ? OpcUaPlugin.StaleText(since) : Quality ?? "";

    /// <summary>Stale: its server's connection was lost; that goes when the connection is back.</summary>
    public bool Stale => StaleSince != null;

    /// <summary>When the source gave the value, in this computer's time; empty where unknown.</summary>
    public string SourceTime { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>A value came, Bad or Uncertain: the connection is up.</summary>
    public void Take(string quality, DateTime? source)
    {
        Quality = quality;
        StaleSince = null;
        SourceTime = source?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void MarkStale(DateTime since)
    {
        if (StaleSince != null) return;
        StaleSince = since;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void ClearStale()
    {
        if (StaleSince == null) return;
        StaleSince = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    /// <summary>What a screen reader says of the row.</summary>
    public override string ToString() => $"{Element}: {State}";
}

/// <summary>The text of a value in the check's list (<see cref="OpcUaPlugin.CheckValueText"/>), following the row's changes.</summary>
internal sealed class CheckValueConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Length > 0 && values[0] is BindingCheckRow row ? OpcUaPlugin.CheckValueText(row) : "";

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// A list whose many changes at once are one Reset, not one event each; a few still go one by
/// one, so the list keeps its place (review 2026-12-04, C1).
/// </summary>
internal sealed class RowCollection<T> : ObservableCollection<T>
{
    private const int OneByOne = 32;

    /// <summary>For tests: how many changes the list told.</summary>
    public int Changes { get; private set; }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        Changes++;
        base.OnCollectionChanged(e);
    }

    public void Apply(IReadOnlySet<T> remove, IReadOnlyList<T> add)
    {
        if (remove.Count == 0 && add.Count == 0) return;
        if (remove.Count + add.Count <= OneByOne)
        {
            foreach (var r in remove) Remove(r);
            foreach (var a in add) Add(a);
            return;
        }
        CheckReentrancy();
        var keep = Items.Where(i => !remove.Contains(i)).ToList();
        Items.Clear();
        foreach (var k in keep) Items.Add(k);
        foreach (var a in add) Items.Add(a);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

public partial class OpcUaPlugin
{
    private readonly RowCollection<NotCurrentRow> _notCurrentRows = new();

    /// <summary>The rows by server, variable and element: thousands are found without a search of the list.</summary>
    private readonly Dictionary<(UaClient Client, UaNodeAddress Address, string Element), NotCurrentRow> _notCurrentIndex = new();

    /// <summary>The servers whose connection is lost now: their values turn stale once, when it is lost.</summary>
    private readonly HashSet<UaClient> _lostClients = new(ReferenceEqualityComparer.Instance);

    /// <summary>For tests: how many servers count as lost now.</summary>
    internal int LostClients => _lostClients.Count;

    /// <summary>For tests: the values kept live that are not current.</summary>
    internal IReadOnlyList<NotCurrentRow> NotCurrentRows => _notCurrentRows;

    /// <summary>For tests: how often changes of quality were taken on the UI thread.</summary>
    internal int LiveQualityCalls { get; private set; }

    /// <summary>For tests: how often the values of a server were made stale.</summary>
    internal int StaleMarks { get; private set; }

    /// <summary>"stale since 10:42:13": a value shown whose server's connection was lost then.</summary>
    internal static string StaleText(DateTime since) =>
        L.T("stale since {0}", since.ToString("HH:mm:ss", CultureInfo.InvariantCulture));

    /// <summary>
    /// Why the server refused to watch or read a node, in words; null for a status that says nothing
    /// of that kind (industry round P2b: every refusal was "not on this server").
    /// </summary>
    internal static string? RefusalText(string status) => status switch
    {
        "BadTooManyMonitoredItems" => L.T("the server allows no more monitored items"),
        "BadNodeIdUnknown" or "BadNodeIdInvalid" => L.T("not on this server"),
        "BadUserAccessDenied" or "BadNotReadable" => L.T("no right to read"),
        "BadSecurityModeInsufficient" => L.T("only over a secured connection"),
        "BadAttributeIdInvalid" => L.T("not a variable"),
        _ => null,
    };

    /// <summary>A node the server refused, said with why: "not watched: the server allows no more monitored items (BadTooManyMonitoredItems)".</summary>
    internal static string? RefusedText(string status) =>
        RefusalText(status) is { } words ? L.T("not watched: {0} ({1})", words, status) : null;

    /// <summary>
    /// The status of a watched value as Not current says it (editor campaign 06): the quality in words, with the
    /// status code of the specification beside it where it says more ("good", "good (GoodLocalOverride)",
    /// "uncertain (UncertainLastUsableValue)", "bad (BadSensorFailure)"); a node the server refused, with why.
    /// </summary>
    internal static string QualityStatusText(UaReadResult r) =>
        r.Good ? (r.Status is "Good" or "" ? L.T("good") : L.T("good ({0})", r.Status))
        : RefusedText(r.Status) ?? (r.Quality == UaQuality.Uncertain ? L.T("uncertain ({0})", r.Status) : L.T("bad ({0})", r.Status));

    private static string QualityText(LiveQuality q) => q.Quality == UaQuality.Bad
        ? L.T("bad ({0})", q.Status)
        : L.T("uncertain ({0})", q.Status);

    /// <summary>
    /// The value of a row of the check, with its quality in words where it is not Good: the colour alone
    /// tells nothing to whom cannot see it (review 2026-12-04).
    /// </summary>
    internal static string CheckValueText(BindingCheckRow row) =>
        row.StaleSince is { } since ? L.T("{0} ({1})", row.Value, StaleText(since))
        : row.Quality == UaQuality.Bad && RefusedText(row.Status) is { } refused ? refused
        : row.Quality == UaQuality.Bad && row.Status.Length > 0 ? L.T("bad ({0})", row.Status)
        : row.Quality == UaQuality.Uncertain ? L.T("{0} (uncertain)", row.Value)
        : row.Value;

    /// <summary>The list empty: live values stopped.</summary>
    private void ClearNotCurrent()
    {
        _notCurrentRows.Clear();
        _notCurrentIndex.Clear();
    }

    /// <summary>
    /// The live values follow other bindings: the rows of elements no longer kept live from that variable
    /// (bound anew, unbound, deleted) go (review 2026-12-04, I2).
    /// </summary>
    private void PruneNotCurrent()
    {
        if (_live is not { } live) return;
        var followed = live.Lives.ToDictionary(l => l.Key, l => l.Value.Followed.ToHashSet(), ReferenceEqualityComparer.Instance);
        ChangeNotCurrent(_notCurrentRows.Where(r => !followed.TryGetValue(r.Client, out var f) || !f.Contains((r.Element, r.Address))).ToHashSet(), []);
        UpdateLiveTabs();
    }

    private void ChangeNotCurrent(HashSet<NotCurrentRow> remove, List<NotCurrentRow> add)
    {
        foreach (var r in remove) _notCurrentIndex.Remove((r.Client, r.Address, r.Element));
        foreach (var a in add) _notCurrentIndex[(a.Client, a.Address, a.Element)] = a;
        _notCurrentRows.Apply(remove, add);
    }

    /// <summary>
    /// Values kept live turned Bad or Uncertain, or Good again, as many as came together: the list,
    /// the status line and the log follow, the log and the status line once for all of them.
    /// </summary>
    private void TakeLiveQualities(UaClient client, IReadOnlyList<LiveQuality> batch)
    {
        LiveQualityCalls++;
        var server = NameOfServer(client);
        var remove = new HashSet<NotCurrentRow>();
        var add = new List<NotCurrentRow>();
        var added = new Dictionary<(UaClient, UaNodeAddress, string), NotCurrentRow>();
        var bad = new List<(string Element, string Status)>();
        var uncertain = new List<(string Element, string Status)>();
        var again = new List<string>();
        foreach (var q in batch)
            foreach (var element in q.Elements)
            {
                var key = (client, q.Address, element);
                var row = added.TryGetValue(key, out var fresh) ? fresh
                    : _notCurrentIndex.TryGetValue(key, out var shown) && !remove.Contains(shown) ? shown : null;
                if (q.Quality == UaQuality.Good)
                {
                    if (row == null) continue;
                    if (row.Quality != null) again.Add(element);
                    if (added.Remove(key)) add.Remove(row);
                    else remove.Add(row);
                    continue;
                }
                if (row == null)
                {
                    row = new NotCurrentRow(client, q.Address, element, server);
                    added[key] = row;
                    add.Add(row);
                }
                var text = QualityText(q);
                if (row.Quality == text && !row.Stale) continue;
                row.Take(text, q.SourceTimestamp);
                (q.Quality == UaQuality.Bad ? bad : uncertain).Add((element, q.Status));
            }
        ChangeNotCurrent(remove, add);
        if (bad.Count + uncertain.Count + again.Count > 0) TellQualities(server, bad, uncertain, again);
        UpdateLiveTabs();
    }

    /// <summary>One line in the log and one in the status line for the changes of quality that came together.</summary>
    private void TellQualities(string server, List<(string Element, string Status)> bad, List<(string Element, string Status)> uncertain,
        List<string> again)
    {
        static string Few(IEnumerable<string> names)
        {
            var all = names.ToList();
            return all.Count <= 5 ? string.Join(", ", all) : string.Join(", ", all.Take(5)) + $" and {all.Count - 5} more";
        }
        static string Statuses(List<(string Element, string Status)> rows) => string.Join(", ", rows.Select(r => r.Status).Distinct());
        var parts = new List<string>();
        if (bad.Count > 0)
            parts.Add($"{Few(bad.Select(b => b.Element))} {(bad.Count == 1 ? "has" : "have")} no valid value, the document keeps the last one ({Statuses(bad)})");
        if (uncertain.Count > 0)
            parts.Add($"{Few(uncertain.Select(u => u.Element))} {(uncertain.Count == 1 ? "is" : "are")} uncertain, written ({Statuses(uncertain)})");
        if (again.Count > 0) parts.Add($"{Few(again)} current again");
        var line = $"Live: {string.Join("; ", parts)} ({server}).";
        if (bad.Count + uncertain.Count == 0)
        {
            PluginLog.Info(line);
            return;
        }
        PluginLog.Warn(line);
        SetStatus(bad.Count == 1 && uncertain.Count == 0
            ? L.T("Live: {0} has no valid value ({1}); the document keeps the last one.", bad[0].Element, bad[0].Status)
            : bad.Count == 0 && uncertain.Count == 1
                ? L.T("Live: {0} is uncertain ({1}); the value was written and is marked.", uncertain[0].Element, uncertain[0].Status)
                : L.T("Live: {0} value(s) without a valid value, {1} uncertain; see Not current.", bad.Count, uncertain.Count));
    }

    /// <summary>
    /// A server's connection was lost: every value of it shown in the lists turns stale, and the
    /// elements kept live from it are named as not current. Once per loss, not at every attempt to restore it.
    /// </summary>
    private void MarkStale(UaClient client, DateTime since)
    {
        if (!_lostClients.Add(client)) return;
        StaleMarks++;
        foreach (var row in _watchRows.Where(r => ReferenceEquals(r.Client, client))) row.MarkStale(since);
        foreach (var (row, of) in _checkClientOf) if (ReferenceEquals(of, client)) row.MarkStale(since);
        var limits = false;
        // Listed together, one change of the list for many (whole-branch review, M5), as Not current does.
        var listed = new List<LimitListItem>();
        foreach (var (row, of) in _limitClientOf)
            if (ReferenceEquals(of, client))
            {
                row.MarkStale(since);
                if (_limitListed.Add(row)) listed.Add(new LimitListItem(row));
                limits = true;
            }
        _limitItems.Apply(new HashSet<LimitListItem>(), listed);
        if (limits) UpdateLimitSummary();
        if (_live?.Lives.TryGetValue(client, out var live) == true)
        {
            var server = NameOfServer(client);
            var add = new List<NotCurrentRow>();
            foreach (var (element, address) in live.Followed)
            {
                if (!_notCurrentIndex.TryGetValue((client, address, element), out var row))
                {
                    row = new NotCurrentRow(client, address, element, server);
                    _notCurrentIndex[(client, address, element)] = row;
                    add.Add(row);
                }
                row.MarkStale(since);
            }
            _notCurrentRows.Apply(new HashSet<NotCurrentRow>(), add);
        }
        UpdateLiveTabs();
    }

    /// <summary>
    /// A server's connection is back: its values kept live are current again, as far as they were good; a Bad or
    /// Uncertain one shows its quality again (review 2026-12-04, I3), until its value says otherwise.
    /// </summary>
    private void ClearStale(UaClient client)
    {
        _lostClients.Remove(client);
        TellRefusedAgain(client);
        var stale = _notCurrentRows.Where(r => ReferenceEquals(r.Client, client) && r.Stale).ToList();
        foreach (var row in stale) row.ClearStale();
        ChangeNotCurrent(stale.Where(r => r.Quality == null).ToHashSet(), []);
        UpdateLiveTabs();
    }

    /// <summary>
    /// The connection is back: a value the server refuses gets none, so its row would stay stale; it
    /// says again what it said before the outage, the server's refusal (review 2026-12-04).
    /// </summary>
    private void TellRefusedAgain(UaClient client)
    {
        var refused = client.RefusedNodes();
        if (refused.Count == 0) return;
        UaReadResult Refusal(UaNodeAddress address) => new(address, null, null, false, refused[address]);
        foreach (var row in _watchRows.Where(r => ReferenceEquals(r.Client, client) && r.Stale && refused.ContainsKey(r.Address)))
            row.Update(Refusal(row.Address));
        var now = DateTime.Now;
        foreach (var (row, of) in _checkClientOf)
            if (ReferenceEquals(of, client) && row.Stale && row.Address is { } address && refused.ContainsKey(address))
                row.Take(Refusal(address), now);
        var limits = false;
        foreach (var (row, of) in _limitClientOf)
            if (ReferenceEquals(of, client) && row.StaleSince != null && refused.ContainsKey(row.Limit.Address))
            {
                row.Take(Refusal(row.Limit.Address), now);
                limits = true;
            }
        if (limits) UpdateLimitSummary();
    }

    /// <summary>
    /// What the history says when the server's clock and this computer's differ by more than a
    /// minute; null when they do not. The history counts with the server's clock.
    /// </summary>
    internal static string? ClockNote(TimeSpan serverAhead)
    {
        if (!UaClient.ClocksDiffer(serverAhead)) return null;
        var d = serverAhead.Duration();
        var amount = d.TotalHours >= 1
            ? L.T("{0} h {1} min", (int)d.TotalHours, d.Minutes)
            : L.T("{0} min {1} s", (int)d.TotalMinutes, d.Seconds);
        return serverAhead > TimeSpan.Zero
            ? L.T("The server's clock is {0} ahead of this computer's; the times are the server's.", amount)
            : L.T("The server's clock is {0} behind this computer's; the times are the server's.", amount);
    }
}
