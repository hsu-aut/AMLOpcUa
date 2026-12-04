using System.Xml.Linq;
using OpcUaAml.Export;

namespace OpcUaAml.Tests;

/// <summary>
/// Defects that documents written by others showed (measurement R2-9: AML
/// e.V. examples and libraries, MTP manifests, AAS examples). Each test holds
/// a small document with the trait of the one that showed it.
/// </summary>
public class ExportThirdPartyTests
{
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;
    private static readonly DateTime Date = new(2026, 9, 19, 0, 0, 0, DateTimeKind.Utc);

    private static XDocument Export(string caex, bool compat = false) =>
        NodeSetExporter.Export(XDocument.Parse(caex), new NodeSetExportOptions { PublicationDate = Date, XsltCompatibility = compat });

    private static int Ns(XDocument nodeSet, string uri) =>
        nodeSet.Root!.Element(Ua + "NamespaceUris")!.Elements().Select(u => u.Value).ToList().IndexOf(uri) + 1;

    private static XElement Node(XDocument nodeSet, string nodeId) =>
        nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("NodeId") == nodeId);

    private static List<string> Targets(XElement node, string referenceType, bool forward = true) =>
        node.Element(Ua + "References")!.Elements()
            .Where(r => (string?)r.Attribute("ReferenceType") == referenceType && ((string?)r.Attribute("IsForward") != "false") == forward)
            .Select(r => r.Value).ToList();

    /// <summary>The targets with aliases replaced by the NodeIds they stand for.</summary>
    private static List<string> Resolved(XDocument nodeSet, XElement node, string referenceType, bool forward = true)
    {
        var aliases = nodeSet.Root!.Element(Ua + "Aliases")!.Elements().ToDictionary(a => (string)a.Attribute("Alias")!, a => a.Value);
        return Targets(node, referenceType, forward).Select(t => aliases.GetValueOrDefault(t, t)).ToList();
    }

    /// <summary>
    /// Reference targets, DataTypes and ParentNodeIds that are neither a
    /// NodeId nor a declared alias. Opc2Aml stops at the first with
    /// "IdentifierMissing".
    /// </summary>
    internal static List<string> UndeclaredAliases(XDocument nodeSet)
    {
        var aliases = nodeSet.Root!.Element(Ua + "Aliases")!.Elements().Select(a => (string)a.Attribute("Alias")!).ToHashSet(StringComparer.Ordinal);
        var bad = new List<string>();
        foreach (var node in nodeSet.Root.Elements().Where(e => e.Name.LocalName.StartsWith("UA", StringComparison.Ordinal)))
        {
            var targets = node.Descendants(Ua + "Reference").Select(r => r.Value.Trim())
                .Append((string?)node.Attribute("DataType"))
                .Append((string?)node.Attribute("ParentNodeId"))
                .OfType<string>();
            bad.AddRange(targets.Where(t => !aliases.Contains(t) && !t.Contains('='))
                .Select(t => $"{(string?)node.Attribute("NodeId")} -> {t}"));
        }
        return bad;
    }

    // ── a document that holds its own AutomationMLInterfaceClassLib (MTP manifests) ──

    private const string OwnBaseLibrary = """
        <CAEXFile SchemaVersion="2.15" FileName="Manifest.aml">
          <InstanceHierarchy Name="Plant">
            <InternalElement Name="Pump" ID="11111111-1111-1111-1111-111111111111">
              <ExternalInterface Name="Port" ID="aaaaaaaa-1111-1111-1111-111111111111"
                                 RefBaseClassPath="AutomationMLInterfaceClassLib@AutomationMLInterfaceClassLib/AutomationMLBaseInterface/PortConnector" />
            </InternalElement>
          </InstanceHierarchy>
          <InterfaceClassLib Name="AutomationMLInterfaceClassLib">
            <InterfaceClass Name="AutomationMLBaseInterface">
              <InterfaceClass Name="PortConnector" RefBaseClassPath="AutomationMLBaseInterface" />
            </InterfaceClass>
          </InterfaceClassLib>
          <InterfaceClassLib Name="MTPCommunicationICLib">
            <InterfaceClass Name="DataItem" />
          </InterfaceClassLib>
        </CAEXFile>
        """;

    [Fact]
    public void D22_every_alias_the_NodeSet_uses_is_declared()
    {
        var nodeSet = Export(OwnBaseLibrary);

        Assert.Empty(UndeclaredAliases(nodeSet));
        Assert.Empty(ExportConformanceTests.DanglingReferences(nodeSet));
    }

    [Fact]
    public void D22_a_class_without_base_class_derives_from_the_document_own_AutomationMLBaseInterface()
    {
        var nodeSet = Export(OwnBaseLibrary);
        var lib = Ns(nodeSet, "http://opcfoundation.org/UA/AML/AutomationMLInterfaceClassLib");
        var own = Ns(nodeSet, "http://opcfoundation.org/UA/AML/MTPCommunicationICLib");

        Assert.Equal([$"ns={lib};s=AutomationMLBaseInterface"], Targets(Node(nodeSet, $"ns={own};s=DataItem"), "HasSubtype", forward: false));
    }

    [Fact]
    public void D22_an_alias_without_ExternalReference_names_the_class_the_document_holds()
    {
        var nodeSet = Export(OwnBaseLibrary);
        var lib = Ns(nodeSet, "http://opcfoundation.org/UA/AML/AutomationMLInterfaceClassLib");
        var plant = Ns(nodeSet, "http://opcfoundation.org/UA/AML/Plant");

        Assert.Equal([$"ns={lib};s=PortConnector"], Targets(Node(nodeSet, $"ns={plant};s={{aaaaaaaa-1111-1111-1111-111111111111}}"), "HasTypeDefinition"));
    }

    [Fact]
    public void D22_compatibility_mode_writes_the_paths_as_the_XSLT_does()
    {
        Assert.NotEmpty(UndeclaredAliases(Export(OwnBaseLibrary, compat: true)));
    }

    // ── a library without FileName (CAEX 2.15 resources of Aml.Engine) ──

    private const string NoFileName = """
        <CAEXFile SchemaVersion="2.15" FileName="">
          <InterfaceClassLib Name="AutomationMLInterfaceClassLib">
            <InterfaceClass Name="AutomationMLBaseInterface" />
          </InterfaceClassLib>
        </CAEXFile>
        """;

    [Fact]
    public void D23_an_empty_FileName_gives_the_file_a_model_of_its_own()
    {
        var nodeSet = Export(NoFileName);
        var uris = nodeSet.Root!.Element(Ua + "NamespaceUris")!.Elements().Select(u => u.Value).ToList();
        var models = nodeSet.Root.Element(Ua + "Models")!.Elements(Ua + "Model").Select(m => (string)m.Attribute("ModelUri")!).ToList();

        // Not the URI of the AML base types, which index 2 stands for.
        Assert.Equal("http://opcfoundation.org/UA/AML/AutomationMLInterfaceClassLib.aml", uris[0]);
        Assert.Equal("http://opcfoundation.org/UA/AML/", uris[1]);
        Assert.Equal(uris.Count, uris.Distinct().Count());
        Assert.Contains(uris[0], models);
        Assert.Contains(NodeSetExporter.NotesOf(nodeSet), n => n.Contains("FileName") && n.Contains(uris[0]));
    }

    [Fact]
    public void D23_compatibility_mode_names_the_file_after_the_base_types_as_the_XSLT_does()
    {
        var uris = Export(NoFileName, compat: true).Root!.Element(Ua + "NamespaceUris")!.Elements().Select(u => u.Value).ToList();

        Assert.Equal("http://opcfoundation.org/UA/AML/", uris[0]);
    }

    // ── RoleRequirements that hold attributes and interfaces (AR Drive Configurations, AAS examples) ──

    private const string Requirements = """
        <CAEXFile SchemaVersion="2.15" FileName="Drives.aml">
          <InstanceHierarchy Name="Plant">
            <InternalElement Name="Axis" ID="11111111-1111-1111-1111-111111111111">
              <ExternalInterface Name="Shaft" ID="aaaaaaaa-1111-1111-1111-111111111111" />
              <RoleRequirements RefBaseRoleClassPath="Roles/Gear">
                <Attribute Name="Ratio" AttributeDataType="xs:double"><Value>3.5</Value></Attribute>
                <ExternalInterface Name="MotorSide" ID="bbbbbbbb-2222-2222-2222-222222222222" />
              </RoleRequirements>
              <InternalLink Name="Coupling" RefPartnerSideA="11111111-1111-1111-1111-111111111111:Shaft" RefPartnerSideB="11111111-1111-1111-1111-111111111111:MotorSide" />
            </InternalElement>
          </InstanceHierarchy>
          <RoleClassLib Name="Roles">
            <RoleClass Name="Gear" />
          </RoleClassLib>
        </CAEXFile>
        """;

    [Fact]
    public void D24_an_interface_of_RoleRequirements_is_left_out_and_named_in_a_note()
    {
        var nodeSet = Export(Requirements);
        var plant = Ns(nodeSet, "http://opcfoundation.org/UA/AML/Plant");

        Assert.DoesNotContain(nodeSet.Root!.Elements(), e => ((string?)e.Attribute("NodeId") ?? "").Contains("bbbbbbbb-2222"));
        Assert.Empty(Targets(Node(nodeSet, $"ns={plant};s={{aaaaaaaa-1111-1111-1111-111111111111}}"), "HasAMLInternalLink"));
        Assert.Empty(ExportConformanceTests.DanglingReferences(nodeSet));
        // The role reference stays.
        Assert.Single(Targets(Node(nodeSet, $"ns={plant};s={{11111111-1111-1111-1111-111111111111}}"), "HasAMLRoleReference"));
        var note = Assert.Single(NodeSetExporter.NotesOf(nodeSet), n => n.Contains("RoleRequirements"));
        Assert.Contains("'Axis'", note);
        Assert.Contains("Roles/Gear", note);
        Assert.Contains("'MotorSide'", note);
    }

    [Fact]
    public void D24_an_attribute_of_RoleRequirements_is_not_written_as_the_stylesheets_do_and_named_in_a_note()
    {
        var nodeSet = Export(Requirements);

        Assert.DoesNotContain(nodeSet.Root!.Elements(), e => ((string?)e.Attribute("NodeId") ?? "").EndsWith("_Ratio"));
        Assert.Contains("'Ratio'", Assert.Single(NodeSetExporter.NotesOf(nodeSet), n => n.Contains("RoleRequirements")));
    }

    [Fact]
    public void D24_compatibility_mode_writes_the_interface_as_the_XSLT_does()
    {
        var nodeSet = Export(Requirements, compat: true);

        Assert.Contains(nodeSet.Root!.Elements(), e => (string?)e.Attribute("NodeId") is { } id && id.Contains("bbbbbbbb-2222"));
    }

    // ── classes in a library the document neither holds nor references ──

    private const string Elsewhere = """
        <CAEXFile SchemaVersion="2.15" FileName="Elsewhere.aml">
          <InstanceHierarchy Name="Plant">
            <InternalElement Name="Pump" ID="11111111-1111-1111-1111-111111111111" RefBaseSystemUnitPath="VendorSUCLib/Pump">
              <Attribute Name="Speed" AttributeDataType="xs:double" RefAttributeType="VendorATLib/Speed"><Value>3.5</Value></Attribute>
              <ExternalInterface Name="Inlet" ID="aaaaaaaa-1111-1111-1111-111111111111" RefBaseClassPath="VendorICLib/Flange" />
              <SupportedRoleClass RefRoleClassPath="VendorRCLib/Mover" />
            </InternalElement>
          </InstanceHierarchy>
        </CAEXFile>
        """;

    [Theory]
    [InlineData("'Pump'", "VendorSUCLib/Pump")]
    [InlineData("'Speed'", "VendorATLib/Speed")]
    [InlineData("'Inlet'", "VendorICLib/Flange")]
    [InlineData("'Pump'", "VendorRCLib/Mover")]
    public void D25_an_object_whose_class_is_in_no_library_of_the_document_is_named_in_a_note(string element, string path)
    {
        var notes = NodeSetExporter.NotesOf(Export(Elsewhere));

        Assert.Contains(notes, n => n.Contains(element) && n.Contains(path));
    }

    [Fact]
    public void D25_a_path_to_a_class_of_another_kind_is_named_as_such()
    {
        // MTPPy types its OPC UA items by RefBaseSystemUnitPath into its InterfaceClassLib.
        var nodeSet = Export("""
            <CAEXFile SchemaVersion="2.15" FileName="Mtp.aml">
              <InstanceHierarchy Name="Plant">
                <InternalElement Name="Server" ID="11111111-1111-1111-1111-111111111111">
                  <ExternalInterface Name="Level" ID="aaaaaaaa-1111-1111-1111-111111111111" RefBaseSystemUnitPath="MTPCommunicationICLib/OPCUAItem" />
                </InternalElement>
              </InstanceHierarchy>
              <InterfaceClassLib Name="MTPCommunicationICLib">
                <InterfaceClass Name="OPCUAItem" />
              </InterfaceClassLib>
            </CAEXFile>
            """);

        var note = Assert.Single(NodeSetExporter.NotesOf(nodeSet), n => n.Contains("'Level'"));
        // One type definition, from the interface's own template (D27).
        var plant = Ns(nodeSet, "http://opcfoundation.org/UA/AML/Plant");
        Assert.Equal(["CAEXObjectType"], Targets(Node(nodeSet, $"ns={plant};s={{aaaaaaaa-1111-1111-1111-111111111111}}"), "HasTypeDefinition"));
        Assert.Contains("names a class of kind InterfaceClass, no SystemUnitClass", note);
    }

    [Fact]
    public void D25_compatibility_mode_says_nothing_as_the_XSLT()
    {
        Assert.Empty(NodeSetExporter.NotesOf(Export(Elsewhere, compat: true)));
    }

    // ── values that do not fit their declared type (Drive Configurations, ZVEI and BucketMTP manifests) ──

    private const string BadValues = """
        <CAEXFile SchemaVersion="2.15" FileName="Values.aml">
          <RoleClassLib Name="Roles">
            <RoleClass Name="Air">
              <Attribute Name="Rate" AttributeDataType="xs:double"><Value>ToDo</Value></Attribute>
              <Attribute Name="Pressure" AttributeDataType="xs:double"><Value>6.5</Value></Attribute>
            </RoleClass>
          </RoleClassLib>
          <InstanceHierarchy Name="Plant">
            <InternalElement Name="Valve" ID="11111111-1111-1111-1111-111111111111">
              <Attribute Name="WQC" AttributeDataType="xs:byte"><Value>255</Value></Attribute>
              <Attribute Name="Open" AttributeDataType="xs:boolean"><DefaultValue>0.0</DefaultValue></Attribute>
              <Attribute Name="Count" AttributeDataType="xs:int"><Value> 42 </Value></Attribute>
              <Attribute Name="Ready" AttributeDataType="xs:boolean"><Value>True</Value></Attribute>
            </InternalElement>
          </InstanceHierarchy>
        </CAEXFile>
        """;

    private static XElement? ValueOf(XDocument nodeSet, string nodeIdEnd) =>
        nodeSet.Root!.Elements().Single(e => ((string?)e.Attribute("NodeId") ?? "").EndsWith(nodeIdEnd)).Element(Ua + "Value");

    [Theory]
    [InlineData("s=Air_Rate", "'Air'", "'Rate'", "'ToDo'", "xs:double")]
    [InlineData("_WQC", "'Valve'", "'WQC'", "'255'", "xs:byte")]
    [InlineData("_Open", "'Valve'", "'Open'", "'0.0'", "xs:boolean")]
    public void D26_a_value_that_is_not_of_its_type_is_left_out_and_named(string nodeIdEnd, string element, string attribute, string value, string type)
    {
        var nodeSet = Export(BadValues);

        Assert.Null(ValueOf(nodeSet, nodeIdEnd));
        Assert.Contains(NodeSetExporter.NotesOf(nodeSet), n => n.Contains(element) && n.Contains(attribute) && n.Contains(value) && n.Contains(type));
    }

    [Fact]
    public void D26_values_of_their_type_are_written_as_before()
    {
        var nodeSet = Export(BadValues);

        Assert.Equal("6.5", ValueOf(nodeSet, "s=Air_Pressure")!.Value);
        Assert.Equal("42", ValueOf(nodeSet, "_Count")!.Value.Trim());
        // The UA decoder reads "True" although xs:boolean has only "true".
        Assert.Equal("True", ValueOf(nodeSet, "_Ready")!.Value);
        Assert.Equal(3, NodeSetExporter.NotesOf(nodeSet).Count);
    }

    // ── objects without a type definition (Opc2Aml fails on them) ──

    private const string Untyped = """
        <CAEXFile SchemaVersion="2.15" FileName="Untyped.aml">
          <InstanceHierarchy Name="Plant">
            <InternalElement Name="Pump" ID="11111111-1111-1111-1111-111111111111" RefBaseSystemUnitPath="VendorSUCLib/Pump">
              <ExternalInterface Name="Inlet" ID="aaaaaaaa-1111-1111-1111-111111111111" RefBaseClassPath="VendorICLib/Flange" />
              <ExternalInterface Name="Moves" ID="bbbbbbbb-2222-2222-2222-222222222222" />
            </InternalElement>
          </InstanceHierarchy>
        </CAEXFile>
        """;

    [Theory]
    [InlineData("{11111111-1111-1111-1111-111111111111}")]
    [InlineData("{aaaaaaaa-1111-1111-1111-111111111111}")]
    [InlineData("{bbbbbbbb-2222-2222-2222-222222222222}")]
    public void D27_an_object_whose_class_cannot_be_resolved_is_a_CAEXObjectType(string id)
    {
        var nodeSet = Export(Untyped);
        var plant = Ns(nodeSet, "http://opcfoundation.org/UA/AML/Plant");

        Assert.Equal(["CAEXObjectType"], Targets(Node(nodeSet, $"ns={plant};s={id}"), "HasTypeDefinition"));
    }

    [Fact]
    public void D27_the_notes_stay_and_compatibility_mode_leaves_the_objects_untyped()
    {
        Assert.Equal(2, NodeSetExporter.NotesOf(Export(Untyped)).Count);
        var nodeSet = Export(Untyped, compat: true);
        var plant = Ns(nodeSet, "http://opcfoundation.org/UA/AML/Plant");
        Assert.Empty(Targets(Node(nodeSet, $"ns={plant};s={{bbbbbbbb-2222-2222-2222-222222222222}}"), "HasTypeDefinition"));
    }

    // ── paths into the AutomationML standard libraries, which the document does not hold ──

    private const string StandardPaths = """
        <CAEXFile SchemaVersion="2.15" FileName="Standard.aml">
          <InstanceHierarchy Name="Plant">
            <InternalElement Name="Robot" ID="11111111-1111-1111-1111-111111111111">
              <ExternalInterface Name="Any" ID="aaaaaaaa-1111-1111-1111-111111111111" RefBaseClassPath="AutomationMLInterfaceClassLib/AutomationMLBaseInterface" />
              <SupportedRoleClass RefRoleClassPath="AutomationMLBaseRoleClassLib/AutomationMLBaseRole/Resource" />
            </InternalElement>
          </InstanceHierarchy>
          <InterfaceClassLib Name="MyInterfaces">
            <InterfaceClass Name="Endpoint" RefBaseClassPath="AutomationMLInterfaceClassLib/AutomationMLBaseInterface/Communication" />
            <InterfaceClass Name="Plain" />
          </InterfaceClassLib>
          <RoleClassLib Name="MyRoles">
            <RoleClass Name="Device" RefBaseClassPath="AutomationMLBaseRoleClassLib/AutomationMLBaseRole/Resource" />
            <RoleClass Name="Odd" RefBaseClassPath="AutomationMLBaseRoleClassLib/AutomationMLBaseRole/NoSuchRole" />
          </RoleClassLib>
        </CAEXFile>
        """;

    private const string Aml = "http://opcfoundation.org/UA/AML/";

    [Theory]
    [InlineData("MyRoles", "Device", "AutomationMLBaseRoleClassLib", "Resource")]
    [InlineData("MyInterfaces", "Endpoint", "AutomationMLInterfaceClassLib", "Communication")]
    [InlineData("MyInterfaces", "Plain", "AutomationMLInterfaceClassLib", "AutomationMLBaseInterface")]
    public void D28_a_base_class_of_a_standard_library_the_document_does_not_hold_is_the_bundled_one(string lib, string cls, string standardLib, string baseClass)
    {
        var nodeSet = Export(StandardPaths);

        Assert.Equal([$"ns={Ns(nodeSet, Aml + standardLib)};s={baseClass}"], Resolved(nodeSet, Node(nodeSet, $"ns={Ns(nodeSet, Aml + lib)};s={cls}"), "HasSubtype", forward: false));
    }

    [Fact]
    public void D28_roles_and_interfaces_of_the_standard_libraries_resolve_and_the_models_are_required()
    {
        var nodeSet = Export(StandardPaths);
        var plant = Ns(nodeSet, Aml + "Plant");
        var roles = Ns(nodeSet, Aml + "AutomationMLBaseRoleClassLib");
        var interfaces = Ns(nodeSet, Aml + "AutomationMLInterfaceClassLib");

        Assert.Equal([$"ns={roles};s=Resource"], Resolved(nodeSet, Node(nodeSet, $"ns={plant};s={{11111111-1111-1111-1111-111111111111}}"), "HasAMLRoleReference"));
        Assert.Equal([$"ns={interfaces};s=AutomationMLBaseInterface"], Resolved(nodeSet, Node(nodeSet, $"ns={plant};s={{aaaaaaaa-1111-1111-1111-111111111111}}"), "HasTypeDefinition"));
        var required = nodeSet.Root!.Element(Ua + "Models")!.Descendants(Ua + "RequiredModel").Select(m => (string)m.Attribute("ModelUri")!).ToHashSet();
        Assert.Contains(Aml + "AutomationMLBaseRoleClassLib", required);
        Assert.Contains(Aml + "AutomationMLInterfaceClassLib", required);
        Assert.Empty(UndeclaredAliases(nodeSet));
        // A class the bundled library does not have stays a note.
        Assert.Contains("NoSuchRole", Assert.Single(NodeSetExporter.NotesOf(nodeSet)));
    }

    [Fact]
    public void D28_the_classes_known_are_those_of_the_bundled_NodeSet()
    {
        var bundled = XDocument.Load(Path.Combine(OpcUaAml.NodeSets.NodeSetCatalog.BundledFolder, "Opc.Ua.AMLStandardLibraries.NodeSet2.xml"));
        var uris = bundled.Root!.Element(Ua + "NamespaceUris")!.Elements().Select(u => u.Value).ToList();
        var inBundle = bundled.Root.Elements(Ua + "UAObjectType")
            .Select(t => (string)t.Attribute("NodeId")!)
            .Select(id => (Lib: uris[int.Parse(id[3..id.IndexOf(';')]) - 1][Aml.Length..], Class: id[(id.IndexOf(";s=") + 3)..]))
            .OrderBy(x => x).ToList();

        var known = AmlStandardLibrariesForTests().OrderBy(x => x).ToList();

        Assert.Equal(inBundle, known);
    }

    private static IEnumerable<(string Lib, string Class)> AmlStandardLibrariesForTests() =>
        OpcUaAml.Export.NodeSetExporter.StandardLibraryClasses.Select(p => (p[..p.IndexOf('/')], p[(p.LastIndexOf('/') + 1)..]));

    [Fact]
    public void D28_compatibility_mode_leaves_the_base_class_as_the_XSLT_does()
    {
        var uris = Export(StandardPaths, compat: true).Root!.Element(Ua + "NamespaceUris")!.Elements().Select(u => u.Value).ToList();

        Assert.DoesNotContain(Aml + "AutomationMLBaseRoleClassLib", uris);
    }
}
