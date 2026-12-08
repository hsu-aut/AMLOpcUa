using System.Net;
using System.Xml.Linq;
using Aml.Engine.CAEX;
using OpcUaAml.Export;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Tests;

/// <summary>
/// What the AML that Annex A yields carries for the AutomationML library
/// guideline (AutomationML e.V., V1.4.6) where OPC 10000-83 Annex A leaves the
/// choice open or asks the same: the XML Schema names of Table A.2, the
/// "OPC:TypeOnly" marker of A.3.1 and A.11.2.2, a SourceDocumentInformation,
/// versions, IDs and Descriptions in the headers. None of it may change what
/// the inverse of Annex A reads back.
/// </summary>
public class LibraryGuidelineTests(BundledDiConversion di) : IClassFixture<BundledDiConversion>
{
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;
    private static readonly XNamespace UaTypes = NodeSetExporter.UaTypesNamespace;
    private const string TestUri = "urn:test:guideline";
    private static readonly string[] LibraryKinds = { "AttributeTypeLib", "InterfaceClassLib", "RoleClassLib", "SystemUnitClassLib" };
    private static readonly string[] ClassKinds = { "SystemUnitClass", "RoleClass", "InterfaceClass" };

    /// <summary>
    /// A small model with what the tests look at: descriptions in two locales and
    /// none, a ReferenceType with an inverse name, a structure, an interface, an
    /// instance with SByte values. Model Version 1.01, no ModelVersion.
    /// </summary>
    private static readonly Lazy<CAEXDocument> Small = new(() => Convert(TestUri, """Version="1.01" """, """
        <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
          <DisplayName>PumpType</DisplayName>
          <Description Locale="de">Eine Pumpe</Description>
          <Description Locale="en">A pump</Description>
          <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
        </UAObjectType>
        <UAObjectType NodeId="ns=1;i=1001" BrowseName="1:ValveType">
          <DisplayName>ValveType</DisplayName>
          <Description>A valve</Description>
          <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
        </UAObjectType>
        <UAObjectType NodeId="ns=1;i=1002" BrowseName="1:PlainType">
          <DisplayName>PlainType</DisplayName>
          <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
        </UAObjectType>
        <UAObjectType NodeId="ns=1;i=1003" BrowseName="1:IPumpType" IsAbstract="true">
          <DisplayName>IPumpType</DisplayName>
          <Description>What a pump offers</Description>
          <References><Reference ReferenceType="i=45" IsForward="false">i=17602</Reference></References>
        </UAObjectType>
        <UAReferenceType NodeId="ns=1;i=4000" BrowseName="1:Feeds">
          <DisplayName>Feeds</DisplayName>
          <Description>Material flows from the source to the target</Description>
          <References><Reference ReferenceType="i=45" IsForward="false">i=32</Reference></References>
          <InverseName>FedBy</InverseName>
        </UAReferenceType>
        <UADataType NodeId="ns=1;i=3000" BrowseName="1:FlowDataType">
          <DisplayName>FlowDataType</DisplayName>
          <Description>A flow rate with its unit</Description>
          <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
          <Definition Name="1:FlowDataType"><Field Name="Rate" DataType="i=11" /><Field Name="Unit" DataType="i=12" /></Definition>
        </UADataType>
        <UAObject NodeId="ns=1;i=5000" BrowseName="1:Pump1">
          <DisplayName>Pump1</DisplayName>
          <References>
            <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
            <Reference ReferenceType="i=40">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=47">ns=1;i=6000</Reference>
            <Reference ReferenceType="i=47">ns=1;i=6001</Reference>
          </References>
        </UAObject>
        <UAVariable NodeId="ns=1;i=6000" BrowseName="1:Offset" ParentNodeId="ns=1;i=5000" DataType="i=2">
          <DisplayName>Offset</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
          </References>
          <Value><SByte xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">-5</SByte></Value>
        </UAVariable>
        <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Offsets" ParentNodeId="ns=1;i=5000" DataType="i=2" ValueRank="1" ArrayDimensions="2">
          <DisplayName>Offsets</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
          </References>
          <Value><ListOfSByte xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><SByte>-1</SByte><SByte>7</SByte></ListOfSByte></Value>
        </UAVariable>
        """));

