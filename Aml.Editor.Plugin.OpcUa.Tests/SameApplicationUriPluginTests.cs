using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Industry round P2b: two PLCs of a series, loaded from one TIA Portal project, give their OPC UA servers the
/// same ApplicationUri. The second was refused as "already connected". Both are connected now; the bindings,
/// which name a server by its ApplicationUri, go to the first only, and the plugin says so and how to fix it.
/// </summary>
[Trait("Speed", "Slow")]
public class SameApplicationUriPluginTests
{
    private const string Uri = "urn:plc:press-line";

    private static string PlantNodeSet()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AMLOpcUa.sln")))
                return Path.Combine(dir.FullName, "examples", "mps500", "MPS500.NodeSet2.xml");
        throw new DirectoryNotFoundException("AMLOpcUa.sln was not found above the test folder.");
    }

    /// <summary>Two servers with the same ApplicationUri, the plugin, and how the question about the bindings is answered.</summary>
    private static void WithTwins(Func<OpcUaPlugin, Func<NodeSetServerHost, Task<UaClient>>, NodeSetServerHost, NodeSetServerHost, Task> act)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-twins-").FullName;
        var german = L.German;
        L.German = false;
        try
        {
            OnUiThread(async () =>
            {
                await using var one = await NodeSetServerHost.StartAsync(new[] { PlantNodeSet() },
                    new NodeSetServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "one"), ApplicationUri = Uri });
                await using var two = await NodeSetServerHost.StartAsync(new[] { PlantNodeSet() },
                    new NodeSetServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "two"), ApplicationUri = Uri });
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                try
                {
                    window.Show();
                    plugin.DocumentLoaded(CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0));
                    async Task<UaClient> Connect(NodeSetServerHost host)
                    {
                        var client = await UaClient.ConnectAsync(new UaConnectOptions
                        {
                            EndpointUrl = host.EndpointUrl, UseSecurity = false, PkiRoot = Path.Combine(pki, "client"),
                        });
                        await plugin.AttachClientAsync(client, host.EndpointUrl);
                        return client;
                    }
                    await act(plugin, Connect, one, two);
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            L.German = german;
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Two_servers_with_the_same_ApplicationUri_are_both_connected_and_the_first_takes_the_bindings()
    {
        int connections = 0;
        string status = "", afterLeft = "", write = "";
        string? asked = null;
        (bool First, bool Second) serves = default;
        bool secondAfterFirstLeft = true;
        WithTwins(async (plugin, connect, one, two) =>
        {
            plugin.AskTwinOwner = question => { asked = question; return false; };
            var first = await connect(one);
            var second = await connect(two);
            connections = plugin.Connections.Count;
            status = plugin.StatusText.Text;
            serves = (first.Serves(Uri), second.Serves(Uri));

            // The first leaves: its bindings are not handed to the other without asking (review of P2b, I1).
            await plugin.DisconnectAsync(first);
            secondAfterFirstLeft = second.Serves(Uri);
            afterLeft = plugin.StatusText.Text;
            // Writing the model's values to the twin not chosen is refused with a plain text.
            await plugin.WriteModelValuesAsync();
            write = plugin.StatusText.Text;
        });

        Assert.Equal(2, connections);
        Assert.Contains($"both call themselves {Uri}", status);
        Assert.Contains("Give the PLCs different application names", status);
        Assert.Equal((true, false), serves);
        Assert.NotNull(asked);
        Assert.False(secondAfterFirstLeft);
        Assert.Contains($"Values bound to {Uri} go to no server now", afterLeft);
        // Alone now: what is said fits that the other left and the values were not given to this one (final review, M6).
        Assert.Contains("were not given to it when the server that held them was disconnected", write);
    }

    [Fact]
    public void The_twin_takes_the_bindings_only_when_the_user_says_so_and_keeps_them_when_the_first_comes_back()
    {
        string afterLeft = "";
        bool secondAfterFirstLeft = false;
        (bool First, bool Second) afterBack = default;
        WithTwins(async (plugin, connect, one, two) =>
        {
            plugin.AskTwinOwner = _ => true;
            var first = await connect(one);
            var second = await connect(two);
            await plugin.DisconnectAsync(first);
            secondAfterFirstLeft = second.Serves(Uri);
            afterLeft = plugin.StatusText.Text;
            // The first connected again: the one chosen keeps the bindings, the first does not take them back unasked.
            var again = await connect(one);
            afterBack = (again.Serves(Uri), second.Serves(Uri));
        });

        Assert.True(secondAfterFirstLeft);
        Assert.Contains($"Values bound to {Uri} now go to", afterLeft);
        Assert.Equal((false, true), afterBack);
    }

    [Theory]
    // The same address: one server.
    [InlineData("opc.tcp://a:4840", "urn:x", null, "opc.tcp://a:4840/", "urn:x", null, true)]
    // The same ApplicationUri and certificate at two addresses: one server reached by two names.
    [InlineData("opc.tcp://a:4840", "urn:x", "AB", "opc.tcp://b:4840", "urn:x", "AB", true)]
    // Certificates differ: two machines of a series.
    [InlineData("opc.tcp://a:4840", "urn:x", "AB", "opc.tcp://b:4840", "urn:x", "CD", false)]
    // A certificate not known on one side, two addresses: two servers, not one (review of P2b, I1).
    [InlineData("opc.tcp://a:4840", "urn:x", null, "opc.tcp://b:4840", "urn:x", null, false)]
    [InlineData("opc.tcp://a:4840", "urn:x", "AB", "opc.tcp://b:4840", "urn:x", null, false)]
    public void Two_connections_are_one_server_only_by_address_or_by_the_same_known_certificate(
        string urlA, string uriA, string? shaA, string urlB, string uriB, string? shaB, bool same) =>
        Assert.Equal(same, OpcUaPlugin.SameServer(urlA, uriA, shaA, urlB, uriB, shaB));
}
