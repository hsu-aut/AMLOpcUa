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
    public void A_list_of_bytes_stays_a_list_and_a_ByteString_stays_a_ByteString()
    {
        // The stack decodes a ListOfByte to byte[] and types it as a scalar ByteString;
        // patch 0015 took that for a scalar and wrote Byte 0 (POWERLINK NMT_EPLVersion_U8,
        // NMT_IsochrSlotAssign_AU8), which the ModelCompiler refuses at ValueRank 1.
        string? listType = null, first = null, second = null, emptyType = null, blobType = null, blob = null;
        var nodeSet = Back("urn:test:bytes", """
            <UAObject NodeId="ns=1;i=5000" BrowseName="1:Device">
              <DisplayName>Device</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6001</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6002</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6003</Reference>
              </References>
            </UAObject>
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Bytes" ParentNodeId="ns=1;i=5000" DataType="i=3" ValueRank="1">
              <DisplayName>Bytes</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=63</Reference>
              </References>
              <Value><ListOfByte xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><Byte>5</Byte><Byte>7</Byte></ListOfByte></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6002" BrowseName="1:NoBytes" ParentNodeId="ns=1;i=5000" DataType="i=3" ValueRank="1">
              <DisplayName>NoBytes</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=63</Reference>
              </References>
              <Value><ListOfByte xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd" /></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6003" BrowseName="1:Blob" ParentNodeId="ns=1;i=5000" DataType="i=15">
              <DisplayName>Blob</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=63</Reference>
              </References>
              <Value><ByteString xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">BQc=</ByteString></Value>
            </UAVariable>
            """,
            document =>
            {
                var device = document.CAEXFile.InstanceHierarchy.SelectMany(h => h.Descendants<InternalElementType>()).First(e => e.Name == "Device");
                var value = device.InternalElement["Bytes"]?.Attribute["Value"];
                listType = value?.RefAttributeType;
                first = value?.Attribute["0"]?.Value;
                second = value?.Attribute["1"]?.Value;
                emptyType = device.InternalElement["NoBytes"]?.Attribute["Value"]?.RefAttributeType;
                blobType = device.InternalElement["Blob"]?.Attribute["Value"]?.RefAttributeType;
                blob = device.InternalElement["Blob"]?.Attribute["Value"]?.Value;
            });

        Assert.EndsWith("[ListOfByte]", listType);
        Assert.Equal(("5", "7"), (first, second));
        Assert.EndsWith("[ListOfByte]", emptyType);
        Assert.EndsWith("[ByteString]", blobType);
        Assert.Equal("BQc=", blob);

        var bytes = ByBrowseName(nodeSet, "1:Bytes").Element(Ua + "Value")?.Element(UaTypes + "ListOfByte");
        Assert.Equal(["5", "7"], bytes?.Elements(UaTypes + "Byte").Select(b => b.Value).ToArray());
        Assert.Null(ByBrowseName(nodeSet, "1:Bytes").Element(Ua + "Value")?.Element(UaTypes + "Byte"));
        Assert.Null(ByBrowseName(nodeSet, "1:NoBytes").Element(Ua + "Value")?.Element(UaTypes + "Byte"));
        Assert.Equal("BQc=", ByBrowseName(nodeSet, "1:Blob").Element(Ua + "Value")?.Element(UaTypes + "ByteString")?.Value);
    }

    /// <summary>
    /// A NodeSet of <paramref name="uri"/> that requires <paramref name="required"/>
    /// (the UA base model first), converted with the NodeSets <paramref name="others"/>
    /// in the catalog, and written back.
    /// </summary>
    private static XDocument BackWith(string uri, string[] required, string namespaces, string nodes, params (string File, string Content)[] others)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-inverse-").FullName;
        try
        {
            foreach (var (name, content) in others) File.WriteAllText(Path.Combine(folder, name), content);
            var file = Path.Combine(folder, "Test.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{uri}</Uri>{namespaces}</NamespaceUris>
                  <Models><Model ModelUri="{uri}" Version="1.0.0" PublicationDate="2026-09-19T00:00:00Z">
                    {string.Concat(required.Select(r => $"<RequiredModel ModelUri=\"{r}\" />"))}</Model></Models>
                {nodes}
                </UANodeSet>
                """);
            var catalog = NodeSetCatalog.Create(new[] { folder });
            var result = OpcUaAml.Import.NodeSetImporter.Convert(file, catalog);
            return NodeSetExporter.Export(result.Document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = uri });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_declaration_held_by_its_type_and_by_a_building_block_names_the_type_as_parent()
    {
        // Mining.General: MachineryEquipment (i=5012) is held by its type through
        // HasComponent and by MachineryBuildingBlocks through HasAddIn. Opc2Aml
        // writes it below both; the inverse named the building blocks, the
        // element it met first, and the ModelCompiler added the child twice.
        // Machinery.Examples: Identification is held by an object through
        // HasComponent and by the machine above it through HasAddIn; the
        // component's holder is the parent. In the instance hierarchy Opc2Aml
        // writes the node below the machine only and links the component's
        // holder to it; that HasComponent was lost.
        var nodeSet = Back("urn:test:blocks", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:MachineType">
              <DisplayName>MachineType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5001</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5002</Reference>
              </References>
            </UAObjectType>
            <UAObject NodeId="ns=1;i=5001" BrowseName="1:MachineryBuildingBlocks" ParentNodeId="ns=1;i=1000">
              <DisplayName>MachineryBuildingBlocks</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=61</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
                <Reference ReferenceType="i=17604">ns=1;i=5002</Reference>
              </References>
            </UAObject>
            <UAObject NodeId="ns=1;i=5002" BrowseName="1:Equipment" ParentNodeId="ns=1;i=1000">
              <DisplayName>Equipment</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=17604" IsForward="false">ns=1;i=5001</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAObject>
            <UAObject NodeId="ns=1;i=5010" BrowseName="1:Machine">
              <DisplayName>Machine</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=17604">ns=1;i=5012</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5011</Reference>
              </References>
            </UAObject>
            <UAObject NodeId="ns=1;i=5011" BrowseName="1:Components" ParentNodeId="ns=1;i=5010">
              <DisplayName>Components</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5010</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5012</Reference>
              </References>
            </UAObject>
            <UAObject NodeId="ns=1;i=5012" BrowseName="1:Identification" ParentNodeId="ns=1;i=5011">
              <DisplayName>Identification</DisplayName>
              <References>
                <Reference ReferenceType="i=17604" IsForward="false">ns=1;i=5010</Reference>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5011</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
              </References>
            </UAObject>
            """);

        Assert.Equal("ns=1;i=1000", (string?)ByBrowseName(nodeSet, "1:Equipment").Attribute("ParentNodeId"));
        Assert.Equal("ns=1;i=5011", (string?)ByBrowseName(nodeSet, "1:Identification").Attribute("ParentNodeId"));
        // Both holders keep their references.
        var held = ByBrowseName(nodeSet, "1:Equipment").Element(Ua + "References")!.Elements().Where(r => (string?)r.Attribute("IsForward") == "false").Select(r => r.Value).ToList();
        Assert.Contains("ns=1;i=1000", held);
        Assert.Contains("ns=1;i=5001", held);
        Assert.Contains(ByBrowseName(nodeSet, "1:Components").Element(Ua + "References")!.Elements(),
            r => r.Value == "ns=1;i=5012" && (string?)r.Attribute("IsForward") != "false");
    }

    [Fact]
    public void A_method_of_an_instance_comes_back_as_a_method()
    {
        // IOLink i=10002, IA examples i=7001: a method of an instance, with no
        // MethodDeclarationId. Opc2Aml writes its class path without brackets
        // there ("SUC_OpcAmlMetaModel/UaMethodNodeClass"); the inverse wrote an
        // object, and the ModelCompiler looked for its object type.
        var nodeSet = Back("urn:test:methods", """
            <UAObject NodeId="ns=1;i=5000" BrowseName="1:Manager">
              <DisplayName>Manager</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5001</Reference>
              </References>
            </UAObject>
            <UAMethod NodeId="ns=1;i=5001" BrowseName="1:Remove" ParentNodeId="ns=1;i=5000">
              <DisplayName>Remove</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5000</Reference>
              </References>
            </UAMethod>
            """);

        var method = ByBrowseName(nodeSet, "1:Remove");
        Assert.Equal(Ua + "UAMethod", method.Name);
        Assert.Equal("ns=1;i=5000", (string?)method.Attribute("ParentNodeId"));
        Assert.Null(method.Attribute("MethodDeclarationId"));
    }

    [Fact]
    public void The_required_models_are_all_the_models_converted_with_it_in_the_order_they_depend_on_each_other()
    {
        // Extrusion_v2 Corrugator: the original requires DI, Machinery, the two
        // GeneralTypes and HaulOff; the inverse listed those its namespace table
        // needed, HaulOff alone, and the ModelCompiler met HaulOff before DI.
        // Here the model requires DI and a base model that requires DI; it uses
        // the base model's type only.
        const string baseUri = "urn:test:base";
        var baseModel = $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>{baseUri}</Uri><Uri>{Fixtures.DiUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{baseUri}" Version="2.0.0" PublicationDate="2026-01-01T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" /><RequiredModel ModelUri="{Fixtures.DiUri}" /></Model></Models>
              <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:BaseMachineType">
                <DisplayName>BaseMachineType</DisplayName>
                <References><Reference ReferenceType="i=45" IsForward="false">ns=2;i=1002</Reference></References>
              </UAObjectType>
            </UANodeSet>
            """;
        var nodeSet = BackWith("urn:test:top", new[] { "http://opcfoundation.org/UA/", Fixtures.DiUri, baseUri },
            $"<Uri>{Fixtures.DiUri}</Uri><Uri>{baseUri}</Uri>", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:TopMachineType">
              <DisplayName>TopMachineType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">ns=3;i=1000</Reference></References>
            </UAObjectType>
            """, ("Base.NodeSet2.xml", baseModel));

        var required = nodeSet.Root!.Element(Ua + "Models")!.Element(Ua + "Model")!.Elements(Ua + "RequiredModel").ToList();
        Assert.Equal(new[] { "http://opcfoundation.org/UA/", Fixtures.DiUri, baseUri }, required.Select(r => (string?)r.Attribute("ModelUri")));
        Assert.Equal("2.0.0", (string?)required[2].Attribute("Version"));
    }

    [Fact]
    public void A_required_model_of_instances_only_is_required_too()
    {
        // PADIM, WMTP, MetalForming …: the original requires the IRDI dictionary,
        // a model of instances only, which has no libraries in AML.
        const string dictUri = "urn:test:dict";
        var dictionary = $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>{dictUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{dictUri}" Version="1.0.0" PublicationDate="2026-01-01T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" /></Model></Models>
              <UAObject NodeId="ns=1;s=0112/2///61987#ABA827#003" BrowseName="1:0112/2///61987#ABA827#003">
                <DisplayName>0112/2///61987#ABA827#003</DisplayName>
                <References>
                  <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                  <Reference ReferenceType="i=40">i=58</Reference>
                </References>
              </UAObject>
            </UANodeSet>
            """;
        var nodeSet = BackWith("urn:test:user", new[] { "http://opcfoundation.org/UA/", dictUri }, $"<Uri>{dictUri}</Uri>", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:UserType">
              <DisplayName>UserType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            """, ("Dict.NodeSet2.xml", dictionary));

        var required = nodeSet.Root!.Element(Ua + "Models")!.Element(Ua + "Model")!.Elements(Ua + "RequiredModel");
        Assert.Equal(new[] { "http://opcfoundation.org/UA/", dictUri }, required.Select(r => (string?)r.Attribute("ModelUri")));
    }

    [Fact]
    public void The_NodeIds_in_the_AML_are_written_as_the_comparison_writes_them()
    {
        // The comparison writes the base model's NodeIds bare ("i=85"); the set kept
        // "nsu=http://opcfoundation.org/UA/;i=85", so for the base model every lost
        // fact counted as never carried into AML.
        var ids = AnnexAInverse.NodeIdsIn(di.Result.Document.CAEXFile.Node);

        Assert.Contains("i=85", ids);
        Assert.DoesNotContain("nsu=http://opcfoundation.org/UA/;i=85", ids);
        Assert.Contains(ids, id => id.StartsWith("nsu=" + Fixtures.DiUri + ";", StringComparison.Ordinal));
    }

    [Fact]
    public void Fields_Annex_A_types_with_classes_of_the_meta_model_come_back_with_their_types()
    {
        // The base model's BuiltInType fields (Byte, OPC 10000-83 A.3.6) and
        // AttributeId fields (IntegerId) have the meta model's BuiltInType and
        // AttributeId enumerations as type, and RelativePathElement's
        // ReferenceTypeId has ExplicitNodeId; the inverse wrote the fields
        // without a type.
        var nodeSet = Back("urn:test:fieldtypes", """
            <UADataType NodeId="ns=1;i=3000" BrowseName="1:Described">
              <DisplayName>Described</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
              <Definition Name="1:Described">
                <Field Name="Kind" DataType="i=3" />
                <Field Name="Attribute" DataType="i=288" />
                <Field Name="Reference" DataType="i=17" />
              </Definition>
            </UADataType>
            """,
            document =>
            {
                var caex = document.CAEXFile.Node.Name.Namespace;
                var type = document.CAEXFile.Node.Descendants(caex + "AttributeType").Single(t => (string?)t.Attribute("Name") == "Described");
                foreach (var (field, meta) in new[] { ("Kind", "BuiltInType"), ("Attribute", "AttributeId"), ("Reference", "ExplicitNodeId") })
                    type.Elements(caex + "Attribute").Single(a => (string?)a.Attribute("Name") == field)
                        .SetAttributeValue("RefAttributeType", "ATL_OpcAmlMetaModel/" + meta);
            });

        var fields = ByBrowseName(nodeSet, "1:Described").Element(Ua + "Definition")!.Elements(Ua + "Field")
            .ToDictionary(f => (string)f.Attribute("Name")!, f => (string?)f.Attribute("DataType"));
        Assert.Equal("i=3", fields["Kind"]);
        Assert.Equal("i=288", fields["Attribute"]);
        Assert.Equal("i=17", fields["Reference"]);
    }

    [Fact]
    public void The_OPC_Foundations_AML_comes_back_without_empty_array_dimensions_and_with_AllowSubTypes()
    {
        // Opc2Aml 1.2.9336, the version of the libraries the OPC Foundation
        // publishes, writes a full StructureField below every field: an
        // ArrayDimensions list with one UInt32 without a value, and the flag as
        // AllowSubtypes. The inverse read the empty list as ArrayDimensions="0"
        // and looked for AllowSubTypes only.
        const string fxData = "http://opcfoundation.org/UA/FX/Data/";
        var document = OpcUaAml.Import.NodeSetImporter.ReadContainer(Fixtures.Path("uafx", "opc.ua.fx.data.nodeset2.xml.amlx"));
        var nodeSet = NodeSetExporter.Export(document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = fxData });
        var original = XDocument.Load(Fixtures.Path("uafx", "opc.ua.fx.data.nodeset2.xml"));

        static IEnumerable<(string Type, string Field, XElement Element)> Fields(XDocument d) =>
            d.Root!.Elements(Ua + "UADataType").SelectMany(t => t.Element(Ua + "Definition")?.Elements(Ua + "Field")
                .Select(f => (((string)t.Attribute("BrowseName")!).Split(':').Last(), (string)f.Attribute("Name")!, f)) ?? []);
        var withDimensions = Fields(original).Where(f => f.Element.Attribute("ArrayDimensions") != null).Select(f => (f.Type, f.Field)).ToHashSet();
        Assert.All(Fields(nodeSet).Where(f => f.Element.Attribute("ArrayDimensions") != null), f => Assert.Contains((f.Type, f.Field), withDimensions));
        var allowSubTypes = Fields(nodeSet).Where(f => (string?)f.Element.Attribute("AllowSubTypes") == "true").Select(f => f.Field).ToList();
        Assert.Contains("CommunicationLinks", allowSubTypes);
        Assert.Contains("Parameter", allowSubTypes);
    }

    [Fact]
    public void A_declaration_of_another_model_is_referenced_not_written()
    {
        // Powertrain: DeviceTypeImage of the model holds DI's <ImageIdentifier>
        // (nsu=…/DI/;i=15056) itself, through HasComponent. Opc2Aml writes the DI
        // node below it; the inverse wrote it into the NodeSet as a node of its
        // own, a second time beside DI's, and the ModelCompiler stopped. The
        // reference stays, as in the original.
        var nodeSet = BackWith("urn:test:foreign", new[] { "http://opcfoundation.org/UA/", Fixtures.DiUri },
            $"<Uri>{Fixtures.DiUri}</Uri>", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:DriveType">
              <DisplayName>DriveType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=5004</Reference>
              </References>
            </UAObjectType>
            <UAObject NodeId="ns=1;i=5004" BrowseName="2:DeviceTypeImage" ParentNodeId="ns=1;i=1000">
              <DisplayName>DeviceTypeImage</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=61</Reference>
                <Reference ReferenceType="i=37">i=80</Reference>
                <Reference ReferenceType="i=47">ns=2;i=15056</Reference>
              </References>
            </UAObject>
            """);

        var nodes = nodeSet.Root!.Elements().Where(e => e.Name.LocalName.StartsWith("UA", StringComparison.Ordinal)).ToList();
        Assert.All(nodes, n => Assert.StartsWith("ns=1;", (string)n.Attribute("NodeId")!));
        var di = nodeSet.Root!.Element(Ua + "NamespaceUris")!.Elements().Select(u => u.Value).ToList().IndexOf(Fixtures.DiUri) + 1;
        Assert.Contains(ByBrowseName(nodeSet, "2:DeviceTypeImage").Element(Ua + "References")!.Elements(),
            r => r.Value == $"ns={di};i=15056" && (string?)r.Attribute("IsForward") != "false");
    }

    [Fact]
    public void A_BrowseName_that_is_no_identifier_gets_the_SymbolicName_the_models_give_it()
    {
        // Pumps: 1XPhase and 2XPhase. Annex A carries no SymbolicName; the
        // ModelCompiler derived one name for both and stopped. The models of
        // the corpus write "S" before such a name and "_" for what an
        // identifier cannot hold (IRDI: 0112/2///61987#ABA827#003 →
        // S0112_2___61987_ABA827_003). Derived, not carried.
        var nodeSet = Back("urn:test:symbolic", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:VibrationType">
              <DisplayName>VibrationType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6001</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6002</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6003</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:1XPhase" SymbolicName="S1XPhase" ParentNodeId="ns=1;i=1000" DataType="i=11">
              <DisplayName>1XPhase</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=63</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6002" BrowseName="1:2X#Phase/1" ParentNodeId="ns=1;i=1000" DataType="i=11">
              <DisplayName>2X#Phase/1</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=63</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6003" BrowseName="1:Phase" ParentNodeId="ns=1;i=1000" DataType="i=11">
              <DisplayName>Phase</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=63</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAVariable>
            """);

        Assert.Equal("S1XPhase", (string?)ByBrowseName(nodeSet, "1:1XPhase").Attribute("SymbolicName"));
        Assert.Equal("S2X_Phase_1", (string?)ByBrowseName(nodeSet, "1:2X#Phase/1").Attribute("SymbolicName"));
        Assert.Null(ByBrowseName(nodeSet, "1:Phase").Attribute("SymbolicName"));
    }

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

    [Fact]
    public void LocalizedTexts_come_back_with_their_locale()
    {
        // Annex A writes the locale of a LocalizedText as a LocalizedAttribute named after it,
        // one for each text; the inverse took the text alone (journal measurement R2-1: 6 716
        // locales lost, Descriptions above all, and EnumStrings, EnumValues, field descriptions).
        var nodeSet = Back("urn:test:locales", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
              <DisplayName Locale="de">Pumpentyp</DisplayName>
              <DisplayName Locale="en">Pump type</DisplayName>
              <Description Locale="en">A pump</Description>
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            <UAObjectType NodeId="ns=1;i=1001" BrowseName="1:PlainType">
              <DisplayName>PlainType</DisplayName>
              <Description>No locale</Description>
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            <UADataType NodeId="ns=1;i=3000" BrowseName="1:Level">
              <DisplayName>Level</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=29</Reference>
                <Reference ReferenceType="i=46">ns=1;i=3001</Reference>
              </References>
              <Definition Name="1:Level">
                <Field Name="Low" Value="0"><Description Locale="en">Below the limit</Description></Field>
                <Field Name="High" Value="1" />
              </Definition>
            </UADataType>
            <UAVariable NodeId="ns=1;i=3001" BrowseName="EnumStrings" ParentNodeId="ns=1;i=3000" DataType="i=21" ValueRank="1" ArrayDimensions="2">
              <DisplayName>EnumStrings</DisplayName>
              <References>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=3000</Reference>
              </References>
              <Value>
                <ListOfLocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <LocalizedText><Locale>en</Locale><Text>Low</Text></LocalizedText>
                  <LocalizedText><Locale>en</Locale><Text>High</Text></LocalizedText>
                </ListOfLocalizedText>
              </Value>
            </UAVariable>
            """);

        static IEnumerable<(string?, string)> Texts(XElement node, string name) =>
            node.Elements(Ua + name).Select(e => ((string?)e.Attribute("Locale"), e.Value));
        var pump = ByBrowseName(nodeSet, "1:PumpType");
        Assert.Equal(new (string?, string)[] { ("de", "Pumpentyp"), ("en", "Pump type") }, Texts(pump, "DisplayName"));
        Assert.Equal(new (string?, string)[] { ("en", "A pump") }, Texts(pump, "Description"));
        // A text without a locale stays without one.
        Assert.Equal(new (string?, string)[] { (null, "No locale") }, Texts(ByBrowseName(nodeSet, "1:PlainType"), "Description"));
        var low = ByBrowseName(nodeSet, "1:Level").Element(Ua + "Definition")!.Elements(Ua + "Field").Single(f => (string?)f.Attribute("Name") == "Low");
        Assert.Equal(new (string?, string)[] { ("en", "Below the limit") }, Texts(low, "Description"));
        XNamespace types = "http://opcfoundation.org/UA/2008/02/Types.xsd";
        var strings = nodeSet.Root!.Elements(Ua + "UAVariable").Single(v => (string?)v.Attribute("BrowseName") == "EnumStrings")
            .Descendants(types + "LocalizedText").Select(t => ((string?)t.Element(types + "Locale"), (string?)t.Element(types + "Text")));
        Assert.Equal(new (string?, string?)[] { ("en", "Low"), ("en", "High") }, strings);
    }

    private static readonly XNamespace UaTypes = "http://opcfoundation.org/UA/2008/02/Types.xsd";

    /// <summary>The Value attribute of a class or element, found by its path in the document.</summary>
    private static AttributeType? ValueAttribute(CAEXDocument document, string path, string? child = null)
    {
        var o = document.FindByPath(path) as SystemUnitClassType;
        if (child != null) o = o?.InternalElement[child];
        return o?.Attribute["Value"];
    }

    [Fact]
    public void The_value_of_a_variable_type_goes_into_its_class_and_comes_back()
    {
        // TMC MaterialQuantityVariableType (Double 0), TMC BooleanGuardVariableType
        // (LocalizedText), PNRIO and UAFX VariableTypes with structure values: Opc2Aml
        // wrote the Value attribute of a VariableType's class without the value, and
        // only when the DataType differed from the supertype's (patch 0014). Table A.7
        // maps Value for VariableTypes as for Variables. A declaration of such a type
        // without a value of its own takes none from its type.
        string? quantity = null, sub = null, guard = null, level = null;
        var nodeSet = Back("urn:test:vt", """
            <UAVariableType NodeId="ns=1;i=2000" BrowseName="1:QuantityType" DataType="i=11">
              <DisplayName>QuantityType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
              <Value><Double xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">2.5</Double></Value>
            </UAVariableType>
            <UAVariableType NodeId="ns=1;i=2001" BrowseName="1:SubQuantityType" DataType="i=11">
              <DisplayName>SubQuantityType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">ns=1;i=2000</Reference></References>
              <Value><Double xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">4</Double></Value>
            </UAVariableType>
            <UAVariableType NodeId="ns=1;i=2002" BrowseName="1:GuardType" DataType="i=21">
              <DisplayName>GuardType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
              <Value><LocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><Text>AllConditionsTrue</Text></LocalizedText></Value>
            </UAVariableType>
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:TankType">
              <DisplayName>TankType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6000</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=6000" BrowseName="1:Level" ParentNodeId="ns=1;i=1000" DataType="i=11">
              <DisplayName>Level</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">ns=1;i=2000</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
            </UAVariable>
            """,
            document =>
            {
                quantity = ValueAttribute(document, "[SUC_urn:test:vt]/[QuantityType]")?.Value;
                sub = ValueAttribute(document, "[SUC_urn:test:vt]/[SubQuantityType]")?.Value;
                guard = ValueAttribute(document, "[SUC_urn:test:vt]/[GuardType]")?.Value;
                level = ValueAttribute(document, "[SUC_urn:test:vt]/[TankType]", "Level")?.Value;
            });

        Assert.Equal("2.5", quantity);
        Assert.Equal("4", sub);
        Assert.Equal("AllConditionsTrue", guard);
        Assert.True(string.IsNullOrEmpty(level), $"Level took the type's value {level}");

        Assert.Equal("2.5", ByBrowseName(nodeSet, "1:QuantityType").Element(Ua + "Value")?.Element(UaTypes + "Double")?.Value);
        Assert.Equal("4", ByBrowseName(nodeSet, "1:SubQuantityType").Element(Ua + "Value")?.Element(UaTypes + "Double")?.Value);
        Assert.Equal("AllConditionsTrue", ByBrowseName(nodeSet, "1:GuardType").Element(Ua + "Value")?.Element(UaTypes + "LocalizedText")?.Element(UaTypes + "Text")?.Value);
        Assert.Null(ByBrowseName(nodeSet, "1:Level").Element(Ua + "Value"));
    }

    [Fact]
    public void A_value_whose_shape_differs_from_the_value_rank_keeps_its_shape_and_comes_back()
    {
        // AML Libraries (235 Variables): no DataType and no ValueRank, so scalar
        // BaseDataType, but a ListOfExtensionObject of Arguments as value. I4AAS Keys,
        // PNRIO InputValues, IOLink StaticNumericNodeIdRange (35): ValueRank 1 and a
        // scalar value. Opc2Aml chose the list form from the ValueRank alone and wrote
        // nothing when the value had the other shape (patch 0015). A.3.4 writes an
        // array as a ListOf attribute, a scalar as its AttributeType; the ValueRank is
        // an attribute of its own (Table A.7) and stays as the NodeSet states it.
        string? ids = null, count = null, range = null;
        var nodeSet = Back("urn:test:shape", """
            <UAObject NodeId="ns=1;i=5000" BrowseName="1:Library">
              <DisplayName>Library</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6002</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6003</Reference>
              </References>
            </UAObject>
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Version" ParentNodeId="ns=1;i=5000">
              <DisplayName>Version</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
              </References>
              <Value>
                <ListOfExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <ExtensionObject>
                    <TypeId><Identifier>i=297</Identifier></TypeId>
                    <Body><Argument><Name>2.2.2</Name><DataType><Identifier>i=12</Identifier></DataType><ValueRank>-1</ValueRank></Argument></Body>
                  </ExtensionObject>
                </ListOfExtensionObject>
              </Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6002" BrowseName="1:Count" ParentNodeId="ns=1;i=5000" DataType="i=6" ValueRank="1" ArrayDimensions="0">
              <DisplayName>Count</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
              </References>
              <Value><Int32 xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">7</Int32></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6003" BrowseName="1:Range" ParentNodeId="ns=1;i=5000" DataType="i=291" ValueRank="1">
              <DisplayName>Range</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
              </References>
              <Value><String xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">0:9999</String></Value>
            </UAVariable>
            """,
            document =>
            {
                var library = document.CAEXFile.InstanceHierarchy.SelectMany(h => h.Descendants<InternalElementType>()).First(e => e.Name == "Library");
                ids = library.InternalElement["Version"]?.Attribute["Value"]?.Attribute["0"]?.Attribute["Name"]?.Value;
                count = library.InternalElement["Count"]?.Attribute["Value"]?.Value;
                range = library.InternalElement["Range"]?.Attribute["Value"]?.Value;
            });

        Assert.Equal("2.2.2", ids);
        Assert.Equal("7", count);
        Assert.Equal("0:9999", range);

        var version = ByBrowseName(nodeSet, "1:Version");
        var argument = version.Element(Ua + "Value")?.Element(UaTypes + "ListOfExtensionObject")?.Element(UaTypes + "ExtensionObject");
        Assert.Equal("i=297", argument?.Element(UaTypes + "TypeId")?.Element(UaTypes + "Identifier")?.Value);
        Assert.Equal("2.2.2", argument?.Element(UaTypes + "Body")?.Element(UaTypes + "Argument")?.Element(UaTypes + "Name")?.Value);
        Assert.Null(version.Attribute("ValueRank"));
        var countBack = ByBrowseName(nodeSet, "1:Count");
        Assert.Equal("7", countBack.Element(Ua + "Value")?.Element(UaTypes + "Int32")?.Value);
        Assert.Equal("1", (string?)countBack.Attribute("ValueRank"));
        Assert.Equal("0:9999", ByBrowseName(nodeSet, "1:Range").Element(Ua + "Value")?.Element(UaTypes + "String")?.Value);
    }

    [Fact]
    public void EnumValues_and_EnumStrings_of_a_variable_keep_their_values_and_come_back()
    {
        // 189 EnumValues (Powertrain, ECM, PADIM, WMTP, ...) and 76 EnumStrings
        // (MTConnect, PNDRV, IJT, ...) of discrete variables: Opc2Aml wrote a
        // constraint with the display names in place of the value and dropped the
        // numbers and descriptions (patch 0016). A.3.3 and A.3.4 give the value its
        // form: a ListOfEnumValueType with the fields of each entry, a
        // ListOfLocalizedText. The constraint stays.
        AttributeType? values = null, strings = null;
        var nodeSet = Back("urn:test:enums", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:DriveType">
              <DisplayName>DriveType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6000</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6010</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=6000" BrowseName="1:Mode" ParentNodeId="ns=1;i=1000" DataType="i=7">
              <DisplayName>Mode</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=11238</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
              </References>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6001" BrowseName="EnumValues" ParentNodeId="ns=1;i=6000" DataType="i=7594" ValueRank="1" ArrayDimensions="0">
              <DisplayName>EnumValues</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=6000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
              <Value>
                <ListOfExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <ExtensionObject>
                    <TypeId><Identifier>i=7616</Identifier></TypeId>
                    <Body><EnumValueType><Value>1</Value><DisplayName><Locale>en</Locale><Text>Run</Text></DisplayName><Description><Locale>en</Locale><Text>Running</Text></Description></EnumValueType></Body>
                  </ExtensionObject>
                  <ExtensionObject>
                    <TypeId><Identifier>i=7616</Identifier></TypeId>
                    <Body><EnumValueType><Value>3</Value><DisplayName><Locale>en</Locale><Text>Stop</Text></DisplayName><Description><Locale>en</Locale><Text>Stopped</Text></Description></EnumValueType></Body>
                  </ExtensionObject>
                </ListOfExtensionObject>
              </Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6010" BrowseName="1:Switch" ParentNodeId="ns=1;i=1000" DataType="i=5">
              <DisplayName>Switch</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                <Reference ReferenceType="i=40">i=2376</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6011</Reference>
              </References>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6011" BrowseName="EnumStrings" ParentNodeId="ns=1;i=6010" DataType="i=21" ValueRank="1" ArrayDimensions="0">
              <DisplayName>EnumStrings</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=6010</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
                <Reference ReferenceType="i=37">i=78</Reference>
              </References>
              <Value>
                <ListOfLocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <LocalizedText><Locale>en</Locale><Text>Off</Text></LocalizedText>
                  <LocalizedText><Locale>en</Locale><Text>On</Text></LocalizedText>
                </ListOfLocalizedText>
              </Value>
            </UAVariable>
            """,
            document =>
            {
                var drive = (SystemUnitClassType)document.FindByPath("[SUC_urn:test:enums]/[DriveType]")!;
                values = drive.InternalElement["Mode"]?.InternalElement["EnumValues"]?.Attribute["Value"];
                strings = drive.InternalElement["Switch"]?.InternalElement["EnumStrings"]?.Attribute["Value"];
            });

        Assert.NotNull(values);
        Assert.Equal("3", values!.Attribute["1"]?.Attribute["Value"]?.Value);
        Assert.Equal("Stopped", values.Attribute["1"]?.Attribute["Description"]?.Value);
        Assert.NotEmpty(values.Constraint);
        Assert.NotNull(strings);
        Assert.Equal("On", strings!.Attribute["1"]?.Value);
        Assert.NotEmpty(strings.Constraint);

        var enumValues = ByBrowseName(nodeSet, "EnumValues").Element(Ua + "Value")?.Descendants(UaTypes + "EnumValueType")
            .Select(v => ((string?)v.Element(UaTypes + "Value"), (string?)v.Element(UaTypes + "DisplayName")?.Element(UaTypes + "Text"), (string?)v.Element(UaTypes + "Description")?.Element(UaTypes + "Text")))
            .ToList();
        Assert.Equal(new (string?, string?, string?)[] { ("1", "Run", "Running"), ("3", "Stop", "Stopped") }, enumValues);
        var enumStrings = ByBrowseName(nodeSet, "EnumStrings").Element(Ua + "Value")?.Descendants(UaTypes + "LocalizedText")
            .Select(t => ((string?)t.Element(UaTypes + "Locale"), (string?)t.Element(UaTypes + "Text"))).ToList();
        Assert.Equal(new (string?, string?)[] { ("en", "Off"), ("en", "On") }, enumStrings);
    }

    [Fact]
    public void An_enumeration_field_whose_name_holds_an_underscore_keeps_its_value_and_comes_back()
    {
        // MachineVision SystemState: <State>NST_6_6</State>, the field NST_6 of
        // SystemStateDataType in the XML encoding (name, underscore, value). Opc2Aml
        // split the text on every underscore, took a name of three parts for no
        // number and found no field: the value was written empty (patch 0017). A.3.5
        // writes an enumeration value as the name of its field.
        string? state = null;
        var nodeSet = Back("urn:test:underscore", """
            <UADataType NodeId="ns=1;i=3000" BrowseName="1:StateEnum">
              <DisplayName>StateEnum</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=29</Reference>
                <Reference ReferenceType="i=46">ns=1;i=3002</Reference>
              </References>
              <Definition Name="1:StateEnum">
                <Field Name="NST_5" Value="5" />
                <Field Name="NST_6" Value="6" />
              </Definition>
            </UADataType>
            <UAVariable NodeId="ns=1;i=3002" BrowseName="EnumValues" ParentNodeId="ns=1;i=3000" DataType="i=7594" ValueRank="1" ArrayDimensions="2">
              <DisplayName>EnumValues</DisplayName>
              <References>
                <Reference ReferenceType="i=46" IsForward="false">ns=1;i=3000</Reference>
                <Reference ReferenceType="i=40">i=68</Reference>
              </References>
              <Value>
                <ListOfExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <ExtensionObject><TypeId><Identifier>i=7616</Identifier></TypeId>
                    <Body><EnumValueType><Value>5</Value><DisplayName><Text>NST_5</Text></DisplayName></EnumValueType></Body></ExtensionObject>
                  <ExtensionObject><TypeId><Identifier>i=7616</Identifier></TypeId>
                    <Body><EnumValueType><Value>6</Value><DisplayName><Text>NST_6</Text></DisplayName></EnumValueType></Body></ExtensionObject>
                </ListOfExtensionObject>
              </Value>
            </UAVariable>
            <UADataType NodeId="ns=1;i=3001" BrowseName="1:StateDataType">
              <DisplayName>StateDataType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
              <Definition Name="1:StateDataType">
                <Field Name="State" DataType="ns=1;i=3000" />
                <Field Name="Note" DataType="i=12" />
              </Definition>
            </UADataType>
            <UAObject NodeId="ns=1;i=5000" BrowseName="1:Camera">
              <DisplayName>Camera</DisplayName>
              <References>
                <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                <Reference ReferenceType="i=40">i=58</Reference>
                <Reference ReferenceType="i=47">ns=1;i=6000</Reference>
              </References>
            </UAObject>
            <UAVariable NodeId="ns=1;i=6000" BrowseName="1:SystemState" ParentNodeId="ns=1;i=5000" DataType="ns=1;i=3001">
              <DisplayName>SystemState</DisplayName>
              <References>
                <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5000</Reference>
                <Reference ReferenceType="i=40">i=63</Reference>
              </References>
              <Value>
                <ExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <TypeId><Identifier>ns=1;i=3001</Identifier></TypeId>
                  <Body><StateDataType xmlns="urn:test:underscore/Types.xsd"><State>NST_6_6</State><Note>ok</Note></StateDataType></Body>
                </ExtensionObject>
              </Value>
            </UAVariable>
            """,
            document =>
            {
                var camera = document.CAEXFile.InstanceHierarchy.SelectMany(h => h.Descendants<InternalElementType>()).First(e => e.Name == "Camera");
                state = camera.InternalElement["SystemState"]?.Attribute["Value"]?.Attribute["State"]?.Value;
            });

        Assert.Equal("NST_6", state);
        var body = ByBrowseName(nodeSet, "1:SystemState").Element(Ua + "Value")?.Descendants().FirstOrDefault(e => e.Name.LocalName == "StateDataType");
        Assert.Equal("NST_6_6", body?.Elements().FirstOrDefault(e => e.Name.LocalName == "State")?.Value);
    }

    [Fact]
    public void An_empty_Description_is_written_empty_not_as_null_and_comes_back_empty()
    {
        // DEXPI (273), AML Libraries (106), MachineVision AMCM, ISA-95, AML Topology,
        // AML BaseTypes: <Description/>. Opc2Aml handed the missing text to a Variant
        // and wrote its string, "(null)", which the inverse read as the text (patch
        // 0018). Table A.5 maps the Description to the attribute Description, A.3.7.2
        // makes it an xs:string with the locale as a sub-attribute: an empty text is
        // an empty value.
        string? plain = null, localized = null, locale = null;
        var nodeSet = Back("urn:test:empty", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PlainType">
              <DisplayName>PlainType</DisplayName>
              <Description />
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            <UAObjectType NodeId="ns=1;i=1001" BrowseName="1:LocalizedType">
              <DisplayName>LocalizedType</DisplayName>
              <Description Locale="en" />
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            <UAObjectType NodeId="ns=1;i=1002" BrowseName="1:NoneType">
              <DisplayName>NoneType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            """,
            document =>
            {
                var p = (SystemUnitClassType)document.FindByPath("[SUC_urn:test:empty]/[PlainType]")!;
                var l = (SystemUnitClassType)document.FindByPath("[SUC_urn:test:empty]/[LocalizedType]")!;
                plain = p.Attribute["Description"]?.Value;
                localized = l.Attribute["Description"]?.Value;
                locale = l.Attribute["Description"]?.Attribute["en"]?.Value;
            });

        Assert.Equal("", plain);
        Assert.Equal("", localized);
        Assert.Equal("", locale);
        Assert.DoesNotContain(nodeSet.Root!.Descendants(), e => e.Value == "(null)");

        var plainBack = ByBrowseName(nodeSet, "1:PlainType").Elements(Ua + "Description").ToList();
        Assert.Equal("", Assert.Single(plainBack).Value);
        Assert.Null(plainBack[0].Attribute("Locale"));
        var localizedBack = Assert.Single(ByBrowseName(nodeSet, "1:LocalizedType").Elements(Ua + "Description"));
        Assert.Equal(("en", ""), ((string?)localizedBack.Attribute("Locale"), localizedBack.Value));
        Assert.Empty(ByBrowseName(nodeSet, "1:NoneType").Elements(Ua + "Description"));
    }

    [Fact]
    public void Empty_values_are_written_as_an_empty_Value_and_come_back_empty_not_as_no_value()
    {
        // Patch 0025 (Paper2 review round 3, M2): Opc2Aml wrote an empty String, ByteString,
        // LocalizedText and an empty array like no value at all, an attribute without a Value
        // element, since Aml.Engine leaves out a Value set to "". Table A.7 makes only an
        // absent value NULL: an empty value is written as <Value/> (as patch 0018 does for an
        // empty Description), an empty array as its ListOf attribute with <Value/> and no
        // items. A list whose items have an empty text (IOLink EnumStrings: 246 of 255) was
        // written with items without Value, and the inverse dropped the whole list.
        string? text = null, bytes = null, localized = null, localizedLocale = null, none = null;
        XElement? emptyList = null, noList = null;
        var nodeSet = Back("urn:test:emptyvalues", """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:HolderType">
              <DisplayName>HolderType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6002</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6003</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6004</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6005</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6006</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6007</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Text" ParentNodeId="ns=1;i=1000" DataType="i=12">
              <DisplayName>Text</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
              <Value><String xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"></String></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6002" BrowseName="1:Bytes" ParentNodeId="ns=1;i=1000" DataType="i=15">
              <DisplayName>Bytes</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
              <Value><ByteString xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"></ByteString></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6003" BrowseName="1:Label" ParentNodeId="ns=1;i=1000" DataType="i=21">
              <DisplayName>Label</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
              <Value><LocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><Locale>en</Locale><Text></Text></LocalizedText></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6004" BrowseName="1:Counts" ParentNodeId="ns=1;i=1000" DataType="i=7" ValueRank="1" ArrayDimensions="0">
              <DisplayName>Counts</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
              <Value><ListOfUInt32 xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd" /></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6005" BrowseName="1:Names" ParentNodeId="ns=1;i=1000" DataType="i=21" ValueRank="1" ArrayDimensions="0">
              <DisplayName>Names</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
              <Value><ListOfLocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                <LocalizedText><Locale>en</Locale><Text>NO_DEVICE</Text></LocalizedText>
                <LocalizedText><Locale>en</Locale><Text /></LocalizedText>
                <LocalizedText><Locale>en</Locale><Text>OPERATE</Text></LocalizedText>
              </ListOfLocalizedText></Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6006" BrowseName="1:Nothing" ParentNodeId="ns=1;i=1000" DataType="i=12">
              <DisplayName>Nothing</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6007" BrowseName="1:NoCounts" ParentNodeId="ns=1;i=1000" DataType="i=7" ValueRank="1" ArrayDimensions="0">
              <DisplayName>NoCounts</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
            </UAVariable>
            """,
            document =>
            {
                var holder = (SystemUnitClassType)document.FindByPath("[SUC_urn:test:emptyvalues]/[HolderType]")!;
                AttributeType? V(string child) => holder.InternalElement[child]?.Attribute["Value"];
                text = V("Text")?.Value;
                bytes = V("Bytes")?.Value;
                localized = V("Label")?.Value;
                localizedLocale = V("Label")?.Attribute["en"]?.Value;
                none = V("Nothing")?.Value;
                emptyList = V("Counts")?.Node;
                noList = V("NoCounts")?.Node;
            });

        Assert.Equal("", text);
        Assert.Equal("", bytes);
        Assert.Equal("", localized);
        Assert.Equal("", localizedLocale);
        Assert.Null(none);
        XNamespace caex = emptyList!.Name.Namespace;
        Assert.NotNull(emptyList.Element(caex + "Value"));
        Assert.Empty(emptyList.Elements(caex + "Attribute"));
        Assert.Null(noList?.Element(caex + "Value"));

        XElement? ValueOf(string browseName) => ByBrowseName(nodeSet, browseName).Element(Ua + "Value")?.Elements().SingleOrDefault();
        Assert.Equal(("String", ""), (ValueOf("1:Text")?.Name.LocalName, ValueOf("1:Text")?.Value));
        Assert.Equal(("ByteString", ""), (ValueOf("1:Bytes")?.Name.LocalName, ValueOf("1:Bytes")?.Value));
        var label = ValueOf("1:Label");
        Assert.Equal("LocalizedText", label?.Name.LocalName);
        Assert.Equal(("en", ""), (label?.Element(UaTypes + "Locale")?.Value, label?.Element(UaTypes + "Text")?.Value));
        var counts = ValueOf("1:Counts");
        Assert.Equal("ListOfUInt32", counts?.Name.LocalName);
        Assert.Empty(counts!.Elements());
        var names = ValueOf("1:Names");
        Assert.Equal("ListOfLocalizedText", names?.Name.LocalName);
        Assert.Equal(new[] { "NO_DEVICE", "", "OPERATE" }, names!.Elements().Select(n => n.Element(UaTypes + "Text")?.Value).ToArray());
        Assert.Null(ValueOf("1:Nothing"));
        Assert.Null(ValueOf("1:NoCounts"));
    }

    [Fact]
    public void A_LocalizedText_without_Text_is_written_as_an_empty_Value_and_comes_back_as_the_same_value()
    {
        // Run of record 59413ee: 146 values written <LocalizedText/> (CAS, I4AAS, IJT Base, the
        // Mining and PlasticsRubber models) were written like no value, an attribute without a Value
        // element: patch 0025 covers an empty Text, not a missing one. OPC 10000-6 5.2.2.14 omits
        // the Text when it is null or empty, so both are the same value; Opc2Aml patch 0033 writes it
        // as an empty text (A.3.7.2: <Value/>, and the locale sub-attribute empty), the inverse
        // writes it back as such, and the comparison counts the two spellings as one value.
        string? text = null, textEn = null, localeEn = null, item = null, none = null;
        XElement? unitName = null;
        const string holder = """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:HolderType">
              <DisplayName>HolderType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6002</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6003</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6004</Reference>
                <Reference ReferenceType="i=46">ns=1;i=6005</Reference>
              </References>
            </UAObjectType>
            <UAVariable NodeId="ns=1;i=6005" BrowseName="1:Unit" ParentNodeId="ns=1;i=1000" DataType="i=887">
              <DisplayName>Unit</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
              <Value><ExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><TypeId><Identifier>i=888</Identifier></TypeId>
                <Body><EUInformation><NamespaceUri>http://www.opcfoundation.org/UA/units/un/cefact</NamespaceUri><UnitId>5066068</UnitId><DisplayName /><Description /></EUInformation></Body></ExtensionObject></Value>
            </UAVariable>
            """;
        static string Variable(int id, string name, string rank, string value) => $"""
            <UAVariable NodeId="ns=1;i={id}" BrowseName="1:{name}" ParentNodeId="ns=1;i=1000" DataType="i=21"{rank}>
              <DisplayName>{name}</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference><Reference ReferenceType="i=37">i=78</Reference><Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference></References>
              {value}
            </UAVariable>
            """;
        var values = new Dictionary<string, string>
        {
            ["Label"] = """<Value><LocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd" /></Value>""",
            ["LabelEn"] = """<Value><LocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><Locale>en</Locale></LocalizedText></Value>""",
            ["Labels"] = """<Value><ListOfLocalizedText xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><LocalizedText /><LocalizedText><Text>B</Text></LocalizedText></ListOfLocalizedText></Value>""",
        };
        var nodeSet = Back("urn:test:notext", holder
            + Variable(6001, "Label", "", values["Label"])
            + Variable(6002, "LabelEn", "", values["LabelEn"])
            + Variable(6003, "Labels", " ValueRank=\"1\" ArrayDimensions=\"0\"", values["Labels"])
            + Variable(6004, "Nothing", "", ""),
            document =>
            {
                var type = (SystemUnitClassType)document.FindByPath("[SUC_urn:test:notext]/[HolderType]")!;
                AttributeType? V(string child) => type.InternalElement[child]?.Attribute["Value"];
                text = V("Label")?.Value;
                textEn = V("LabelEn")?.Value;
                localeEn = V("LabelEn")?.Attribute["en"]?.Value;
                item = V("Labels")?.Attribute["0"]?.Value;
                none = V("Nothing")?.Value;
                unitName = V("Unit")?.Attribute["DisplayName"]?.Node;
            });

        Assert.Equal("", text);
        Assert.Equal("", textEn);
        Assert.Equal("", localeEn);
        Assert.Equal("", item);
        Assert.Null(none);
        // Only the Value of a node and its items: a field of a structure without Text (IJT Base's
        // EUInformation) stays without Value, as the inverse reads it back already.
        Assert.NotNull(unitName);
        Assert.Null(unitName!.Element(unitName.Name.Namespace + "Value"));
        foreach (var (name, original) in values)
        {
            var back = ByBrowseName(nodeSet, "1:" + name).Element(Ua + "Value");
            Assert.NotNull(back);
            Assert.Equal(OpcUaAml.Compare.NodeSetComparer.NormalizeValue(XElement.Parse(original)), OpcUaAml.Compare.NodeSetComparer.NormalizeValue(back!));
        }
        Assert.Equal("en", ByBrowseName(nodeSet, "1:LabelEn").Element(Ua + "Value")!.Descendants(UaTypes + "Locale").Single().Value);
        Assert.Null(ByBrowseName(nodeSet, "1:Nothing").Element(Ua + "Value"));
    }

    // ── structures with optional fields (OPC 10000-6, 5.3.6) ─────────────

    /// <summary>
    /// Options has the mandatory Name and the optional Speed, Note and Count, bits 0 to 2
    /// of its EncodingMask; Plain has no optional field. Both have a Default XML encoding.
    /// </summary>
    private static string OptionalNodes(params (string Name, string Body)[] values) => """
        <UADataType NodeId="ns=1;i=3000" BrowseName="1:Options">
          <DisplayName>Options</DisplayName>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=22</Reference>
            <Reference ReferenceType="i=38">ns=1;i=5000</Reference>
          </References>
          <Definition Name="1:Options">
            <Field Name="Name" DataType="i=12" />
            <Field Name="Speed" DataType="i=11" IsOptional="true" />
            <Field Name="Note" DataType="i=12" IsOptional="true" />
            <Field Name="Count" DataType="i=6" IsOptional="true" />
          </Definition>
        </UADataType>
        <UAObject NodeId="ns=1;i=5000" BrowseName="Default XML" SymbolicName="DefaultXml">
          <DisplayName>Default XML</DisplayName>
          <References>
            <Reference ReferenceType="i=38" IsForward="false">ns=1;i=3000</Reference>
            <Reference ReferenceType="i=40">i=76</Reference>
          </References>
        </UAObject>
        <UADataType NodeId="ns=1;i=3001" BrowseName="1:Plain">
          <DisplayName>Plain</DisplayName>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=22</Reference>
            <Reference ReferenceType="i=38">ns=1;i=5001</Reference>
          </References>
          <Definition Name="1:Plain"><Field Name="Name" DataType="i=12" /><Field Name="Speed" DataType="i=11" /></Definition>
        </UADataType>
        <UAObject NodeId="ns=1;i=5001" BrowseName="Default XML" SymbolicName="DefaultXml">
          <DisplayName>Default XML</DisplayName>
          <References>
            <Reference ReferenceType="i=38" IsForward="false">ns=1;i=3001</Reference>
            <Reference ReferenceType="i=40">i=76</Reference>
          </References>
        </UAObject>
        <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:MachineType">
          <DisplayName>MachineType</DisplayName>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
        """ + string.Concat(values.Select((v, i) => $"""
                <Reference ReferenceType="i=46">ns=1;i={1001 + i}</Reference>
        """)) + """
          </References>
        </UAObjectType>
        """ + string.Concat(values.Select((v, i) => $"""
        <UAVariable NodeId="ns=1;i={1001 + i}" BrowseName="1:{v.Name}" ParentNodeId="ns=1;i=1000" DataType="ns=1;i={(v.Body.Contains("<Plain") ? 3001 : 3000)}">
          <DisplayName>{v.Name}</DisplayName>
          <References>
            <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=40">i=68</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
          </References>
          <Value>{OptionalValue(v.Body)}</Value>
        </UAVariable>
        """));

    private static string OptionalValue(string body) => $"""
        <ExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
          <TypeId><Identifier>ns=1;i={(body.Contains("<Plain") ? 5001 : 5000)}</Identifier></TypeId>
          <Body>{body}</Body>
        </ExtensionObject>
        """;

    private void ComesBackEqual(params (string Name, string Body)[] values)
    {
        var nodeSet = Back("urn:test:optional", OptionalNodes(values));
        foreach (var (name, body) in values)
        {
            var back = ByBrowseName(nodeSet, "1:" + name).Element(Ua + "Value");
            Assert.True(back != null, $"{name} has no Value");
            // The inverse gives the encodings new NodeIds; the TypeId is compared by the round trip, not here.
            var original = new XElement(Ua + "Value", XElement.Parse(OptionalValue(body)));
            var copy = new XElement(back!);
            foreach (var value in new[] { original, copy }) value.Descendants().Where(e => e.Name.LocalName == "TypeId").Remove();
            Assert.Equal(OpcUaAml.Compare.NodeSetComparer.NormalizeValue(original), OpcUaAml.Compare.NodeSetComparer.NormalizeValue(copy));
        }
    }

    [Fact]
    public void A_structure_with_some_optional_fields_present_comes_back_with_its_encoding_mask()
    {
        // Speed (bit 0) and Count (bit 2) present, Note (bit 1) absent: mask 5.
        ComesBackEqual(("Some", """<Options xmlns="urn:test:optional/Types.xsd"><EncodingMask>5</EncodingMask><Name>M1</Name><Speed>1500</Speed><Count>3</Count></Options>"""),
            ("Other", """<Options xmlns="urn:test:optional/Types.xsd"><EncodingMask>2</EncodingMask><Name>M2</Name><Note>slow</Note></Options>"""));
    }

    [Fact]
    public void A_structure_with_all_optional_fields_absent_comes_back_with_a_zero_mask()
    {
        ComesBackEqual(("None", """<Options xmlns="urn:test:optional/Types.xsd"><EncodingMask>0</EncodingMask><Name>M1</Name></Options>"""));
    }

    [Fact]
    public void A_structure_without_optional_fields_gets_no_encoding_mask()
    {
        const string plain = """<Plain xmlns="urn:test:optional/Types.xsd"><Name>M1</Name><Speed>1500</Speed></Plain>""";
        ComesBackEqual(("PlainValue", plain));
        var nodeSet = Back("urn:test:optional", OptionalNodes(("PlainValue", plain)));
        var body = ByBrowseName(nodeSet, "1:PlainValue").Descendants().Single(e => e.Name.LocalName == "Plain");
        Assert.Equal(["Name", "Speed"], body.Elements().Select(f => f.Name.LocalName));
    }
}
