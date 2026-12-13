using System.Xml.Linq;
using System.Xml.Schema;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using MarkdownProcessor;
using OpcUaAml.Compare;
using OpcUaAml.Export;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Tests;

/// <summary>
/// Optional additions to OPC 10000-83 Annex A (docs/roundtrip.md, "Additions to Annex A"):
/// what Annex A has no place for, carried in CAEX AdditionalInformation, so
/// that a reader that does not know an addition reads the document as before.
/// Each addition is switched on for the converter and for the inverse alone;
/// off, the converter writes what it wrote before.
/// </summary>
[Trait("Speed", "Slow")]
public class AnnexAExtensionTests
{
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;
    private static readonly XNamespace Info = AnnexAExtensionNames.NodeInfoNamespace;
    private const string Uri = "urn:test:documented";
    private static readonly NodeSetCatalog Catalog = NodeSetCatalog.Create(Array.Empty<string>());

    /// <summary>One node of each class Annex A maps, most with a Documentation; the instance's child without one.</summary>
    private const string Nodes = """
        <UAReferenceType NodeId="ns=1;i=4001" BrowseName="1:Feeds">
          <DisplayName>Feeds</DisplayName>
          <Documentation>https://example.org/docs/Feeds</Documentation>
          <References><Reference ReferenceType="i=45" IsForward="false">i=32</Reference></References>
          <InverseName>FedBy</InverseName>
        </UAReferenceType>
        <UADataType NodeId="ns=1;i=3001" BrowseName="1:Setting">
          <DisplayName>Setting</DisplayName>
          <Documentation>https://example.org/docs/Setting</Documentation>
          <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
          <Definition Name="1:Setting"><Field Name="Speed" DataType="i=11" /></Definition>
        </UADataType>
        <UAVariableType NodeId="ns=1;i=2001" BrowseName="1:SpeedType" DataType="i=11">
          <DisplayName>SpeedType</DisplayName>
          <Documentation>https://example.org/docs/SpeedType</Documentation>
          <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
        </UAVariableType>
        <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
          <DisplayName>PumpType</DisplayName>
          <Documentation>https://example.org/docs/PumpType</Documentation>
          <References>
            <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
            <Reference ReferenceType="i=47">ns=1;i=6001</Reference>
            <Reference ReferenceType="i=47">ns=1;i=7001</Reference>
          </References>
        </UAObjectType>
        <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Speed" ParentNodeId="ns=1;i=1000" DataType="i=11">
          <DisplayName>Speed</DisplayName>
          <Documentation>https://example.org/docs/PumpType/Speed</Documentation>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
          </References>
        </UAVariable>
        <UAMethod NodeId="ns=1;i=7001" BrowseName="1:Start" ParentNodeId="ns=1;i=1000">
          <DisplayName>Start</DisplayName>
          <Documentation>https://example.org/docs/PumpType/Start</Documentation>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=37">i=78</Reference>
          </References>
        </UAMethod>
        <UAObject NodeId="ns=1;i=5100" BrowseName="1:Pump1">
          <DisplayName>Pump1</DisplayName>
          <Documentation>https://example.org/plant/Pump1</Documentation>
          <References>
            <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
            <Reference ReferenceType="i=40">ns=1;i=1000</Reference>
            <Reference ReferenceType="i=47">ns=1;i=6101</Reference>
          </References>
        </UAObject>
        <UAVariable NodeId="ns=1;i=6101" BrowseName="1:Speed" ParentNodeId="ns=1;i=5100" DataType="i=11">
          <DisplayName>Speed</DisplayName>
          <References>
            <Reference ReferenceType="i=47" IsForward="false">ns=1;i=5100</Reference>
            <Reference ReferenceType="i=40">i=63</Reference>
          </References>
        </UAVariable>
        """;

