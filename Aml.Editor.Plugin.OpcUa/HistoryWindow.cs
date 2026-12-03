// History…: the values a server kept of a variable (OPC 10000-11), over the
// last ten minutes, the last hour, today or two times typed; a curve for
// numbers and booleans, a table with the newest first, and the values as CSV.

using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using Aml.Editor.Plugin.OpcUa.Localization;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public enum HistoryRange { TenMinutes, Hour, Today, Between }

/// <summary>A row of the table: the time in local time, the value as AML writes it, the status in words.</summary>
public sealed record HistoryRow(string Time, string Value, string Status);

public sealed class HistoryWindow : Window
{
    private const string TimeForm = "yyyy-MM-dd HH:mm";
    private readonly string _variable;
    private readonly Func<DateTime, DateTime, CancellationToken, Task<UaHistory>> _read;
    /// <summary>Now, UTC, by the clock the history counts with.</summary>
    private readonly Func<DateTime> _now;
    private readonly ListView _table = new();
    private readonly TextBlock _chartHint = new() { Foreground = DialogKit.Muted, Margin = new Thickness(0, 4, 0, 4), Visibility = Visibility.Collapsed };
    private List<UaHistoryValue> _drawn = [];

    internal RadioButton TenMinutesButton { get; } = new() { Content = L.T("last 10 minutes"), Margin = new Thickness(0, 0, 12, 0) };
    internal RadioButton HourButton { get; } = new() { Content = L.T("last hour"), Margin = new Thickness(0, 0, 12, 0) };
    internal RadioButton TodayButton { get; } = new() { Content = L.T("today"), Margin = new Thickness(0, 0, 12, 0) };
    internal RadioButton BetweenButton { get; } = new() { Content = L.T("from"), Margin = new Thickness(0, 0, 6, 0) };
    internal TextBox FromBox { get; } = new() { Width = 120, VerticalContentAlignment = VerticalAlignment.Center };
    internal TextBox ToBox { get; } = new() { Width = 120, VerticalContentAlignment = VerticalAlignment.Center };
    internal Canvas Chart { get; } = new() { Height = 160, ClipToBounds = true, Margin = new Thickness(0, 6, 0, 6) };
    internal TextBlock Summary { get; } = DialogKit.Message();
    internal Button SaveButton { get; } = DialogKit.Action(L.T("Save as CSV…"));
    internal IReadOnlyList<HistoryRow> Rows { get; private set; } = [];

    /// <summary>The read now running, or the last; for tests.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    private UaHistory? _history;

    /// <summary>Said with every result when the server's clock and this computer's differ by more than a minute.</summary>
    internal string? ClockNote { get; init; }

    /// <summary>The read now running: a newer choice cancels it, and its answer is not shown.</summary>
    private CancellationTokenSource? _reading;

