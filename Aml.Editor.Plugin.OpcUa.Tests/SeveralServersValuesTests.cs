using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Several servers at once, step 2 (2026-11-27): the values of every server connected are
/// kept live, read into the document, watched, checked and watched for limits, and the events
/// of every server are received; the lists name the server from the second one on.
/// </summary>
public class SeveralServersValuesTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");

    private sealed record Plant(OpcUaPlugin Plugin, CAEXDocument Document, UaClient First, NodeSetServerHost Second, string Pki)
    {
        public UaClient? SecondClient { get; set; }
    }

    private static void Run(Func<Plant, Task> body, bool both = true, string? secondName = null)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-severalvalues-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                NodeSetServerHost? second = null;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant");
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    second = await NodeSetServerHost.StartAsync(new[] { PlantNodeSet() },
                        new NodeSetServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "second"), Instance = "ST20", ApplicationName = secondName });
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var first = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    // The speed holds still once a client wrote it.
                    Assert.True((await first.WriteValueAsync(SwivelSpeed, "1111")).Good);
                    await plugin.AttachClientAsync(first, url);
                    var p = new Plant(plugin, document, first, second, pki);
                    if (both) await AddSecondAsync(p);
                    await body(p);
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    await plugin.StopPracticePlantAsync();
                    if (second != null) await second.DisposeAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static string PlantNodeSet()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AMLOpcUa.sln")))
                return Path.Combine(dir.FullName, "examples", "mps500", "MPS500.NodeSet2.xml");
        throw new DirectoryNotFoundException("AMLOpcUa.sln was not found above the test folder.");
    }

    private static async Task AddSecondAsync(Plant p)
    {
        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = p.Second.EndpointUrl, UseSecurity = false, PkiRoot = Path.Combine(p.Pki, "client") });
        Assert.True((await client.WriteValueAsync(SwivelSpeed, "2222")).Good);
        await p.Plugin.AttachClientAsync(client, p.Second.EndpointUrl);
        p.SecondClient = client;
    }

    /// <summary>An element bound to the speed of the first server (ST10) or the second (ST20).</summary>
    private static InternalElementType Speed(Plant p, string name, bool second)
    {
        var element = p.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append(name);
        AnnexANodeId.Write(element, SwivelSpeed with { ServerUri = second ? "urn:AMLOpcUa:ST20" : OwnApplicationUris.NodeSetServer });
        element.Attribute.Append("Value").AttributeDataType = "xs:double";
        return element;
    }

    private static string? ValueOf(InternalElementType e) => e.Attribute["Value"]!.Value;

    private static TreeViewItem ServerNode(OpcUaPlugin plugin, int index) =>
        plugin.AddressTree.Items.OfType<TreeViewItem>().Where(i => i.Tag is not UaBrowseItem).ElementAt(index);

    private static async Task<TreeViewItem> SpeedNode(OpcUaPlugin plugin, int server)
    {
        var station = await Child(await Child(ServerNode(plugin, server), "MPS500"), "ST10_Distributing");
        return await Child(await Child(await Child(station, "MD_Transfer_arm"), "DV_Swivel_drive"), "Speed");
    }

    private static bool HasServerColumn(ListView list) =>
        ((GridView)list.View).Columns.Any(c => c.Header as string == "Server");

    [Fact]
    public void Values_kept_live_come_from_every_server()
    {
        (string? First, string? Second) values = default;
        string status = "";
        Run(async p =>
        {
            var a = Speed(p, "ST10Speed", second: false);
            var b = Speed(p, "ST20Speed", second: true);
            Click(p.Plugin.LiveButton);
            await Until(() => ValueOf(a) == "1111" && ValueOf(b) == "2222", 20);
            values = (ValueOf(a), ValueOf(b));
            status = p.Plugin.StatusText.Text;
        });

        Assert.Equal(("1111", "2222"), values);
        Assert.Contains("2 servers", status);
    }

    [Fact]
    public void Reading_values_into_the_document_reads_every_server()
    {
        (string? First, string? Second) values = default;
        Run(async p =>
        {
            var a = Speed(p, "ST10Speed", second: false);
            var b = Speed(p, "ST20Speed", second: true);
            Click(p.Plugin.SnapshotButton);
            await Until(() => ValueOf(a) == "1111" && ValueOf(b) == "2222", 20);
            values = (ValueOf(a), ValueOf(b));
        });

        Assert.Equal(("1111", "2222"), values);
    }

    [Fact]
    public void A_node_of_each_server_is_watched_with_its_server_named()
    {
        string[] rows = [];
        bool column = false;
        Run(async p =>
        {
            foreach (var server in new[] { 0, 1 })
            {
                (await SpeedNode(p.Plugin, server)).IsSelected = true;
                await Until(() => p.Plugin.WatchButton.IsEnabled, 5);
                Click(p.Plugin.WatchButton);
                await Until(() => p.Plugin.WatchRows.Count == server + 1, 10);
            }
            await Until(() => p.Plugin.WatchRows.All(r => r.Good), 20);
            rows = p.Plugin.WatchRows.Select(r => $"{r.Server}={r.Value}").ToArray();
            column = HasServerColumn(p.Plugin.WatchList);
        });

        Assert.Equal(["AMLOpcUa NodeSet server=1111", "AMLOpcUa ST20=2222"], rows);
        Assert.True(column);
    }

    [Fact]
    public void Checking_bindings_lists_every_server_and_a_change_on_the_second_lights_its_row()
    {
        string[] rows = [];
        int changes = -1;
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            Speed(p, "ST20Speed", second: true);
            await p.Plugin.StartBindingCheckAsync();
            await Until(() => p.Plugin.CheckRows.Count == 2 && p.Plugin.CheckRows.All(r => r.Good), 20);
            rows = p.Plugin.CheckRows.OrderBy(r => r.Element).Select(r => $"{r.Element}@{r.Server}={r.Value}").ToArray();
            Assert.True((await p.SecondClient!.WriteValueAsync(SwivelSpeed, "3333")).Good);
            await Until(() => p.Plugin.CheckRows.Any(r => r.Changes == 1), 10);
            changes = p.Plugin.CheckRows.Single(r => r.Changes == 1).Element == "Plant/ST20Speed" ? 1 : 0;
        });

        Assert.Equal(["Plant/ST10Speed@AMLOpcUa NodeSet server=1111", "Plant/ST20Speed@AMLOpcUa ST20=2222"], rows);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Limits_are_watched_on_every_server()
    {
        (int Rows, bool Out, string Server) seen = default;
        Run(async p =>
        {
            var b = Speed(p, "ST20Speed", second: true);
            var constraint = b.Attribute["Value"]!.Constraint.Append();
            constraint.Name = "Range";
            constraint.New_OrdinalType().RequiredMaxValue = "2500";
            await p.Plugin.FollowLimitsAsync();
            await Until(() => p.Plugin.WatchingLimits, 10);
            Assert.True((await p.SecondClient!.WriteValueAsync(SwivelSpeed, "3000")).Good);
            await Until(() => p.Plugin.LimitRows.Count == 1 && p.Plugin.LimitRows[0].Out, 10);
            seen = (p.Plugin.LimitRows.Count, p.Plugin.LimitRows[0].Out, p.Plugin.LimitRows[0].Server);
        });

        Assert.Equal((1, true, "AMLOpcUa ST20"), seen);
    }

    [Fact]
    public void The_events_of_every_server_are_received()
    {
        string[] servers = [];
        Run(async p =>
        {
            await Until(() => p.Plugin.EventServers.Count == 2, 10);
            servers = p.Plugin.EventServers.Order().ToArray();
        });

        Assert.Equal(["AMLOpcUa NodeSet server", "AMLOpcUa ST20"], servers);
    }

    [Fact]
    public void A_server_added_while_values_are_live_is_followed_and_one_removed_is_let_go()
    {
        (string? Before, string? After) second = default;
        bool live = false;
        Run(async p =>
        {
            var a = Speed(p, "ST10Speed", second: false);
            var b = Speed(p, "ST20Speed", second: true);
            Click(p.Plugin.LiveButton);
            await Until(() => ValueOf(a) == "1111", 20);
            var before = ValueOf(b);
            await AddSecondAsync(p);
            await Until(() => ValueOf(b) == "2222", 20);
            second = (before, ValueOf(b));
            await p.Plugin.DisconnectAsync(p.SecondClient!);
            live = p.Plugin.LiveText.Text == "Stop keeping values live";
        }, both: false);

        Assert.Equal((null, "2222"), second);
        Assert.True(live);
    }

    [Fact]
    public void The_lists_name_the_server_from_the_second_on()
    {
        (bool One, bool Two) watch = default, check = default;
        Run(async p =>
        {
            watch.One = HasServerColumn(p.Plugin.WatchList);
            check.One = HasServerColumn(p.Plugin.CheckList);
            await AddSecondAsync(p);
            watch.Two = HasServerColumn(p.Plugin.WatchList);
            check.Two = HasServerColumn(p.Plugin.CheckList);
        }, both: false);

        Assert.Equal((false, true), watch);
        Assert.Equal((false, true), check);
    }

    private static InternalElementType Broken(Plant p)
    {
        var element = p.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append("Broken");
        element.Attribute.Append(AnnexANodeId.AttributeName).Attribute.Append("RootNodeId");
        element.Attribute.Append("Value");
        return element;
    }

    // Review 2026-11-27: one server failing to follow changed bindings left the others' new subscriptions running unseen.
    [Fact]
    public void Live_values_follow_changed_bindings_on_the_servers_that_answer()
    {
        (bool Kept, bool Followed, int Fresh) after = default;
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            Speed(p, "ST20Speed", second: true);
            var lives = new Dictionary<UaClient, LiveValues>();
            foreach (var c in new[] { p.First, p.SecondClient! })
                lives[c] = await LiveValues.FollowAsync(p.Document, c, write => write());
            var set = new LiveSet(lives);
            Speed(p, "ST10Other", second: false);
            var change = await set.FollowChangesAsync((client, live) =>
                ReferenceEquals(client, p.SecondClient) ? throw new InvalidOperationException("not answering") : live.FollowChangesAsync());
            after = (ReferenceEquals(change!.Value.Set.Lives[p.SecondClient!], lives[p.SecondClient!]),
                !ReferenceEquals(change.Value.Set.Lives[p.First], lives[p.First]), change.Value.Fresh.Count);
            await change.Value.Set.DisposeAsync();
        });

        Assert.Equal((true, true, 1), after);
    }

    // Review 2026-11-27: adding the second server made every row new: the ticks of the check and the counts of the limits were lost.
    [Fact]
    public void Ticks_of_the_check_and_limits_out_stay_when_a_server_is_added()
    {
        (bool Ticked, int Times, bool Out) after = default;
        Run(async p =>
        {
            var a = Speed(p, "ST10Speed", second: false);
            Speed(p, "ST20Speed", second: true);
            var constraint = a.Attribute["Value"]!.Constraint.Append();
            constraint.Name = "Range";
            constraint.New_OrdinalType().RequiredMaxValue = "1000";
            await p.Plugin.FollowLimitsAsync();
            await Until(() => p.Plugin.LimitRows.Count == 1, 10);
            await p.Plugin.StartBindingCheckAsync();
            await Until(() => p.Plugin.CheckRows.Count == 1 && p.Plugin.CheckRows[0].Good, 20);
            p.Plugin.CheckRows[0].Checked = true;
            await AddSecondAsync(p);
            await Until(() => p.Plugin.CheckRows.Count == 2, 20);
            var row = p.Plugin.CheckRows.Single(r => r.Element == "Plant/ST10Speed");
            var limit = p.Plugin.LimitRows.Single();
            after = (row.Checked, limit.Times, limit.Out);
        }, both: false);

        Assert.Equal((true, 1, true), after);
    }

    // Review 2026-11-27: two PLCs of one type name themselves alike; the events must name the connection, and acknowledge go to it.
    [Fact]
    public void Events_name_the_connection_where_two_servers_name_themselves_alike()
    {
        string[] connected = [];
        string second = "";
        Run(async p =>
        {
            await Until(() => p.Plugin.EventServers.Count == 2, 10);
            second = p.Plugin.Connections[1].Name;
            connected = p.Plugin.Events.Rows.Where(r => r.Event == null).Select(r => r.Server).ToArray();
        }, secondName: "AMLOpcUa NodeSet server");

        Assert.Contains("(", second);
        Assert.Contains(second, connected);
    }

    // Review 2026-11-27: a server added while live values were starting was never followed.
    [Fact]
    public void A_server_added_while_live_values_start_is_followed()
    {
        string? second = null;
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            var b = Speed(p, "ST20Speed", second: true);
            p.Plugin.DuringLiveStart = () => AddSecondAsync(p);
            Click(p.Plugin.LiveButton);
            await Until(() => ValueOf(b) == "2222", 20);
            second = ValueOf(b);
        }, both: false);

        Assert.Equal("2222", second);
    }

    // Review 2026-11-27: one server failing stopped watching on every server.
    [Fact]
    public void One_server_failing_leaves_watching_on_the_others()
    {
        string? value = null;
        Run(async p =>
        {
            foreach (var server in new[] { 0, 1 })
            {
                (await SpeedNode(p.Plugin, server)).IsSelected = true;
                Click(p.Plugin.WatchButton);
                await Until(() => p.Plugin.WatchRows.Count == server + 1, 10);
            }
            p.Plugin.BeforeWatchSubscribe = c => ReferenceEquals(c, p.SecondClient) ? throw new InvalidOperationException("not answering") : Task.CompletedTask;
            var station = await Child(await Child(ServerNode(p.Plugin, 0), "MPS500"), "ST10_Distributing");
            (await Child(station, "StationNumber")).IsSelected = true;
            Click(p.Plugin.WatchButton);
            await Until(() => p.Plugin.WatchRows.Count == 3, 10);
            await Task.Delay(500);
            Assert.True((await p.First.WriteValueAsync(SwivelSpeed, "4444")).Good);
            await Until(() => p.Plugin.WatchRows[0].Value == "4444", 10);
            value = p.Plugin.WatchRows[0].Value;
        });

        Assert.Equal("4444", value);
    }

    // Review 2026-11-27: two unresolved bindings of the same path and reason were merged, with one server too.
    [Fact]
    public void Two_unresolved_bindings_are_two_rows()
    {
        int rows = 0;
        Run(async p =>
        {
            Broken(p);
            Broken(p);
            await p.Plugin.StartBindingCheckAsync();
            await Until(() => p.Plugin.CheckRows.Count > 0, 10);
            await Task.Delay(300);
            rows = p.Plugin.CheckRows.Count;
        }, both: false);

        Assert.Equal(2, rows);
    }
}
