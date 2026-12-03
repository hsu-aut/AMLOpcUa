using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using System.Xml.Linq;
using System.Xml.Schema;
using OpcUaAml.Export;
using OpcUaAml.NodeSets;
using OpcUaAml.Roundtrip;

namespace OpcUaAml.Tests;

/// <summary>
/// The inverse of OPC 10000-83 Annex A, measured as chain C: a NodeSet into AML
/// by Annex A and back. What Annex A carries into AML has to come back; what it
/// never carries is counted apart. A change in these numbers is a change in the
/// inverse or in Opc2Aml and should be looked at.
/// </summary>
public class AnnexAInverseTests(BundledDiConversion di) : IClassFixture<BundledDiConversion>
{
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;

    private static Criterion C(RoundtripReport r, string name) => r.Criteria.Single(c => c.Name == name);

    private static void AllKept(RoundtripReport r, params string[] names)
    {
        foreach (var name in names) Assert.True(C(r, name).Kept == C(r, name).Total, $"{name}: {C(r, name).Kept}/{C(r, name).Total}");
    }

    /// <summary>Lost only where Annex A never put the node into AML.</summary>
    private static void OnlyAnnexALosses(RoundtripReport r, params string[] names)
    {
        foreach (var name in names) Assert.True(C(r, name).LostExamples.Count == 0, $"{name}: {string.Join(", ", C(r, name).LostExamples.Take(5))}");
    }

    [Fact]
    public void DI_comes_back_as_the_same_nodes()
    {
        var report = RoundtripRunner.UaAmlUaInverse(Path.Combine(NodeSetCatalog.BundledFolder, "Opc.Ua.Di.NodeSet2.xml"), di.Catalog);

        Assert.True(report.Completed, report.Error);
        Assert.Equal(RoundtripRunner.ChainC, report.Chain);
        AllKept(report, "Description kept", "ValueRank and ArrayDimensions kept", "IsAbstract, Symmetric, InverseName kept", "MethodDeclarationId kept");
        // The DataType of a VariableType without a Value attribute (DI i=468) and an
        // empty string (Annex A writes no value) count as lost on the way in.
        OnlyAnnexALosses(report, "Nodes present, with their node class", "BrowseName kept", "DisplayName kept", "ParentNodeId kept", "DataType kept", "Values kept");
        // 447 nodes; the 38 missing are the type dictionaries, their encodings
        // and nodes no type holds. The four JSON encodings DI does have are
        // among them: the inverse writes the encodings a structure needs
        // (Binary and XML) and does not invent a JSON one for a model that
        // never declared it.
        Assert.Equal(447, C(report, "Nodes present, with their node class").Total);
        Assert.Equal(409, C(report, "Nodes present, with their node class").Kept);
        Assert.Equal(0, C(report, "Documentation kept").Kept);
    }

    [Fact]
    public void UAFX_connection_manager_keeps_methods_arguments_and_structure_values()
    {
        var report = RoundtripRunner.UaAmlUaInverse(Fixtures.Path("uafx", "opc.ua.fx.cm.nodeset2.xml"), NodeSetCatalog.Create(new[] { Fixtures.Path("uafx") }));

        Assert.True(report.Completed, report.Error);
        AllKept(report, "MethodDeclarationId kept", "ValueRank and ArrayDimensions kept", "IsAbstract, Symmetric, InverseName kept");
        OnlyAnnexALosses(report, "Nodes present, with their node class", "ParentNodeId kept", "DataType kept");
        // Qos (i=6113) has a CommunicationFlowQosDataType value whose fields are all
        // empty; in AML that is the field skeleton of a variable without a value, which
        // the inverse writes as none since the n2-diagnosis fix: lost on the way into AML.
        Assert.True(C(report, "Values kept").Kept >= 55, $"Values {C(report, "Values kept").Kept}");
        Assert.True(C(report, "DataType definitions kept (per field)").Kept >= 230);
    }

    [Fact]
    public void The_export_is_a_valid_NodeSet_of_the_one_namespace()
    {
        var nodeSet = NodeSetExporter.Export(di.Result.Document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse });

