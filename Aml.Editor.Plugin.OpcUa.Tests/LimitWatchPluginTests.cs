using System.Globalization;
using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Watch limits against the practice plant (2026-11-27): while connected, a bound value
/// out of the limit its model sets shows in the list Limits and in the status line, and
/// what comes back says so; a limit added meanwhile is followed; the watch ends with the
/// connection and with watching turned off.
/// </summary>
public class LimitWatchPluginTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");

    private static void Run(Func<OpcUaPlugin, CAEXDocument, UaClient, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-limits-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin();
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    // The speed holds still once a client wrote it.
                    Assert.True((await client.WriteValueAsync(SwivelSpeed, "1000")).Good);
                    await plugin.AttachClientAsync(client, url);
                    await body(plugin, document, client);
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

    private static InternalElementType Speed(CAEXDocument document, string min, string max)
    {
        var element = document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!.InternalElement.Append("Speed");
        AnnexANodeId.Write(element, SwivelSpeed);
        var value = element.Attribute.Append("Value");
        value.AttributeDataType = "xs:double";
        var constraint = value.Constraint.Append();
        constraint.Name = "Range";
        var ordinal = constraint.New_OrdinalType();
        ordinal.RequiredMinValue = min;
        ordinal.RequiredMaxValue = max;
        return element;
    }

    [Fact]
    public void A_value_out_of_its_limit_shows_in_the_list_and_the_status_line_and_coming_back_says_so()
    {
        (string Header, string Status, bool Out, int Rows) outside = default, back = default;
        Run(async (plugin, document, client) =>
        {
            Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            await Until(() => plugin.LimitsTab.Visibility == Visibility.Visible, 10);

            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.LimitRows.Count == 1 && plugin.LimitRows[0].Out, 10);
            outside = ((string)plugin.LimitsTab.Header, plugin.StatusText.Text, plugin.LimitRows[0].Out, plugin.LimitRows.Count);

            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1000")).Good);
            await Until(() => plugin.LimitRows.Count == 1 && !plugin.LimitRows[0].Out, 10);
            back = ((string)plugin.LimitsTab.Header, plugin.StatusText.Text, plugin.LimitRows[0].Out, plugin.LimitRows.Count);
        });

        Assert.Equal(("Limits (1)", "Limit out: Plant/Station/Speed = 1500, allowed 0 to 1200.", true, 1), outside);
        Assert.Equal("Limits", back.Header);
        Assert.False(back.Out);
        Assert.Equal(1, back.Rows);
    }

    [Fact]
    public void A_value_inside_its_limit_shows_no_row_but_the_list_says_what_is_watched()
    {
        string summary = "";
        Visibility tab = default;
        int rows = -1;
        Run(async (plugin, document, _) =>
        {
            Speed(document, "0", "3000");
            await plugin.FollowLimitsAsync();
            await Until(() => plugin.LimitsTab.Visibility == Visibility.Visible, 10);
            await Task.Delay(1000);
            (summary, tab, rows) = (plugin.LimitsSummary.Text, plugin.LimitsTab.Visibility, plugin.LimitRows.Count);
        });

        Assert.Equal(Visibility.Visible, tab);
        Assert.Equal(0, rows);
        Assert.Equal("1 limit(s) watched, none out so far.", summary);
    }

    [Fact]
    public void A_limit_added_while_connected_is_followed()
    {
        Visibility before = default, after = default;
        Run(async (plugin, document, _) =>
        {
            await Task.Delay(500);
            before = plugin.LimitsTab.Visibility;
            Speed(document, "0", "1200");
            // Without being told: the plugin looks every two seconds.
            await Until(() => plugin.LimitsTab.Visibility == Visibility.Visible, 10);
            after = plugin.LimitsTab.Visibility;
        });

        Assert.Equal(Visibility.Collapsed, before);
        Assert.Equal(Visibility.Visible, after);
    }

    [Fact]
    public void Disconnecting_ends_the_watch_and_closes_the_list()
    {
        (bool Watching, Visibility Tab, int Rows) after = (true, Visibility.Visible, -1);
        Run(async (plugin, document, client) =>
        {
            Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.LimitRows.Count == 1, 10);

            await plugin.DisconnectAsync();

            after = (plugin.WatchingLimits, plugin.LimitsTab.Visibility, plugin.LimitRows.Count);
        });

        Assert.Equal((false, Visibility.Collapsed, 0), after);
    }

    [Fact]
    public void Without_watching_no_limit_is_watched_and_turning_it_on_again_watches_again()
    {
        bool off = true, on = false;
        Run(async (plugin, document, _) =>
        {
            Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            await Until(() => plugin.WatchingLimits, 10);

            plugin.SetFeatures(PluginFeatures.All.Where(f => f != PluginFeature.Watch).ToHashSet());
            await Until(() => !plugin.WatchingLimits, 10);
            off = plugin.WatchingLimits || plugin.LimitsTab.Visibility == Visibility.Visible;

            plugin.SetFeatures(PluginFeatures.All.ToHashSet());
            await Until(() => plugin.WatchingLimits && plugin.LimitsTab.Visibility == Visibility.Visible, 10);
            on = plugin.WatchingLimits;
        });

        Assert.False(off);
        Assert.True(on);
    }

    // Review 2026-11-27: the document was read twice every two seconds while connected, even unchanged.
    [Fact]
    public void An_unchanged_document_or_a_value_written_into_it_is_not_read_again()
    {
        (int Unchanged, int Value, int Limit) looks = default;
        Run(async (plugin, document, _) =>
        {
            var speed = Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            await Until(() => plugin.WatchingLimits, 10);
            var before = plugin.LimitLooks;

            await plugin.FollowLimitsAsync();
            await plugin.FollowLimitsAsync();
            var unchanged = plugin.LimitLooks - before;
            speed.Attribute["Value"]!.Value = "17";
            await plugin.FollowLimitsAsync();
            var value = plugin.LimitLooks - before;
            speed.Attribute["Value"]!.Constraint.First().OrdinalScaledType!.RequiredMaxValue = "1300";
            await plugin.FollowLimitsAsync();
            looks = (unchanged, value, plugin.LimitLooks - before);
        });

        Assert.Equal((0, 0, 1), looks);
    }

    // Review 2026-11-27: a watch begun before another document opened took the old document back.
    [Fact]
    public void A_document_opened_while_the_watch_begins_is_the_one_watched()
    {
        bool watching = true;
        Run(async (plugin, document, _) =>
        {
            Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            await Until(() => plugin.WatchingLimits, 10);

            var start = plugin.StartLimitWatchAsync();
            var other = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            other.CAEXFile.InstanceHierarchy.Append("Other");
            plugin.DocumentLoaded(other);
            await start;
            await Task.Delay(1500);
            watching = plugin.WatchingLimits;
        });

        Assert.False(watching);
    }

    // Review 2026-11-27: when watching anew failed, a limit out vanished from the list for good.
    [Fact]
    public void A_limit_out_stays_in_the_list_when_watching_anew_fails()
    {
        (int Rows, bool Out, string Status) after = default;
        Run(async (plugin, document, client) =>
        {
            var speed = Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.LimitRows.Count == 1 && plugin.LimitRows[0].Out, 10);

            plugin.BeforeLimitSubscribe = () => throw new InvalidOperationException("the server refused");
            speed.Attribute["Value"]!.Constraint.First().OrdinalScaledType!.RequiredMaxValue = "1300";
            await plugin.FollowLimitsAsync();
            after = (plugin.LimitRows.Count, plugin.LimitRows.FirstOrDefault()?.Out ?? false, plugin.StatusText.Text);
        });

        Assert.Equal((1, true), (after.Rows, after.Out));
        Assert.Equal("Watching the limits failed: the server refused", after.Status);
    }

    // Review 2026-11-27: a value going in and out of its limit took over the status line each time.
    [Fact]
    public void A_value_going_out_again_soon_does_not_take_the_status_line_again()
    {
        string status = "";
        Run(async (plugin, document, client) =>
        {
            Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.LimitRows.Count == 1 && plugin.LimitRows[0].Out, 10);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1000")).Good);
            await Until(() => !plugin.LimitRows[0].Out, 10);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1600")).Good);
            await Until(() => plugin.LimitRows[0].Times == 2, 10);
            status = plugin.StatusText.Text;
        });

        Assert.Equal("Limit out: Plant/Station/Speed = 1500, allowed 0 to 1200.", status);
    }

    // Cleanup 2026-12-01 (limit-watch, deferred): a bound element renamed while its limit is out shows its new path, and
    // the row keeps what it heard.
    [Fact]
    public void A_row_follows_its_element_renamed_and_keeps_what_it_heard()
    {
        (string Element, bool Out, int Times) seen = ("", false, 0);
        bool same = false;
        Run(async (plugin, document, client) =>
        {
            var speed = Speed(document, "0", "1200");
            await plugin.FollowLimitsAsync();
            await Until(() => plugin.LimitsTab.Visibility == Visibility.Visible, 10);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.LimitRows.Count == 1 && plugin.LimitRows[0].Out, 10);

            var row = plugin.LimitRows[0];
            speed.Name = "SwivelSpeed";
            await plugin.FollowLimitsAsync();
            await Until(() => plugin.LimitRows.Count == 1 && plugin.LimitRows[0].Limit.Element == "Plant/Station/SwivelSpeed", 10);
            seen = (plugin.LimitRows[0].Limit.Element, plugin.LimitRows[0].Out, plugin.LimitRows[0].Times);
            // Review 2026-12-01 (R3): the same row, not a new one that heard the same value.
            same = ReferenceEquals(row, plugin.LimitRows[0]);
        });

        Assert.Equal(("Plant/Station/SwivelSpeed", true, 1), seen);
        Assert.True(same);
    }
}
