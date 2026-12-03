using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 29, stage B (2026-11-29): the shells served live from the AAS window, the values read when asked.</summary>
public class AasLiveTests
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static void Run(Func<OpcUaPlugin, InternalElementType, Task> body, bool plant = true)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-aaslive-").FullName;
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
                    var station = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drilling");
                    var speed = station.InternalElement.Append("Speed");
                    speed.Attribute.Append("Value").AttributeDataType = "xs:double";
                    AnnexANodeId.Write(speed, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1167"));
                    plugin.DocumentLoaded(document);
                    plugin.ChangeSelectedObject(station);
                    if (plant)
                    {
                        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                        var url = plugin.PracticePlant!.EndpointUrl;
                        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, url);
                    }
                    await body(plugin, station);
                }
                finally
                {
                    await plugin.StopAasServerAsync();
                    await plugin.DisconnectAsync();
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string ValuesPath(InternalElementType station) =>
        $"/submodels/{AasApi.Encode($"urn:aml:{Uri.EscapeDataString(station.ID)}/sm/BoundValues")}/$value";

    [Fact]
    public void Served_live_the_values_are_read_when_asked()
    {
        (HttpStatusCode Status, string Body, string Addresses) seen = default;
        Run(async (plugin, station) =>
        {
            plugin.ShowAas = async w =>
            {
                await w.StartServingAsync(port: 0);
                var answer = await Http.GetAsync(plugin.AasServer!.Urls[0] + ValuesPath(station));
                seen = (answer.StatusCode, await answer.Content.ReadAsStringAsync(), w.AddressText);
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.Equal(HttpStatusCode.OK, seen.Status);
        Assert.True(JsonNode.Parse(seen.Body)!["Speed"]!.GetValue<double>() > 0);
        Assert.Contains("http://127.0.0.1:", seen.Addresses);
    }

    // 2026-11-30: the shells served carry the AIMC version chosen, and a window opened meanwhile shows it. Cleanup
    // 2026-12-01 (aas-live M1): while served, the choice is free for saving; the address says the version served.
    [Fact]
    public void Served_live_the_mapping_is_in_the_version_chosen_and_saving_may_take_the_other()
    {
        (string Aimc, bool Free, string Address, string Saved, AimcVersion Reopened) seen = ("", false, "", "", AimcVersion.V1_0);
        Run(async (plugin, station) =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"aimc-{Guid.NewGuid():N}.json");
            plugin.ShowAas = async w =>
            {
                w.Aimc = AimcVersion.V2_0;
                await w.StartServingAsync(port: 0);
                seen.Free = w.AimcEnabled;
                seen.Address = w.AddressText;
                var aimc = $"urn:aml:{Uri.EscapeDataString(station.ID)}/sm/AssetInterfacesMappingConfiguration";
                var json = await Http.GetStringAsync(plugin.AasServer!.Urls[0] + "/submodels/" + AasApi.Encode(aimc));
                seen.Aimc = (string)JsonNode.Parse(json)!["semanticId"]!["keys"]![0]!["value"]!;
                w.Aimc = AimcVersion.V1_0;
                w.WithValues = false;
                w.ChooseFile = () => file;
                await w.SaveAsync();
                seen.Saved = File.Exists(file)
                    ? (string)JsonNode.Parse(File.ReadAllText(file))!["submodels"]!.AsArray().First(s => (string?)s!["idShort"] == "AssetInterfacesMappingConfiguration")!["semanticId"]!["keys"]![0]!["value"]!
                    : "";
            };
            await plugin.ShowAasWindowAsync();
            plugin.ShowAas = w => { seen.Reopened = w.Aimc; return Task.CompletedTask; };
            await plugin.ShowAasWindowAsync();
            File.Delete(file);
        });

        Assert.Equal("https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/2/0/Submodel", seen.Aimc);
        Assert.True(seen.Free);
        Assert.Contains("AIMC 2.0", seen.Address);
        Assert.Equal("https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/1/0/Submodel", seen.Saved);
        Assert.Equal(AimcVersion.V2_0, seen.Reopened);
    }

    [Fact]
    public void Without_a_server_connected_serving_is_not_offered()
    {
        bool enabled = true;
        Run(async plugin =>
        {
            plugin.ShowAas = w => { enabled = w.ServeEnabled; return Task.CompletedTask; };
            await plugin.ShowAasWindowAsync();
        }, plant: false);

        Assert.False(enabled);
    }

    [Fact]
    public void An_element_removed_meanwhile_is_answered_as_unavailable()
    {
        HttpStatusCode status = default;
        Run(async (plugin, station) =>
        {
            plugin.ShowAas = async w =>
            {
                await w.StartServingAsync(port: 0);
                var path = ValuesPath(station);
                station.Remove();
                status = (await Http.GetAsync(plugin.AasServer!.Urls[0] + path)).StatusCode;
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
    }

    [Fact]
    public void Stopped_the_shells_are_no_longer_served()
    {
        (bool Running, Type? Failure) seen = default;
        Run(async (plugin, station) =>
        {
            plugin.ShowAas = async w =>
            {
                await w.StartServingAsync(port: 0);
                var url = plugin.AasServer!.Urls[0] + ValuesPath(station);
                await w.StopServingAsync();
                try { await Http.GetAsync(url); }
                catch (Exception ex) { seen.Failure = ex.GetType(); }
                seen.Running = plugin.AasServer != null;
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.False(seen.Running);
        Assert.Equal(typeof(HttpRequestException), seen.Failure);
    }

    // Review 2026-11-29 (I3): removed while the values were read, the element is not served from a detached node.
    [Fact]
    public void An_element_removed_while_its_values_are_read_is_answered_as_unavailable()
    {
        HttpStatusCode status = default;
        Run(async (plugin, station) =>
        {
            plugin.ShowAas = async w =>
            {
                await w.StartServingAsync(port: 0);
                plugin.AasValuesRead = () => station.Remove();
                status = (await Http.GetAsync(plugin.AasServer!.Urls[0] + ValuesPath(station))).StatusCode;
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
    }

    // Industry round P3: each request walked the whole document on the UI thread to build the shells.
    [Fact]
    public void Served_live_the_shells_take_from_the_document_again_only_after_it_changed()
    {
        (int First, int Again, int Changed, string Body) seen = default;
        Run(async (plugin, station) =>
        {
            plugin.ShowAas = async w =>
            {
                await w.StartServingAsync(port: 0);
                async Task<string> Ask()
                {
                    // Past the second in which requests share one build.
                    await Task.Delay(1200);
                    return await Http.GetStringAsync(plugin.AasServer!.Urls[0] + ValuesPath(station));
                }
                await Ask();
                var first = plugin.AasShellPlansMade;
                await Ask();
                var again = plugin.AasShellPlansMade;
                var gate = station.InternalElement.Append("Gate");
                gate.Attribute.Append("Value").AttributeDataType = "xs:double";
                AnnexANodeId.Write(gate, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1074"));
                var body = await Ask();
                seen = (first, again, plugin.AasShellPlansMade, body);
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.Equal((1, 1, 2), (seen.First, seen.Again, seen.Changed));
        Assert.Contains("Gate", seen.Body);
    }

    private static void Run(Func<OpcUaPlugin, Task> body, bool plant) => Run((p, _) => body(p), plant);
}
