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
        Assert.True(C(report, "Values kept").Kept >= 56, $"Values {C(report, "Values kept").Kept}");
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

    // ── instances created with the plugin ("New instance…"), written back ──

    private const string Plant = "urn:test:plant";

    /// <summary>
    /// PumpType with a Mandatory Speed and Motor and an Optional Note; AlarmType
    /// whose Mandatory EnabledState has a HasTrueSubState to its Mandatory
    /// ActiveState; BoxType holding an AlarmType, the declarations of which the
    /// NodeSet repeats below it as a real one does.
    /// </summary>
    private const string PlantNodes = """
        <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
          <DisplayName>PumpType</DisplayName>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
            <Reference ReferenceType="i=47">ns=1;i=1001</Reference>
            <Reference ReferenceType="i=47">ns=1;i=1002</Reference>
            <Reference ReferenceType="i=47">ns=1;i=1003</Reference>
          </References>
        </UAObjectType>
        <UAVariable NodeId="ns=1;i=1001" BrowseName="1:Speed" ParentNodeId="ns=1;i=1000" DataType="i=11">
          <DisplayName>Speed</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
          </References>
        </UAVariable>
        <UAObject NodeId="ns=1;i=1002" BrowseName="1:Motor" ParentNodeId="ns=1;i=1000">
          <DisplayName>Motor</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=40">i=58</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
          </References>
        </UAObject>
        <UAVariable NodeId="ns=1;i=1003" BrowseName="1:Note" ParentNodeId="ns=1;i=1000" DataType="i=12">
          <DisplayName>Note</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=80</Reference>
          </References>
        </UAVariable>
        <UAObjectType NodeId="ns=1;i=2000" BrowseName="1:AlarmType">
          <DisplayName>AlarmType</DisplayName>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
            <Reference ReferenceType="i=47">ns=1;i=2001</Reference>
            <Reference ReferenceType="i=47">ns=1;i=2002</Reference>
          </References>
        </UAObjectType>
        <UAVariable NodeId="ns=1;i=2001" BrowseName="1:EnabledState" ParentNodeId="ns=1;i=2000" DataType="i=1">
          <DisplayName>EnabledState</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=2000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
            <Reference ReferenceType="i=9004">ns=1;i=2002</Reference>
          </References>
        </UAVariable>
        <UAVariable NodeId="ns=1;i=2002" BrowseName="1:ActiveState" ParentNodeId="ns=1;i=2000" DataType="i=1">
          <DisplayName>ActiveState</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=2000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
            <Reference ReferenceType="i=9004" IsForward="false">ns=1;i=2001</Reference>
          </References>
        </UAVariable>
        <UAObjectType NodeId="ns=1;i=3000" BrowseName="1:BoxType">
          <DisplayName>BoxType</DisplayName>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
            <Reference ReferenceType="i=47">ns=1;i=3001</Reference>
          </References>
        </UAObjectType>
        <UAObject NodeId="ns=1;i=3001" BrowseName="1:Alarm" ParentNodeId="ns=1;i=3000">
          <DisplayName>Alarm</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=3000</Reference>
            <Reference ReferenceType="i=40">ns=1;i=2000</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
            <Reference ReferenceType="i=47">ns=1;i=3002</Reference>
            <Reference ReferenceType="i=47">ns=1;i=3003</Reference>
          </References>
        </UAObject>
        <UAVariable NodeId="ns=1;i=3002" BrowseName="1:EnabledState" ParentNodeId="ns=1;i=3001" DataType="i=1">
          <DisplayName>EnabledState</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=3001</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
            <Reference ReferenceType="i=9004">ns=1;i=3003</Reference>
          </References>
        </UAVariable>
        <UAVariable NodeId="ns=1;i=3003" BrowseName="1:ActiveState" ParentNodeId="ns=1;i=3001" DataType="i=1">
          <DisplayName>ActiveState</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=3001</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
            <Reference ReferenceType="i=9004" IsForward="false">ns=1;i=3002</Reference>
          </References>
        </UAVariable>
        """;

    /// <summary>What InstanceButton_Click does: an instance with the Mandatory children, at the end of the hierarchy.</summary>
    private static Aml.Engine.CAEX.InternalElementType Create(Aml.Engine.CAEX.CAEXDocument document, string type, string name, string hierarchy)
    {
        var typeClass = (Aml.Engine.CAEX.SystemUnitFamilyType)Aml.Engine.CAEX.Extensions.CAEXDocumentExtensions.FindByPath(document, type)!;
        var result = OpcUaAml.Types.TypeInstantiator.Instantiate(typeClass, name, new OpcUaAml.Types.InstantiationOptions { AllowAbstract = true });
        var ih = document.CAEXFile.InstanceHierarchy[hierarchy] ?? document.CAEXFile.InstanceHierarchy.Append(hierarchy);
        ih.InternalElement.Insert(result.Instance, asFirst: false);
        return ih.InternalElement.Last();
    }

    private static string PlantType(string name) => $"[SUC_{Plant}]/[{name}]";

    private static IEnumerable<XElement> References(XElement node, string name, string id) =>
        node.Element(Ua + "References")?.Elements().Where(r => (string?)r.Attribute("ReferenceType") == name || (string?)r.Attribute("ReferenceType") == id) ?? [];

    private static XElement ChildOf(XDocument nodeSet, XElement parent, string browseName) =>
        nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("BrowseName") == browseName && (string?)e.Attribute("ParentNodeId") == (string?)parent.Attribute("NodeId"));

    [Theory]
    [InlineData("OpcUaInstances")]
    [InlineData("Plant")]
    [InlineData("IH_plant")]
    public void An_instance_made_with_the_plugin_comes_back_from_any_hierarchy_of_the_user(string hierarchy)
    {
        var nodeSet = Back(Plant, PlantNodes, document => Create(document, PlantType("PumpType"), "Pump1", hierarchy));

        var pump = ByBrowseName(nodeSet, "1:Pump1");
        Assert.Equal("UAObject", pump.Name.LocalName);
        Assert.StartsWith("ns=1;i=", (string)pump.Attribute("NodeId")!);
        Assert.Equal(["ns=1;i=1000"], References(pump, "HasTypeDefinition", "i=40").Select(r => r.Value));
        Assert.Contains(References(pump, "Organizes", "i=35"), r => (string?)r.Attribute("IsForward") == "false" && r.Value == "i=85");

        // The Mandatory children, with NodeIds of their own in the model's namespace; the Optional one not.
        var speed = ChildOf(nodeSet, pump, "1:Speed");
        var motor = ChildOf(nodeSet, pump, "1:Motor");
        Assert.Equal("UAVariable", speed.Name.LocalName);
        Assert.Equal(["i=63"], References(speed, "HasTypeDefinition", "i=40").Select(r => r.Value));
        Assert.Equal(["i=58"], References(motor, "HasTypeDefinition", "i=40").Select(r => r.Value));
        Assert.NotEqual("ns=1;i=1001", (string?)speed.Attribute("NodeId"));
        Assert.NotEqual("ns=1;i=1002", (string?)motor.Attribute("NodeId"));
        Assert.DoesNotContain(nodeSet.Root!.Elements(), e => (string?)e.Attribute("BrowseName") == "1:Note" && (string?)e.Attribute("ParentNodeId") == (string?)pump.Attribute("NodeId"));
        Assert.Empty(NodeSetExporter.NotesOf(nodeSet));
    }

    [Fact]
    public void An_instance_of_another_model_left_out_is_named_in_the_notes()
    {
        // BaseObjectType is of the UA base model: outside IH_<model> nothing says it belongs to this one.
        var nodeSet = Back(Plant, PlantNodes, document =>
        {
            Create(document, PlantType("PumpType"), "Pump1", "OpcUaInstances");
            Create(document, "[SUC_http://opcfoundation.org/UA/]/[BaseObjectType]", "Cabinet", "OpcUaInstances");
        });

        Assert.Single(nodeSet.Root!.Elements(), e => (string?)e.Attribute("BrowseName") == "1:Pump1");
        Assert.DoesNotContain(nodeSet.Root!.Elements(), e => ((string?)e.Attribute("BrowseName"))?.EndsWith("Cabinet", StringComparison.Ordinal) == true);
        var note = Assert.Single(NodeSetExporter.NotesOf(nodeSet));
        Assert.Contains("Cabinet", note);
        Assert.Contains("OpcUaInstances", note);
        Assert.Contains("IH_plant", note);
    }

    [Fact]
    public void A_reference_between_two_children_of_an_instance_joins_its_own_nodes()
    {
        Aml.Engine.CAEX.InternalElementType? alarm = null;
        var nodeSet = Back(Plant, PlantNodes, document => alarm = Create(document, PlantType("AlarmType"), "Alarm1", "IH_plant"));

        // In AML: the interface lists the ID of the instance's own ActiveState, not the declaration's.
        var enabledElement = alarm!.InternalElement["EnabledState"]!;
        var activeElement = alarm.InternalElement["ActiveState"]!;
        var listed = enabledElement.ExternalInterface.Select(ei => ei.Attribute["ReferenceIds"]).Where(a => a != null)
            .SelectMany(a => a!.Attribute.Select(v => v.Value)).ToList();
        Assert.Equal([activeElement.ID], listed);

        var instance = ByBrowseName(nodeSet, "1:Alarm1");
        var enabled = ChildOf(nodeSet, instance, "1:EnabledState");
        var active = ChildOf(nodeSet, instance, "1:ActiveState");
        Assert.Equal([(string)active.Attribute("NodeId")!], References(enabled, "HasTrueSubState", "i=9004").Where(r => (string?)r.Attribute("IsForward") != "false").Select(r => r.Value));
        Assert.Equal([(string)enabled.Attribute("NodeId")!], References(active, "HasTrueSubState", "i=9004").Where(r => (string?)r.Attribute("IsForward") == "false").Select(r => r.Value));
    }

    [Fact]
    public void A_child_added_by_the_upgrade_lists_the_instance_own_elements()
    {
        // The upgrade looks at instances of "[SUC_…]" paths, which a URI with a slash gives.
        const string plant = "http://test.org/plant/";
        Aml.Engine.CAEX.InternalElementType? alarm = null;
        var nodeSet = Back(plant, PlantNodes, document =>
        {
            alarm = Create(document, $"[SUC_{plant}]/[AlarmType]", "Alarm1", "IH_plant");
            // An instance made before the type declared EnabledState.
            InstanceTests.RemoveChild(alarm, "EnabledState");
            Assert.Equal("EnabledState", Assert.Single(OpcUaAml.Types.InstanceUpgrader.AddMissingMandatory(alarm)).Added);
        });

        var enabledElement = alarm!.InternalElement["EnabledState"]!;
        var activeElement = alarm.InternalElement["ActiveState"]!;
        var listed = enabledElement.ExternalInterface.Select(ei => ei.Attribute["ReferenceIds"]).Where(a => a != null)
            .SelectMany(a => a!.Attribute.Select(v => v.Value)).ToList();
        Assert.Equal([activeElement.ID], listed);

        var instance = ByBrowseName(nodeSet, "1:Alarm1");
        var enabled = ChildOf(nodeSet, instance, "1:EnabledState");
        var active = ChildOf(nodeSet, instance, "1:ActiveState");
        Assert.Equal([(string)active.Attribute("NodeId")!], References(enabled, "HasTrueSubState", "i=9004").Where(r => (string?)r.Attribute("IsForward") != "false").Select(r => r.Value));
    }

    [Fact]
    public void An_instance_of_a_model_with_a_URN_is_checked_and_upgraded()
    {
        // Aml.Engine writes "SUC_urn:test:plant/AlarmType" without brackets: the URI has no slash.
        Back(Plant, PlantNodes, document =>
        {
            var alarm = Create(document, PlantType("AlarmType"), "Alarm1", "IH_plant");
            Assert.Equal("SUC_urn:test:plant/AlarmType", alarm.RefBaseSystemUnitPath);
            InstanceTests.RemoveChild(alarm, "EnabledState");

            Assert.Contains(OpcUaAml.Checks.AnnexAChecker.Check(document), f => f.Rule == OpcUaAml.Checks.Rules.MissingMandatory && f.ElementPath == "IH_plant/Alarm1");
            Assert.Equal("EnabledState", Assert.Single(OpcUaAml.Types.InstanceUpgrader.AddMissingMandatory(alarm)).Added);
        });
    }

    [Fact]
    public void A_reference_inside_a_typed_child_of_an_instance_joins_the_nodes_of_that_child()
    {
        var nodeSet = Back(Plant, PlantNodes, document => Create(document, PlantType("BoxType"), "Box1", "IH_plant"));

        // In the type too: Opc2Aml names the declarations below Alarm by IDs of their path, not by NodeIds.
        var declared = nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("NodeId") == "ns=1;i=3002");
        Assert.Equal(["ns=1;i=3003"], References(declared, "HasTrueSubState", "i=9004").Select(r => r.Value));

        var box = ByBrowseName(nodeSet, "1:Box1");
        var alarm = ChildOf(nodeSet, box, "1:Alarm");
        var enabled = ChildOf(nodeSet, alarm, "1:EnabledState");
        var active = ChildOf(nodeSet, alarm, "1:ActiveState");
        Assert.Equal([(string)active.Attribute("NodeId")!], References(enabled, "HasTrueSubState", "i=9004").Where(r => (string?)r.Attribute("IsForward") != "false").Select(r => r.Value));
        Assert.Equal([(string)enabled.Attribute("NodeId")!], References(active, "HasTrueSubState", "i=9004").Where(r => (string?)r.Attribute("IsForward") == "false").Select(r => r.Value));
    }
}