    private static CAEXDocument Convert(string uri, string model, string nodes)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-guideline-").FullName;
        try
        {
            var file = Path.Combine(folder, "Test.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{uri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{uri}" {model} PublicationDate="2026-09-19T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                {nodes}
                </UANodeSet>
                """);
            return NodeSetImporter.Convert(file, NodeSetCatalog.Create(Array.Empty<string>())).Document;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static XDocument Inverse(CAEXDocument document, string uri) =>
        NodeSetExporter.Export(document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = uri });

    private static XElement Root(CAEXDocument document) => document.CAEXFile.Node;

    private static XNamespace Caex(XElement root) => root.Name.Namespace;

    private static XElement Library(CAEXDocument document, string name) =>
        Root(document).Elements().Single(e => LibraryKinds.Contains(e.Name.LocalName) && (string?)e.Attribute("Name") == name);

    private static XElement Child(XElement parent, string kind, string name) =>
        parent.Elements(parent.Name.Namespace + kind).Single(e => (string?)e.Attribute("Name") == name);

    private static string? Header(XElement e, string name) => (string?)e.Element(e.Name.Namespace + name);

    private static XElement ByBrowseName(XDocument nodeSet, string browseName) =>
        nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("BrowseName") == browseName);

    // ── patch 0019: SByte is xs:byte (Table A.2, guideline A_NKA_02) ─────────

    [Fact]
    public void SByte_is_the_XML_Schema_type_xs_byte_as_Table_A2_names_it()
    {
        var root = Root(di.Result.Document);
        var sbyteType = Child(Library(di.Result.Document, "ATL_http://opcfoundation.org/UA/"), "AttributeType", "SByte");
        Assert.Equal("xs:byte", (string?)sbyteType.Attribute("AttributeDataType"));
        // "xs:Byte" is no XML Schema type; nothing in the document names it.
        Assert.DoesNotContain(root.Descendants(), e => (string?)e.Attribute("AttributeDataType") == "xs:Byte");
    }

    [Fact]
    public void SByte_values_come_back()
    {
        var nodeSet = Inverse(Small.Value, TestUri);
        var scalar = ByBrowseName(nodeSet, "1:Offset").Element(Ua + "Value")!.Elements().Single();
        Assert.Equal((UaTypes + "SByte", "-5"), (scalar.Name, scalar.Value));
        var list = ByBrowseName(nodeSet, "1:Offsets").Element(Ua + "Value")!.Elements().Single();
        Assert.Equal(UaTypes + "ListOfSByte", list.Name);
        Assert.Equal(new[] { "-1", "7" }, list.Elements(UaTypes + "SByte").Select(v => v.Value));
    }

    // ── patch 0020: the marker is "OPC:TypeOnly" (A.3.1, A.11.2.2) ───────────

    private static List<(XElement Library, string Marker)> TypeOnlyMarkers(CAEXDocument document) =>
        Root(document).Elements().SelectMany(top => top.Descendants(Caex(top) + "AdditionalInformation")
                .Select(ai => (top, ai.Value.Trim())))
            .Where(x => x.Item2 is "OPC:TypeOnly" or "OpcUa:TypeOnly").ToList();

    [Fact]
    public void The_TypeOnly_marker_is_written_as_Annex_A_names_it_and_only_on_types()
    {
        var markers = TypeOnlyMarkers(di.Result.Document);
        Assert.Contains(markers, m => m.Marker == "OPC:TypeOnly");
        Assert.DoesNotContain(markers, m => m.Marker == "OpcUa:TypeOnly");
        // Opc2Aml still removes the marked attributes from classes and instances.
        Assert.All(markers, m => Assert.Contains(m.Library.Name.LocalName, new[] { "AttributeTypeLib", "InterfaceClassLib" }));
    }

    [Fact]
    public void The_inverse_reads_a_document_with_either_spelling_of_the_marker_alike()
    {
        // Documents written before patch 0020, and the libraries the OPC Foundation
        // publishes, say "OpcUa:TypeOnly".
        var text = Small.Value.XDocument.ToString();
        Assert.Contains("TypeOnly", text);
        var annexA = CAEXDocument.LoadFromString(text.Replace("OpcUa:TypeOnly", "OPC:TypeOnly"));
        var old = CAEXDocument.LoadFromString(text.Replace("OPC:TypeOnly", "OpcUa:TypeOnly"));
        Assert.Equal(Inverse(annexA, TestUri).ToString(), Inverse(old, TestUri).ToString());
    }

    // ── patch 0021: SourceDocumentInformation (guideline A_NM_01) ────────────

    private static string PackageVersion()
    {
        var project = XDocument.Load(Path.Combine(Repository.Root, "Aml.Editor.Plugin.OpcUa", "Aml.Editor.Plugin.OpcUa.csproj"));
        return project.Descendants("Version").First().Value.Trim();
    }

    [Fact]
    public void The_document_names_the_program_that_wrote_it_and_the_model()
    {
        var root = Root(di.Result.Document);
        var sdi = Assert.Single(root.Elements(Caex(root) + "SourceDocumentInformation"));
        Assert.Equal("AMLOpcUa", (string?)sdi.Attribute("OriginName"));
        Assert.Equal("https://github.com/hsu-aut/AMLOpcUa", (string?)sdi.Attribute("OriginID"));
        Assert.Equal(PackageVersion(), (string?)sdi.Attribute("OriginVersion"));
        Assert.False(string.IsNullOrWhiteSpace((string?)sdi.Attribute("OriginVendor")));
        Assert.False(string.IsNullOrWhiteSpace((string?)sdi.Attribute("OriginVendorURL")));
        Assert.False(string.IsNullOrWhiteSpace((string?)sdi.Attribute("LastWritingDateTime")));
        Assert.Equal(Fixtures.DiUri, (string?)sdi.Attribute("OriginProjectTitle"));
    }

    [Fact]
    public void The_version_a_document_names_is_the_version_of_the_package()
    {
        var metadata = XDocument.Load(Path.Combine(Repository.Root, "Aml.Editor.Plugin.OpcUa", "Metadata.xml"));
        Assert.Equal(PackageVersion(), SourceDocument.Version);
        Assert.Equal(PackageVersion(), metadata.Descendants("Version").First().Value.Trim());
    }

    // ── patch 0022: versions from the model (guideline A_V_01 to A_V_03) ─────

    private static IEnumerable<XElement> GeneratedLibraries(CAEXDocument document, string uri) =>
        Root(document).Elements().Where(e => LibraryKinds.Contains(e.Name.LocalName)
            && ((string?)e.Attribute("Name"))?.Length > 4 && ((string?)e.Attribute("Name"))![4..] == uri);

    private static void AllVersioned(CAEXDocument document, string uri, string version)
    {
        var libraries = GeneratedLibraries(document, uri).ToList();
        Assert.NotEmpty(libraries);
        foreach (var library in libraries)
        {
            Assert.Equal(version, Header(library, "Version"));
            foreach (var cls in library.Descendants().Where(e => ClassKinds.Contains(e.Name.LocalName)))
                Assert.True(Header(cls, "Version") == version, $"{(string?)cls.Attribute("Name")}: {Header(cls, "Version")}");
        }
    }

    [Fact]
    public void Libraries_and_their_classes_carry_the_model_version_as_a_semantic_version()
    {
        // DI 1.05.0 (ModelVersion 1.5.0), UA 1.05.07 (ModelVersion 1.5.7).
        AllVersioned(di.Result.Document, Fixtures.DiUri, "1.5.0");
        AllVersioned(di.Result.Document, Fixtures.UaUri, "1.5.7");
        // OpcUaLibInfo keeps the model's own Version (OPC 10000-83 7.7).
        var info = Library(di.Result.Document, "SUC_" + Fixtures.DiUri).Descendants().Single(e => e.Name.LocalName == "ModelVersion");
        Assert.Equal("1.05.0", info.Value);
    }

    [Fact]
    public void A_model_version_without_ModelVersion_is_written_without_leading_zeros_in_three_parts()
    {
        AllVersioned(Small.Value, TestUri, "1.1.0");
        var info = Library(Small.Value, "SUC_" + TestUri).Descendants().Single(e => e.Name.LocalName == "ModelVersion");
        Assert.Equal("1.01", info.Value);
    }

    [Fact]
    public void The_ModelVersion_of_a_model_comes_before_its_Version()
    {
        const string uri = "urn:test:modelversion";
        var document = Convert(uri, """Version="1.01" ModelVersion="1.1.3" """, """
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:ThingType">
              <DisplayName>ThingType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            """);
        AllVersioned(document, uri, "1.1.3");
    }

    // ── patch 0023: IDs of libraries and ListOf types (guideline A_AE_ME_07) ──

    [Fact]
    public void Every_generated_library_and_attribute_type_has_an_ID_derived_from_its_namespace_and_name()
    {
        foreach (var document in new[] { di.Result.Document, Small.Value })
        {
            var root = Root(document);
            foreach (var library in root.Elements().Where(e => LibraryKinds.Contains(e.Name.LocalName)))
            {
                var name = (string)library.Attribute("Name")!;
                if (!LibraryMerger.IsGeneratedLibrary(name)) continue;
                var kind = name[..3];
                var rest = name[4..];
                var expected = rest == "OpcAmlMetaModel" ? kind + ";OpcAmlMetaModel" : kind + ";nsu=" + rest;
                Assert.Equal(WebUtility.UrlEncode(expected), (string?)library.Attribute("ID"));

                foreach (var type in library.Elements(Caex(root) + "AttributeType"))
                {
                    var typeName = (string)type.Attribute("Name")!;
                    Assert.True(!string.IsNullOrEmpty((string?)type.Attribute("ID")), $"{name}/{typeName} has no ID");
                    if (rest == "OpcAmlMetaModel")
                        Assert.Equal(WebUtility.UrlEncode(kind + ";OpcAmlMetaModel;" + typeName), (string?)type.Attribute("ID"));
                    if (typeName.StartsWith("ListOf", StringComparison.Ordinal)
                        && (string?)type.Attribute("RefAttributeType") == "AutomationMLBaseAttributeTypeLib/OrderedListType"
                        && library.Elements(Caex(root) + "AttributeType").FirstOrDefault(t => (string?)t.Attribute("Name") == typeName[6..]) is { } element)
                        Assert.Equal(WebUtility.UrlEncode("ListOf;" + WebUtility.UrlDecode((string)element.Attribute("ID")!)), (string?)type.Attribute("ID"));
                }
                foreach (var cls in library.Descendants().Where(e => ClassKinds.Contains(e.Name.LocalName)))
                    Assert.True(!string.IsNullOrEmpty((string?)cls.Attribute("ID")), $"{name}/{(string?)cls.Attribute("Name")} has no ID");
            }

            // Unique among libraries, classes and attribute types.
            var ids = root.Elements().Where(e => LibraryKinds.Contains(e.Name.LocalName) && LibraryMerger.IsGeneratedLibrary((string)e.Attribute("Name")!))
                .SelectMany(l => l.DescendantsAndSelf())
                .Where(e => LibraryKinds.Contains(e.Name.LocalName) || ClassKinds.Contains(e.Name.LocalName) || e.Name.LocalName == "AttributeType")
                .Select(e => (string?)e.Attribute("ID")).Where(id => !string.IsNullOrEmpty(id)).ToList();
            Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        }
    }

    // ── patch 0024: Descriptions in the headers (guideline A_AE_ME_03, A_AE_ME_05) ─

    [Fact]
    public void Classes_attribute_types_and_interface_classes_carry_the_node_Description_in_their_header()
    {
        var document = Small.Value;
        var suc = Library(document, "SUC_" + TestUri);
        Assert.Equal("A pump", Header(Child(suc, "SystemUnitClass", "PumpType"), "Description"));   // en before the first
        Assert.Equal("A valve", Header(Child(suc, "SystemUnitClass", "ValveType"), "Description"));
        Assert.Null(Header(Child(suc, "SystemUnitClass", "PlainType"), "Description"));
        Assert.Equal("What a pump offers", Header(Child(Library(document, "RCL_" + TestUri), "RoleClass", "IPumpType"), "Description"));
        var feeds = Child(Library(document, "ICL_" + TestUri), "InterfaceClass", "Feeds");
        Assert.Equal("Material flows from the source to the target", Header(feeds, "Description"));
        Assert.Equal("Material flows from the source to the target", Header(Child(feeds, "InterfaceClass", "FedBy"), "Description"));
        var atl = Library(document, "ATL_" + TestUri);
        Assert.Equal("A flow rate with its unit", Header(Child(atl, "AttributeType", "FlowDataType"), "Description"));
        Assert.Null(Header(Child(atl, "AttributeType", "ListOfFlowDataType"), "Description"));
        // Instances take nothing from it.
        var root = Root(document);
        Assert.All(root.Elements(Caex(root) + "InstanceHierarchy").Descendants(Caex(root) + "InternalElement"),
            e => Assert.Null(Header(e, "Description")));
    }

    [Fact]
    public void The_inverse_reads_no_Description_from_the_header_of_a_class()
    {
        // The papers measure what Annex A carries: the inverse takes a Description
        // from the attribute Description only, as before patch 0024.
        var document = Small.Value;
        var withHeaders = Inverse(document, TestUri);

        var stripped = CAEXDocument.LoadFromString(document.XDocument.ToString());
        foreach (var header in Root(stripped).Descendants()
                     .Where(e => ClassKinds.Contains(e.Name.LocalName) || e.Name.LocalName == "AttributeType")
                     .Select(e => e.Element(e.Name.Namespace + "Description")).Where(d => d != null).ToList())
            header!.Remove();
        Assert.Equal(Inverse(stripped, TestUri).ToString(), withHeaders.ToString());

        // The ObjectType's Description comes from its attribute, both locales; the
        // ReferenceType and the DataType have none in Annex A's attributes and get none.
        Assert.Equal(new[] { ("de", "Eine Pumpe"), ("en", "A pump") },
            ByBrowseName(withHeaders, "1:PumpType").Elements(Ua + "Description").Select(d => ((string?)d.Attribute("Locale"), d.Value)));
        Assert.Empty(ByBrowseName(withHeaders, "1:Feeds").Elements(Ua + "Description"));
        Assert.Empty(ByBrowseName(withHeaders, "1:FlowDataType").Elements(Ua + "Description"));
    }
}
