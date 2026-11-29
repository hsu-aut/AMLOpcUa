using System.IO;
using System.IO.Packaging;
using System.Text.Json.Nodes;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 29, stage A (2026-11-29): Server › More › Asset Administration Shell…</summary>
public class AasWindowTests
{
    private static void Run(Func<OpcUaPlugin, InternalElementType, string, Task> body, bool plant = false)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-aas-").FullName;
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
                    var line = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
                    foreach (var (station, part, node) in new[] { ("Drilling", "Speed", "1167"), ("Sorting", "Gate", "1074") })
                    {
                        var e = line.InternalElement.Append(station).InternalElement.Append(part);
                        e.Attribute.Append("Value").AttributeDataType = "xs:double";
                        AnnexANodeId.Write(e, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, node));
                    }
                    plugin.DocumentLoaded(document);
                    plugin.ChangeSelectedObject(line);
                    if (plant)
                    {
                        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                        var url = plugin.PracticePlant!.EndpointUrl;
                        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, url);
                    }
                    await body(plugin, line, pki);
                }
                finally
                {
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

    private static JsonObject FromAasx(string path)
    {
        using var package = Package.Open(path, FileMode.Open, FileAccess.Read);
        using var reader = new StreamReader(package.GetPart(new Uri("/aasx/data.json", UriKind.Relative)).GetStream());
        return (JsonObject)JsonNode.Parse(reader.ReadToEnd())!;
    }

    [Fact]
    public void A_line_is_saved_as_an_AASX_with_a_shell_per_station()
    {
        (bool PerChild, int Shells, string Message) seen = default;
        Run(async (plugin, _, pki) =>
        {
            var aasx = Path.Combine(pki, "line.aasx");
            plugin.ShowAas = async w =>
            {
                w.ChooseFile = () => aasx;
                var perChild = w.PerChild;
                await w.SaveAsync();
                seen = (perChild, File.Exists(aasx) ? FromAasx(aasx)["assetAdministrationShells"]!.AsArray().Count : 0, w.MessageText);
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.True(seen.PerChild);
        Assert.Equal(2, seen.Shells);
        Assert.Contains("2 shell(s)", seen.Message);
    }

    [Fact]
    public void With_the_plant_connected_its_endpoint_and_the_values_read_now_are_in_it()
    {
        (string Json, string Url, bool Offered) seen = default;
        Run(async (plugin, _, pki) =>
        {
            var json = Path.Combine(pki, "line.json");
            plugin.ShowAas = async w =>
            {
                w.ChooseFile = () => json;
                seen.Offered = w.WithValues;
                await w.SaveAsync();
                seen = (File.Exists(json) ? File.ReadAllText(json) : "", plugin.PracticePlant!.EndpointUrl, seen.Offered);
            };
            await plugin.ShowAasWindowAsync();
        }, plant: true);

        Assert.True(seen.Offered);
        Assert.Contains(seen.Url, seen.Json);
        var values = JsonNode.Parse(seen.Json)!["submodels"]!.AsArray().First(s => (string?)s!["idShort"] == "BoundValues")!;
        Assert.NotNull(values["submodelElements"]![0]!["value"]);
    }

    [Fact]
    public void What_could_not_be_done_as_asked_is_said()
    {
        string message = "";
        Run(async (plugin, line, pki) =>
        {
            var belt = line.InternalElement["Sorting"]!.InternalElement.Append("Belt");
            belt.Attribute.Append("Value");
            AnnexANodeId.Write(belt, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1200", "urn:other:PLC"));
            plugin.ShowAas = async w =>
            {
                w.ChooseFile = () => Path.Combine(pki, "line.aasx");
                await w.SaveAsync();
                message = w.MessageText;
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.Contains("urn:other:PLC", message);
    }

    [Fact]
    public void A_second_click_while_reading_starts_nothing()
    {
        int asked = 0;
        Run(async (plugin, _, pki) =>
        {
            plugin.ShowAas = async w =>
            {
                w.ChooseFile = () => { asked++; return Path.Combine(pki, "line.aasx"); };
                await Task.WhenAll(w.SaveAsync(), w.SaveAsync());
            };
            await plugin.ShowAasWindowAsync();
        }, plant: true);

        Assert.Equal(1, asked);
    }

    // Review 2026-11-29 (I2): an element with nothing bound below it gives no file, and it is said.
    [Fact]
    public void Nothing_bound_nothing_is_saved_and_it_is_said()
    {
        (bool Saved, string Message) seen = default;
        Run(async (plugin, line, pki) =>
        {
            var store = line.InternalElement.Append("Store");
            plugin.ChangeSelectedObject(store);
            var aasx = Path.Combine(pki, "store.aasx");
            plugin.ShowAas = async w =>
            {
                w.ChooseFile = () => aasx;
                await w.SaveAsync();
                seen = (File.Exists(aasx), w.MessageText);
            };
            await plugin.ShowAasWindowAsync();
        });

        Assert.False(seen.Saved);
        Assert.Contains("No value below Store is bound", seen.Message);
    }
}
