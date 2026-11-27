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

    private sealed record Plant(OpcUaPlugin Plugin, UaClient First, NodeSetServerHost Second, string Pki);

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
                    plugin.DocumentLoaded(CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0));
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    second = await NodeSetServerHost.StartAsync(new[] { PlantNodeSet() },
                        new NodeSetServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "second"), Instance = "ST20" });
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var first = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(first, url);
                    await body(new Plant(plugin, first, second, pki));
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
}
