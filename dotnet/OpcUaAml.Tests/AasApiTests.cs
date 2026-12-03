using System.Text;
using System.Text.Json.Nodes;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Idea 29, stage B (2026-11-29): the shells answered as an AAS and a Submodel repository answers
/// reading (IDTA 01002, Part 2, HTTP/REST): ids base64url, idShortPaths, the value-only form, paging.
/// </summary>
public class AasApiTests
{
    private static readonly JsonObject Environment = Build();

    private static JsonObject Build()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var line = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
        line.ID = "line-1";
        foreach (var (station, part, node, type) in new[] { ("Drilling", "Speed", "1167", "xs:double"), ("Sorting", "Gate", "1074", "xs:boolean") })
        {
            var s = line.InternalElement.Append(station);
            s.ID = station.ToLowerInvariant();
            var e = s.InternalElement.Append(part);
            e.Attribute.Append("Value").AttributeDataType = type;
            AnnexANodeId.Write(e, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, node, "urn:plant"));
        }
        var speed = line.InternalElement["Drilling"]!.InternalElement["Speed"]!;
        var gate = line.InternalElement["Sorting"]!.InternalElement["Gate"]!;
        var values = new BoundValueAnswer
        {
            ReadAt = "2026-11-29T10:00:00+01:00",
            Values =
            [
                new BoundValueRow(speed.ID, "Plant/Line/Drilling/Speed", "Value", "Plant", "nsu=http://hsu-hh.de/UA/MPS500/;i=1167", "1450.5", null, "Good") { Key = speed.Node },
                new BoundValueRow(gate.ID, "Plant/Line/Sorting/Gate", "Value", "Plant", "nsu=http://hsu-hh.de/UA/MPS500/;i=1074", "true", null, "Good") { Key = gate.Node },
            ],
        };
        var result = AasExport.Build(doc, line, true, values, [new AasServer("Plant", "opc.tcp://plc:4840", false, "urn:plant")], AimcVersion.V2_0);
        AasOnePass.AssertSame(AasOnePass.Build(doc, line, true, values, [new AasServer("Plant", "opc.tcp://plc:4840", false, "urn:plant")], AimcVersion.V2_0), result);
        return result.Environment;
    }

    private static string B64(string id) => Convert.ToBase64String(Encoding.UTF8.GetBytes(id)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (int Status, JsonNode? Json) Get(string path, string? query = null)
    {
        var (status, json) = AasApi.Answer(Environment, "GET", path, query);
        return (status, JsonNode.Parse(json));
    }

    [Fact]
    public void All_shells_come_as_a_page()
    {
        var (status, json) = Get("/shells");

        Assert.Equal(200, status);
        Assert.Equal(["Drilling", "Sorting"], json!["result"]!.AsArray().Select(s => (string?)s!["idShort"]));
        Assert.NotNull(json["paging_metadata"]);
    }

    [Fact]
    public void A_shell_is_found_by_its_id_in_base64url()
    {
        var (status, json) = Get($"/shells/{B64("urn:aml:drilling/aas")}");

        Assert.Equal((200, "Drilling"), (status, (string?)json!["idShort"]));
    }

    [Fact]
    public void An_unknown_id_is_not_found_and_says_so()
    {
        var (status, json) = Get($"/shells/{B64("urn:nothing")}");

        Assert.Equal(404, status);
        Assert.Contains("urn:nothing", (string?)json!["messages"]![0]!["text"]);
    }

    // 2026-12-01, IDTA aas-test-engines 1.0.3 against Serve live: a level or extent that is no value Part 2 knows is a
    // bad request, not passed over; the ones it knows stay answered (deep, without blob values, as before).
    [Fact]
    public void A_level_or_extent_that_is_no_known_value_is_a_bad_request()
    {
        var sm = $"/submodels/{B64("urn:aml:drilling/sm/AssetInterfacesDescription")}";

        Assert.Equal(400, Get(sm, "level=%23%23%23").Item1);
        Assert.Equal(400, Get(sm + "/submodel-elements", "extent=nothing").Item1);
        Assert.Equal(400, Get("/shells", "level=everything").Item1);
        Assert.Equal(200, Get(sm, "level=core&extent=withoutBlobValue").Item1);
        Assert.Equal(200, Get(sm, "level=deep&extent=withBlobValue").Item1);
    }

    [Fact]
    public void An_id_that_is_no_base64url_is_a_bad_request()
    {
        Assert.Equal(400, Get("/shells/!!!").Status);
    }

    [Fact]
    public void The_references_of_a_shell_to_its_submodels()
    {
        var (status, json) = Get($"/shells/{B64("urn:aml:drilling/aas")}/submodel-refs");

        Assert.Equal(200, status);
        Assert.Equal(3, json!["result"]!.AsArray().Count);
    }

    [Fact]
    public void The_values_of_a_submodel_in_the_value_only_form()
    {
        var (status, json) = Get($"/submodels/{B64("urn:aml:drilling/sm/BoundValues")}/$value");

        Assert.Equal(200, status);
        Assert.Equal(1450.5, (double)json!["Speed"]!);
        Assert.True((bool)Get($"/submodels/{B64("urn:aml:sorting/sm/BoundValues")}/$value").Json!["Gate"]!);
    }

    [Fact]
    public void An_element_by_its_idShort_path_and_its_value()
    {
        var aid = B64("urn:aml:drilling/sm/AssetInterfacesDescription");
        const string href = "InterfaceOPCUA.InteractionMetadata.properties.Speed.forms.href";

        var (status, json) = Get($"/submodels/{aid}/submodel-elements/{href}");
        var value = Get($"/submodels/{aid}/submodel-elements/{href}/$value").Json;

        Assert.Equal((200, "Property"), (status, (string?)json!["modelType"]));
        Assert.Equal("/?id=nsu=http://hsu-hh.de/UA/MPS500/;i=1167", (string?)value);
    }

    [Fact]
    public void An_element_in_a_list_by_its_index()
    {
        var aimc = B64("urn:aml:drilling/sm/AssetInterfacesMappingConfiguration");

        var (status, json) = Get($"/submodels/{aimc}/submodel-elements/MappingConfigurations%5B0%5D.Sources%5B0%5D.SourceId/$value");

        Assert.Equal((200, "Speed"), (status, (string?)json));
    }

    [Fact]
    public void Through_the_shell_to_its_submodel()
    {
        var (status, json) = Get($"/shells/{B64("urn:aml:drilling/aas")}/submodels/{B64("urn:aml:drilling/sm/BoundValues")}/submodel-elements/Speed/$value");

        Assert.Equal((200, 1450.5), (status, (double)json!));
    }

    [Fact]
    public void A_submodel_not_of_the_shell_is_not_found_through_it()
    {
        Assert.Equal(404, Get($"/shells/{B64("urn:aml:drilling/aas")}/submodels/{B64("urn:aml:sorting/sm/BoundValues")}").Status);
    }

    [Fact]
    public void Submodels_filtered_by_their_semanticId()
    {
        var (status, json) = Get("/submodels", "semanticId=" + B64(AasExport.AidSubmodel));

        Assert.Equal(200, status);
        Assert.Equal(["AssetInterfacesDescription", "AssetInterfacesDescription"], json!["result"]!.AsArray().Select(s => (string?)s!["idShort"]));
    }

    [Fact]
    public void A_long_list_comes_in_pages()
    {
        var first = Get("/submodels", "limit=4").Json!;
        var cursor = (string?)first["paging_metadata"]!["cursor"];
        var second = Get("/submodels", $"limit=4&cursor={cursor}").Json!;

        Assert.Equal(4, first["result"]!.AsArray().Count);
        Assert.Equal(2, second["result"]!.AsArray().Count);
        Assert.Null(second["paging_metadata"]!["cursor"]);
    }

    [Fact]
    public void Only_reading_is_answered()
    {
        Assert.Equal(405, AasApi.Answer(Environment, "POST", "/shells", null).Status);
    }

    [Fact]
    public void An_unknown_path_is_not_found()
    {
        Assert.Equal(404, Get("/registry").Status);
    }

    [Fact]
    public void The_description_claims_no_profile()
    {
        var (status, json) = Get("/description");

        Assert.Equal(200, status);
        Assert.Empty(json!["profiles"]!.AsArray());
    }

    // Review 2026-11-29 (I1): an element without a value answers null, not a dropped connection.
    [Fact]
    public void An_element_without_a_value_answers_null()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drilling");
        station.ID = "drilling";
        var speed = station.InternalElement.Append("Speed");
        speed.Attribute.Append("Value").AttributeDataType = "xs:double";
        AnnexANodeId.Write(speed, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1167", "urn:plant"));
        var environment = AasExport.Build(doc, station, false, null, []).Environment;

        var (status, json) = AasApi.Answer(environment, "GET", $"/submodels/{B64("urn:aml:drilling/sm/BoundValues")}/submodel-elements/Speed/$value", null);

        Assert.Equal((200, "null"), (status, json));
    }

    // Review 2026-11-29 (I5): a shell is found by its asset (assetIds, base64url of a SpecificAssetId).
    [Fact]
    public void Shells_filtered_by_their_asset()
    {
        var asset = B64("{\"name\":\"globalAssetId\",\"value\":\"urn:aml:sorting\"}");

        var (status, json) = Get("/shells", "assetIds=" + asset);

        Assert.Equal(200, status);
        Assert.Equal(["Sorting"], json!["result"]!.AsArray().Select(s => (string?)s!["idShort"]));
    }

    [Fact]
    public void An_asset_filter_that_is_no_SpecificAssetId_is_a_bad_request()
    {
        Assert.Equal(400, Get("/shells", "assetIds=" + B64("not json")).Status);
    }

    // Review 2026-11-29 (minor): idShortPaths with an empty step, an index alone, or an index into a collection are refused.
    [Theory]
    [InlineData("InterfaceOPCUA..title")]
    [InlineData("%5B0%5D")]
    [InlineData("InterfaceOPCUA%5B0%5D")]
    public void An_idShortPath_that_is_none_is_a_bad_request(string idShortPath)
    {
        Assert.Equal(400, Get($"/submodels/{B64("urn:aml:drilling/sm/AssetInterfacesDescription")}/submodel-elements/{idShortPath}").Status);
    }

    // Review 2026-11-29 (minor): all elements in the value-only form, as a page.
    [Fact]
    public void All_elements_of_a_submodel_in_the_value_only_form()
    {
        var (status, json) = Get($"/submodels/{B64("urn:aml:drilling/sm/BoundValues")}/submodel-elements/$value");

        Assert.Equal(200, status);
        Assert.Equal(1450.5, (double)json!["result"]![0]!["Speed"]!);
    }
}
