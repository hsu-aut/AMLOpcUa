using System.IO;
using System.Net.Http;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 26 (2026-11-29): Server › More › Live values as a web page…</summary>
public class LivePageTests
{
    private static void Run(Func<OpcUaPlugin, CAEXDocument, Task> body, bool plant)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-livepage-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 1000, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    var speed = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drill").InternalElement.Append("SpindleSpeed");
                    speed.Attribute.Append("Value");
                    AnnexANodeId.Write(speed, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1167"));
                    plugin.DocumentLoaded(document);
                    if (plant)
                    {
                        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                        var url = plugin.PracticePlant!.EndpointUrl;
                        await plugin.AttachClientAsync(await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") }), url);
                    }
                    await body(plugin, document);
                }
                finally
                {
                    await plugin.StopLivePageAsync();
                    await plugin.DisconnectAsync();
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

    // The page's values are read off the UI thread's document, while the UI thread itself waits
    // for nothing: the request is answered by the server's own thread.
    private static Task<string> Get(string url) => Task.Run(async () =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        return await http.GetStringAsync(url);
    });

    [Fact]
    public void The_page_shows_the_bound_values_of_the_document_from_the_plant()
    {
        string json = "", page = "";
        Run(async (plugin, _) =>
        {
            var server = await plugin.StartLivePageAsync(0, network: false);
            page = await Get(server.Urls[0]);
            json = await Get($"http://127.0.0.1:{server.Port}/values?t={server.Token}");
        }, plant: true);

        Assert.Contains("<title>", page);
        var answer = BoundValueAnswer.Parse(json);
        Assert.Null(answer.Refused);
        var row = Assert.Single(answer.Values);
        Assert.Equal("Plant/Drill/SpindleSpeed", row.Path);
        Assert.False(string.IsNullOrEmpty(row.Value));
    }

    // Whole-branch review, M8: the page's problem lines follow the plugin's language, as its other texts do.
    [Fact]
    public void The_problem_lines_of_the_page_are_German_in_German()
    {
        var german = Aml.Editor.Plugin.OpcUa.Localization.L.German;
        Aml.Editor.Plugin.OpcUa.Localization.L.German = true;
        try
        {
            Assert.Equal("PLC1 antwortet nicht.", OpcUaPlugin.PageText("{0} does not answer.", ["PLC1"]));
            Assert.Equal("PLC1 hat nicht rechtzeitig geantwortet.", OpcUaPlugin.PageText("{0} did not answer in time.", ["PLC1"]));
        }
        finally { Aml.Editor.Plugin.OpcUa.Localization.L.German = german; }
    }

    [Fact]
    public void Without_a_server_the_page_says_so()
    {
        string json = "";
        Run(async (plugin, _) =>
        {
            var server = await plugin.StartLivePageAsync(0, network: false);
            json = await Get($"http://127.0.0.1:{server.Port}/values?t={server.Token}");
        }, plant: false);

        Assert.Equal("not connected", BoundValueAnswer.Parse(json).Refused);
    }

    [Fact]
    public void Stopped_or_with_the_plugin_closed_the_page_is_gone()
    {
        (bool AfterStop, bool AfterRelease) gone = default;
        Run(async (plugin, _) =>
        {
            var first = await plugin.StartLivePageAsync(0, network: false);
            await plugin.StopLivePageAsync();
            gone.AfterStop = await Refused(first.Urls[0]);
            var second = await plugin.StartLivePageAsync(0, network: false);
            plugin.ApplicationClose();
            await Task.Delay(500);
            gone.AfterRelease = await Refused(second.Urls[0]);
        }, plant: false);

        Assert.Equal((true, true), gone);

        static async Task<bool> Refused(string url)
        {
            try { await Get(url); return false; }
            catch (HttpRequestException) { return true; }
        }
    }

    [Fact]
    public void The_window_starts_it_and_shows_its_address()
    {
        (string Before, string After, bool Running) seen = default;
        Run(async (plugin, _) =>
        {
            plugin.ShowLivePage = async w =>
            {
                seen.Before = w.AddressText;
                await w.StartAsync();
                seen.After = w.AddressText;
                seen.Running = plugin.LivePage != null;
            };
            await plugin.ShowLivePageWindowAsync();
        }, plant: false);

        Assert.DoesNotContain("http://", seen.Before);
        Assert.Contains("http://127.0.0.1:", seen.After);
        Assert.True(seen.Running);
    }

    // Review 2026-11-29 (I1): closing the plugin while the page runs does not stall the editor.
    [Fact]
    public void Closing_the_plugin_with_the_page_running_is_quick()
    {
        TimeSpan took = default;
        Run(async (plugin, _) =>
        {
            await plugin.StartLivePageAsync(0, network: false);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            plugin.ApplicationClose();
            took = watch.Elapsed;
        }, plant: false);

        Assert.True(took < TimeSpan.FromSeconds(1), took.ToString());
    }

    // Review 2026-11-29 (I5): a restart at a port that is taken keeps the page that runs, and the window says so.
    [Fact]
    public void A_restart_at_a_taken_port_keeps_the_running_page()
    {
        (int Before, int? After, string Address) seen = default;
        var taken = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        taken.Start();
        try
        {
            Run(async (plugin, _) =>
            {
                var running = await plugin.StartLivePageAsync(0, network: false);
                plugin.ShowLivePage = async w =>
                {
                    w.PortText = ((System.Net.IPEndPoint)taken.LocalEndpoint).Port.ToString();
                    await w.StartAsync();
                    seen = (running.Port, plugin.LivePage?.Port, w.AddressText);
                };
                await plugin.ShowLivePageWindowAsync();
            }, plant: false);
        }
        finally { taken.Stop(); }

        Assert.Equal(seen.Before, seen.After);
        Assert.Contains($":{seen.Before}/", seen.Address);
    }
}
