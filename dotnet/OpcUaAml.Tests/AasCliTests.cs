using System.IO.Compression;
using System.Text.Json.Nodes;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// uaaml aas (2026-12-01, for the SoftwareX paper's example): the shells of the bindings below an element, written
/// without the editor, as the plugin's Asset Administration Shell window writes them.
/// </summary>
[Trait("Speed", "Slow")]
public class AasCliTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";

    /// <summary>Plant/ProcessingStation/Drill/SpindleSpeed bound to the practice plant's spindle speed (i=1167).</summary>
    private static CAEXDocument Station()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("ProcessingStation");
        var speed = station.InternalElement.Append("Drill").InternalElement.Append("SpindleSpeed");
        speed.Attribute.Append("Value").AttributeDataType = "xs:double";
        speed.Attribute["Value"]!.Value = "1450";
        AnnexANodeId.Write(speed, new UaNodeAddress(Mps500, UaIdType.Numeric, "1167"));
        return doc;
    }

    private static async Task<NodeSetServerHost> PracticePlantAsync(string pki) =>
        await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = Uaaml.FreePort(), PkiRoot = Path.Combine(pki, "server") });

    private static JsonObject Environment(string file) =>
        file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? (JsonObject)JsonNode.Parse(File.ReadAllText(file))!
            : (JsonObject)JsonNode.Parse(new StreamReader(ZipFile.OpenRead(file).GetEntry("aasx/data.json")!.Open()).ReadToEnd())!;

    private static JsonObject Submodel(JsonObject env, string idShort) =>
        (JsonObject)env["submodels"]!.AsArray().First(s => (string?)s!["idShort"] == idShort)!;

    private static string Semantic(JsonObject element) => (string)element["semanticId"]!["keys"]![0]!["value"]!;

    [Fact]
    public async Task With_an_endpoint_the_values_are_read_and_the_server_named()
    {
        using var uaaml = new Uaaml();
        await using var plant = await PracticePlantAsync(uaaml.Folder);
        var doc = uaaml.Save(Station());
        var aasx = Path.Combine(uaaml.Folder, "station.aasx");

        var run = await uaaml.RunAsync("aas", plant.EndpointUrl, doc, "--element", "Plant/ProcessingStation", "-o", aasx, "--insecure", "--accept");

        Assert.True(run.Exit == 0, run.Out + run.Error);
        var env = Environment(aasx);
        Assert.Equal("https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/1/0/Submodel", Semantic(Submodel(env, "AssetInterfacesMappingConfiguration")));
        var aid = Submodel(env, "AssetInterfacesDescription").ToJsonString();
        Assert.Contains(plant.EndpointUrl, aid);
        Assert.Contains("nosec_sc", aid);
        var value = (string?)Submodel(env, "BoundValues")["submodelElements"]![0]!["value"];
        Assert.NotNull(value);
        Assert.Contains("1 shell(s), 1 binding(s)", run.Out);
    }

    [Fact]
    public async Task Without_an_endpoint_the_document_values_are_written_as_AIMC_2_0_JSON()
    {
        using var uaaml = new Uaaml();
        var doc = uaaml.Save(Station());
        var json = Path.Combine(uaaml.Folder, "station.json");

        var run = await uaaml.RunAsync("aas", doc, "--element", "Plant/ProcessingStation", "--aimc", "2.0", "-o", json);

        Assert.True(run.Exit == 0, run.Out + run.Error);
        var env = Environment(json);
        Assert.Equal("https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/2/0/Submodel", Semantic(Submodel(env, "AssetInterfacesMappingConfiguration")));
        Assert.Equal("1450", (string?)Submodel(env, "BoundValues")["submodelElements"]![0]!["value"]);
        // No server connected: the base is not known, and it is said.
        Assert.Contains("note:", run.Error);
    }

    [Fact]
    public async Task An_element_not_in_the_document_or_an_unknown_version_is_refused()
    {
        using var uaaml = new Uaaml();
        var doc = uaaml.Save(Station());

        var missing = await uaaml.RunAsync("aas", doc, "--element", "Plant/Nowhere", "-o", Path.Combine(uaaml.Folder, "x.aasx"));
        var version = await uaaml.RunAsync("aas", doc, "--element", "Plant/ProcessingStation", "--aimc", "3.0", "-o", Path.Combine(uaaml.Folder, "y.aasx"));

        Assert.NotEqual(0, missing.Exit);
        Assert.Contains("Plant/Nowhere", missing.Error);
        Assert.NotEqual(0, version.Exit);
        Assert.Contains("--aimc", version.Error);
    }

    // Review 2026-12-01 (M9, M11): connection options without an endpoint are refused, not passed over; bindings that are
    // there but cannot be written (an alias, no server to resolve it) are said as such, not as "nothing bound".
    [Fact]
    public async Task Connection_options_need_an_endpoint_and_dropped_bindings_are_named_as_such()
    {
        using var uaaml = new Uaaml();
        var doc = Station();
        var belt = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["ProcessingStation"]!.InternalElement.Append("Belt");
        belt.Attribute.Append("Value").AttributeDataType = "xs:double";
        belt.Attribute.Append(AnnexANodeId.AttributeName).Attribute.Append("Alias").Attribute.Append("AliasName").Value = "BeltSpeed";
        var file = uaaml.Save(doc);

        var insecure = await uaaml.RunAsync("aas", file, "--element", "Plant/ProcessingStation", "--insecure", "-o", Path.Combine(uaaml.Folder, "a.aasx"));
        var dropped = await uaaml.RunAsync("aas", file, "--element", "Plant/ProcessingStation/Belt", "-o", Path.Combine(uaaml.Folder, "b.aasx"));

        Assert.NotEqual(0, insecure.Exit);
        Assert.Contains("--insecure", insecure.Error);
        Assert.NotEqual(0, dropped.Exit);
        Assert.Contains("notes above", dropped.Error);
        Assert.False(File.Exists(Path.Combine(uaaml.Folder, "b.aasx")));
    }
}
