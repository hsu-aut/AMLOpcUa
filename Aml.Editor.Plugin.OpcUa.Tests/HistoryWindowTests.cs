using System.IO;
using System.Windows;
using System.Windows.Controls;
using Polyline = System.Windows.Shapes.Polyline;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// History… (2026-11-26): the values a server kept of a variable, over a time
/// chosen, as a curve and a table, the newest first; a server without a history
/// says so.
/// </summary>
public class HistoryWindowTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 14, 30, 0, DateTimeKind.Local);

    private static UaHistory Values(params object?[] values) => new(
        values.Select((v, i) => new UaHistoryValue(Now.ToUniversalTime().AddSeconds(-10 * (values.Length - i)), v, true, "Good")).ToList(), false, "Good");

    private static HistoryWindow Window(Func<DateTime, DateTime, Task<UaHistory>> read) =>
        new("ST30/DV_Drill_spindle/Speed", "opc.tcp://localhost:4840", (from, to, _) => read(from, to), () => Now);

    // Review 2026-11-26: "today" answered after "last hour" and showed the wrong time.
    [Fact]
    public void A_later_choice_wins_over_an_earlier_read_that_ends_later()
    {
        string[] values = [];
        CancellationToken first = default;
        OnUiThread(async () =>
        {
            var slow = new TaskCompletionSource<UaHistory>();
            var window = new HistoryWindow("Speed", "opc.tcp://localhost:4840", (from, _, ct) =>
            {
                if (from == Now.Date.ToUniversalTime()) { first = ct; return slow.Task; }
                return Task.FromResult(Values(5.0));
            }, () => Now);
            var today = window.ChooseAsync(HistoryRange.Today);
            await window.ChooseAsync(HistoryRange.Hour);
            slow.SetResult(Values(1.0, 2.0, 3.0));
            await today;
            values = window.Rows.Select(r => r.Value).ToArray();
        });

        Assert.Equal(["5"], values);
        Assert.True(first.IsCancellationRequested);
    }

    // Review 2026-11-26: one NaN made every point of the curve NaN.
    [Fact]
    public void Values_that_are_no_finite_number_are_listed_but_not_drawn()
    {
        Point[] points = [];
        int rows = 0;
        OnUiThread(async () =>
        {
            var window = Window((_, _) => Task.FromResult(Values(double.NaN, 1.0, 2.0, double.PositiveInfinity)));
            await window.ChooseAsync(HistoryRange.Hour);
            points = window.Chart.Children.OfType<Polyline>().SelectMany(p => p.Points).ToArray();
            rows = window.Rows.Count;
        });

        Assert.Equal(4, rows);
        Assert.True(points.Length >= 2);
        Assert.All(points, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y), p.ToString()));
    }

    [Fact]
    public void Ten_minutes_reads_the_last_ten_minutes_and_shows_the_newest_first()
    {
        (DateTime From, DateTime To) asked = default;
        string[] times = [], values = [];
        string summary = "";
        int points = 0;
        OnUiThread(async () =>
        {
            var window = Window((from, to) => { asked = (from, to); return Task.FromResult(Values(1000.0, 1100.0, 1200.0)); });
            await window.ChooseAsync(HistoryRange.TenMinutes);
            times = window.Rows.Select(r => r.Time).ToArray();
            values = window.Rows.Select(r => r.Value).ToArray();
            summary = window.Summary.Text;
            points = window.Chart.Children.OfType<Polyline>().Sum(p => p.Points.Count);
        });

        Assert.Equal(Now.AddMinutes(-10).ToUniversalTime(), asked.From);
        Assert.Equal(Now.ToUniversalTime(), asked.To);
        Assert.Equal(["1200", "1100", "1000"], values);
        Assert.Equal("14:29:50", times[0]);
        Assert.Equal("3 value(s).", summary);
        Assert.True(points >= 3);
    }

    // Cleanup 2026-12-01 (value-history, deferred): in the night the clocks go back, the last hour read two hours (or
    // none when they go forward): the range is counted in UTC.
    [Fact]
    public void The_last_hour_is_an_hour_also_in_the_night_the_clocks_go_back()
    {
        var zone = TimeZoneInfo.Local;
        // 02:30 on the last Sunday of October is ambiguous where the clocks go back then (Central Europe).
        var night = new DateTime(2026, 10, 25, 2, 30, 0, DateTimeKind.Local);
        if (!zone.IsAmbiguousTime(night)) return;
        (DateTime From, DateTime To) asked = default;
        // The clock is a UTC one (the server's): 00:30 UTC is the first 02:30 of that night in Central Europe.
        var utc = new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc);
        OnUiThread(async () =>
        {
            var window = new HistoryWindow("Speed", "opc.tcp://localhost:4840", (from, to, _) => { asked = (from, to); return Task.FromResult(Values()); }, () => utc);
            await window.ChooseAsync(HistoryRange.Hour);
        });

        Assert.Equal(TimeSpan.FromHours(1), asked.To - asked.From);
    }

    // Review 2026-12-04 (P1b, minor): the clock was this computer's local time plus the server's lead, and "today" began
    // at the date of that sum taken as it came; counted in UTC now, today from this computer's midnight.
    [Fact]
    public void Today_begins_at_local_midnight_and_ends_at_the_servers_now_in_utc()
    {
        var utc = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
        (DateTime From, DateTime To) asked = default;
        OnUiThread(async () =>
        {
            var window = new HistoryWindow("Speed", "opc.tcp://localhost:4840", (from, to, _) => { asked = (from, to); return Task.FromResult(Values()); }, () => utc);
            await window.ChooseAsync(HistoryRange.Today);
        });

        Assert.Equal(utc, asked.To);
        Assert.Equal(DateTimeKind.Utc, asked.From.Kind);
        Assert.Equal(utc.ToLocalTime().Date.ToUniversalTime(), asked.From);
    }

    // Cleanup 2026-12-01 (value-history, deferred): one value was drawn as a line of one point, which shows nothing.
    [Fact]
    public void A_single_value_is_drawn_as_a_dot()
    {
        int dots = 0;
        OnUiThread(async () =>
        {
            var window = Window((_, _) => Task.FromResult(Values(1200.0)));
            await window.ChooseAsync(HistoryRange.Hour);
            dots = window.Chart.Children.OfType<System.Windows.Shapes.Ellipse>().Count();
        });

        Assert.Equal(1, dots);
    }

    // Cleanup 2026-12-01 (value-history, deferred): a range over days labelled its ends with the time of day only.
    [Fact]
    public void A_range_over_days_labels_its_ends_with_the_date()
    {
        string[] labels = [];
        OnUiThread(async () =>
        {
            var start = Now.ToUniversalTime().AddDays(-2);
            var window = Window((_, _) => Task.FromResult(new UaHistory(
                [new UaHistoryValue(start, 1.0, true, "Good"), new UaHistoryValue(Now.ToUniversalTime(), 2.0, true, "Good")], false, "Good")));
            await window.ChooseAsync(HistoryRange.Hour);
            labels = window.Chart.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
        });

        Assert.Contains("2026-11-24 14:30", labels);
        Assert.Contains("2026-11-26 14:30", labels);
    }

    // Editor run 2026-12-01 (scene L): on a German Windows the axis said "952,424" beside the table's "952.424".
    [Fact]
    public void The_axis_writes_numbers_as_the_table_does_whatever_the_culture()
    {
        string[] labels = [], values = [];
        OnUiThread(async () =>
        {
            var culture = System.Threading.Thread.CurrentThread.CurrentCulture;
            System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            try
            {
                var window = Window((_, _) => Task.FromResult(Values(1450.0, 952.424)));
                await window.ChooseAsync(HistoryRange.Hour);
                labels = window.Chart.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
                values = window.Rows.Select(r => r.Value).ToArray();
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = culture; }
        });

        Assert.Contains("952.424", values);
        Assert.Contains("952.424", labels);
        Assert.Contains("1450", labels);
    }

    [Fact]
    public void Today_starts_at_midnight()
    {
        DateTime from = default;
        OnUiThread(async () =>
        {
            var window = Window((f, _) => { from = f; return Task.FromResult(Values()); });
            await window.ChooseAsync(HistoryRange.Today);
        });

        Assert.Equal(Now.Date.ToUniversalTime(), from);
    }

    [Fact]
    public void Between_takes_the_times_typed_and_refuses_what_is_no_time()
    {
        (DateTime From, DateTime To) asked = default;
        var reads = 0;
        string refused = "";
        OnUiThread(async () =>
        {
            var window = Window((f, t) => { reads++; asked = (f, t); return Task.FromResult(Values(1.0)); });
            window.FromBox.Text = "yesterday";
            await window.ChooseAsync(HistoryRange.Between);
            refused = window.Summary.Text;
            window.FromBox.Text = "2026-11-26 10:00";
            window.ToBox.Text = "2026-11-26 11:00";
            await window.ChooseAsync(HistoryRange.Between);
        });

        Assert.Contains("2026-11-26 10:30", refused);
        Assert.Equal(1, reads);
        Assert.Equal(new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Local).ToUniversalTime(), asked.From);
        Assert.Equal(new DateTime(2026, 11, 26, 11, 0, 0, DateTimeKind.Local).ToUniversalTime(), asked.To);
    }

    // Review 2026-11-27: "Show" read a time whose end lay before its start.
    [Theory]
    [InlineData("2026-11-26 11:00", "2026-11-26 10:00")]
    [InlineData("2026-11-26 10:00", "2026-11-26 10:00")]
    public void Between_refuses_a_start_that_is_not_before_the_end(string from, string to)
    {
        var reads = 0;
        string refused = "";
        OnUiThread(async () =>
        {
            var window = Window((_, _) => { reads++; return Task.FromResult(Values(1.0)); });
            window.FromBox.Text = from;
            window.ToBox.Text = to;
            await window.ChooseAsync(HistoryRange.Between);
            refused = window.Summary.Text;
        });

        Assert.Equal(0, reads);
        Assert.Equal("The first time must lie before the second.", refused);
    }

    // Review 2026-11-27: a server that stopped partway read as "the server gave no history" beside the values it gave.
    [Fact]
    public void A_history_the_server_stopped_partway_shows_what_it_gave_and_says_why()
    {
        string summary = "";
        int rows = 0;
        bool save = false;
        OnUiThread(async () =>
        {
            var window = Window((_, _) => Task.FromResult(Values(1.0, 2.0) with { Status = "BadContinuationPointInvalid" }));
            await window.ChooseAsync(HistoryRange.Hour);
            summary = window.Summary.Text;
            rows = window.Rows.Count;
            save = window.SaveButton.IsEnabled;
        });

        Assert.Equal("The server stopped after 2 value(s): BadContinuationPointInvalid. The values before are shown.", summary);
        Assert.Equal(2, rows);
        Assert.True(save);
    }

    // Review 2026-11-27: values without a time were drawn in the year 1; the client leaves them out and counts them.
    [Fact]
    public void Values_without_a_time_are_counted()
    {
        string summary = "";
        OnUiThread(async () =>
        {
            var window = Window((_, _) => Task.FromResult(Values(1.0, 2.0) with { Untimed = 3 }));
            await window.ChooseAsync(HistoryRange.Hour);
            summary = window.Summary.Text;
        });

        Assert.Equal("2 value(s). 3 value(s) without a time left out.", summary);
    }

    [Fact]
    public void A_history_cut_off_at_the_limit_says_so()
    {
        string summary = "";
        OnUiThread(async () =>
        {
            var window = Window((_, _) => Task.FromResult(Values(1.0, 2.0) with { Truncated = true }));
            await window.ChooseAsync(HistoryRange.Hour);
            summary = window.Summary.Text;
        });

        Assert.Equal("The first 2 values; choose a shorter time for the rest.", summary);
    }

    [Fact]
    public void A_server_without_a_history_says_so_in_everyday_words()
    {
        string summary = "";
        bool save = true;
        OnUiThread(async () =>
        {
            var window = Window((_, _) => Task.FromResult(new UaHistory([], false, "BadHistoryOperationUnsupported")));
            await window.ChooseAsync(HistoryRange.Hour);
            summary = window.Summary.Text;
            save = window.SaveButton.IsEnabled;
        });

        Assert.Equal("The server keeps no history for this variable.", summary);
        Assert.False(save);
    }

    [Fact]
    public void Texts_are_listed_but_not_drawn()
    {
        Visibility chart = Visibility.Visible;
        int rows = 0;
        OnUiThread(async () =>
        {
            var window = Window((_, _) => Task.FromResult(Values("Idle", "Running")));
            await window.ChooseAsync(HistoryRange.Hour);
            chart = window.Chart.Visibility;
            rows = window.Rows.Count;
        });

        Assert.Equal(Visibility.Collapsed, chart);
        Assert.Equal(2, rows);
    }

    [Fact]
    public void A_read_that_fails_is_told()
    {
        string summary = "";
        OnUiThread(async () =>
        {
            var window = Window((_, _) => throw new InvalidOperationException("the server is gone"));
            await window.ChooseAsync(HistoryRange.Hour);
            summary = window.Summary.Text;
        });

        Assert.Equal("Reading the history failed: the server is gone", summary);
    }

    [Fact]
    public void The_summary_is_German_in_German()
    {
        string summary = "", title = "";
        var german = L.German;
        try
        {
            OnUiThread(async () =>
            {
                L.German = true;
                var window = Window((_, _) => Task.FromResult(Values(1.0, 2.0)));
                await window.ChooseAsync(HistoryRange.Hour);
                (summary, title) = (window.Summary.Text, window.Title);
            });
        }
        finally { L.German = german; }

        Assert.Equal("2 Wert(e).", summary);
        Assert.Equal("Verlauf von ST30/DV_Drill_spindle/Speed", title);
    }

    // ── in the plugin, against the practice plant ───────────────────────

    private static void WithPlant(Func<OpcUaPlugin, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-history-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var plugin = new OpcUaPlugin();
                var window = new Window { Content = plugin, Width = 900, Height = 700, ShowInTaskbar = false, Left = -4000 };
                window.Show();
                try
                {
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(client, url);
                    await plugin.LoadRootAsync();
                    await body(plugin);
                }
                finally
                {
                    plugin.SetFeatures(PluginFeatures.All.ToHashSet());
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task<TreeViewItem> CycleTime(OpcUaPlugin plugin)
    {
        var mps = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
        return await Child(await Child(await Child(mps, "ST30_Processing"), "ParameterSet"), "CycleTime");
    }

    [Fact]
    public void The_practice_plant_shows_the_history_of_a_value()
    {
        string title = "";
        int rows = 0;
        bool details = false;
        WithPlant(async plugin =>
        {
            var node = await CycleTime(plugin);
            node.IsSelected = true;
            await Until(() => plugin.HistoryDetailsButton is { IsEnabled: true }, 10);
            details = plugin.HistoryDetailsButton is { IsEnabled: true };
            plugin.ShowHistory = async w =>
            {
                await w.ChooseAsync(HistoryRange.TenMinutes);
                title = w.Title;
                rows = w.Rows.Count;
            };
            await plugin.OpenHistoryAsync((UaBrowseItem)node.Tag);
        });

        Assert.True(details);
        Assert.Equal("History of MPS500/ST30_Processing/ParameterSet/CycleTime", title);
        Assert.True(rows >= 1);
    }

    [Fact]
    public void History_is_in_the_menu_of_a_variable_while_watching_is_shown()
    {
        bool shown = false, hidden = true;
        WithPlant(async plugin =>
        {
            var node = await CycleTime(plugin);
            var address = ((UaBrowseItem)node.Tag).Address;
            bool Entry() => node.ContextMenu!.Items.OfType<MenuItem>().Any(m => m.Header as string == "History…" && m.Visibility == Visibility.Visible);
            plugin.PrepareNodeMenu(node.ContextMenu!, address);
            shown = Entry();
            plugin.SetFeatures(new HashSet<PluginFeature> { PluginFeature.LiveValues });
            plugin.PrepareNodeMenu(node.ContextMenu!, address);
            hidden = Entry();
        });

        Assert.True(shown);
        Assert.False(hidden);
    }
}