        var schemas = new XmlSchemaSet();
        schemas.Add(NodeSetExporter.UaNodeSetNamespace, Path.Combine(AppContext.BaseDirectory, "UANodeSet.xsd"));
        var errors = new List<string>();
        nodeSet.Validate(schemas, (_, e) => errors.Add(e.Message));
        Assert.Empty(errors);

        var root = nodeSet.Root!;
        Assert.Equal(Fixtures.DiUri, root.Element(Ua + "NamespaceUris")!.Elements().First().Value);
        Assert.Equal(Fixtures.DiUri, (string?)root.Element(Ua + "Models")!.Element(Ua + "Model")!.Attribute("ModelUri"));
        // Methods, DataTypes and ReferenceTypes are nodes of their own class again.
        Assert.Contains(root.Elements(Ua + "UAMethod"), m => (string?)m.Attribute("BrowseName") == "1:InitLock");
        Assert.Contains(root.Elements(Ua + "UADataType"), d => (string?)d.Attribute("BrowseName") == "1:DeviceHealthEnumeration");
        Assert.Contains(root.Elements(Ua + "UAReferenceType"), r => (string?)r.Attribute("BrowseName") == "1:ConnectsTo");
        // Every NodeId once.
        var ids = root.Elements().Where(e => e.Name.LocalName.StartsWith("UA", StringComparison.Ordinal)).Select(e => (string)e.Attribute("NodeId")!).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void A_document_with_several_models_needs_the_namespace_named()
    {
        // Opc2Aml's container for FX AC also carries the models it requires.
        var document = OpcUaAml.Import.NodeSetImporter.ReadContainer(Fixtures.Path("uafx", "opc.ua.fx.ac.nodeset2.xml.amlx"));
        var root = document.CAEXFile.Node;
        Assert.Contains("http://opcfoundation.org/UA/FX/AC/", AnnexAInverse.Namespaces(root));
        Assert.Contains(Fixtures.DiUri, AnnexAInverse.Namespaces(root));

        var error = Assert.Throws<ArgumentException>(() => NodeSetExporter.Export(document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse }));
        Assert.Contains("http://opcfoundation.org/UA/FX/AC/", error.Message);