    /// <param name="nowUtc">The clock the history counts with, UTC: the server's (review 2026-12-04); this computer's where none is given.</param>
    public HistoryWindow(string variable, string server, Func<DateTime, DateTime, CancellationToken, Task<UaHistory>> read, Func<DateTime>? nowUtc = null)
    {
        _variable = variable;
        _read = read;
        _now = nowUtc ?? (() => DateTime.UtcNow);
        Width = 760;
        Height = 620;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var local = _now().ToLocalTime();
        FromBox.Text = local.AddHours(-1).ToString(TimeForm, CultureInfo.InvariantCulture);
        ToBox.Text = local.ToString(TimeForm, CultureInfo.InvariantCulture);
        var ranges = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        ranges.Children.Add(new TextBlock { Text = L.T("Time") + ":", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        foreach (var b in new[] { TenMinutesButton, HourButton, TodayButton, BetweenButton }) { b.VerticalAlignment = VerticalAlignment.Center; ranges.Children.Add(b); }
        ranges.Children.Add(FromBox);
        ranges.Children.Add(new TextBlock { Text = L.T("to"), Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        ranges.Children.Add(ToBox);
        var show = DialogKit.Action(L.T("Show"));
        show.Margin = new Thickness(8, 0, 0, 0);
        show.Click += (_, _) => Loading = ChooseAsync(HistoryRange.Between);
        ranges.Children.Add(show);
        TenMinutesButton.Checked += (_, _) => Loading = ChooseAsync(HistoryRange.TenMinutes);
        HourButton.Checked += (_, _) => Loading = ChooseAsync(HistoryRange.Hour);
        TodayButton.Checked += (_, _) => Loading = ChooseAsync(HistoryRange.Today);
        BetweenButton.Checked += (_, _) => Loading = ChooseAsync(HistoryRange.Between);

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = L.T("Time"), Width = 150, DisplayMemberBinding = new Binding(nameof(HistoryRow.Time)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Value"), Width = 260, DisplayMemberBinding = new Binding(nameof(HistoryRow.Value)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Status"), Width = 200, DisplayMemberBinding = new Binding(nameof(HistoryRow.Status)) });
        _table.View = grid;
        System.Windows.Automation.AutomationProperties.SetName(_table, L.T("Values of the history"));
        Chart.SizeChanged += (_, _) => Draw();

        var body = new DockPanel();
        foreach (var top in new FrameworkElement[] { ranges, new TextBlock { Text = L.T("Server") + ": " + server, Foreground = DialogKit.Muted }, Chart, _chartHint })
        {
            DockPanel.SetDock(top, Dock.Top);
            body.Children.Add(top);
        }
        body.Children.Add(_table);

        SaveButton.IsEnabled = false;
        SaveButton.Click += (_, _) => Save();
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("History of {0}", variable),
            L.T("The values the server kept of the variable. Where it keeps them, on the PLC or in a database beside it, is the server's business."),
            body, Summary, SaveButton, DialogKit.Action(L.T("Close"), primary: true, cancel: true));
        // The last ten minutes once the window is open, not while it is built.
        Loaded += (_, _) => TenMinutesButton.IsChecked = true;
        Closed += (_, _) => _reading?.Cancel();
    }

    /// <summary>Reads the history of <paramref name="range"/> and shows it.</summary>
    internal async Task ChooseAsync(HistoryRange range)
    {
        DateTime from, to;
        var now = _now();
        switch (range)
        {
            // Counted in UTC: in the night the clocks change, an hour of local time is two or none (cleanup 2026-12-01).
            case HistoryRange.TenMinutes: (from, to) = (now.AddMinutes(-10), now); break;
            case HistoryRange.Hour: (from, to) = (now.AddHours(-1), now); break;
            // Today is this computer's: from its midnight, the date the clock shows here.
            case HistoryRange.Today: (from, to) = (now.ToLocalTime().Date.ToUniversalTime(), now); break;
            default:
                if (!Local(FromBox.Text, out from) || !Local(ToBox.Text, out to))
                {
                    Summary.Text = L.T("Write times as {0}.", "2026-11-26 10:30");
                    return;
                }
                // A time whose end is not after its start holds nothing to read (review 2026-11-27).
                if (from >= to)
                {
                    Summary.Text = L.T("The first time must lie before the second.");
                    return;
                }
                break;
        }
        Summary.Text = L.T("Reading the history …");
        _reading?.Cancel();
        var reading = _reading = new CancellationTokenSource();
        try
        {
            var history = await _read(from.ToUniversalTime(), to.ToUniversalTime(), reading.Token);
            // A newer choice was made meanwhile: its answer is the one to show.
            if (!ReferenceEquals(reading, _reading)) return;
            _history = history;
        }
        catch (Exception) when (!ReferenceEquals(reading, _reading) || reading.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            _history = null;
            Show([]);
            Summary.Text = L.T("Reading the history failed: {0}", OpcUaPlugin.Why(ex));
            return;
        }
        Show(_history.Values);
        // Stopped partway: the values before are shown, and why it stopped (review 2026-11-27).
        Summary.Text = _history.Stopped
            ? L.T("The server stopped after {0} value(s): {1}. The values before are shown.", _history.Values.Count, _history.Status)
            : !_history.Good
            ? _history.Status is "BadHistoryOperationUnsupported" or "BadNotReadable" or "BadUserAccessDenied" or "BadHistoryOperationInvalid"
                ? L.T("The server keeps no history for this variable.")
                : L.T("The server gave no history: {0}", _history.Status)
            : _history.Truncated ? L.T("The first {0} values; choose a shorter time for the rest.", _history.Values.Count)
            : _history.Values.Count == 0 ? L.T("No values in this time.")
            : L.T("{0} value(s).", _history.Values.Count);
        if (_history.Untimed > 0) Summary.Text += " " + L.T("{0} value(s) without a time left out.", _history.Untimed);
        if (ClockNote is { } note) Summary.Text += " " + note;
        DialogKit.Announce(Summary);
    }

    private static bool Local(string text, out DateTime time) =>
        DateTime.TryParseExact(text.Trim(), [TimeForm, "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out time);

    private void Show(IReadOnlyList<UaHistoryValue> values)
    {
        var today = _now().ToLocalTime().Date;
        Rows = values.OrderByDescending(v => v.Time).Select(v =>
        {
            var local = v.Time.ToLocalTime();
            return new HistoryRow(local.ToString(local.Date == today ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                v.ValueText ?? "", v.Good ? L.T("good") : v.Status);
        }).ToList();
        _table.ItemsSource = Rows;
        SaveButton.IsEnabled = values.Count > 0;
        _drawn = values.OrderBy(v => v.Time).ToList();
        Draw();
    }

    /// <summary>The value as a number to draw: a number, or a boolean as 0 and 1.</summary>
    private static double? Number(object? value) => value switch
    {
        bool b => b ? 1 : 0,
        // NaN and infinity, which sensors send, have no place on the curve; the table lists them.
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal
            => Convert.ToDouble(value, CultureInfo.InvariantCulture) is var d && double.IsFinite(d) ? d : null,
        _ => null,
    };

    private void Draw()
    {
        Chart.Children.Clear();
        var points = _drawn.Where(v => v.Good && Number(v.Value) != null).Select(v => (v.Time, Value: Number(v.Value)!.Value, Step: v.Value is bool)).ToList();
        var drawable = points.Count >= 2 || (points.Count == 1 && _drawn.Count == 1);
        Chart.Visibility = drawable ? Visibility.Visible : Visibility.Collapsed;
        _chartHint.Visibility = !drawable && _drawn.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _chartHint.Text = L.T("Only numbers and booleans are drawn.");
        if (!drawable) return;

        var width = Chart.ActualWidth > 0 ? Chart.ActualWidth : 700;
        const double left = 56, bottom = 18, height = 160;
        var (t0, t1) = (points[0].Time, points[^1].Time);
        var (v0, v1) = (points.Min(p => p.Value), points.Max(p => p.Value));
        if (v1 - v0 < 1e-9) { v0 -= 1; v1 += 1; }
        var span = Math.Max(1, (t1 - t0).TotalSeconds);
        Point At(DateTime t, double v) => new(left + (width - left - 4) * (t - t0).TotalSeconds / span, (height - bottom) * (1 - (v - v0) / (v1 - v0)) + 2);
        var line = new Polyline { Stroke = DialogKit.Exchange, StrokeThickness = 1.5 };
        for (var i = 0; i < points.Count; i++)
        {
            // Booleans hold until they change: steps, not slopes.
            if (points[i].Step && i > 0) line.Points.Add(At(points[i].Time, points[i - 1].Value));
            line.Points.Add(At(points[i].Time, points[i].Value));
        }
        Chart.Children.Add(new Line { X1 = left, X2 = left, Y1 = 0, Y2 = height - bottom + 2, Stroke = DialogKit.Muted, StrokeThickness = 0.5 });
        Chart.Children.Add(new Line { X1 = left, X2 = width, Y1 = height - bottom + 2, Y2 = height - bottom + 2, Stroke = DialogKit.Muted, StrokeThickness = 0.5 });
        Chart.Children.Add(line);
        // One value: a line of one point shows nothing, a dot does (cleanup 2026-12-01).
        if (points.Count == 1)
        {
            var at = At(points[0].Time, points[0].Value);
            var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = DialogKit.Exchange };
            Canvas.SetLeft(dot, at.X - 3);
            Canvas.SetTop(dot, at.Y - 3);
            Chart.Children.Add(dot);
        }
        void Label(string text, double x, double y) { var t = new TextBlock { Text = text, FontSize = 10, Foreground = DialogKit.Muted }; Canvas.SetLeft(t, x); Canvas.SetTop(t, y); Chart.Children.Add(t); }
        Label(Short(v1), 0, 0);
        Label(Short(v0), 0, height - bottom - 12);
        // Over days, the ends name their date (cleanup 2026-12-01).
        var days = t0.ToLocalTime().Date != t1.ToLocalTime().Date;
        var form = days ? "yyyy-MM-dd HH:mm" : "HH:mm:ss";
        Label(t0.ToLocalTime().ToString(form, CultureInfo.InvariantCulture), left, height - bottom + 3);
        Label(t1.ToLocalTime().ToString(form, CultureInfo.InvariantCulture), width - (days ? 92 : 52), height - bottom + 3);
    }

    // As the table beside it and the document write numbers: with a point, whatever the culture.
    private static string Short(double v) => v.ToString("G6", CultureInfo.InvariantCulture);

    private void Save()
    {
        if (_history is not { Values.Count: > 0 } history) return;
        var name = string.Concat(_variable.Split('/').Last().Split(System.IO.Path.GetInvalidFileNameChars()));
        var dialog = new SaveFileDialog { Title = L.T("Save the history"), Filter = L.T("CSV (*.csv)|*.csv"), FileName = $"{name}-history.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, history.ToCsv(null, (format, args) => L.T(format, args)), new UTF8Encoding(true));
            DialogKit.ShowInfo(Summary, L.T("Saved the history to {0}.", dialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(Summary, L.T("Saving the history failed: {0}", ex.Message));
        }
    }
}
