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
/// Several servers at once, step 4 (2026-11-28): the commands that act on one whole server (Bind
/// model, Bind from signal list, Write model values, Save bindings as table, Check server, Types of
/// the server) take the server of the node selected; with several servers and none selected they
/// ask which one, and act on that one alone.
/// </summary>
public class SeveralServersCommandsTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");

    private sealed record Plant(OpcUaPlugin Plugin, CAEXDocument Document, NodeSetServerHost Second, string Pki);

    private static void Run(Func<Plant, Task> body, bool both = true)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-severalcommands-pki-").FullName;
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
                        new NodeSetServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "second"), Instance = "ST20" });
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var first = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(first, url);
                    if (both)
                    {
                        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = second.EndpointUrl, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, second.EndpointUrl);
                    }
                    await body(new Plant(plugin, document, second, pki));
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

    /// <summary>An element bound to the speed of the first server (ST10) or the second (ST20).</summary>
    private static InternalElementType Speed(Plant p, string name, bool second)
    {
        var element = p.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append(name);
        AnnexANodeId.Write(element, SwivelSpeed with { ServerUri = second ? "urn:AMLOpcUa:ST20" : OwnApplicationUris.NodeSetServer });
        element.Attribute.Append("Value").AttributeDataType = "xs:double";
        return element;
    }

    private static TreeViewItem ServerNode(OpcUaPlugin plugin, int index) =>
        plugin.AddressTree.Items.OfType<TreeViewItem>().Where(i => i.Tag is not UaBrowseItem).ElementAt(index);

    /// <summary>Saves the bindings as table into a file of the test's own; its text, or null when nothing was saved.</summary>
    private static async Task<string?> TableAsync(Plant p)
    {
        var path = Path.Combine(p.Pki, "table.csv");
        if (File.Exists(path)) File.Delete(path);
        p.Plugin.ChooseBindingTable = () => path;
        await p.Plugin.SaveBindingTableAsync();
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    [Fact]
    public void With_several_servers_and_no_node_selected_a_command_asks_which_server()
    {
        (IReadOnlyList<string> Offered, string? Table) seen = ([], null);
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            Speed(p, "ST20Speed", second: true);
            IReadOnlyList<string> offered = [];
            p.Plugin.ChooseServer = names => { offered = names; return 1; };
            var table = await TableAsync(p);
            seen = (offered, table);
        });

        Assert.Equal(2, seen.Offered.Count);
        Assert.Contains("AMLOpcUa ST20", seen.Offered[1]);
        Assert.Contains("ST20Speed", seen.Table);
        Assert.DoesNotContain("ST10Speed", seen.Table);
    }

    [Fact]
    public void A_command_takes_the_server_of_the_node_selected_without_asking()
    {
        (bool Asked, string? Table) seen = default;
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            Speed(p, "ST20Speed", second: true);
            var asked = false;
            p.Plugin.ChooseServer = _ => { asked = true; return 0; };
            ServerNode(p.Plugin, 1).IsSelected = true;
            var table = await TableAsync(p);
            seen = (asked, table);
        });

        Assert.False(seen.Asked);
        Assert.Contains("ST20Speed", seen.Table);
        Assert.DoesNotContain("ST10Speed", seen.Table);
    }

    [Fact]
    public void Cancelling_the_choice_of_server_runs_nothing()
    {
        var chosenFile = false;
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            p.Plugin.ChooseServer = _ => null;
            p.Plugin.ChooseBindingTable = () => { chosenFile = true; return null; };
            await p.Plugin.SaveBindingTableAsync();
        });

        Assert.False(chosenFile);
    }

    [Fact]
    public void With_one_server_no_server_is_asked()
    {
        (bool Asked, string? Table) seen = default;
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            var asked = false;
            p.Plugin.ChooseServer = _ => { asked = true; return 0; };
            var table = await TableAsync(p);
            seen = (asked, table);
        }, both: false);

        Assert.False(seen.Asked);
        Assert.Contains("ST10Speed", seen.Table);
    }

    [Fact]
    public void Write_model_values_compares_with_the_server_chosen_alone()
    {
        string[] rows = [];
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false).Attribute["Value"]!.Value = "10";
            Speed(p, "ST20Speed", second: true).Attribute["Value"]!.Value = "20";
            p.Plugin.ChooseServer = _ => 1;
            p.Plugin.ShowModelValues = w =>
            {
                rows = w.Items.Select(i => i.Row.What).ToArray();
                return Task.CompletedTask;
            };
            await p.Plugin.WriteModelValuesAsync();
        });

        Assert.Equal(new[] { "ST20Speed" }, rows);
    }

    // Stage 2, deferred: "bound to this server" did not say which, with several.
    [Fact]
    public void With_several_servers_the_status_names_the_server_nothing_is_bound_to()
    {
        string status = "";
        Run(async p =>
        {
            Speed(p, "ST10Speed", second: false);
            p.Plugin.ChooseServer = _ => 1;
            await TableAsync(p);
            status = p.Plugin.StatusText.Text;
        });

        Assert.Equal("No value of the document is bound to AMLOpcUa ST20.", status);
    }

    // Review 2026-11-28 (I2): Instances of a type and Load kept selection took the first server silently.
    [Fact]
    public void Instances_of_a_type_asks_which_server_without_a_node_selected()
    {
        var asked = false;
        Run(async p =>
        {
            p.Plugin.ChooseServer = _ => { asked = true; return null; };
            await p.Plugin.InstancesOfAsync();
        });

        Assert.True(asked);
    }

    [Fact]
    public void Load_kept_selection_asks_which_server_and_names_it()
    {
        string status = "";
        Run(async p =>
        {
            await Task.Yield();
            p.Plugin.ChooseServer = _ => 1;
            p.Plugin.LoadSelection();
            status = p.Plugin.StatusText.Text;
        });

        Assert.Contains("keeps no selection for AMLOpcUa ST20", status);
    }
}
