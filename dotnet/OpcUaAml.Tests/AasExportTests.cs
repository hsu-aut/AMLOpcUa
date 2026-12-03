using System.Globalization;
using System.IO.Packaging;
using System.Text.Json.Nodes;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using Aas = AasCore.Aas3_0;

namespace OpcUaAml.Tests;

/// <summary>
/// Idea 29, stage A (2026-11-29): an Asset Administration Shell per station, with the bindings as an
/// Asset Interfaces Description (IDTA 02017-1-1), the values in a submodel BoundValues, and an Asset
/// Interfaces Mapping Configuration (IDTA 02027, 1.0 by default, 2.0 on request) from each AID property to its value; every
/// environment checked by the reference library (AasCore.Aas3_0).
/// </summary>
public class AasExportTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private const string Plant = "urn:AMLOpcUa:NodeSetServer";
    private static UaNodeAddress Node(string id, string? server = Plant) => new(Mps500, UaIdType.Numeric, id, server);

    private static InternalElementType Bound(InternalElementType parent, string name, UaNodeAddress address, string type = "xs:double", string? unit = null)
    {
        var element = parent.InternalElement.Append(name);
        AnnexANodeId.Write(element, address);
        var value = element.Attribute.Append("Value");
        value.AttributeDataType = type;
        if (unit != null) value.Unit = unit;
        return element;
    }

    /// <summary>Line/Drilling/Drill/Speed (range 0..3000, 1/min), Line/Sorting/Gate (boolean).</summary>
    private static (CAEXDocument Doc, InternalElementType Line, InternalElementType Speed, InternalElementType Gate) Document()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var line = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
        var speed = Bound(line.InternalElement.Append("Drilling").InternalElement.Append("Drill"), "Speed", Node("1167"), unit: "1/min");
        var c = speed.Attribute["Value"]!.Constraint.Append();
        c.Name = "Allowed speed";
        var ordinal = c.New_OrdinalType();
        ordinal.RequiredMinValue = "0";
        ordinal.RequiredMaxValue = "3000";
        var gate = Bound(line.InternalElement.Append("Sorting"), "Gate", Node("1074"), "xs:boolean");
        return (doc, line, speed, gate);
    }

    private static readonly AasServer Practice = new("Practice plant", "opc.tcp://127.0.0.1:4840/AMLOpcUa", Secured: false, Plant);

    // Every export is built the way before the split too (industry round P3) and must come out the same.
    private static AasExportResult Export(CAEXDocument doc, InternalElementType element, bool perChild = true, BoundValueAnswer? values = null,
        AimcVersion aimc = AimcVersion.V1_0, params AasServer[] servers)
    {
        IReadOnlyList<AasServer> connected = servers.Length == 0 ? [Practice] : servers;
        var result = AasExport.Build(doc, element, perChild, values, connected, aimc);
        AasOnePass.AssertSame(AasOnePass.Build(doc, element, perChild, values, connected, aimc), result);
        return result;
    }

    /// <summary>The reference library reads the environment and finds nothing against the metamodel.</summary>
    private static Aas.IEnvironment Verified(JsonObject environment)
    {
        var env = Aas.Jsonization.Deserialize.EnvironmentFrom(JsonNode.Parse(environment.ToJsonString())!);
        var errors = Aas.Verification.Verify(env).Select(e => $"{Aas.Reporting.GenerateJsonPath(e.PathSegments)}: {e.Cause}").ToList();
        Assert.Empty(errors);
        return env;
    }

    private static Aas.ISubmodel Submodel(Aas.IEnvironment env, string idShort, int shell = 0) =>
        env.Submodels!.Single(s => s.IdShort == idShort && env.AssetAdministrationShells![shell].Submodels!.Any(r => r.Keys[0].Value == s.Id));

    private static T Child<T>(IEnumerable<Aas.ISubmodelElement>? elements, string idShort) where T : Aas.ISubmodelElement =>
        (T)elements!.Single(e => e.IdShort == idShort);

    private static Aas.ISubmodelElementCollection AidProperty(Aas.ISubmodel aid, string property)
    {
        var face = (Aas.ISubmodelElementCollection)aid.SubmodelElements!.Single();
        var interaction = Child<Aas.ISubmodelElementCollection>(face.Value, "InteractionMetadata");
        var properties = Child<Aas.ISubmodelElementCollection>(interaction.Value, "properties");
        return Child<Aas.ISubmodelElementCollection>(properties.Value, property);
    }

    private static string? PropertyValue(IEnumerable<Aas.ISubmodelElement>? elements, string idShort) => Child<Aas.IProperty>(elements, idShort).Value;

    [Fact]
    public void A_line_gives_a_valid_shell_per_station_with_its_three_submodels()
    {
        var (doc, line, speed, _) = Document();

        var result = Export(doc, line);
        var env = Verified(result.Environment);

        Assert.Equal(["Drilling", "Sorting"], env.AssetAdministrationShells!.Select(s => s.IdShort));
        var drilling = env.AssetAdministrationShells![0];
        var drillingId = line.InternalElement["Drilling"]!.ID;
        Assert.Equal(($"urn:aml:{drillingId}/aas", $"urn:aml:{drillingId}"), (drilling.Id, drilling.AssetInformation.GlobalAssetId));
        Assert.Equal(["AssetInterfacesDescription", "BoundValues", "AssetInterfacesMappingConfiguration"],
            drilling.Submodels!.Select(r => env.Submodels!.Single(s => s.Id == r.Keys[0].Value).IdShort));
        Assert.Equal("https://admin-shell.io/idta/AssetInterfacesDescription/1/1/Submodel", Submodel(env, "AssetInterfacesDescription").SemanticId!.Keys[0].Value);
        Assert.Equal("https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/1/0/Submodel", Submodel(env, "AssetInterfacesMappingConfiguration").SemanticId!.Keys[0].Value);
        Assert.Equal(2, result.Bindings);
    }

    // 2026-11-30: the plugin connected without security proves an endpoint without security; AAS-Camel-DMP applies
    // nothing but nosec to OPC UA (auto_sc blocked its mapping, checked live). A secured connection, or none, tells
    // nothing about the endpoints: then the client chooses (auto_sc, review 2026-11-29, M8).
    [Fact]
    public void A_server_connected_without_security_is_described_as_needing_none()
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line).Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        Assert.Equal("InterfaceOPCUA", face.IdShort);
        Assert.Contains(face.SupplementalSemanticIds!, r => r.Keys[0].Value == "http://opcfoundation.org/UA/WoT-Binding/");
        Assert.Equal("Practice plant", PropertyValue(face.Value, "title"));
        var endpoint = Child<Aas.ISubmodelElementCollection>(face.Value, "EndpointMetadata");
        Assert.Equal("opc.tcp://127.0.0.1:4840/AMLOpcUa", PropertyValue(endpoint.Value, "base"));
        var definitions = Child<Aas.ISubmodelElementCollection>(endpoint.Value, "securityDefinitions");
        var scheme = Child<Aas.ISubmodelElementCollection>(definitions.Value, "nosec_sc");
        Assert.Equal(("nosec", "https://www.w3.org/2019/wot/security#NoSecurityScheme"), (PropertyValue(scheme.Value, "scheme"), scheme.SemanticId!.Keys[0].Value));
        var security = Child<Aas.ISubmodelElementList>(endpoint.Value, "security");
        Assert.Equal("nosec_sc", ((Aas.IReferenceElement)security.Value!.Single()).Value!.Keys[^1].Value);
    }

    // 2026-12-01 (user, reviewer): a secured connection is described by its mode and policy (AID Table 44,
    // opcua_channel_sc), a user name by the token it took (Table 45, opcua_authentication_sc); both are asked for.
    [Fact]
    public void A_secured_connection_is_described_by_its_mode_policy_and_user_token()
    {
        var (doc, line, _, _) = Document();
        var secured = Practice with { Secured = true, SecurityMode = "SignAndEncrypt", SecurityPolicy = "Basic256Sha256", UserName = "operator" };

        var env = Verified(Export(doc, line, servers: secured).Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        var endpoint = Child<Aas.ISubmodelElementCollection>(face.Value, "EndpointMetadata");
        var definitions = Child<Aas.ISubmodelElementCollection>(endpoint.Value, "securityDefinitions");
        var channel = Child<Aas.ISubmodelElementCollection>(definitions.Value, "opcua_channel_sc");
        Assert.Equal("http://opcfoundation.org/UA/WoT-Binding/OPCUASecurityChannelScheme", channel.SemanticId!.Keys[0].Value);
        Assert.Equal(("uav_channelsec", "SignAndEncrypt", "Basic256Sha256"),
            (PropertyValue(channel.Value, "scheme"), PropertyValue(channel.Value, "uav_securityMode"), PropertyValue(channel.Value, "uav_securityPolicy")));
        Assert.Equal("http://opcfoundation.org/UA/WoT-Binding/securityMode", Child<Aas.IProperty>(channel.Value, "uav_securityMode").SemanticId!.Keys[0].Value);
        var user = Child<Aas.ISubmodelElementCollection>(definitions.Value, "opcua_authentication_sc");
        Assert.Equal(("uav_authentication", "UserName"), (PropertyValue(user.Value, "scheme"), PropertyValue(user.Value, "uav_userIdentityToken")));
        var security = Child<Aas.ISubmodelElementList>(endpoint.Value, "security");
        Assert.Equal(["opcua_channel_sc", "opcua_authentication_sc"], security.Value!.Cast<Aas.IReferenceElement>().Select(r => r.Value!.Keys[^1].Value));
    }

    [Fact]
    public void A_secured_connection_without_a_user_asks_for_the_channel_only()
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line, servers: Practice with { Secured = true, SecurityMode = "Sign", SecurityPolicy = "Aes128_Sha256_RsaOaep" }).Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        var endpoint = Child<Aas.ISubmodelElementCollection>(face.Value, "EndpointMetadata");
        var security = Child<Aas.ISubmodelElementList>(endpoint.Value, "security");
        Assert.Equal(["opcua_channel_sc"], security.Value!.Cast<Aas.IReferenceElement>().Select(r => r.Value!.Keys[^1].Value));
    }

    [Fact]
    public void A_server_not_connected_leaves_the_security_to_the_client()
    {
        var (doc, line, _, _) = Document();
        var other = new AasServer("Other PLC", "opc.tcp://plc2:4840", false, "urn:other:PLC");

        var env = Verified(Export(doc, line, servers: other).Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        var endpoint = Child<Aas.ISubmodelElementCollection>(face.Value, "EndpointMetadata");
        var definitions = Child<Aas.ISubmodelElementCollection>(endpoint.Value, "securityDefinitions");
        Assert.Equal("auto", PropertyValue(Child<Aas.ISubmodelElementCollection>(definitions.Value, "auto_sc").Value, "scheme"));
    }

    // 2026-11-30: AID 1.1 names it twice (Table 5: td#PropertyAffordance, Table 7: td#hasPropertyAffordance); the
    // IDTA template and AAS-Camel-DMP take the first, which found no property under the second.
    [Fact]
    public void The_properties_collection_carries_the_semantic_id_of_the_IDTA_template()
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line).Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        var properties = Child<Aas.ISubmodelElementCollection>(Child<Aas.ISubmodelElementCollection>(face.Value, "InteractionMetadata").Value, "properties");
        Assert.Equal(["https://www.w3.org/2019/wot/td#PropertyAffordance"], properties.SemanticId!.Keys.Select(k => k.Value));
        Assert.Equal(["https://www.w3.org/2019/wot/td#hasPropertyAffordance"], properties.SupplementalSemanticIds!.Select(r => r.Keys[0].Value));
    }

    [Fact]
    public void A_secured_server_asks_the_client_to_choose_its_endpoint()
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line, servers: Practice with { Secured = true }).Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        var endpoint = Child<Aas.ISubmodelElementCollection>(face.Value, "EndpointMetadata");
        var definitions = Child<Aas.ISubmodelElementCollection>(endpoint.Value, "securityDefinitions");
        Assert.Equal("auto", PropertyValue(Child<Aas.ISubmodelElementCollection>(definitions.Value, "auto_sc").Value, "scheme"));
    }

    [Fact]
    public void An_AID_property_carries_its_node_type_unit_and_range()
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line).Environment);

        var speed = AidProperty(Submodel(env, "AssetInterfacesDescription"), "Drill_Speed");
        Assert.Equal(("Drill/Speed", "number", "1/min", "true"),
            (PropertyValue(speed.Value, "key"), PropertyValue(speed.Value, "type"), PropertyValue(speed.Value, "unit"), PropertyValue(speed.Value, "observable")));
        var range = Child<Aas.IRange>(speed.Value, "min_max");
        Assert.Equal(("0", "3000", Aas.DataTypeDefXsd.Float), (range.Min, range.Max, range.ValueType));
        var forms = Child<Aas.ISubmodelElementCollection>(speed.Value, "forms");
        Assert.Equal("/?id=nsu=http://hsu-hh.de/UA/MPS500/;i=1167", PropertyValue(forms.Value, "href"));
        var gate = AidProperty(Submodel(env, "AssetInterfacesDescription", 1), "Gate");
        Assert.Equal("boolean", PropertyValue(gate.Value, "type"));
    }

    [Fact]
    public void A_hash_or_ampersand_in_a_node_is_escaped_in_href()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
        Bound(station, "Odd", new UaNodeAddress(Mps500, UaIdType.String, "a#b&c", Plant));

        var env = Verified(Export(doc, station, perChild: false).Environment);

        var forms = Child<Aas.ISubmodelElementCollection>(AidProperty(Submodel(env, "AssetInterfacesDescription"), "Odd").Value, "forms");
        Assert.Equal("/?id=nsu=http://hsu-hh.de/UA/MPS500/;s=a%23b%26c", PropertyValue(forms.Value, "href"));
    }

    [Fact]
    public void The_values_read_now_are_the_values_of_BoundValues()
    {
        var (doc, line, speed, gate) = Document();
        var values = new BoundValueAnswer
        {
            ReadAt = "2026-11-29T10:00:00+01:00",
            Values =
            [
                new BoundValueRow(speed.ID, "Plant/Line/Drilling/Drill/Speed", "Value", "Practice plant", Node("1167").ToString(), "1450.5", "1/min", "Good") { Key = speed.Node },
                new BoundValueRow(gate.ID, "Plant/Line/Sorting/Gate", "Value", "Practice plant", Node("1074").ToString(), "true", null, "Good") { Key = gate.Node },
            ],
        };

        var env = Verified(Export(doc, line, values: values).Environment);

        var drill = Child<Aas.IProperty>(Submodel(env, "BoundValues").SubmodelElements, "Drill_Speed");
        Assert.Equal(("1450.5", Aas.DataTypeDefXsd.Double), (drill.Value, drill.ValueType));
        Assert.Equal("true", Child<Aas.IProperty>(Submodel(env, "BoundValues", 1).SubmodelElements, "Gate").Value);
    }

    [Fact]
    public void A_value_that_does_not_fit_its_type_is_left_out()
    {
        var (doc, line, speed, _) = Document();
        speed.Attribute["Value"]!.Value = "not a number";

        var env = Verified(Export(doc, line).Environment);

        Assert.Null(Child<Aas.IProperty>(Submodel(env, "BoundValues").SubmodelElements, "Drill_Speed").Value);
    }

    [Fact]
    public void As_AIMC_2_0_the_mapping_configuration_maps_each_AID_property_onto_its_value()
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line, aimc: AimcVersion.V2_0).Environment);

        Assert.Equal("https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/2/0/Submodel", Submodel(env, "AssetInterfacesMappingConfiguration").SemanticId!.Keys[0].Value);

        var aimc = Submodel(env, "AssetInterfacesMappingConfiguration");
        var configurations = Child<Aas.ISubmodelElementList>(aimc.SubmodelElements, "MappingConfigurations");
        var configuration = (Aas.ISubmodelElementCollection)configurations.Value!.Single();
        var source = (Aas.ISubmodelElementCollection)Child<Aas.ISubmodelElementList>(configuration.Value, "Sources").Value!.Single();
        var sink = (Aas.ISubmodelElementCollection)Child<Aas.ISubmodelElementList>(configuration.Value, "Sinks").Value!.Single();
        var from = Child<Aas.IReferenceElement>(source.Value, "Source").Value!.Keys.Select(k => k.Value).ToList();
        var to = Child<Aas.IReferenceElement>(sink.Value, "Sink").Value!.Keys.Select(k => k.Value).ToList();
        Assert.Equal([Submodel(env, "AssetInterfacesDescription").Id, "InterfaceOPCUA", "InteractionMetadata", "properties", "Drill_Speed"], from);
        Assert.Equal([Submodel(env, "BoundValues").Id, "Drill_Speed"], to);
        Assert.Equal(PropertyValue(source.Value, "SourceId"), PropertyValue(sink.Value, "SinkId"));
    }

    // 2026-11-30: FA³ST, the AASX Package Explorer and nodered-dmp read AIMC 1.0 only; checked live with FA³ST 1.4.0-SNAPSHOT.
    [Fact]
    public void By_default_the_mapping_is_AIMC_1_0_a_configuration_per_interface_with_a_relation_per_binding()
    {
        var (doc, line, _, _) = Document();
        Bound(line.InternalElement["Drilling"]!, "Feed", Node("1168"));

        var env = Verified(Export(doc, line).Environment);

        const string A = "https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/1/0/";
        var aimc = Submodel(env, "AssetInterfacesMappingConfiguration");
        Assert.Equal(A + "Submodel", aimc.SemanticId!.Keys[0].Value);
        var configurations = Child<Aas.ISubmodelElementList>(aimc.SubmodelElements, "MappingConfigurations");
        Assert.Equal((A + "MappingConfigurations", A + "MappingConfiguration"), (configurations.SemanticId!.Keys[0].Value, configurations.SemanticIdListElement!.Keys[0].Value));
        var configuration = (Aas.ISubmodelElementCollection)configurations.Value!.Single();
        Assert.Equal(A + "MappingConfiguration", configuration.SemanticId!.Keys[0].Value);
        var face = Child<Aas.IReferenceElement>(configuration.Value, "InterfaceReference");
        Assert.Equal(A + "InterfaceReference", face.SemanticId!.Keys[0].Value);
        var aidId = Submodel(env, "AssetInterfacesDescription").Id;
        Assert.Equal([aidId, "InterfaceOPCUA"], face.Value!.Keys.Select(k => k.Value));
        var relations = Child<Aas.ISubmodelElementList>(configuration.Value, "MappingSourceSinkRelations");
        Assert.Equal((A + "MappingSourceSinkRelations", A + "MappingSourceSinkRelation", Aas.AasSubmodelElements.RelationshipElement),
            (relations.SemanticId!.Keys[0].Value, relations.SemanticIdListElement!.Keys[0].Value, relations.TypeValueListElement));
        var pairs = relations.Value!.Cast<Aas.IRelationshipElement>().ToList();
        Assert.All(pairs, r => Assert.Equal(A + "MappingSourceSinkRelation", r.SemanticId!.Keys[0].Value));
        var valuesId = Submodel(env, "BoundValues").Id;
        Assert.Equal(
            [
                ($"{aidId}|InterfaceOPCUA|InteractionMetadata|properties|Drill_Speed", $"{valuesId}|Drill_Speed"),
                ($"{aidId}|InterfaceOPCUA|InteractionMetadata|properties|Feed", $"{valuesId}|Feed"),
            ],
            pairs.Select(r => (string.Join("|", r.First.Keys.Select(k => k.Value)), string.Join("|", r.Second.Keys.Select(k => k.Value)))));
        Assert.Equal([Aas.KeyTypes.Submodel, Aas.KeyTypes.Property], pairs[0].Second.Keys.Select(k => k.Type));
    }

    [Fact]
    public void As_AIMC_1_0_each_server_gets_its_own_configuration()
    {
        var (doc, line, _, _) = Document();
        var other = new AasServer("Other PLC", "opc.tcp://plc2:4840", false, "urn:other:PLC");
        Bound(line.InternalElement["Drilling"]!, "Belt", Node("1200", "urn:other:PLC"));

        var env = Verified(Export(doc, line, servers: [Practice, other]).Environment);

        var configurations = Child<Aas.ISubmodelElementList>(Submodel(env, "AssetInterfacesMappingConfiguration").SubmodelElements, "MappingConfigurations");
        var seen = configurations.Value!.Cast<Aas.ISubmodelElementCollection>().Select(c => (
            Child<Aas.IReferenceElement>(c.Value, "InterfaceReference").Value!.Keys[^1].Value,
            Child<Aas.ISubmodelElementList>(c.Value, "MappingSourceSinkRelations").Value!.Cast<Aas.IRelationshipElement>().Select(r => r.First.Keys[^1].Value).Single())).ToList();
        Assert.Equal([("InterfaceOPCUA", "Drill_Speed"), ("InterfaceOPCUA_2", "Belt")], seen);
    }

    // Review 2026-11-30: a mapping for an interface without an address had the runtime connect to nothing.
    [Theory]
    [InlineData(AimcVersion.V1_0)]
    [InlineData(AimcVersion.V2_0)]
    public void An_interface_without_an_address_gets_no_mapping(AimcVersion version)
    {
        var (doc, line, _, _) = Document();
        Bound(line.InternalElement["Drilling"]!, "Belt", Node("1200", "urn:unknown:PLC"));

        var result = Export(doc, line, aimc: version);
        var env = Verified(result.Environment);

        var configurations = Child<Aas.ISubmodelElementList>(Submodel(env, "AssetInterfacesMappingConfiguration").SubmodelElements, "MappingConfigurations");
        var mapped = configurations.Value!.Cast<Aas.ISubmodelElementCollection>().SelectMany(c => version == AimcVersion.V1_0
            ? Child<Aas.ISubmodelElementList>(c.Value, "MappingSourceSinkRelations").Value!.Cast<Aas.IRelationshipElement>().Select(r => r.First.Keys[^1].Value)
            : Child<Aas.ISubmodelElementList>(c.Value, "Sources").Value!.Cast<Aas.ISubmodelElementCollection>()
                .Select(s => Child<Aas.IReferenceElement>(s.Value, "Source").Value!.Keys[^1].Value)).ToList();
        Assert.Equal(["Drill_Speed"], mapped);
        Assert.Contains(result.Notes, n => n.Format == AasNoteTexts.NoAddress);
        // The description stays: what the interface offers is known, only where to reach it is not.
        Assert.Equal(2, Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Count);
    }

    [Theory]
    [InlineData(AimcVersion.V1_0)]
    [InlineData(AimcVersion.V2_0)]
    public void A_shell_whose_only_interface_has_no_address_has_an_empty_mapping(AimcVersion version)
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line, aimc: version, servers: new AasServer("Other PLC", "opc.tcp://plc2:4840", false, "urn:other:PLC")).Environment);

        Assert.Null(Child<Aas.ISubmodelElementList>(Submodel(env, "AssetInterfacesMappingConfiguration").SubmodelElements, "MappingConfigurations").Value);
    }

    // 2026-12-01 (user): the asset's id from the element: GlobalAssetId, else ProductInstanceUri (as an attribute, or as
    // a child element with a Value, as OPC UA DI is taken into a document), else urn:aml:<ID>; a SerialNumber as a
    // specific asset id beside it.
    [Fact]
    public void The_asset_id_comes_from_the_element_where_it_says_one()
    {
        var (doc, line, _, _) = Document();
        var drilling = line.InternalElement["Drilling"]!;
        drilling.Attribute.Append("GlobalAssetId").Value = "https://example.com/plant/drilling-7";
        var sorting = line.InternalElement["Sorting"]!;
        sorting.InternalElement.Append("ProductInstanceUri").Attribute.Append("Value").Value = "https://example.com/plant/sorting-3";
        sorting.InternalElement.Append("SerialNumber").Attribute.Append("Value").Value = "SN-4711";

        var env = Verified(Export(doc, line).Environment);

        var (first, second) = (env.AssetAdministrationShells![0].AssetInformation, env.AssetAdministrationShells![1].AssetInformation);
        Assert.Equal("https://example.com/plant/drilling-7", first.GlobalAssetId);
        Assert.Null(first.SpecificAssetIds);
        Assert.Equal("https://example.com/plant/sorting-3", second.GlobalAssetId);
        var serial = Assert.Single(second.SpecificAssetIds!);
        Assert.Equal(("SerialNumber", "SN-4711"), (serial.Name, serial.Value));
        Assert.Equal("https://example.com/plant/drilling-7", AasExport.AssetIdOf(drilling));
        Assert.Equal($"urn:aml:{line.ID}", AasExport.AssetIdOf(line));
    }

    [Fact]
    public void Names_that_are_no_idShort_become_valid_and_unique_ones()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("3D Station");
        Bound(station.InternalElement.Append("Motor 1"), "Speed (rpm)", Node("1"));
        Bound(station.InternalElement.Append("Motor_1"), "Speed_rpm_", Node("2"));
        Bound(station, "X", Node("3"));

        var env = Verified(Export(doc, station, perChild: false).Environment);

        Assert.Equal("B_3D_Station", env.AssetAdministrationShells![0].IdShort);
        Assert.Equal(["Motor_1_Speed_rpm_", "Motor_1_Speed_rpm__2", "X_"], Submodel(env, "BoundValues").SubmodelElements!.Select(e => e.IdShort));
    }

    [Fact]
    public void The_package_holds_the_environment_where_the_origin_points()
    {
        var (doc, line, _, _) = Document();
        var result = Export(doc, line);
        var path = Path.Combine(Directory.CreateTempSubdirectory("opcuaaml-aasx-").FullName, "line.aasx");

        using (var file = File.Create(path)) AasExport.WriteAasx(result.Environment, file);

        using var package = Package.Open(path, FileMode.Open, FileAccess.Read);
        var origin = package.GetRelationshipsByType("http://admin-shell.io/aasx/relationships/aasx-origin").Single();
        var originPart = package.GetPart(PackUriHelper.ResolvePartUri(new Uri("/", UriKind.Relative), origin.TargetUri));
        var spec = originPart.GetRelationshipsByType("http://admin-shell.io/aasx/relationships/aas-spec").Single();
        var data = package.GetPart(PackUriHelper.ResolvePartUri(originPart.Uri, spec.TargetUri));
        Assert.Equal("/aasx/data.json", data.Uri.ToString());
        using var reader = new StreamReader(data.GetStream());
        Verified((JsonObject)JsonNode.Parse(reader.ReadToEnd())!);
    }

    [Fact]
    public void A_binding_to_a_server_not_connected_takes_the_address_the_document_remembers()
    {
        var (doc, line, _, _) = Document();
        var other = Bound(line.InternalElement["Sorting"]!, "Belt", Node("1200", "urn:other:PLC"));

        var result = Export(doc, line);
        var env = Verified(result.Environment);

        var faces = Submodel(env, "AssetInterfacesDescription", 1).SubmodelElements!.Cast<Aas.ISubmodelElementCollection>().ToList();
        Assert.Equal(["InterfaceOPCUA", "InterfaceOPCUA_2"], faces.Select(f => f.IdShort));
        Assert.Equal("urn:other:PLC", PropertyValue(faces[1].Value, "title"));
        Assert.Contains(result.Notes, n => n.Text.Contains("urn:other:PLC", StringComparison.Ordinal));
    }

    // The check above is not empty: the reference library finds a wrong idShort and a value that does not fit its type.
    [Fact]
    public void The_reference_check_finds_what_is_wrong()
    {
        var (doc, line, _, _) = Document();
        var environment = Export(doc, line).Environment;
        environment["assetAdministrationShells"]![0]!["idShort"] = "1 bad";
        var values = environment["submodels"]!.AsArray().First(s => (string?)s!["idShort"] == "BoundValues")!["submodelElements"]![0]!.AsObject();
        values["value"] = "fast";

        var env = Aas.Jsonization.Deserialize.EnvironmentFrom(JsonNode.Parse(environment.ToJsonString())!);

        Assert.True(Aas.Verification.Verify(env).Count() >= 2);
    }

    private static InternalElementType Alias(InternalElementType parent, string name, string alias)
    {
        var element = parent.InternalElement.Append(name);
        element.Attribute.Append("Value").AttributeDataType = "xs:double";
        var nodeId = element.Attribute.Append(AnnexANodeId.AttributeName);
        nodeId.Attribute.Append("ServerInstanceUri").Value = Plant;
        nodeId.Attribute.Append("Alias").Attribute.Append("AliasName").Value = alias;
        return element;
    }

    // Review 2026-11-29 (I1): an indirect binding (alias, browse path) has no href until a server resolved it:
    // left out and said, never written as a path.
    [Fact]
    public void An_indirect_binding_not_resolved_is_left_out_and_said()
    {
        var (doc, line, _, _) = Document();
        Alias(line.InternalElement["Sorting"]!, "Belt", "BeltSpeed");

        var result = Export(doc, line);
        var env = Verified(result.Environment);

        Assert.Equal(["Gate"], Submodel(env, "BoundValues", 1).SubmodelElements!.Select(e => e.IdShort));
        Assert.Contains(result.Notes, n => n.Format == AasNoteTexts.NoNode && n.Args[0] == "Belt");
        Assert.DoesNotContain("uav_browsePath", result.Environment.ToJsonString());
    }

    [Fact]
    public void An_indirect_binding_read_gets_the_href_of_the_node_it_led_to()
    {
        var (doc, line, _, _) = Document();
        var belt = Alias(line.InternalElement["Sorting"]!, "Belt", "BeltSpeed");
        var values = new BoundValueAnswer
        {
            ReadAt = "2026-11-29T10:00:00+01:00",
            Values = [new BoundValueRow(belt.ID, "Plant/Line/Sorting/Belt", "Value", "Practice plant", $"svu={Plant};nsu={Mps500};i=55", "2.5", null, "Good") { Key = belt.Node }],
        };

        var env = Verified(Export(doc, line, values: values).Environment);

        var forms = Child<Aas.ISubmodelElementCollection>(AidProperty(Submodel(env, "AssetInterfacesDescription", 1), "Belt").Value, "forms");
        Assert.Equal($"/?id=nsu={Mps500};i=55", PropertyValue(forms.Value, "href"));
    }

    /// <summary>An element bound by a browse path from <paramref name="root"/> (Annex A RootNodeId with BrowsePath).</summary>
    private static InternalElementType BrowsePath(InternalElementType parent, string name, int root, params (string? Namespace, string Name)[] steps)
    {
        var element = parent.InternalElement.Append(name);
        element.Attribute.Append("Value").AttributeDataType = "xs:double";
        var nodeId = element.Attribute.Append(AnnexANodeId.AttributeName);
        nodeId.Attribute.Append("ServerInstanceUri").Value = Plant;
        var start = nodeId.Attribute.Append("RootNodeId");
        start.Attribute.Append("NamespaceUri").Value = "http://opcfoundation.org/UA/";
        start.Attribute.Append("NumericId").Value = root.ToString(CultureInfo.InvariantCulture);
        var elements = nodeId.Attribute.Append("BrowsePath").Attribute.Append("Elements");
        foreach (var (ns, step) in steps)
        {
            var target = elements.Attribute.Append(step).Attribute.Append("TargetName");
            if (ns != null) target.Attribute.Append("NamespaceUri").Value = ns;
            target.Attribute.Append("Name").Value = step;
        }
        return element;
    }

    // 2026-12-01 (user, reviewer): a browse path from the Root node (A.3.7.3) is written as uav_browsePath beside the
    // href of the node it led to, with the namespace indexes of the server connected; from another root, or without
    // the server's namespaces, the href alone.
    [Fact]
    public void A_browse_path_from_Root_is_written_beside_the_href_with_the_servers_indexes()
    {
        var (doc, line, _, _) = Document();
        var sorting = line.InternalElement["Sorting"]!;
        var belt = BrowsePath(sorting, "Belt", 84, (null, "Objects"), (Mps500, "MPS500"), (Mps500, "BeltSpeed"));
        var fx = BrowsePath(sorting, "Feeder", 71, (Mps500, "Feeder"));
        BoundValueRow Row(InternalElementType e, string id) =>
            new(e.ID, "Plant/Line/Sorting/" + e.Name, "Value", "Practice plant", $"svu={Plant};nsu={Mps500};i={id}", "2.5", null, "Good") { Key = e.Node };
        var values = new BoundValueAnswer { ReadAt = "2026-12-01T10:00:00+01:00", Values = [Row(belt, "55"), Row(fx, "56")] };
        var server = Practice with { Namespaces = ["http://opcfoundation.org/UA/", "urn:AMLOpcUa:NodeSetServer", Mps500] };

        var env = Verified(Export(doc, line, values: values, servers: server).Environment);
        var without = Verified(Export(doc, line, values: values).Environment);

        var aid = Submodel(env, "AssetInterfacesDescription", 1);
        var forms = Child<Aas.ISubmodelElementCollection>(AidProperty(aid, "Belt").Value, "forms");
        Assert.Equal($"/?id=nsu={Mps500};i=55", PropertyValue(forms.Value, "href"));
        var path = Child<Aas.IProperty>(forms.Value, "uav_browsePath");
        Assert.Equal(("/Root/Objects/2:MPS500/2:BeltSpeed", "http://opcfoundation.org/UA/WoT-Binding/browsePath"), (path.Value, path.SemanticId!.Keys[0].Value));
        Assert.DoesNotContain(Child<Aas.ISubmodelElementCollection>(AidProperty(aid, "Feeder").Value, "forms").Value!, e => e.IdShort == "uav_browsePath");
        var plain = Child<Aas.ISubmodelElementCollection>(AidProperty(Submodel(without, "AssetInterfacesDescription", 1), "Belt").Value, "forms");
        Assert.DoesNotContain(plain.Value!, e => e.IdShort == "uav_browsePath");
    }

    // Review 2026-12-01 (M1): a BrowseName holding a character the path syntax reserves, or a step along a reference
    // that is no hierarchical one, gives no uav_browsePath: the href alone.
    [Fact]
    public void A_browse_path_the_syntax_cannot_hold_is_left_out()
    {
        var (doc, line, _, _) = Document();
        var sorting = line.InternalElement["Sorting"]!;
        var odd = BrowsePath(sorting, "Odd", 84, (null, "Objects"), (Mps500, "Line/1"));
        var referenced = BrowsePath(sorting, "Referenced", 84, (null, "Objects"), (Mps500, "Belt"));
        var step = referenced.Attribute[AnnexANodeId.AttributeName]!.Attribute["BrowsePath"]!.Attribute["Elements"]!.Attribute["Belt"]!;
        var type = step.Attribute.Append("ReferenceTypeId");
        type.Attribute.Append("NamespaceUri").Value = "http://opcfoundation.org/UA/";
        type.Attribute.Append("NumericId").Value = "41"; // GeneratesEvent: no hierarchical reference
        BoundValueRow Row(InternalElementType e, string id) =>
            new(e.ID, "Plant/Line/Sorting/" + e.Name, "Value", "Practice plant", $"svu={Plant};nsu={Mps500};i={id}", "2.5", null, "Good") { Key = e.Node };
        var values = new BoundValueAnswer { ReadAt = "2026-12-01T10:00:00+01:00", Values = [Row(odd, "57"), Row(referenced, "58")] };

        var env = Verified(Export(doc, line, values: values, servers: Practice with { Namespaces = ["http://opcfoundation.org/UA/", Mps500] }).Environment);

        var aid = Submodel(env, "AssetInterfacesDescription", 1);
        foreach (var name in new[] { "Odd", "Referenced" })
            Assert.DoesNotContain(Child<Aas.ISubmodelElementCollection>(AidProperty(aid, name).Value, "forms").Value!, e => e.IdShort == "uav_browsePath");
    }

    // Review 2026-12-01 (M4, M5, M6): an asset id that is no identifier (over 2048 characters, a control character)
    // gives urn:aml:<ID> and is said; an empty attribute leaves the child element its say; two shells of one asset id
    // are said.
    [Fact]
    public void An_asset_id_is_checked_looked_up_past_an_empty_attribute_and_said_when_shared()
    {
        var (doc, line, _, _) = Document();
        var drilling = line.InternalElement["Drilling"]!;
        drilling.Attribute.Append("GlobalAssetId").Value = "bad\u0001id";
        var sorting = line.InternalElement["Sorting"]!;
        sorting.Attribute.Append("GlobalAssetId").Value = "";
        sorting.InternalElement.Append("GlobalAssetId").Attribute.Append("Value").Value = "https://example.com/plant/sorting";
        var packing = line.InternalElement.Append("Packing");
        Bound(packing, "Count", Node("1200"));
        packing.Attribute.Append("GlobalAssetId").Value = "https://example.com/plant/sorting";

        var result = Export(doc, line);
        var env = Verified(result.Environment);

        Assert.Equal($"urn:aml:{drilling.ID}", env.AssetAdministrationShells![0].AssetInformation.GlobalAssetId);
        Assert.Equal("https://example.com/plant/sorting", env.AssetAdministrationShells![1].AssetInformation.GlobalAssetId);
        Assert.Contains(result.Notes, n => n.Format == AasNoteTexts.BadAssetId && n.Args[0].EndsWith("Drilling", StringComparison.Ordinal));
        Assert.Contains(result.Notes, n => n.Format == AasNoteTexts.SharedAssetId && n.Args[0] == "https://example.com/plant/sorting");
    }

    // Review 2026-12-01 (M7): a secured connection whose policy has no name asks the client to choose.
    [Fact]
    public void A_secured_connection_of_an_unknown_policy_leaves_the_choice_to_the_client()
    {
        var (doc, line, _, _) = Document();

        var env = Verified(Export(doc, line, servers: Practice with { Secured = true, SecurityMode = "Sign", SecurityPolicy = "" }).Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        var definitions = Child<Aas.ISubmodelElementCollection>(Child<Aas.ISubmodelElementCollection>(face.Value, "EndpointMetadata").Value, "securityDefinitions");
        Assert.Equal(["auto_sc"], definitions.Value!.Select(e => e.IdShort));
    }

    // Review 2026-11-29 (I2): nothing bound, nothing empty: the environment stays valid and says there is nothing.
    [Fact]
    public void An_element_without_bindings_gives_a_valid_environment_without_shells()
    {
        var (doc, line, _, _) = Document();
        var store = line.InternalElement.Append("Store");

        var result = Export(doc, store, perChild: false);

        Assert.Equal((0, 0), (result.Shells, result.Bindings));
        Verified(result.Environment);
    }

    // Review 2026-11-29 (I3): asked for the values read now, a binding not read has no value, not the document's.
    [Fact]
    public void A_binding_not_read_now_has_no_value_and_it_is_said()
    {
        var (doc, line, speed, gate) = Document();
        gate.Attribute["Value"]!.Value = "true";
        var values = new BoundValueAnswer
        {
            ReadAt = "2026-11-29T10:00:00+01:00",
            Values = [new BoundValueRow(speed.ID, "Plant/Line/Drilling/Drill/Speed", "Value", "Practice plant", Node("1167").ToString(), "1450.5", "1/min", "Good") { Key = speed.Node }],
            NotRead = 1,
        };

        var result = Export(doc, line, values: values);
        var env = Verified(result.Environment);

        Assert.Null(Child<Aas.IProperty>(Submodel(env, "BoundValues", 1).SubmodelElements, "Gate").Value);
        Assert.Contains(result.Notes, n => n.Format == AasNoteTexts.NotReadNow && n.Args[0] == "1");
    }

    // Review 2026-11-29 (M1): what is said of one server is said once.
    [Fact]
    public void A_note_about_one_server_is_given_once()
    {
        var (doc, line, _, _) = Document();
        Bound(line.InternalElement["Drilling"]!, "Belt", Node("1200", "urn:other:PLC"));
        Bound(line.InternalElement["Sorting"]!, "Belt", Node("1201", "urn:other:PLC"));

        var result = Export(doc, line);

        Assert.Single(result.Notes, n => n.Text.Contains("urn:other:PLC", StringComparison.Ordinal));
    }

    // Review 2026-11-29 (M2): a range of a large integer is written in digits.
    [Fact]
    public void A_range_of_a_large_integer_is_written_in_digits()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var station = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
        var counter = Bound(station, "Counter", Node("9"), "xs:unsignedLong");
        var c = counter.Attribute["Value"]!.Constraint.Append();
        c.Name = "Counter";
        var ordinal = c.New_OrdinalType();
        ordinal.RequiredMinValue = "0";
        ordinal.RequiredMaxValue = "1000000000000000000";

        var env = Verified(Export(doc, station, perChild: false).Environment);

        var range = Child<Aas.IRange>(AidProperty(Submodel(env, "AssetInterfacesDescription"), "Counter").Value, "min_max");
        Assert.Equal(("0", "1000000000000000000"), (range.Min, range.Max));
    }

    // Review 2026-11-29 (M3): a server whose ServerUri is unknown serves every binding, as the plugin reads them.
    [Fact]
    public void A_server_that_names_no_ServerUri_serves_the_bindings()
    {
        var (doc, line, _, _) = Document();

        var result = Export(doc, line, servers: Practice with { ServerUri = null });
        var env = Verified(result.Environment);

        var face = (Aas.ISubmodelElementCollection)Submodel(env, "AssetInterfacesDescription").SubmodelElements!.Single();
        Assert.Equal("Practice plant", PropertyValue(face.Value, "title"));
        Assert.Empty(result.Notes);
    }
}
