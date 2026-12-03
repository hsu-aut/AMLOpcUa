// Honest values (industry round P1b): what the plugin shows of a value that is not
// current. A Bad value keeps the document's last good one, an Uncertain one is written;
// both are named, with their element and status, in the list "Not current", the status
// line and the log. While a server's connection is lost, its values (watched, checked,
// watched for limits, kept live) turn "stale since …"; once restored, they are current again.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>A value kept live that is not current: Bad, Uncertain, or stale while its server's connection is lost.</summary>
internal sealed class NotCurrentRow(UaClient client, UaNodeAddress address, string element, string server)
{
    public UaClient Client { get; } = client;
    public UaNodeAddress Address { get; } = address;
    public string Element { get; } = element;
    public string Server { get; } = server;

    /// <summary>"bad (BadSensorFailure)", "uncertain (…)" or "stale since 10:42:13".</summary>
    public string State { get; set; } = "";

    /// <summary>Stale: its server's connection was lost; it goes when the connection is back.</summary>
    public bool Stale { get; set; }

    /// <summary>When the source gave the value, in this computer's time; empty where unknown.</summary>
    public string SourceTime { get; set; } = "";

    /// <summary>What a screen reader says of the row.</summary>
    public override string ToString() => $"{Element}: {State}";
}

public partial class OpcUaPlugin
{
    private readonly ObservableCollection<NotCurrentRow> _notCurrentRows = new();

    /// <summary>For tests: the values kept live that are not current.</summary>
    internal IReadOnlyList<NotCurrentRow> NotCurrentRows => _notCurrentRows;

    /// <summary>"stale since 10:42:13": a value shown whose server's connection was lost then.</summary>
    internal static string StaleText(DateTime since) =>
        L.T("stale since {0}", since.ToString("HH:mm:ss", CultureInfo.InvariantCulture));

    private static string QualityText(LiveQuality q) => q.Quality == UaQuality.Bad
        ? L.T("bad ({0})", q.Status)
        : L.T("uncertain ({0})", q.Status);

    /// <summary>A value kept live turned Bad or Uncertain, or Good again: the list, the status line and the log follow.</summary>
    private void TakeLiveQuality(UaClient client, LiveQuality q)
    {
        var server = NameOfServer(client);
        foreach (var element in q.Elements)
        {
            var row = _notCurrentRows.FirstOrDefault(r => ReferenceEquals(r.Client, client) && r.Address == q.Address && r.Element == element);
            if (q.Quality == UaQuality.Good)
            {
                if (row != null) _notCurrentRows.Remove(row);
                continue;
            }
            if (row == null) _notCurrentRows.Add(row = new NotCurrentRow(client, q.Address, element, server));
            row.State = QualityText(q);
            row.Stale = false;
            row.SourceTime = q.SourceTimestamp?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "";
        }
        NotCurrentList.Items.Refresh();
        var names = string.Join(", ", q.Elements);
        if (q.Quality == UaQuality.Good)
        {
            PluginLog.Info($"Live: {names} current again ({server}).");
        }
        else
        {
            PluginLog.Warn($"Live: {names} {(q.Quality == UaQuality.Bad ? "has no valid value, the document keeps the last one" : "is uncertain, written")} ({q.Status}, {server}).");
            SetStatus(q.Quality == UaQuality.Bad
                ? L.T("Live: {0} has no valid value ({1}); the document keeps the last one.", names, q.Status)
                : L.T("Live: {0} is uncertain ({1}); the value was written and is marked.", names, q.Status));
        }
        UpdateLiveTabs();
    }

    /// <summary>
    /// A server's connection was lost: every value of it shown in the lists turns stale, and the
    /// elements kept live from it are named as not current.
    /// </summary>
    private void MarkStale(UaClient client, DateTime since)
    {
        foreach (var row in _watchRows.Where(r => ReferenceEquals(r.Client, client))) row.MarkStale(since);
        foreach (var (row, of) in _checkClientOf) if (ReferenceEquals(of, client)) row.MarkStale(since);
        foreach (var (row, of) in _limitClientOf) if (ReferenceEquals(of, client)) row.MarkStale(since);
        if (_live?.Lives.TryGetValue(client, out var live) == true)
        {
            var server = NameOfServer(client);
            foreach (var (element, address) in live.Followed)
            {
                var row = _notCurrentRows.FirstOrDefault(r => ReferenceEquals(r.Client, client) && r.Address == address && r.Element == element);
                if (row == null) _notCurrentRows.Add(row = new NotCurrentRow(client, address, element, server));
                row.State = StaleText(since);
                row.Stale = true;
            }
            NotCurrentList.Items.Refresh();
        }
        UpdateLiveTabs();
    }

    /// <summary>A server's connection is back: its values kept live are current again, as far as they were good.</summary>
    private void ClearStale(UaClient client)
    {
        foreach (var row in _notCurrentRows.Where(r => ReferenceEquals(r.Client, client) && r.Stale).ToList()) _notCurrentRows.Remove(row);
        UpdateLiveTabs();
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