        var nodeSet = NodeSetExporter.Export(document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = "http://opcfoundation.org/UA/FX/AC/" });
        Assert.Equal("http://opcfoundation.org/UA/FX/AC/", nodeSet.Root!.Element(Ua + "NamespaceUris")!.Elements().First().Value);
    }

    /// <summary>A small NodeSet of <paramref name="uri"/> into AML by Annex A, changed there if asked, and written back.</summary>
    private XDocument Back(string uri, string nodes, Action<Aml.Engine.CAEX.CAEXDocument>? edit = null)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-inverse-").FullName;
        try
        {
            var file = Path.Combine(folder, "Test.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{uri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{uri}" Version="1.0.0" PublicationDate="2026-09-19T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                {nodes}
                </UANodeSet>
                """);
            var result = OpcUaAml.Import.NodeSetImporter.Convert(file, di.Catalog);
            edit?.Invoke(result.Document);
            return NodeSetExporter.Export(result.Document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = uri });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void String_NodeIds_with_spaces_come_back_with_their_spaces()
    {
        // Opc2Aml writes NodeIds into IDs URL-encoded, a space as '+'.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-spaces-").FullName;
        try
        {
            var converted = OpcUaAml.Import.NodeSetImporter.Convert(StateMachineTests.MachineWithSpaces(folder), di.Catalog);
            var nodeSet = NodeSetExporter.Export(converted.Document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = "http://example.org/Pump/" });

            Assert.Equal("ns=1;s=Idle State", (string?)ByBrowseName(nodeSet, "1:Idle").Attribute("NodeId"));
            Assert.Equal("ns=1;s=Start Pump", (string?)ByBrowseName(nodeSet, "1:Start").Attribute("NodeId"));
            // FromState and HasCause come from the lists of NodeIds on the transition's interfaces.
            var ends = ByBrowseName(nodeSet, "1:IdleToRunning").Element(Ua + "References")!.Elements().Select(r => r.Value).ToList();
            Assert.Contains("ns=1;s=Idle State", ends);
            Assert.Contains("ns=1;s=Start Pump", ends);
            Assert.DoesNotContain(nodeSet.Root!.Descendants(), e => e.Value.Contains("Idle+State") || e.Attributes().Any(a => a.Value.Contains('+')));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static XElement ByBrowseName(XDocument nodeSet, string browseName) =>
        nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("BrowseName") == browseName);

    [Fact]
    public void A_declaration_a_folder_of_the_type_organizes_is_part_of_the_class_and_comes_back()
    {
        // AutoID: a folder of a type organizes a placeholder (<ImageName>, with a
        // ModellingRule); GDS organizes Mandatory declarations. Opc2Aml took the
        // children of a class from Aggregates references only and left them out
        // with everything below them (patch 0013). A node the folder organizes
        // without a ModellingRule is no declaration and stays out. The classes of
        // the libraries the OPC Foundation publishes stay as published: the base
        // model's AlarmGroupType organizes <AlarmConditionInstance> and is not
        // expanded.
        Aml.Engine.CAEX.InternalElementType? images = null;
        Aml.Engine.CAEX.SystemUnitFamilyType? alarmGroup = null;
        var nodeSet = Back("urn:test:organized", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:ArchiveType">
              <DisplayName>ArchiveType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5000</Reference>
              </References>
            </UAObjectType>
            <UAObject NodeId="ns=1;i=5000" BrowseName="1:Images" ParentNodeId="ns=1;i=1000">
              <DisplayName>Images</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=61</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
                <Reference ReferenceType="i=35">ns=1;i=5001</Reference>
                <Reference ReferenceType="i=35">ns=1;i=5002</Reference>
                <Reference ReferenceType="i=35">ns=1;i=5003</Reference>
              </References>
            </UAObject>
            <UAObject NodeId="ns=1;i=5003" BrowseName="1:Index" ParentNodeId="ns=1;i=5000">
              <DisplayName>Index</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=61</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAObject>
            <UAObject NodeId="ns=1;i=5001" BrowseName="1:&lt;ImageName&gt;" ParentNodeId="ns=1;i=5000">
              <DisplayName>&lt;ImageName&gt;</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=37">i=11508</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
              </References>
            </UAObject>
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Size" ParentNodeId="ns=1;i=5001" DataType="i=9">
              <DisplayName>Size</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=5001</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAVariable>
            <UAObject NodeId="ns=1;i=5002" BrowseName="1:Loose">
              <DisplayName>Loose</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
              </References>
            </UAObject>
            """,
            document =>
            {
                images = (Aml.Engine.CAEX.InternalElementType?)((Aml.Engine.CAEX.SystemUnitFamilyType?)document
                    .FindByPath("[SUC_urn:test:organized]/[ArchiveType]"))?.InternalElement["Images"];
                alarmGroup = (Aml.Engine.CAEX.SystemUnitFamilyType?)document.FindByPath("[SUC_http://opcfoundation.org/UA/]/[AlarmGroupType]");
            });

        Assert.NotNull(images);
        Assert.Equal(new[] { "<ImageName>", "Index" }, images!.InternalElement.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal));
        var placeholder = images.InternalElement["<ImageName>"]!;
        Assert.EndsWith("i%3D5001", placeholder.ID);
        Assert.Equal("Size", Assert.Single(placeholder.InternalElement).Name);
        Assert.EndsWith("i%3D5003", images.InternalElement["Index"]!.ID);
        Assert.NotNull(alarmGroup);
        Assert.DoesNotContain(alarmGroup!.InternalElement, e => e.Name == "<AlarmConditionInstance>");

        var back = ByBrowseName(nodeSet, "1:<ImageName>");
        Assert.Equal("ns=1;i=5000", (string?)back.Attribute("ParentNodeId"));
        var references = back.Element(Ua + "References")!.Elements()
            .Select(r => ((string?)r.Attribute("ReferenceType"), (string?)r.Attribute("IsForward"), r.Value)).ToList();
        Assert.Contains(references, r => r.Item1 is "Organizes" or "i=35" && r.Item2 == "false" && r.Value == "ns=1;i=5000");
        Assert.Contains(references, r => r.Item1 is "HasModellingRule" or "i=37" && r.Value == "i=11508");
        Assert.Contains(nodeSet.Root!.Elements(), e => (string?)e.Attribute("BrowseName") == "1:Size");
        Assert.Equal("ns=1;i=5000", (string?)ByBrowseName(nodeSet, "1:Index").Attribute("ParentNodeId"));
    }

    [Fact]
    public void Declarations_of_two_types_that_hold_each_other_come_back()
    {
        // Robotics: AxisType holds a <PowerTrainIdentifier> of PowerTrainType,
        // PowerTrainType an <AxisIdentifier> of AxisType with children of its
        // own (ParameterSet, MotionProfile). Opc2Aml writes each type with a
        // copy of the other inside; the inverse took the copy of ParameterSet
        // inside AxisType for its declaration and dropped the real one.
        var nodeSet = Back("urn:test:mutual", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:AxisType">
              <DisplayName>AxisType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5000</Reference>
              </References>
            </UAObjectType>
            <UAObject NodeId="ns=1;i=5000" BrowseName="1:&lt;PowerTrainIdentifier&gt;" ParentNodeId="ns=1;i=1000">
              <DisplayName>&lt;PowerTrainIdentifier&gt;</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">ns=1;i=1001</Reference>
                <Reference ReferenceType="i=37">i=11508</Reference>
              </References>
            </UAObject>
            <UAObjectType NodeId="ns=1;i=1001" BrowseName="1:PowerTrainType">
              <DisplayName>PowerTrainType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5001</Reference>
              </References>
            </UAObjectType>
            <UAObject NodeId="ns=1;i=5001" BrowseName="1:&lt;AxisIdentifier&gt;" ParentNodeId="ns=1;i=1001">
              <DisplayName>&lt;AxisIdentifier&gt;</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1001</Reference>
                <Reference ReferenceType="i=40">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=37">i=11508</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5002</Reference>
              </References>
            </UAObject>
            <UAObject NodeId="ns=1;i=5002" BrowseName="1:ParameterSet" ParentNodeId="ns=1;i=5001">
              <DisplayName>ParameterSet</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5001</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAObject>
            """);

        var parameterSet = ByBrowseName(nodeSet, "1:ParameterSet");
        Assert.Equal("ns=1;i=5002", (string?)parameterSet.Attribute("NodeId"));
        Assert.Equal("ns=1;i=5001", (string?)parameterSet.Attribute("ParentNodeId"));
    }

    [Fact]
    public void A_time_keeps_its_fractions_of_a_second()
    {
        var nodeSet = Back("urn:test:times", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:ClockType">
              <DisplayName>ClockType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=46">ns=1;i=1001</Reference>
                <Reference ReferenceType="i=46">ns=1;i=1002</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=1001" BrowseName="1:Started" ParentNodeId="ns=1;i=1000" DataType="i=13">
              <DisplayName>Started</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
              <Value><DateTime xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">2026-09-18T12:34:56.789Z</DateTime></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=1002" BrowseName="1:Stopped" ParentNodeId="ns=1;i=1000" DataType="i=13">
              <DisplayName>Stopped</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
              <Value><DateTime xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">2026-09-18T12:34:56Z</DateTime></Value>
            </UAVariable>
            """,
            // Opc2Aml already drops the fraction on the way in; here it is a time given in AML.
            document => document.CAEXFile.Node.Descendants()
                .Single(e => e.Name.LocalName == "Attribute" && (string?)e.Attribute("Name") == "Value" && (string?)e.Parent?.Attribute("Name") == "Started")
                .Elements().Single(v => v.Name.LocalName == "Value").Value = "2026-09-18T12:34:56.789Z");

        XNamespace types = NodeSetExporter.UaTypesNamespace;
        Assert.Equal("2026-09-18T12:34:56.789Z", ByBrowseName(nodeSet, "1:Started").Element(Ua + "Value")!.Element(types + "DateTime")!.Value);
        // A whole second stays without a fraction.
        Assert.Equal("2026-09-18T12:34:56Z", ByBrowseName(nodeSet, "1:Stopped").Element(Ua + "Value")!.Element(types + "DateTime")!.Value);
    }

    [Fact]
    public void A_structure_value_writes_the_fields_of_its_base_structure_first()
    {
        // The XML encoding of MotorConfig : BaseConfig is Name (from BaseConfig), then Speed.
        var nodeSet = Back("urn:test:motor", """
            <UADataType NodeId="ns=1;i=3000" BrowseName="1:BaseConfig">
              <DisplayName>BaseConfig</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
              <Definition Name="1:BaseConfig"><Field Name="Name" DataType="i=12" /></Definition>
            </UADataType>
            <UADataType NodeId="ns=1;i=3001" BrowseName="1:MotorConfig">
              <DisplayName>MotorConfig</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">ns=1;i=3000</Reference>
                <Reference ReferenceType="i=38">ns=1;i=5001</Reference>
              </References>
              <Definition Name="1:MotorConfig"><Field Name="Speed" DataType="i=11" /></Definition>
            </UADataType>
            <UAObject NodeId="ns=1;i=5001" BrowseName="Default XML" SymbolicName="DefaultXml">
              <DisplayName>Default XML</DisplayName>
              <References>
                <Reference ReferenceType="i=38" IsForward="false">ns=1;i=3001</Reference>
                <Reference ReferenceType="i=40">i=76</Reference>
              </References>
            </UAObject>
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:MotorType">
              <DisplayName>MotorType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=46">ns=1;i=1001</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=1001" BrowseName="1:Config" ParentNodeId="ns=1;i=1000" DataType="ns=1;i=3001">
              <DisplayName>Config</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
              <Value>
                <ExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <TypeId><Identifier>ns=1;i=5001</Identifier></TypeId>
                  <Body><MotorConfig xmlns="urn:test:motor/Types.xsd"><Name>M1</Name><Speed>1500</Speed></MotorConfig></Body>
                </ExtensionObject>
              </Value>
            </UAVariable>
            """);

        XNamespace types = NodeSetExporter.UaTypesNamespace;
        var body = ByBrowseName(nodeSet, "1:Config").Element(Ua + "Value")?.Element(types + "ExtensionObject")?.Element(types + "Body")?.Elements().Single();
        Assert.NotNull(body);
        Assert.Equal(["Name", "Speed"], body.Elements().Select(f => f.Name.LocalName));
        Assert.Equal(["M1", "1500"], body.Elements().Select(f => f.Value));
    }

    [Fact]
    public void The_items_of_an_array_field_are_in_the_namespace_of_their_type()
    {
        // The field is an element of the structure's namespace, its items those
        // of ListOfString, which OPC 10000-6 defines in the UA Types namespace.
        // The inverse wrote the items into the model's namespace, and Opc2Aml
        // could not read its own result back (PlasticsRubber.GeneralTypes in
        // the fixed point of the round trip).
        var nodeSet = Back("http://example.org/Recipe/", """
            <UADataType NodeId="ns=1;i=3000" BrowseName="1:Recipe">
              <DisplayName>Recipe</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=22</Reference>
                <Reference ReferenceType="i=38">ns=1;i=5001</Reference>
              </References>
              <Definition Name="1:Recipe"><Field Name="Steps" DataType="i=12" ValueRank="1" /><Field Name="Speed" DataType="i=11" /></Definition>
            </UADataType>
            <UAObject NodeId="ns=1;i=5001" BrowseName="Default XML" SymbolicName="DefaultXml">
              <DisplayName>Default XML</DisplayName>
              <References>
                <Reference ReferenceType="i=38" IsForward="false">ns=1;i=3000</Reference>
                <Reference ReferenceType="i=40">i=76</Reference>
              </References>
            </UAObject>
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:MixerType">
              <DisplayName>MixerType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=46">ns=1;i=1001</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=1001" BrowseName="1:CurrentRecipe" ParentNodeId="ns=1;i=1000" DataType="ns=1;i=3000">
              <DisplayName>CurrentRecipe</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
              <Value>
                <ExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <TypeId><Identifier>ns=1;i=5001</Identifier></TypeId>
                  <Body><Recipe xmlns="http://example.org/Recipe/Types.xsd"><Steps><String xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">Fill</String><String xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">Stir</String></Steps><Speed>12.5</Speed></Recipe></Body>
                </ExtensionObject>
              </Value>
            </UAVariable>
            """);

        XNamespace types = NodeSetExporter.UaTypesNamespace;
        var body = ByBrowseName(nodeSet, "1:CurrentRecipe").Element(Ua + "Value")?.Element(types + "ExtensionObject")?.Element(types + "Body")?.Elements().Single();
        Assert.NotNull(body);
        XNamespace model = "http://example.org/Recipe/Types.xsd";
        var steps = body!.Element(model + "Steps");
        Assert.NotNull(steps);
        Assert.Equal(new[] { types + "String", types + "String" }, steps!.Elements().Select(e => e.Name));
        Assert.Equal(new[] { "Fill", "Stir" }, steps.Elements().Select(e => e.Value));
        Assert.Equal(model + "Speed", body.Elements().Last().Name);
    }

    private const string Mixer = """
        <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:MixerType">
          <DisplayName>MixerType</DisplayName>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
            <Reference ReferenceType="i=47">ns=1;i=1001</Reference>
            <Reference ReferenceType="i=47">ns=1;i=1002</Reference>
          </References>
        </UAObjectType>
        <UAVariable NodeId="ns=1;i=1001" BrowseName="1:Units" ParentNodeId="ns=1;i=1000" DataType="i=887">
          <DisplayName>Units</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
          </References>
        </UAVariable>
        <UAVariable NodeId="ns=1;i=1002" BrowseName="1:Limits" ParentNodeId="ns=1;i=1000" DataType="i=884">
          <DisplayName>Limits</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
          </References>
          <Value>
            <ExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
              <TypeId><Identifier>i=885</Identifier></TypeId>
              <Body><Range><Low>1</Low><High>2</High></Range></Body>
            </ExtensionObject>
          </Value>
        </UAVariable>
        """;

    [Fact]
    public void A_variable_without_a_value_gets_no_structure_from_the_field_skeleton()
    {
        // Opc2Aml gives the Value attribute of every structure variable the fields
        // of its type, also when the variable has no value. The inverse wrote that
        // skeleton as an ExtensionObject with empty fields (<UnitId/>, not an
        // xs:int), which Opc2Aml read back as 0: the fixed point lost the values.
        var nodeSet = Back("http://example.org/Mixer/", Mixer);

        Assert.Null(ByBrowseName(nodeSet, "1:Units").Element(Ua + "Value"));
        Assert.NotNull(ByBrowseName(nodeSet, "1:Limits").Element(Ua + "Value"));
    }

    [Fact]
    public void A_field_skeleton_does_not_count_as_a_value_carried_into_AML()
    {
        // The analysis puts a lost value on the inverse when the AML carries it;
        // the bare fields of a variable without a value carry none.
        CAEXDocument? converted = null;
        Back("http://example.org/Mixer/", Mixer, d => converted = d);

        var withValues = AnnexAInverse.NodesWithValues(converted!.CAEXFile.Node);
        Assert.DoesNotContain("nsu=http://example.org/Mixer/;i=1001", withValues);
        Assert.Contains("nsu=http://example.org/Mixer/;i=1002", withValues);
    }

    [Fact]
    public void A_number_field_without_a_value_is_left_out_not_written_empty()
    {
        // An empty element is no number in the XML encoding (xs:double); a field
        // left out is read as its default. The other fields stay.
        var nodeSet = Back("http://example.org/Mixer/", Mixer, d =>
        {
            var caex = d.CAEXFile.Node.Name.Namespace;
            var high = d.CAEXFile.Node.Descendants(caex + "Attribute")
                .Single(a => (string?)a.Attribute("Name") == "High" && (string?)a.Parent?.Attribute("Name") == "Value"
                             && a.Ancestors(caex + "InternalElement").Concat(a.Ancestors(caex + "SystemUnitClass")).Any(e => (string?)e.Attribute("Name") == "Limits"));
            high.Elements(caex + "Value").Remove();
        });

        XNamespace types = NodeSetExporter.UaTypesNamespace;
        var range = ByBrowseName(nodeSet, "1:Limits").Element(Ua + "Value")?.Element(types + "ExtensionObject")?.Element(types + "Body")?.Elements().Single();
        Assert.NotNull(range);
        Assert.Equal(["Low"], range!.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("1", range.Element(types + "Low")!.Value);
    }
}
