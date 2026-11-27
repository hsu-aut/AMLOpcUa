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
/// Several servers at once, step 1 (2026-11-27): the practice plant and a second NodeSet
/// server of its own name. One connection looks as before; a second one gets a dot in the
/// connection band and a node of its own in the address space; a node shows and acts on its
/// own server; one server is disconnected alone, Disconnect ends them all.
/// </summary>
public class SeveralServersPluginTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");

    private sealed record Plant(OpcUaPlugin Plugin, UaClient First, NodeSetServerHost Second, string Pki, CAEXDocument Document);

    private static void Run(Func<Plant, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-several-pki-").FullName;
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
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    second = await NodeSetServerHost.StartAsync(new[] { PlantNodeSet() },
                        new NodeSetServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "second"), Instance = "ST20" });
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var first = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(first, url);
                    await body(new Plant(plugin, first, second, pki, document));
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

    private static async Task<UaClient> AddSecondAsync(Plant p)
    {
        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = p.Second.EndpointUrl, UseSecurity = false, PkiRoot = Path.Combine(p.Pki, "client") });
        await p.Plugin.AttachClientAsync(client, p.Second.EndpointUrl);
        return client;
    }

    /// <summary>The text shown in the details' Value row, or null.</summary>
    private static string? ValueShown(OpcUaPlugin plugin)
    {
        var label = plugin.NodeDetails.Children.OfType<TextBlock>().FirstOrDefault(t => t.Text == "Value");
        if (label == null) return null;
        var row = Grid.GetRow(label);
        var cell = plugin.NodeDetails.Children.OfType<DockPanel>().FirstOrDefault(c => Grid.GetRow(c) == row);
        return cell?.Children.OfType<TextBlock>().LastOrDefault()?.Text;
    }

    private static TreeViewItem ServerNode(OpcUaPlugin plugin, int index) =>
        plugin.AddressTree.Items.OfType<TreeViewItem>().Where(i => i.Tag is not UaBrowseItem).ElementAt(index);

    [Fact]
    public void One_server_looks_as_before()
    {
        (bool Plain, Visibility Bar, Visibility Add, int Connections) seen = default;
        Run(p =>
        {
            seen = (p.Plugin.AddressTree.Items.OfType<TreeViewItem>().Any(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" }),
                p.Plugin.ConnectionsBar.Visibility, p.Plugin.AddServerButton.Visibility, p.Plugin.Connections.Count);
            return Task.CompletedTask;
        });

        Assert.Equal((true, Visibility.Collapsed, Visibility.Visible, 1), seen);
    }

    [Fact]
    public void A_second_server_gets_a_dot_and_a_node_of_its_own()
    {
        (int Top, int Dots, Visibility Bar, string State) seen = default;
        string[] names = [];
        Run(async p =>
        {
            await AddSecondAsync(p);
            var top = p.Plugin.AddressTree.Items.OfType<TreeViewItem>().ToList();
            names = top.Select(i => System.Windows.Automation.AutomationProperties.GetName(i)).ToArray();
            seen = (top.Count, p.Plugin.ConnectionsBar.Children.Count, p.Plugin.ConnectionsBar.Visibility, p.Plugin.ServerStateText.Text);
        });

        Assert.Equal((2, 2, Visibility.Visible), (seen.Top, seen.Dots, seen.Bar));
        Assert.StartsWith("Connected to 2 servers", seen.State);
        Assert.Equal(["AMLOpcUa NodeSet server", "AMLOpcUa ST20"], names);
    }

    [Fact]
    public void A_node_shows_the_value_of_its_own_server()
    {
        string? first = null, second = null;
        UaClient? current = null, other = null;
        Run(async p =>
        {
            // The speed holds still once a client wrote it.
            Assert.True((await p.First.WriteValueAsync(SwivelSpeed, "1111")).Good);
            var client = await AddSecondAsync(p);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "2222")).Good);

            async Task<string?> Shown(int server)
            {
                var station = await Child(await Child(ServerNode(p.Plugin, server), "MPS500"), "ST10_Distributing");
                (await Child(await Child(await Child(station, "MD_Transfer_arm"), "DV_Swivel_drive"), "Speed")).IsSelected = true;
                await Until(() => ValueShown(p.Plugin) is { } v && v != "…", 10);
                return ValueShown(p.Plugin);
            }
            second = await Shown(1);
            current = p.Plugin.CurrentClient;
            other = client;
            first = await Shown(0);
        });

        Assert.Equal("2222", second);
        Assert.Same(other, current);
        Assert.Equal("1111", first);
    }

    [Fact]
    public void A_server_disconnected_alone_leaves_the_other_as_before()
    {
        (int Connections, Visibility Bar, bool Plain, bool Kept) after = default;
        Run(async p =>
        {
            var client = await AddSecondAsync(p);
            await p.Plugin.DisconnectAsync(client);
            after = (p.Plugin.Connections.Count, p.Plugin.ConnectionsBar.Visibility,
                p.Plugin.AddressTree.Items.OfType<TreeViewItem>().Any(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" }),
                ReferenceEquals(p.Plugin.CurrentClient, p.First));
        });

        Assert.Equal((1, Visibility.Collapsed, true, true), after);
    }

    [Fact]
    public void Disconnect_ends_every_connection()
    {
        (int Connections, string State) after = default;
        Run(async p =>
        {
            await AddSecondAsync(p);
            await p.Plugin.DisconnectAsync();
            after = (p.Plugin.Connections.Count, p.Plugin.ServerStateText.Text);
        });

        Assert.Equal((0, "Not connected"), after);
    }

    [Fact]
    public void The_same_server_twice_is_refused()
    {
        (int Connections, string Status) after = default;
        Run(async p =>
        {
            var url = p.Plugin.PracticePlant!.EndpointUrl;
            var again = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(p.Pki, "client") });
            await p.Plugin.AttachClientAsync(again, url);
            after = (p.Plugin.Connections.Count, p.Plugin.StatusText.Text);
        });

        Assert.Equal(1, after.Connections);
        Assert.StartsWith("Already connected to AMLOpcUa NodeSet server", after.Status);
    }

    [Fact]
    public void Add_server_connects_the_address_given_in_its_window()
    {
        (int Connections, string? Uri) after = default;
        Run(async p =>
        {
            p.Plugin.ShowAddServer = w =>
            {
                w.Address.Text = p.Second.EndpointUrl;
                w.Secure.IsChecked = false;
                return true;
            };
            await p.Plugin.AddServerAsync();
            after = (p.Plugin.Connections.Count, p.Plugin.Connections.Last().Client.ServerUri);
        });

        Assert.Equal((2, "urn:AMLOpcUa:ST20"), after);
    }

    [Fact]
    public void Values_live_and_watched_stay_with_the_first_server_in_this_step()
    {
        bool watchable = true;
        Run(async p =>
        {
            await AddSecondAsync(p);
            var station = await Child(await Child(ServerNode(p.Plugin, 1), "MPS500"), "ST10_Distributing");
            (await Child(station, "StationNumber")).IsSelected = true;
            await Task.Delay(200);
            watchable = p.Plugin.WatchButton.IsEnabled;
        });

        Assert.False(watchable);
    }

    private static InternalElementType BoundSpeed(Plant p, UaNodeAddress address)
    {
        var document = p.Document;
        var ih = document.CAEXFile.InstanceHierarchy["Plant"] ?? document.CAEXFile.InstanceHierarchy.Append("Plant");
        var element = ih.InternalElement.Append("Speed");
        AnnexANodeId.Write(element, address);
        element.Attribute.Append("Value").AttributeDataType = "xs:double";
        return element;
    }

    private static async Task<TreeViewItem> SpeedNode(OpcUaPlugin plugin, int server)
    {
        var station = await Child(await Child(ServerNode(plugin, server), "MPS500"), "ST10_Distributing");
        return await Child(await Child(await Child(station, "MD_Transfer_arm"), "DV_Swivel_drive"), "Speed");
    }

    private static bool Chained(TreeViewItem item) =>
        item.Header is StackPanel header && header.Children.OfType<TextBlock>().Any(t => t.Text == OpcUaPlugin.ChainGlyph && t.Visibility == Visibility.Visible);

    // Review 2026-11-27: a binding without a server name counted for every server, and Write model values wrote it into the selected one.
    [Fact]
    public void A_binding_without_a_server_name_belongs_to_no_server_while_two_are_connected()
    {
        (int One, int Two, bool Taken, int Again) bound = default;
        Run(async p =>
        {
            BoundSpeed(p, SwivelSpeed);
            p.Plugin.RefreshBound();
            var one = p.Plugin.BoundTo(SwivelSpeed).Count;
            var client = await AddSecondAsync(p);
            var two = p.Plugin.BoundTo(SwivelSpeed).Count;
            var taken = p.Plugin.Connections.Any(c => c.Client.TakesUnnamedBindings);
            await p.Plugin.DisconnectAsync(client);
            bound = (one, two, taken, p.Plugin.BoundTo(SwivelSpeed).Count);
        });

        Assert.Equal((1, 0, false, 1), bound);
    }

    // Review 2026-11-27: the marks and the menu of a node followed the server selected, not the node's.
    [Fact]
    public void The_marks_and_the_menu_of_a_node_are_those_of_its_own_server()
    {
        (bool First, bool Second) chained = default;
        (bool First, bool Second) unbind = default;
        Run(async p =>
        {
            BoundSpeed(p, SwivelSpeed with { ServerUri = p.First.ServerUri });
            await AddSecondAsync(p);
            var first = await SpeedNode(p.Plugin, 0);
            var second = await SpeedNode(p.Plugin, 1);
            first.IsSelected = true;
            p.Plugin.RefreshBound();
            chained = (Chained(first), Chained(second));
            bool Offers(TreeViewItem item)
            {
                item.ContextMenu!.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, item.ContextMenu));
                return item.ContextMenu.Items.OfType<MenuItem>().Any(m => m.Header is TextBlock { Text: var t } && t.StartsWith("Unbind", StringComparison.Ordinal));
            }
            unbind = (Offers(first), Offers(second));
        });

        Assert.Equal((true, false), chained);
        Assert.Equal((true, false), unbind);
    }

    // Review 2026-11-27: with values live, the details of a node of the second server showed the first server's value.
    [Fact]
    public void The_details_of_a_node_of_the_second_server_keep_its_value_while_values_are_live()
    {
        string? shown = null, written = null;
        Run(async p =>
        {
            Assert.True((await p.First.WriteValueAsync(SwivelSpeed, "1111")).Good);
            var element = BoundSpeed(p, SwivelSpeed with { ServerUri = p.First.ServerUri });
            var client = await AddSecondAsync(p);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "2222")).Good);
            Click(p.Plugin.LiveButton);
            await Until(() => p.Plugin.StatusText.Text.StartsWith("Live", StringComparison.Ordinal), 30);
            (await SpeedNode(p.Plugin, 1)).IsSelected = true;
            await Until(() => ValueShown(p.Plugin) == "2222", 10);
            Assert.True((await p.First.WriteValueAsync(SwivelSpeed, "3333")).Good);
            await Until(() => element.Attribute["Value"]!.Value == "3333", 10);
            await Task.Delay(300);
            (shown, written) = (ValueShown(p.Plugin), element.Attribute["Value"]!.Value);
        });

        Assert.Equal("3333", written);
        Assert.Equal("2222", shown);
    }

    // Review 2026-11-27: parts checked on one server were taken from the server selected.
    [Fact]
    public void Checked_parts_belong_to_one_server_and_are_taken_from_it()
    {
        (bool FirstBox, bool SecondBox, int Parts) afterSecond = default;
        UaClient? takenFrom = null, first = null;
        Run(async p =>
        {
            first = p.First;
            await AddSecondAsync(p);
            var a = await SpeedNode(p.Plugin, 0);
            var b = await SpeedNode(p.Plugin, 1);
            static CheckBox Box(TreeViewItem i) => ((StackPanel)i.Header).Children.OfType<CheckBox>().First();
            Box(a).IsChecked = true;
            var boxB = Box(b).IsChecked == true;
            b.IsSelected = true;
            takenFrom = p.Plugin.CheckedClient;
            Box(b).IsChecked = true;
            afterSecond = (Box(a).IsChecked == true, Box(b).IsChecked == true && !boxB, p.Plugin.CheckedParts);
        });

        Assert.Same(first, takenFrom);
        Assert.Equal((false, true, 1), afterSecond);
    }

    // Review 2026-11-27: the cross of a dot ended a server while a command was using it.
    [Fact]
    public void A_server_is_not_disconnected_while_the_plugin_is_busy()
    {
        int connections = 0;
        Run(async p =>
        {
            var client = await AddSecondAsync(p);
            p.Plugin.SetBusy(true, "Busy");
            await p.Plugin.DisconnectAsync(client);
            connections = p.Plugin.Connections.Count;
            p.Plugin.SetBusy(false, null);
        });

        Assert.Equal(2, connections);
    }

    // Review 2026-11-27: stopping the practice plant ended every connection, or none, after which server was selected.
    [Fact]
    public void Stopping_the_practice_plant_disconnects_it_alone()
    {
        string? left = null;
        Run(async p =>
        {
            await AddSecondAsync(p);
            (await SpeedNode(p.Plugin, 1)).IsSelected = true;
            await p.Plugin.StopPracticePlantAsync();
            left = string.Join(",", p.Plugin.Connections.Select(c => c.Client.ServerUri));
        });

        Assert.Equal("urn:AMLOpcUa:ST20", left);
    }

    // Review 2026-11-27: disconnecting the first server ended receiving events although they were on.
    [Fact]
    public void Disconnecting_the_first_server_receives_the_events_of_the_next()
    {
        (bool Before, bool After) receiving = default;
        Run(async p =>
        {
            await Until(() => p.Plugin.ReceivingEvents, 10);
            var before = p.Plugin.ReceivingEvents;
            await AddSecondAsync(p);
            await p.Plugin.DisconnectAsync(p.First);
            await Until(() => p.Plugin.ReceivingEvents, 10);
            receiving = (before, p.Plugin.ReceivingEvents);
        });

        Assert.Equal((true, true), receiving);
    }
}