    private static readonly Dictionary<string, string> Documented = new()
    {
        ["ns=1;i=4001"] = "https://example.org/docs/Feeds",
        ["ns=1;i=3001"] = "https://example.org/docs/Setting",
        ["ns=1;i=2001"] = "https://example.org/docs/SpeedType",
        ["ns=1;i=1000"] = "https://example.org/docs/PumpType",
        ["ns=1;i=6001"] = "https://example.org/docs/PumpType/Speed",
        ["ns=1;i=7001"] = "https://example.org/docs/PumpType/Start",
        ["ns=1;i=5100"] = "https://example.org/plant/Pump1",
    };

    /// <summary>The test NodeSet as a file in <paramref name="folder"/>.</summary>
    private static string WriteNodeSet(string folder)
    {
        var file = Path.Combine(folder, "Documented.NodeSet2.xml");
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>{Uri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{Uri}" Version="1.0.0" PublicationDate="2026-12-04T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
            {Nodes}
            </UANodeSet>
            """);
        return file;
    }

    /// <summary>The test NodeSet converted with the additions given.</summary>
    private static ConversionResult Convert(AnnexAExtensions extensions)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName;
        try
        {
            return NodeSetImporter.Convert(WriteNodeSet(folder), Catalog, extensions);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static XDocument Inverse(ConversionResult conversion, AnnexAExtensions extensions) =>
        NodeSetExporter.Export(conversion.Document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = Uri, AnnexAExtensions = extensions,
        });

    private static XElement Node(XDocument nodeSet, string nodeId) =>
        nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("NodeId") == nodeId);

    /// <summary>The Documentation the AdditionalInformation of the elements of a node carries, by element kind.</summary>
    private static List<(string Kind, string Text)> CarriedFor(CAEXDocument document, string nodeIdSuffix) =>
        document.CAEXFile.Node.Descendants()
            .Where(e => e.Name.LocalName is "InternalElement" or "SystemUnitClass" or "AttributeType" or "InterfaceClass" or "RoleClass"
                        && DecodedId(e).EndsWith(nodeIdSuffix, StringComparison.Ordinal))
            .SelectMany(e => e.Elements(e.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo").Elements(Info + "Documentation")
                .Select(d => (e.Name.LocalName, d.Value)))
            .ToList();

    private static string DecodedId(XElement e) => System.Net.WebUtility.UrlDecode((string?)e.Attribute("ID") ?? "");

    [Fact]
    public void The_Documentation_of_every_kind_of_node_goes_into_AdditionalInformation_and_comes_back()
    {
        var extended = Convert(AnnexAExtensions.Documentation);

        // ReferenceType, DataType, VariableType, ObjectType, declarations and an instance: each on its own element.
        foreach (var (id, suffix, kind) in new[]
                 {
                     ("ns=1;i=4001", "i=4001", "InterfaceClass"), ("ns=1;i=3001", "i=3001", "AttributeType"),
                     ("ns=1;i=2001", "i=2001", "SystemUnitClass"), ("ns=1;i=1000", "i=1000", "SystemUnitClass"),
                     ("ns=1;i=6001", "i=6001", "InternalElement"), ("ns=1;i=7001", "i=7001", "InternalElement"),
                     ("ns=1;i=5100", "i=5100", "InternalElement"),
                 })
            Assert.Contains((kind, Documented[id]), CarriedFor(extended.Document, $"{Uri};{suffix}"));

        var back = Inverse(extended, AnnexAExtensions.Documentation);
        foreach (var (id, text) in Documented)
            Assert.Equal(text, (string?)Node(back, id).Element(Ua + "Documentation"));
        // The instance's child has none of its own; the declaration's does not stick to it.
        Assert.Null(Node(back, "ns=1;i=6101").Element(Ua + "Documentation"));

        // Before the References, as UANodeSet.xsd orders a node's elements.
        var schemas = new XmlSchemaSet();
        schemas.Add(NodeSetExporter.UaNodeSetNamespace, Path.Combine(AppContext.BaseDirectory, "UANodeSet.xsd"));
        var errors = new List<string>();
        back.Validate(schemas, (_, e) => errors.Add(e.Message));
        Assert.Empty(errors);
    }

    [Fact]
    public void Without_the_switch_neither_side_carries_Documentation()
    {
        var plain = Convert(AnnexAExtensions.None);
        var extended = Convert(AnnexAExtensions.Documentation);

        Assert.DoesNotContain(plain.Document.CAEXFile.Node.Descendants(), e => e.Name.Namespace == Info);
        Assert.Empty(Inverse(plain, AnnexAExtensions.Documentation).Root!.Descendants(Ua + "Documentation"));
        // The inverse without the switch reads the extended document as the plain one, fact by fact.
        Assert.Empty(new NodeSetComparer().Compare(Inverse(plain, AnnexAExtensions.None), Inverse(extended, AnnexAExtensions.None)));
    }

    [Fact]
    public void The_extended_document_is_valid_CAEX_3_and_the_engine_reads_the_addition_as_AdditionalInformation()
    {
        var extended = Convert(AnnexAExtensions.Documentation);

        Assert.True(extended.Document.Validate(out var messages), string.Join("\n", messages ?? Array.Empty<string>()));
        var pump = (SystemUnitFamilyType)extended.Document.FindByPath($"[SUC_{Uri}]/[PumpType]")!;
        // The engine lists it among the class's AdditionalInformation, as untyped content (its text).
        Assert.Equal("https://example.org/docs/PumpType", Assert.Single(pump.AdditionalInformation.Cast<object>()).ToString());
        var info = Assert.Single(pump.Node.Elements(pump.Node.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo"));
        Assert.Equal("https://example.org/docs/PumpType", (string?)info.Element(Info + "Documentation"));

        // An instance the engine makes of the class does not take the class's own; the
        // declarations it copies keep theirs, with the NodeId attribute of the declaration.
        var instance = pump.CreateClassInstance();
        Assert.Empty(instance.Node.Elements(instance.Node.Name.Namespace + "AdditionalInformation"));
        Assert.Equal("https://example.org/docs/PumpType/Speed",
            (string?)instance.InternalElement["Speed"]!.Node.Elements(instance.Node.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo").Elements(Info + "Documentation").Single());
    }

    [Fact]
    public void The_AML_UA_XSLT_export_of_the_extended_document_adds_only_the_AdditionalInformation_variables()
    {
        var plain = Convert(AnnexAExtensions.None);
        var extended = Convert(AnnexAExtensions.Documentation);

        foreach (var compatible in new[] { false, true })
        {
            var options = new NodeSetExportOptions { PublicationDate = new DateTime(2026, 1, 1), XsltCompatibility = compatible };
            // The time the converter wrote each document is no difference of the addition.
            var differences = new NodeSetComparer().Compare(NodeSetExporter.Export(plain.Document, options), NodeSetExporter.Export(extended.Document, options))
                .Where(d => !d.Path.Contains("CAEXFile_SourceDocumentInformation", StringComparison.Ordinal)).ToList();

            Assert.NotEmpty(differences);
            Assert.All(differences, d =>
            {
                Assert.Equal(DifferenceKind.OnlyRight, d.Kind);
                Assert.Contains("_AdditionalInformation", d.Path);
            });
        }
    }

    [Fact]
    public void A_conversion_with_an_addition_is_cached_apart_and_the_plain_key_stays()
    {
        var file = Catalog.Find(Fixtures.DiUri)!.FilePath;
        var info = NodeSetInfo.Read(file);

        var plain = ConversionCache.Key(info, Catalog);
        Assert.Equal(plain, ConversionCache.Key(info, Catalog, AnnexAExtensions.None));
        Assert.NotEqual(plain, ConversionCache.Key(info, Catalog, AnnexAExtensions.Documentation));
    }

    [Theory]
    [InlineData("documentation", AnnexAExtensions.Documentation)]
    [InlineData("Documentation ,documentation", AnnexAExtensions.Documentation)]
    public void The_names_of_the_additions_are_read_as_given_on_the_command_line(string text, AnnexAExtensions expected)
    {
        Assert.Equal(expected, AnnexAExtensionNames.Parse(new[] { text }));
        Assert.Equal(AnnexAExtensions.None, AnnexAExtensionNames.Parse(Array.Empty<string>()));
        Assert.Equal("documentation", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation));
    }

    [Theory]
    [InlineData("type-dictionaries")]
    [InlineData("encodings")]
    [InlineData("value-states")]
    [InlineData("descriptions")]
    public void A_planned_addition_is_named_but_refused_until_it_is_built(string name)
    {
        var error = Assert.Throws<ArgumentException>(() => AnnexAExtensionNames.Parse(new[] { name }));
        Assert.Contains("not built yet", error.Message);
    }

    [Fact]
    public void An_unknown_addition_is_refused_with_the_known_names()
    {
        var error = Assert.Throws<ArgumentException>(() => AnnexAExtensionNames.Parse(new[] { "documentaton" }));
        Assert.Contains("documentation", error.Message);
        Assert.Contains("type-dictionaries", error.Message);
    }

    [Fact]
    public async Task The_command_line_switches_an_addition_on_for_convert_export_and_roundtrip()
    {
        using var uaaml = new Uaaml();
        var nodeSet = WriteNodeSet(uaaml.Folder);
        string In(string name) => Path.Combine(uaaml.Folder, name);

        var plain = await uaaml.RunAsync("convert", nodeSet, "-o", In("plain.aml"));
        var extended = await uaaml.RunAsync("convert", nodeSet, "--annex-a-extension", "documentation", "-o", In("extended.aml"));
        Assert.Equal(0, plain.Exit);
        Assert.Equal(0, extended.Exit);
        Assert.DoesNotContain(AnnexAExtensionNames.NodeInfoNamespace, File.ReadAllText(In("plain.aml")));
        Assert.Contains(AnnexAExtensionNames.NodeInfoNamespace, File.ReadAllText(In("extended.aml")));

        var back = await uaaml.RunAsync("export", In("extended.aml"), "--annex-a-inverse", "--annex-a-extension", "documentation", "-o", In("back.xml"));
        Assert.Equal(0, back.Exit);
        Assert.Equal(Documented.Count, XDocument.Load(In("back.xml")).Root!.Descendants(Ua + "Documentation").Count());
        // The AML-UA-XSLT rules have no use for it: the switch belongs to the inverse.
        Assert.NotEqual(0, (await uaaml.RunAsync("export", In("extended.aml"), "--annex-a-extension", "documentation", "-o", In("xslt.xml"))).Exit);

        var planned = await uaaml.RunAsync("convert", nodeSet, "--annex-a-extension", "encodings", "-o", In("planned.aml"));
        Assert.NotEqual(0, planned.Exit);
        Assert.Contains("not built yet", planned.Error);

        var round = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--annex-a-extension", "documentation", "-o", In("round.md"));
        Assert.Equal(0, round.Exit);
        Assert.Contains($"Documentation kept {Documented.Count}/{Documented.Count}", round.Out);
        // The fixed point converts the result with the same addition, so the Documentation stays.
        Assert.Matches($"Fixed point[^\n]*Documentation kept {Documented.Count}/{Documented.Count}", round.Out);
        // Chain A and the null round trip neither convert by Annex A nor read it back by the inverse.
        Assert.NotEqual(0, (await uaaml.RunAsync("roundtrip", nodeSet, "--annex-a-extension", "documentation")).Exit);
        Assert.NotEqual(0, (await uaaml.RunAsync("roundtrip", nodeSet, "--null", "--annex-a-extension", "documentation")).Exit);
    }
}
