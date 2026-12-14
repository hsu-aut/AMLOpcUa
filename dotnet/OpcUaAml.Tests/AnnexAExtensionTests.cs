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
        Assert.NotEqual(plain, ConversionCache.Key(info, Catalog, AnnexAExtensions.TypeDictionaries));
        Assert.NotEqual(ConversionCache.Key(info, Catalog, AnnexAExtensions.Documentation), ConversionCache.Key(info, Catalog, AnnexAExtensions.TypeDictionaries));
        Assert.NotEqual(plain, ConversionCache.Key(info, Catalog, AnnexAExtensions.Encodings));
        Assert.NotEqual(ConversionCache.Key(info, Catalog, AnnexAExtensions.TypeDictionaries), ConversionCache.Key(info, Catalog, AnnexAExtensions.Encodings));
        Assert.NotEqual(plain, ConversionCache.Key(info, Catalog, AnnexAExtensions.ValueStates));
        Assert.NotEqual(ConversionCache.Key(info, Catalog, AnnexAExtensions.Encodings), ConversionCache.Key(info, Catalog, AnnexAExtensions.ValueStates));
        Assert.NotEqual(plain, ConversionCache.Key(info, Catalog, AnnexAExtensions.Descriptions));
        Assert.NotEqual(ConversionCache.Key(info, Catalog, AnnexAExtensions.ValueStates), ConversionCache.Key(info, Catalog, AnnexAExtensions.Descriptions));
        Assert.NotEqual(ConversionCache.Key(info, Catalog, AnnexAExtensions.ValueStates),
            ConversionCache.Key(info, Catalog, AnnexAExtensions.ValueStates | AnnexAExtensions.Descriptions));
    }

    [Theory]
    [InlineData("documentation", AnnexAExtensions.Documentation)]
    [InlineData("Documentation ,documentation", AnnexAExtensions.Documentation)]
    [InlineData("type-dictionaries", AnnexAExtensions.TypeDictionaries)]
    [InlineData("documentation,Type-Dictionaries", AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries)]
    [InlineData("encodings", AnnexAExtensions.Encodings)]
    [InlineData("documentation,type-dictionaries,encodings", AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings)]
    [InlineData("value-states", AnnexAExtensions.ValueStates)]
    [InlineData("documentation,type-dictionaries,encodings,value-states", AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings | AnnexAExtensions.ValueStates)]
    [InlineData("descriptions", AnnexAExtensions.Descriptions)]
    [InlineData("documentation,type-dictionaries,encodings,value-states,descriptions", AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings | AnnexAExtensions.ValueStates | AnnexAExtensions.Descriptions)]
    public void The_names_of_the_additions_are_read_as_given_on_the_command_line(string text, AnnexAExtensions expected)
    {
        Assert.Equal(expected, AnnexAExtensionNames.Parse(new[] { text }));
        Assert.Equal(AnnexAExtensions.None, AnnexAExtensionNames.Parse(Array.Empty<string>()));
        Assert.Equal("documentation", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation));
        Assert.Equal("documentation,type-dictionaries", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries));
        Assert.Equal("documentation,type-dictionaries,encodings", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings));
        Assert.Equal("documentation,type-dictionaries,encodings,value-states", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings | AnnexAExtensions.ValueStates));
        Assert.Equal("documentation,type-dictionaries,encodings,value-states,descriptions",
            AnnexAExtensionNames.Format(AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings | AnnexAExtensions.ValueStates | AnnexAExtensions.Descriptions));
    }

    [Fact]
    public void Every_named_addition_is_built()
    {
        // The last planned addition, descriptions (E5), is built; the command line refuses none of the names it knows.
        Assert.Equal(new[] { "documentation", "type-dictionaries", "encodings", "value-states", "descriptions" }, AnnexAExtensionNames.All);
        foreach (var name in AnnexAExtensionNames.All)
            Assert.NotEqual(AnnexAExtensions.None, AnnexAExtensionNames.Parse(new[] { name }));
    }

    [Fact]
    public void An_unknown_addition_is_refused_with_the_known_names()
    {
        var error = Assert.Throws<ArgumentException>(() => AnnexAExtensionNames.Parse(new[] { "documentaton" }));
        Assert.Contains("documentation", error.Message);
        Assert.Contains("type-dictionaries", error.Message);
        Assert.Contains("encodings", error.Message);
        Assert.Contains("value-states", error.Message);
        Assert.Contains("descriptions", error.Message);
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
        // A document converted without the addition: read as without the switch, and the export says so.
        var notCarried = await uaaml.RunAsync("export", In("plain.aml"), "--annex-a-inverse", "--annex-a-extension", "documentation", "-o", In("plain-back.xml"));
        Assert.Equal(0, notCarried.Exit);
        Assert.Matches("note: [^\n]*documentation", notCarried.Error);
        Assert.Empty(XDocument.Load(In("plain-back.xml")).Root!.Descendants(Ua + "Documentation"));
        // The AML-UA-XSLT rules have no use for it: the switch belongs to the inverse.
        Assert.NotEqual(0, (await uaaml.RunAsync("export", In("extended.aml"), "--annex-a-extension", "documentation", "-o", In("xslt.xml"))).Exit);

        var unknown = await uaaml.RunAsync("convert", nodeSet, "--annex-a-extension", "descriptoins", "-o", In("unknown.aml"));
        Assert.NotEqual(0, unknown.Exit);
        Assert.Contains("Unknown addition", unknown.Error);

        var round = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--annex-a-extension", "documentation", "-o", In("round.md"));
        Assert.Equal(0, round.Exit);
        Assert.Contains($"Documentation kept {Documented.Count}/{Documented.Count}", round.Out);
        // The fixed point converts the result with the same addition, so the Documentation stays.
        Assert.Matches($"Fixed point[^\n]*Documentation kept {Documented.Count}/{Documented.Count}", round.Out);
        // Chain A and the null round trip neither convert by Annex A nor read it back by the inverse.
        Assert.NotEqual(0, (await uaaml.RunAsync("roundtrip", nodeSet, "--annex-a-extension", "documentation")).Exit);
        Assert.NotEqual(0, (await uaaml.RunAsync("roundtrip", nodeSet, "--null", "--annex-a-extension", "documentation")).Exit);
    }

    // ── E7: type dictionaries ───────────────────────────────────────────────

    private const string DictionaryUri = "urn:test:dictionaries";

    /// <summary>
    /// A model with one structure, its binary encoding, and the type dictionary
    /// that describes it: the dictionary, the description of the structure and
    /// the dictionary's NamespaceUri, written with aliases as published NodeSets
    /// are. Annex A has no element for any of the last three.
    /// </summary>
    private static string WriteDictionaryNodeSet(string folder, string dictionaryValue = "<uax:ByteString>PG9wYzpUeXBlRGljdGlvbmFyeSAvPg==</uax:ByteString>")
    {
        var file = Path.Combine(folder, "Dictionaries.NodeSet2.xml");
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
              <NamespaceUris><Uri>{DictionaryUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{DictionaryUri}" Version="1.0.0" PublicationDate="2026-12-05T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
              <Aliases>
                <Alias Alias="Boolean">i=1</Alias>
                <Alias Alias="String">i=12</Alias>
                <Alias Alias="ByteString">i=15</Alias>
                <Alias Alias="HasEncoding">i=38</Alias>
                <Alias Alias="HasDescription">i=39</Alias>
                <Alias Alias="HasTypeDefinition">i=40</Alias>
                <Alias Alias="HasSubtype">i=45</Alias>
                <Alias Alias="HasProperty">i=46</Alias>
                <Alias Alias="HasComponent">i=47</Alias>
              </Aliases>
              <UADataType NodeId="ns=1;i=3001" BrowseName="1:Setting">
                <DisplayName>Setting</DisplayName>
                <References>
                  <Reference ReferenceType="HasSubtype" IsForward="false">i=22</Reference>
                  <Reference ReferenceType="HasEncoding">ns=1;i=5001</Reference>
                </References>
                <Definition Name="1:Setting"><Field Name="Speed" DataType="i=11" /></Definition>
              </UADataType>
              <UAObject NodeId="ns=1;i=5001" BrowseName="Default Binary" SymbolicName="DefaultBinary">
                <DisplayName>Default Binary</DisplayName>
                <References>
                  <Reference ReferenceType="HasEncoding" IsForward="false">ns=1;i=3001</Reference>
                  <Reference ReferenceType="HasDescription">ns=1;i=6002</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=76</Reference>
                </References>
              </UAObject>
              <UAVariable NodeId="ns=1;i=6001" BrowseName="1:TestDictionary" DataType="ByteString">
                <DisplayName>TestDictionary</DisplayName>
                <Description>The binary schema of the test model</Description>
                <References>
                  <Reference ReferenceType="HasProperty">ns=1;i=6003</Reference>
                  <Reference ReferenceType="HasComponent">ns=1;i=6002</Reference>
                  <Reference ReferenceType="HasComponent" IsForward="false">i=93</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=72</Reference>
                </References>
                <Value>{dictionaryValue}</Value>
              </UAVariable>
              <UAVariable NodeId="ns=1;i=6002" BrowseName="1:Setting" ParentNodeId="ns=1;i=6001" DataType="String">
                <DisplayName>Setting</DisplayName>
                <References>
                  <Reference ReferenceType="HasDescription" IsForward="false">ns=1;i=5001</Reference>
                  <Reference ReferenceType="HasComponent" IsForward="false">ns=1;i=6001</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=69</Reference>
                </References>
                <Value><uax:String>Setting</uax:String></Value>
              </UAVariable>
              <UAVariable NodeId="ns=1;i=6003" BrowseName="NamespaceUri" ParentNodeId="ns=1;i=6001" DataType="String">
                <DisplayName>NamespaceUri</DisplayName>
                <References>
                  <Reference ReferenceType="HasProperty" IsForward="false">ns=1;i=6001</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=68</Reference>
                </References>
                <Value><uax:String>{DictionaryUri}</uax:String></Value>
              </UAVariable>
            </UANodeSet>
            """);
        return file;
    }

    private static readonly string[] DictionaryNodes = { "i=6001", "i=6002", "i=6003" };

    private static ConversionResult ConvertDictionaries(AnnexAExtensions extensions, string? dictionaryValue = null)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName;
        try
        {
            return NodeSetImporter.Convert(dictionaryValue == null ? WriteDictionaryNodeSet(folder) : WriteDictionaryNodeSet(folder, dictionaryValue), Catalog, extensions);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static XDocument InverseDictionaries(ConversionResult conversion, AnnexAExtensions extensions) =>
        NodeSetExporter.Export(conversion.Document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = DictionaryUri, AnnexAExtensions = extensions,
        });

    /// <summary>The OpcUaModelInfo elements in the AdditionalInformation of the libraries of a model.</summary>
    private static List<XElement> ModelInfoOf(CAEXDocument document, string uri) =>
        document.CAEXFile.Node.Elements()
            .Where(l => ((string?)l.Attribute("Name"))?.EndsWith("_" + uri, StringComparison.Ordinal) == true)
            .SelectMany(l => l.Elements(l.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaModelInfo"))
            .ToList();

    /// <summary>The facts of the dictionary nodes of a NodeSet, as the comparison of chain C counts them.</summary>
    private static Dictionary<string, string> DictionaryFacts(XDocument nodeSet) =>
        new NodeSetComparer().Flatten(nodeSet)
            .Where(f => DictionaryNodes.Any(n => f.Key.StartsWith($"node:nsu={DictionaryUri};{n}", StringComparison.Ordinal)))
            .ToDictionary(f => f.Key, f => f.Value);

    [Fact]
    public void The_type_dictionaries_go_into_the_library_of_their_model_and_come_back()
    {
        var extended = ConvertDictionaries(AnnexAExtensions.TypeDictionaries);

        // On the model's AttributeTypeLib, as a fragment of a UANodeSet with the nodes as the file states them.
        var info = Assert.Single(ModelInfoOf(extended.Document, DictionaryUri));
        Assert.Equal("ATL_" + DictionaryUri, (string?)info.Parent!.Parent!.Attribute("Name"));
        var fragment = info.Element(Info + "TypeDictionaries")!.Element(Ua + "UANodeSet")!;
        Assert.Equal(new[] { "ns=1;i=6001", "ns=1;i=6002", "ns=1;i=6003" },
            fragment.Elements(Ua + "UAVariable").Select(v => (string?)v.Attribute("NodeId")));
        Assert.Equal(DictionaryUri, fragment.Element(Ua + "NamespaceUris")!.Element(Ua + "Uri")!.Value);
        // The aliases the nodes use come along, the others do not.
        Assert.Contains("ByteString", fragment.Element(Ua + "Aliases")!.Elements(Ua + "Alias").Select(a => (string?)a.Attribute("Alias")));
        Assert.DoesNotContain("Boolean", fragment.Element(Ua + "Aliases")!.Elements(Ua + "Alias").Select(a => (string?)a.Attribute("Alias")));
        // The UA base model's dictionaries go into its own library the same way.
        Assert.Contains(Assert.Single(ModelInfoOf(extended.Document, "http://opcfoundation.org/UA/")).Descendants(Ua + "UAVariable"),
            v => (string?)v.Attribute("NodeId") == "i=7617");

        var original = XDocument.Load(WriteDictionaryNodeSet(Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName));
        var back = InverseDictionaries(extended, AnnexAExtensions.TypeDictionaries);
        var expected = DictionaryFacts(original);
        var actual = DictionaryFacts(back);
        // Every fact comes back except the reference to the encoding, which Annex A does not carry:
        // the result has no such node, and a reference to it would not load.
        Assert.Equal(new[] { $"node:nsu={DictionaryUri};i=6002/ref:i=39<nsu={DictionaryUri};i=5001" },
            expected.Where(f => !actual.TryGetValue(f.Key, out var v) || v != f.Value).Select(f => f.Key));
        Assert.Equal(expected.Count - 1, actual.Count);

        var schemas = new XmlSchemaSet();
        schemas.Add(NodeSetExporter.UaNodeSetNamespace, Path.Combine(AppContext.BaseDirectory, "UANodeSet.xsd"));
        var errors = new List<string>();
        back.Validate(schemas, (_, e) => errors.Add(e.Message));
        Assert.Empty(errors);
        Assert.Equal("loadable", OpcUaAml.Roundtrip.LoadCheck.Check(back, Array.Empty<string>(), Catalog).Kind);
    }

    [Fact]
    public void A_dictionary_written_as_CDATA_between_white_space_comes_back_with_its_white_space()
    {
        // As MTConnect writes its dictionaries: the ByteString's text is a CDATA section on a line of its own.
        const string value = "<uax:ByteString>\n          <![CDATA[PG9wYzpUeXBlRGljdGlvbmFyeSAv\nPg==]]>\n        </uax:ByteString>";
        var extended = ConvertDictionaries(AnnexAExtensions.TypeDictionaries, value);

        // Read as chain C reads the original: the white space around the CDATA section is part of the value.
        var original = SafeXml.Load(WriteDictionaryNodeSet(Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName, value));
        var back = InverseDictionaries(extended, AnnexAExtensions.TypeDictionaries);
        var key = $"node:nsu={DictionaryUri};i=6001/@Value";
        Assert.StartsWith("ByteString:\n", DictionaryFacts(original)[key]);
        Assert.Equal(DictionaryFacts(original)[key], DictionaryFacts(back)[key]);
    }

    [Fact]
    public void Without_the_switch_neither_side_carries_type_dictionaries()
    {
        var plain = ConvertDictionaries(AnnexAExtensions.None);
        var extended = ConvertDictionaries(AnnexAExtensions.TypeDictionaries);

        Assert.DoesNotContain(plain.Document.CAEXFile.Node.Descendants(), e => e.Name.Namespace == Info);
        Assert.Empty(DictionaryFacts(InverseDictionaries(plain, AnnexAExtensions.TypeDictionaries)));
        // E1 alone does not read them either.
        Assert.Empty(DictionaryFacts(InverseDictionaries(extended, AnnexAExtensions.Documentation)));
        // The inverse without the switch reads the extended document as the plain one, fact by fact.
        Assert.Empty(new NodeSetComparer().Compare(InverseDictionaries(plain, AnnexAExtensions.None), InverseDictionaries(extended, AnnexAExtensions.None)));
    }

    [Fact]
    public void The_document_with_type_dictionaries_is_valid_CAEX_3_and_the_engine_reads_the_addition_as_AdditionalInformation_of_the_library()
    {
        var plain = ConvertDictionaries(AnnexAExtensions.None);
        var extended = ConvertDictionaries(AnnexAExtensions.TypeDictionaries);

        Assert.True(extended.Document.Validate(out var messages), string.Join("\n", messages ?? Array.Empty<string>()));
        var before = plain.Document.CAEXFile.AttributeTypeLib["ATL_" + DictionaryUri]!.AdditionalInformation.Count;
        var library = extended.Document.CAEXFile.AttributeTypeLib["ATL_" + DictionaryUri]!;
        Assert.Equal(before + 1, library.AdditionalInformation.Count);
        // After the AdditionalInformation already there, so their order and names stay.
        Assert.Equal(Info + "OpcUaModelInfo", library.Node.Elements(library.Node.Name.Namespace + "AdditionalInformation").Last().Elements().Single().Name);
    }

    [Fact]
    public void The_AML_UA_XSLT_export_of_the_document_with_type_dictionaries_adds_only_the_AdditionalInformation_variables()
    {
        var plain = ConvertDictionaries(AnnexAExtensions.None);
        var extended = ConvertDictionaries(AnnexAExtensions.TypeDictionaries);

        foreach (var compatible in new[] { false, true })
        {
            var options = new NodeSetExportOptions { PublicationDate = new DateTime(2026, 1, 1), XsltCompatibility = compatible };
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
    public async Task The_command_line_carries_type_dictionaries_through_chain_C_and_its_fixed_point()
    {
        using var uaaml = new Uaaml();
        var nodeSet = WriteDictionaryNodeSet(uaaml.Folder);

        var off = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "-o", Path.Combine(uaaml.Folder, "off.md"));
        var on = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "--annex-a-extension", "type-dictionaries", "-o", Path.Combine(uaaml.Folder, "on.md"));
        Assert.Equal(0, off.Exit);
        Assert.Equal(0, on.Exit);
        // The DataType alone without; the dictionary, its description and its NamespaceUri with. The encoding stays lost.
        Assert.Contains("Nodes present, with their node class 1/5", off.Out);
        Assert.Contains("Nodes present, with their node class 4/5", on.Out);
        // The fixed point converts the result with the addition again: every node of the result stays (with the
        // encodings the inverse writes for the structure anew).
        Assert.Matches(@"Fixed point[^\n]*Nodes present, with their node class (\d+)/\1,", on.Out);
        Assert.Matches(@"Fixed point[^\n]*References kept (\d+)/\1", on.Out);
        Assert.Contains("loadable", File.ReadAllText(Path.Combine(uaaml.Folder, "on.checks.md")));
    }

    // ── E4: encodings ───────────────────────────────────────────────────────

    private const string EncodingUri = "urn:test:encodings";

    /// <summary>
    /// A model with two structures. Setting has three encodings: Default Binary,
    /// described in the type dictionary; Default XML, which only the DataType
    /// points to and whose id lies where the inverse starts the ids it invents;
    /// Default JSON, which only points back to the DataType. Limits has none. An
    /// encoding of no DataType stands beside them.
    /// </summary>
    private static string WriteEncodingNodeSet(string folder)
    {
        var file = Path.Combine(folder, "Encodings.NodeSet2.xml");
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
              <NamespaceUris><Uri>{EncodingUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{EncodingUri}" Version="1.0.0" PublicationDate="2026-12-05T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
              <Aliases>
                <Alias Alias="Boolean">i=1</Alias>
                <Alias Alias="Double">i=11</Alias>
                <Alias Alias="String">i=12</Alias>
                <Alias Alias="ByteString">i=15</Alias>
                <Alias Alias="HasEncoding">i=38</Alias>
                <Alias Alias="HasDescription">i=39</Alias>
                <Alias Alias="HasTypeDefinition">i=40</Alias>
                <Alias Alias="HasSubtype">i=45</Alias>
                <Alias Alias="HasProperty">i=46</Alias>
                <Alias Alias="HasComponent">i=47</Alias>
              </Aliases>
              <UADataType NodeId="ns=1;i=3001" BrowseName="1:Setting">
                <DisplayName>Setting</DisplayName>
                <Documentation>https://example.org/docs/Setting</Documentation>
                <References>
                  <Reference ReferenceType="HasSubtype" IsForward="false">i=22</Reference>
                  <Reference ReferenceType="HasEncoding">ns=1;i=5001</Reference>
                  <Reference ReferenceType="HasEncoding">ns=1;i=100000</Reference>
                </References>
                <Definition Name="1:Setting"><Field Name="Speed" DataType="Double" /></Definition>
              </UADataType>
              <UADataType NodeId="ns=1;i=3003" BrowseName="1:Limits">
                <DisplayName>Limits</DisplayName>
                <References><Reference ReferenceType="HasSubtype" IsForward="false">i=22</Reference></References>
                <Definition Name="1:Limits"><Field Name="Low" DataType="Double" /></Definition>
              </UADataType>
              <UAObject NodeId="ns=1;i=5001" BrowseName="Default Binary" SymbolicName="DefaultBinary">
                <DisplayName>Default Binary</DisplayName>
                <References>
                  <Reference ReferenceType="HasEncoding" IsForward="false">ns=1;i=3001</Reference>
                  <Reference ReferenceType="HasDescription">ns=1;i=6002</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=76</Reference>
                </References>
              </UAObject>
              <UAObject NodeId="ns=1;i=100000" BrowseName="Default XML" SymbolicName="DefaultXml">
                <DisplayName>Default XML</DisplayName>
                <References><Reference ReferenceType="HasTypeDefinition">i=76</Reference></References>
              </UAObject>
              <UAObject NodeId="ns=1;i=5003" BrowseName="Default JSON" SymbolicName="DefaultJson">
                <DisplayName>Default JSON</DisplayName>
                <References>
                  <Reference ReferenceType="HasEncoding" IsForward="false">ns=1;i=3001</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=76</Reference>
                </References>
              </UAObject>
              <UAObject NodeId="ns=1;i=5009" BrowseName="Default Binary" SymbolicName="DefaultBinary">
                <DisplayName>Default Binary</DisplayName>
                <References><Reference ReferenceType="HasTypeDefinition">i=76</Reference></References>
              </UAObject>
              <UAVariable NodeId="ns=1;i=6001" BrowseName="1:TestDictionary" DataType="ByteString">
                <DisplayName>TestDictionary</DisplayName>
                <References>
                  <Reference ReferenceType="HasComponent">ns=1;i=6002</Reference>
                  <Reference ReferenceType="HasComponent" IsForward="false">i=93</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=72</Reference>
                </References>
                <Value><uax:ByteString>PG9wYzpUeXBlRGljdGlvbmFyeSAvPg==</uax:ByteString></Value>
              </UAVariable>
              <UAVariable NodeId="ns=1;i=6002" BrowseName="1:Setting" ParentNodeId="ns=1;i=6001" DataType="String">
                <DisplayName>Setting</DisplayName>
                <References>
                  <Reference ReferenceType="HasDescription" IsForward="false">ns=1;i=5001</Reference>
                  <Reference ReferenceType="HasComponent" IsForward="false">ns=1;i=6001</Reference>
                  <Reference ReferenceType="HasTypeDefinition">i=69</Reference>
                </References>
                <Value><uax:String>Setting</uax:String></Value>
              </UAVariable>
            </UANodeSet>
            """);
        return file;
    }

    private static readonly string[] EncodingNodes = { "i=5001", "i=100000", "i=5003" };
    private const string OrphanEncoding = "i=5009";

    private static ConversionResult ConvertEncodings(AnnexAExtensions extensions)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName;
        try
        {
            return NodeSetImporter.Convert(WriteEncodingNodeSet(folder), Catalog, extensions);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static XDocument InverseEncodings(ConversionResult conversion, AnnexAExtensions extensions) =>
        NodeSetExporter.Export(conversion.Document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = EncodingUri, AnnexAExtensions = extensions,
        });

    private static XDocument OriginalEncodings() =>
        SafeXml.Load(WriteEncodingNodeSet(Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName));

    /// <summary>
    /// The facts chain C counts as serialization artefacts of the test model:
    /// those of its encodings and dictionary nodes, and references to them.
    /// </summary>
    private static Dictionary<string, string> ArtefactFacts(XDocument nodeSet)
    {
        var nodes = EncodingNodes.Append(OrphanEncoding).Concat(new[] { "i=6001", "i=6002" }).Select(n => $"nsu={EncodingUri};{n}").ToHashSet();
        return new NodeSetComparer().Flatten(nodeSet)
            .Where(f => nodes.Any(n => f.Key.StartsWith("node:" + n + "/", StringComparison.Ordinal) || f.Key == "node:" + n
                                       || (f.Key.Contains("/ref:", StringComparison.Ordinal) && (f.Key.EndsWith(">" + n, StringComparison.Ordinal) || f.Key.EndsWith("<" + n, StringComparison.Ordinal)))))
            .ToDictionary(f => f.Key, f => f.Value);
    }

    private static List<string> Lost(Dictionary<string, string> expected, Dictionary<string, string> actual) =>
        expected.Where(f => !actual.TryGetValue(f.Key, out var v) || v != f.Value).Select(f => f.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();

    private static XElement AttributeTypeOf(CAEXDocument document, string uri, string name) =>
        document.CAEXFile.Node.Elements().Single(l => (string?)l.Attribute("Name") == "ATL_" + uri)
            .Elements().Single(e => e.Name.LocalName == "AttributeType" && (string?)e.Attribute("Name") == name);

    private static void AssertLoads(XDocument nodeSet)
    {
        var schemas = new XmlSchemaSet();
        schemas.Add(NodeSetExporter.UaNodeSetNamespace, Path.Combine(AppContext.BaseDirectory, "UANodeSet.xsd"));
        var errors = new List<string>();
        nodeSet.Validate(schemas, (_, e) => errors.Add(e.Message));
        Assert.Empty(errors);
        Assert.Equal("loadable", OpcUaAml.Roundtrip.LoadCheck.Check(nodeSet, Array.Empty<string>(), Catalog).Kind);
    }

    [Fact]
    public void The_encodings_go_into_the_AttributeType_of_their_DataType_and_come_back()
    {
        var extended = ConvertEncodings(AnnexAExtensions.Encodings);

        // On the AttributeType of the DataType, as a fragment of a UANodeSet with the encodings as the file states them.
        var setting = AttributeTypeOf(extended.Document, EncodingUri, "Setting");
        var info = Assert.Single(setting.Elements(setting.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo"));
        Assert.Null(info.Element(Info + "Documentation"));
        var fragment = info.Element(Info + "Encodings")!.Element(Ua + "UANodeSet")!;
        Assert.Equal(new[] { "ns=1;i=5001", "ns=1;i=100000", "ns=1;i=5003" }, fragment.Elements(Ua + "UAObject").Select(o => (string?)o.Attribute("NodeId")));
        Assert.Equal(EncodingUri, fragment.Element(Ua + "NamespaceUris")!.Element(Ua + "Uri")!.Value);
        var aliases = fragment.Element(Ua + "Aliases")!.Elements(Ua + "Alias").Select(a => (string?)a.Attribute("Alias")).ToList();
        Assert.Contains("HasEncoding", aliases);
        Assert.DoesNotContain("ByteString", aliases);
        // A structure without encodings and the encoding of no DataType carry nothing.
        var limits = AttributeTypeOf(extended.Document, EncodingUri, "Limits");
        Assert.Empty(limits.Elements(limits.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo"));
        Assert.DoesNotContain(extended.Document.CAEXFile.Node.Descendants(Ua + "UAObject"), o => (string?)o.Attribute("NodeId") == "ns=1;i=5009");
        // The UA base model's DataTypes carry theirs the same way (Argument and its Default Binary, i=298).
        var argument = AttributeTypeOf(extended.Document, "http://opcfoundation.org/UA/", "Argument");
        Assert.Contains(argument.Descendants(Ua + "UAObject"), o => (string?)o.Attribute("NodeId") == "i=298");

        var back = InverseEncodings(extended, AnnexAExtensions.Encodings);
        // Every fact of the encodings comes back, and the DataType's HasEncoding with them, except the reference to the
        // dictionary's description, which this switch does not carry, and the encoding of no DataType.
        Assert.Equal(new[]
            {
                $"node:nsu={EncodingUri};i=5001/ref:i=39>nsu={EncodingUri};i=6002",
                $"node:nsu={EncodingUri};{OrphanEncoding}",
                $"node:nsu={EncodingUri};{OrphanEncoding}/@BrowseName",
                $"node:nsu={EncodingUri};{OrphanEncoding}/@DisplayName",
                $"node:nsu={EncodingUri};{OrphanEncoding}/ref:i=40>i=76",
            },
            Lost(ArtefactFacts(OriginalEncodings()), ArtefactFacts(back)).Where(k => !k.StartsWith($"node:nsu={EncodingUri};i=600", StringComparison.Ordinal)));
        // Setting points to its own encodings and gets none invented. Limits gets invented ones, above every id the model carries.
        var objects = back.Root!.Elements(Ua + "UAObject").ToList();
        Assert.Equal(new[] { "ns=1;i=100000", "ns=1;i=5001", "ns=1;i=5003" },
            Node(back, "ns=1;i=3001").Descendants(Ua + "Reference").Where(r => (string?)r.Attribute("ReferenceType") is "i=38" or "HasEncoding").Select(r => r.Value).OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal("Default XML", (string?)Node(back, "ns=1;i=100000").Attribute("BrowseName"));
        var invented = objects.Where(o => o.Descendants(Ua + "Reference").Any(r => r.Value == "ns=1;i=3003")).Select(o => (string)o.Attribute("NodeId")!).ToList();
        Assert.Equal(2, invented.Count);
        Assert.All(invented, id => Assert.True(uint.Parse(id[(id.LastIndexOf('=') + 1)..]) >= 200000, id));
        AssertLoads(back);
    }

    [Fact]
    public void With_the_type_dictionaries_the_encodings_and_their_descriptions_keep_their_references()
    {
        var both = AnnexAExtensions.Encodings | AnnexAExtensions.TypeDictionaries;
        var back = InverseEncodings(ConvertEncodings(both), both);

        // Only the encoding of no DataType stays lost.
        Assert.All(Lost(ArtefactFacts(OriginalEncodings()), ArtefactFacts(back)), k => Assert.StartsWith($"node:nsu={EncodingUri};{OrphanEncoding}", k));
        Assert.Contains($"node:nsu={EncodingUri};i=6002/ref:i=39<nsu={EncodingUri};i=5001", ArtefactFacts(back).Keys);
        Assert.Contains($"node:nsu={EncodingUri};i=5001/ref:i=39>nsu={EncodingUri};i=6002", ArtefactFacts(back).Keys);
        AssertLoads(back);

        // The type dictionaries alone still leave out the description's reference to the encoding.
        var dictionariesOnly = InverseEncodings(ConvertEncodings(both), AnnexAExtensions.TypeDictionaries);
        Assert.DoesNotContain($"node:nsu={EncodingUri};i=6002/ref:i=39<nsu={EncodingUri};i=5001", ArtefactFacts(dictionariesOnly).Keys);
        AssertLoads(dictionariesOnly);
    }

    [Fact]
    public void Without_the_switch_neither_side_carries_encodings()
    {
        var plain = ConvertEncodings(AnnexAExtensions.None);
        var extended = ConvertEncodings(AnnexAExtensions.Encodings);

        Assert.DoesNotContain(plain.Document.CAEXFile.Node.Descendants(), e => e.Name.Namespace == Info);
        // Read with the switch, the plain document gives the invented encodings as before.
        var fromPlain = InverseEncodings(plain, AnnexAExtensions.Encodings);
        Assert.DoesNotContain(fromPlain.Root!.Elements(), e => (string?)e.Attribute("NodeId") is "ns=1;i=5001" or "ns=1;i=5003");
        Assert.Empty(new NodeSetComparer().Compare(InverseEncodings(plain, AnnexAExtensions.None), fromPlain));
        // The other additions do not read them.
        Assert.DoesNotContain(InverseEncodings(extended, AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries).Root!.Elements(),
            e => (string?)e.Attribute("NodeId") == "ns=1;i=5003");
        // The inverse without the switch reads the extended document as the plain one, fact by fact.
        Assert.Empty(new NodeSetComparer().Compare(InverseEncodings(plain, AnnexAExtensions.None), InverseEncodings(extended, AnnexAExtensions.None)));
    }

    [Fact]
    public void The_Documentation_and_the_encodings_of_a_DataType_share_one_OpcUaNodeInfo()
    {
        var documentation = ConvertEncodings(AnnexAExtensions.Documentation);
        var both = ConvertEncodings(AnnexAExtensions.Documentation | AnnexAExtensions.Encodings);

        XElement InfoOf(ConversionResult c) => Assert.Single(AttributeTypeOf(c.Document, EncodingUri, "Setting")
            .Elements(c.Document.CAEXFile.Node.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo"));
        Assert.Equal(new[] { "Documentation" }, InfoOf(documentation).Elements().Select(e => e.Name.LocalName));
        Assert.Equal(new[] { "Documentation", "Encodings" }, InfoOf(both).Elements().Select(e => e.Name.LocalName));

        var back = InverseEncodings(both, AnnexAExtensions.Documentation | AnnexAExtensions.Encodings);
        Assert.Equal("https://example.org/docs/Setting", (string?)Node(back, "ns=1;i=3001").Element(Ua + "Documentation"));
        Assert.NotNull(back.Root!.Elements().SingleOrDefault(e => (string?)e.Attribute("NodeId") == "ns=1;i=5003"));
    }

    [Fact]
    public void The_document_with_encodings_is_valid_CAEX_3_and_the_engine_reads_the_addition_as_AdditionalInformation_of_the_AttributeType()
    {
        var plain = ConvertEncodings(AnnexAExtensions.None);
        var extended = ConvertEncodings(AnnexAExtensions.Encodings);

        Assert.True(extended.Document.Validate(out var messages), string.Join("\n", messages ?? Array.Empty<string>()));
        var before = plain.Document.CAEXFile.AttributeTypeLib["ATL_" + EncodingUri]!.AttributeType["Setting"]!.AdditionalInformation.Count;
        var setting = extended.Document.CAEXFile.AttributeTypeLib["ATL_" + EncodingUri]!.AttributeType["Setting"]!;
        Assert.Equal(before + 1, setting.AdditionalInformation.Count);
    }

    [Fact]
    public void The_AML_UA_XSLT_export_of_the_document_with_encodings_adds_only_the_AdditionalInformation_variables()
    {
        var plain = ConvertEncodings(AnnexAExtensions.None);
        var extended = ConvertEncodings(AnnexAExtensions.Encodings);

        foreach (var compatible in new[] { false, true })
        {
            var options = new NodeSetExportOptions { PublicationDate = new DateTime(2026, 1, 1), XsltCompatibility = compatible };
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
    public async Task The_command_line_carries_encodings_through_chain_C_and_its_fixed_point()
    {
        using var uaaml = new Uaaml();
        var nodeSet = WriteEncodingNodeSet(uaaml.Folder);

        var off = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "-o", Path.Combine(uaaml.Folder, "off.md"));
        var on = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "--annex-a-extension", "encodings", "-o", Path.Combine(uaaml.Folder, "on.md"));
        var all = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "--annex-a-extension", "documentation,type-dictionaries,encodings", "-o", Path.Combine(uaaml.Folder, "all.md"));
        Assert.Equal(0, off.Exit);
        Assert.Equal(0, on.Exit);
        Assert.Equal(0, all.Exit);
        // The two DataTypes alone without, and the node at i=100000: the inverse invents an encoding there (with the
        // wrong name), since the plain document says nothing of that id. Their three encodings with; the dictionary
        // nodes as well with all three. The encoding of no DataType stays lost.
        Assert.Contains("Nodes present, with their node class 3/8, BrowseName kept 2/8", off.Out);
        Assert.Contains("Nodes present, with their node class 5/8", on.Out);
        Assert.Contains("Nodes present, with their node class 7/8", all.Out);
        Assert.Matches(@"Fixed point[^\n]*Nodes present, with their node class (\d+)/\1,", on.Out);
        Assert.Matches(@"Fixed point[^\n]*References kept (\d+)/\1", all.Out);
        Assert.Contains("loadable", File.ReadAllText(Path.Combine(uaaml.Folder, "on.checks.md")));
        Assert.Contains("loadable", File.ReadAllText(Path.Combine(uaaml.Folder, "all.checks.md")));
    }

    // ── E3: values the AML holds none of ────────────────────────────────────

    private const string ValueUri = "urn:test:values";

    /// <summary>
    /// The declarations of PumpType: an empty String, an empty list and an
    /// empty ByteString, which the AML holds as empty values (an empty Value
    /// element, Opc2Aml patch 0025), and a String of white space only and a
    /// matrix of NodeIds, which it cannot tell from none; beside them a
    /// Variable without a value whose DataType is an option set, and a Double
    /// with a value. An instance below Objects has an empty String of its own.
    /// </summary>
    private static string WriteValueNodeSet(string folder)
    {
        var file = Path.Combine(folder, "Values.NodeSet2.xml");
        static string Property(string id, string name, string dataType, string value, string extra = "", string documentation = "") => $"""
              <UAVariable NodeId="ns=1;i={id}" BrowseName="1:{name}" ParentNodeId="ns=1;i=1000" DataType="{dataType}"{extra}>
                <DisplayName>{name}</DisplayName>{documentation}
                <References>
                  <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                  <Reference ReferenceType="i=40">i=68</Reference>
                  <Reference ReferenceType="i=37">i=78</Reference>
                </References>{value}
              </UAVariable>
            """;
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
              <NamespaceUris><Uri>{ValueUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{ValueUri}" Version="1.0.0" PublicationDate="2026-12-06T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
              <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
                <DisplayName>PumpType</DisplayName>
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
            {Property("6001", "Name", "i=12", "\n    <Value><uax:String /></Value>", documentation: "<Documentation>https://example.org/docs/PumpType/Name</Documentation>")}
            {Property("6002", "Tags", "i=12", "\n    <Value><uax:ListOfString /></Value>", " ValueRank=\"1\" ArrayDimensions=\"0\"")}
            {Property("6003", "Data", "i=15", "\n    <Value><uax:ByteString /></Value>")}
            {Property("6004", "Version", "i=12", "\n    <Value>\n      <uax:String>\n      </uax:String>\n    </Value>", documentation: "<Documentation>https://example.org/docs/PumpType/Version</Documentation>")}
            {Property("6005", "Entries", "i=17", """

                <Value>
                  <uax:Matrix>
                    <uax:Dimensions><uax:Int32>2</uax:Int32><uax:Int32>1</uax:Int32></uax:Dimensions>
                    <uax:Elements>
                      <uax:NodeId><uax:Identifier>ns=1;i=6001</uax:Identifier></uax:NodeId>
                      <uax:NodeId><uax:Identifier>i=85</uax:Identifier></uax:NodeId>
                    </uax:Elements>
                  </uax:Matrix>
                </Value>
            """, " ValueRank=\"2\" ArrayDimensions=\"2,1\"")}
            {Property("6006", "Restrictions", "i=95", "")}
            {Property("6007", "Speed", "i=11", "\n    <Value><uax:Double>1.5</uax:Double></Value>")}
              <UAObject NodeId="ns=1;i=5100" BrowseName="1:Pump1">
                <DisplayName>Pump1</DisplayName>
                <References>
                  <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                  <Reference ReferenceType="i=40">i=58</Reference>
                  <Reference ReferenceType="i=46">ns=1;i=6101</Reference>
                </References>
              </UAObject>
              <UAVariable NodeId="ns=1;i=6101" BrowseName="1:Name" ParentNodeId="ns=1;i=5100" DataType="i=12">
                <DisplayName>Name</DisplayName>
                <References>
                  <Reference ReferenceType="i=46" IsForward="false">ns=1;i=5100</Reference>
                  <Reference ReferenceType="i=40">i=68</Reference>
                </References>
                <Value><uax:String /></Value>
              </UAVariable>
            </UANodeSet>
            """);
        return file;
    }

    /// <summary>The Variables whose value the AML holds none of: the white space and the matrix; i=6006 has no value.</summary>
    private static readonly string[] ValueNodes = { "i=6004", "i=6005" };

    /// <summary>The empty values, which the AML holds as an empty Value element (Opc2Aml patch 0025); i=6007 holds a Double.</summary>
    private static readonly string[] EmptyValueNodes = { "i=6001", "i=6002", "i=6003", "i=6101" };

    private static ConversionResult ConvertValues(AnnexAExtensions extensions)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName;
        try
        {
            return NodeSetImporter.Convert(WriteValueNodeSet(folder), Catalog, extensions);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static XDocument InverseValues(ConversionResult conversion, AnnexAExtensions extensions) =>
        NodeSetExporter.Export(conversion.Document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = ValueUri, AnnexAExtensions = extensions,
        });

    /// <summary>Read as chain C reads the original.</summary>
    private static XDocument OriginalValues() =>
        SafeXml.Load(WriteValueNodeSet(Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName));

    /// <summary>The Value, ValueRank and ArrayDimensions facts of the test model's Variables, as chain C counts them.</summary>
    private static Dictionary<string, string> ValueFacts(XDocument nodeSet) =>
        new NodeSetComparer().Flatten(nodeSet)
            .Where(f => f.Key.StartsWith($"node:nsu={ValueUri};i=6", StringComparison.Ordinal)
                        && (f.Key.EndsWith("/@Value", StringComparison.Ordinal) || f.Key.EndsWith("/@ValueRank", StringComparison.Ordinal)
                            || f.Key.EndsWith("/@ArrayDimensions", StringComparison.Ordinal)))
            .ToDictionary(f => f.Key, f => f.Value);

    /// <summary>The Value the OpcUaNodeInfo of the elements of a node carries.</summary>
    private static List<XElement> CarriedValues(CAEXDocument document, string nodeIdSuffix) =>
        document.CAEXFile.Node.Descendants()
            .Where(e => e.Name.LocalName is "InternalElement" or "SystemUnitClass" && DecodedId(e).EndsWith($"{ValueUri};{nodeIdSuffix}", StringComparison.Ordinal))
            .SelectMany(e => e.Elements(e.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo").Elements(Info + "Value"))
            .ToList();

    [Fact]
    public void The_values_the_AML_holds_none_of_go_into_AdditionalInformation_and_come_back()
    {
        var extended = ConvertValues(AnnexAExtensions.ValueStates);

        // Each as the NodeSet file states it; a value naming a namespace by its index brings the file's namespace table.
        foreach (var id in ValueNodes)
            Assert.NotNull(Assert.Single(CarriedValues(extended.Document, id)).Element(Ua + "Value"));
        var matrix = Assert.Single(CarriedValues(extended.Document, "i=6005"));
        Assert.Equal(ValueUri, matrix.Element(Ua + "NamespaceUris")!.Element(Ua + "Uri")!.Value);
        Assert.Null(Assert.Single(CarriedValues(extended.Document, "i=6004")).Element(Ua + "NamespaceUris"));
        // No value, one the AML holds, or an empty value the AML holds as an empty Value element: nothing carried.
        foreach (var id in EmptyValueNodes.Append("i=6006").Append("i=6007"))
            Assert.Empty(CarriedValues(extended.Document, id));
        // The empty String and the String of white space only look alike in the AML; the file tells them apart.
        var pump = (SystemUnitFamilyType)extended.Document.FindByPath($"[SUC_{ValueUri}]/[PumpType]")!;
        foreach (var name in new[] { "Name", "Version" })
            Assert.Equal("", Assert.Single(pump.InternalElement[name]!.Attribute["Value"]!.Node.Elements(pump.Node.Name.Namespace + "Value")).Value);

        var original = ValueFacts(OriginalValues());
        var back = InverseValues(extended, AnnexAExtensions.ValueStates);
        Assert.Equal(original.OrderBy(f => f.Key, StringComparer.Ordinal), ValueFacts(back).OrderBy(f => f.Key, StringComparer.Ordinal));
        // The white space of the String is part of its value, through Aml.Engine as well.
        Assert.StartsWith("String:\n", original[$"node:nsu={ValueUri};i=6004/@Value"]);
        AssertLoads(back);
    }

    [Fact]
    public void With_the_switch_a_Variable_without_a_value_gets_none()
    {
        // The plain inverse reads the option set's bits, which hold nothing, as the value 0.
        var plain = InverseValues(ConvertValues(AnnexAExtensions.None), AnnexAExtensions.None);
        Assert.Contains($"node:nsu={ValueUri};i=6006/@Value", ValueFacts(plain).Keys);

        var back = InverseValues(ConvertValues(AnnexAExtensions.ValueStates), AnnexAExtensions.ValueStates);
        Assert.DoesNotContain($"node:nsu={ValueUri};i=6006/@Value", ValueFacts(back).Keys);
        Assert.Null(Node(back, "ns=1;i=6006").Element(Ua + "Value"));
    }

    [Fact]
    public void Without_the_switch_neither_side_carries_values()
    {
        var plain = ConvertValues(AnnexAExtensions.None);
        var extended = ConvertValues(AnnexAExtensions.ValueStates);

        Assert.DoesNotContain(plain.Document.CAEXFile.Node.Descendants(), e => e.Name.Namespace == Info);
        // Without the switch the white space and the matrix are lost as before; the empty values the AML holds come back.
        var original = ValueFacts(OriginalValues());
        var lost = Lost(original, ValueFacts(InverseValues(extended, AnnexAExtensions.None)));
        Assert.Equal(ValueNodes.Select(id => $"node:nsu={ValueUri};{id}/@Value").OrderBy(k => k, StringComparer.Ordinal), lost);
        // The inverse without the switch reads the extended document as the plain one, fact by fact.
        Assert.Empty(new NodeSetComparer().Compare(InverseValues(plain, AnnexAExtensions.None), InverseValues(extended, AnnexAExtensions.None)));
        // The other additions do not read it.
        Assert.Empty(new NodeSetComparer().Compare(InverseValues(plain, AnnexAExtensions.None),
            InverseValues(extended, AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings)));
    }

    [Fact]
    public void The_Documentation_and_the_value_of_a_Variable_share_one_OpcUaNodeInfo()
    {
        var both = ConvertValues(AnnexAExtensions.Documentation | AnnexAExtensions.ValueStates);
        var info = Assert.Single(CarriedValues(both.Document, "i=6004")).Parent!;
        Assert.Equal(new[] { "Documentation", "Value" }, info.Elements().Select(e => e.Name.LocalName));
        Assert.Single(info.Parent!.Parent!.Elements(info.Parent.Name));
    }

    [Fact]
    public void The_document_with_values_is_valid_CAEX_3_and_the_engine_reads_the_addition_as_AdditionalInformation()
    {
        var plain = ConvertValues(AnnexAExtensions.None);
        var extended = ConvertValues(AnnexAExtensions.ValueStates);

        Assert.True(extended.Document.Validate(out var messages), string.Join("\n", messages ?? Array.Empty<string>()));
        var before = ((SystemUnitFamilyType)plain.Document.FindByPath($"[SUC_{ValueUri}]/[PumpType]")!).InternalElement["Version"]!.AdditionalInformation.Count;
        var version = ((SystemUnitFamilyType)extended.Document.FindByPath($"[SUC_{ValueUri}]/[PumpType]")!).InternalElement["Version"]!;
        Assert.Equal(before + 1, version.AdditionalInformation.Count);
    }

    [Fact]
    public void The_AML_UA_XSLT_export_of_the_document_with_values_adds_only_the_AdditionalInformation_variables()
    {
        var plain = ConvertValues(AnnexAExtensions.None);
        var extended = ConvertValues(AnnexAExtensions.ValueStates);

        foreach (var compatible in new[] { false, true })
        {
            var options = new NodeSetExportOptions { PublicationDate = new DateTime(2026, 1, 1), XsltCompatibility = compatible };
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
    public async Task The_command_line_carries_values_through_chain_C_and_its_fixed_point()
    {
        using var uaaml = new Uaaml();
        var nodeSet = WriteValueNodeSet(uaaml.Folder);

        var off = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "-o", Path.Combine(uaaml.Folder, "off.md"));
        var on = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "--annex-a-extension", "value-states", "-o", Path.Combine(uaaml.Folder, "on.md"));
        Assert.Equal(0, off.Exit);
        Assert.Equal(0, on.Exit);
        // Seven values in the original: the Double and the four empty values without the switch, all with it.
        Assert.Contains("Values kept 5/7", off.Out);
        Assert.Contains("Values kept 7/7", on.Out);
        Assert.Matches(@"Fixed point[^\n]*Values kept (\d+)/\1", on.Out);
        Assert.Contains("loadable", File.ReadAllText(Path.Combine(uaaml.Folder, "on.checks.md")));
    }

    // ── E5: descriptions the AML does not hold ──────────────────────────────

    private const string DescriptionUri = "urn:test:descriptions";

    /// <summary>
    /// One node per way the AML loses a Description: a ReferenceType and two
    /// DataTypes (Annex A writes no Description for them; one is a structure with
    /// a field named Description, one an option set whose bits have descriptions
    /// and which has two locales), and an instance and its child without one,
    /// which get the Description of their class. Beside them what the AML holds:
    /// PumpType with a locale, Speed, the fields of the structure and of an
    /// enumeration, and a declaration with an empty Description (Opc2Aml patch
    /// 0018 writes it as an empty value; before it the AML held "(null)").
    /// </summary>
    private static string WriteDescriptionNodeSet(string folder)
    {
        var file = Path.Combine(folder, "Descriptions.NodeSet2.xml");
        static string Property(string id, string name, string parent, string dataType, string description, string rule = """<Reference ReferenceType="i=37">i=78</Reference>""") => $"""
              <UAVariable NodeId="ns=1;i={id}" BrowseName="1:{name}" ParentNodeId="ns=1;i={parent}" DataType="{dataType}">
                <DisplayName>{name}</DisplayName>{description}
                <References>
                  <Reference ReferenceType="i=46" IsForward="false">ns=1;i={parent}</Reference>
                  <Reference ReferenceType="i=40">i=68</Reference>
                  {rule}
                </References>
              </UAVariable>
            """;
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
              <NamespaceUris><Uri>{DescriptionUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{DescriptionUri}" Version="1.0.0" PublicationDate="2026-12-07T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
              <UAReferenceType NodeId="ns=1;i=4001" BrowseName="1:Feeds">
                <DisplayName>Feeds</DisplayName>
                <Description Locale="en">The source feeds the target.</Description>
                <References><Reference ReferenceType="i=45" IsForward="false">i=32</Reference></References>
                <InverseName>FedBy</InverseName>
              </UAReferenceType>
              <UADataType NodeId="ns=1;i=3001" BrowseName="1:Setting">
                <DisplayName>Setting</DisplayName>
                <Description>A setting of a pump.</Description>
                <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
                <Definition Name="1:Setting">
                  <Field Name="Description" DataType="i=12"><Description Locale="en">What the setting is for.</Description></Field>
                  <Field Name="Speed" DataType="i=11"><Description>The speed in rpm.</Description></Field>
                </Definition>
              </UADataType>
              <UADataType NodeId="ns=1;i=3002" BrowseName="1:PumpOptions">
                <DisplayName>PumpOptions</DisplayName>
                <Description Locale="en">Options of a pump.</Description>
                <Description Locale="de">Optionen einer Pumpe.</Description>
                <References><Reference ReferenceType="i=45" IsForward="false">i=7</Reference></References>
                <Definition Name="1:PumpOptions" IsOptionSet="true">
                  <Field Name="Heated" Value="0"><Description Locale="en">The pump is heated.</Description></Field>
                  <Field Name="Sealed" Value="1"><Description>The pump is sealed.</Description></Field>
                </Definition>
              </UADataType>
              <UADataType NodeId="ns=1;i=3003" BrowseName="1:PumpState">
                <DisplayName>PumpState</DisplayName>
                <References><Reference ReferenceType="i=45" IsForward="false">i=29</Reference></References>
                <Definition Name="1:PumpState">
                  <Field Name="Off" Value="0"><Description Locale="en">The pump is off.</Description></Field>
                  <Field Name="On" Value="1"><Description>The pump runs.</Description></Field>
                </Definition>
              </UADataType>
              <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
                <DisplayName>PumpType</DisplayName>
                <Description Locale="en">A pump.</Description>
                <References>
                  <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                  <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
                  <Reference ReferenceType="i=46">ns=1;i=6002</Reference>
                </References>
              </UAObjectType>
            {Property("6001", "Name", "1000", "i=12", "\n    <Description />")}
            {Property("6002", "Speed", "1000", "i=11", "\n    <Description>The speed of the pump.</Description>")}
              <UAObject NodeId="ns=1;i=5100" BrowseName="1:Pump1">
                <DisplayName>Pump1</DisplayName>
                <References>
                  <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                  <Reference ReferenceType="i=40">ns=1;i=1000</Reference>
                  <Reference ReferenceType="i=46">ns=1;i=6102</Reference>
                </References>
              </UAObject>
            {Property("6102", "Speed", "5100", "i=11", "", "")}
            </UANodeSet>
            """);
        return file;
    }

    /// <summary>The nodes whose Description the AML does not hold, by the element kind that carries it.</summary>
    private static readonly (string Id, string Kind)[] DescribedNodes =
    {
        ("i=4001", "InterfaceClass"), ("i=3001", "AttributeType"), ("i=3002", "AttributeType"),
        ("i=5100", "InternalElement"), ("i=6102", "InternalElement"),
    };

    private static ConversionResult ConvertDescriptions(AnnexAExtensions extensions)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName;
        try
        {
            return NodeSetImporter.Convert(WriteDescriptionNodeSet(folder), Catalog, extensions);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static XDocument InverseDescriptions(ConversionResult conversion, AnnexAExtensions extensions) =>
        NodeSetExporter.Export(conversion.Document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = DescriptionUri, AnnexAExtensions = extensions,
        });

    private static XDocument OriginalDescriptions() =>
        SafeXml.Load(WriteDescriptionNodeSet(Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName));

    /// <summary>The Description and definition facts of the test model, as chain C counts them.</summary>
    private static Dictionary<string, string> DescriptionFacts(XDocument nodeSet) =>
        new NodeSetComparer().Flatten(nodeSet)
            .Where(f => f.Key.StartsWith($"node:nsu={DescriptionUri};", StringComparison.Ordinal)
                        && (f.Key.EndsWith("/@Description", StringComparison.Ordinal) || f.Key.Contains("/definition", StringComparison.Ordinal)))
            .ToDictionary(f => f.Key, f => f.Value);

    /// <summary>Each node's Descriptions and those of its fields with their locales, which no criterion counts.</summary>
    private static Dictionary<string, string> Locales(XDocument nodeSet) =>
        nodeSet.Root!.Elements().Where(n => n.Attribute("NodeId") != null)
            .ToDictionary(n => (string)n.Attribute("NodeId")!, n => string.Join(" | ",
                n.Elements(Ua + "Description").Select(d => $"{(string?)d.Attribute("Locale")}:{d.Value}")
                    .Concat(n.Elements(Ua + "Definition").Elements(Ua + "Field")
                        .SelectMany(f => f.Elements(Ua + "Description").Select(d => $"{(string?)f.Attribute("Name")}/{(string?)d.Attribute("Locale")}:{d.Value}")))));

    /// <summary>The Descriptions the OpcUaNodeInfo of the elements of a node carries, with the kind of element.</summary>
    private static List<(string Kind, XElement Carried)> CarriedDescriptions(CAEXDocument document, string nodeIdSuffix) =>
        document.CAEXFile.Node.Descendants()
            .Where(e => e.Name.LocalName is "InternalElement" or "SystemUnitClass" or "AttributeType" or "InterfaceClass" or "RoleClass"
                        && DecodedId(e).EndsWith($"{DescriptionUri};{nodeIdSuffix}", StringComparison.Ordinal))
            .SelectMany(e => e.Elements(e.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaNodeInfo").Elements(Info + "Descriptions")
                .Select(d => (e.Name.LocalName, d)))
            .ToList();

    [Fact]
    public void The_descriptions_the_AML_does_not_hold_go_into_AdditionalInformation_and_come_back()
    {
        var extended = ConvertDescriptions(AnnexAExtensions.Descriptions);

        // On the element the inverse reads the node from: not on the inverse InterfaceClass of a ReferenceType.
        foreach (var (id, kind) in DescribedNodes)
            Assert.Equal(kind, Assert.Single(CarriedDescriptions(extended.Document, id)).Kind);
        // As the NodeSet file states them, with their locales; none for a node without one.
        string Carried(string id) => string.Join(" | ", Assert.Single(CarriedDescriptions(extended.Document, id)).Carried
            .Elements(Ua + "Description").Select(d => $"{(string?)d.Attribute("Locale")}:{d.Value}"));
        Assert.Equal("en:The source feeds the target.", Carried("i=4001"));
        Assert.Equal("en:Options of a pump. | de:Optionen einer Pumpe.", Carried("i=3002"));
        Assert.Equal("", Carried("i=5100"));
        Assert.Equal("", Carried("i=6102"));
        // The bits of the option set, which Annex A has no place for; the fields of the structure are held.
        Assert.Equal(new[] { "Heated", "Sealed" }, Assert.Single(CarriedDescriptions(extended.Document, "i=3002")).Carried
            .Elements(Info + "Field").Select(f => (string?)f.Attribute("Name")));
        Assert.Empty(Assert.Single(CarriedDescriptions(extended.Document, "i=3001")).Carried.Elements(Info + "Field"));
        // What the AML holds is not carried: the locale of PumpType, Speed, the enumeration's fields, the empty one.
        foreach (var id in new[] { "i=1000", "i=6002", "i=3003", "i=6001" })
            Assert.Empty(CarriedDescriptions(extended.Document, id));

        var original = OriginalDescriptions();
        var back = InverseDescriptions(extended, AnnexAExtensions.Descriptions);
        Assert.Equal(DescriptionFacts(original).OrderBy(f => f.Key, StringComparer.Ordinal), DescriptionFacts(back).OrderBy(f => f.Key, StringComparer.Ordinal));
        // The carried ones come back with their locales, the option bits' too.
        var locales = Locales(original);
        var backLocales = Locales(back);
        foreach (var id in new[] { "ns=1;i=4001", "ns=1;i=3002", "ns=1;i=6001", "ns=1;i=5100" })
            Assert.Equal(locales[id], backLocales[id]);
        // A held field keeps its text and its locale, which the AML holds and the inverse writes back (not carried).
        Assert.StartsWith(":A setting of a pump. | Description/en:What the setting is for.", backLocales["ns=1;i=3001"]);
        AssertLoads(back);
    }

    [Fact]
    public void With_the_switch_a_node_without_a_Description_gets_none()
    {
        // The plain inverse gives the instance and its child the Description of their class.
        var plain = DescriptionFacts(InverseDescriptions(ConvertDescriptions(AnnexAExtensions.None), AnnexAExtensions.None));
        Assert.Equal("A pump.", plain[$"node:nsu={DescriptionUri};i=5100/@Description"]);
        Assert.Contains($"node:nsu={DescriptionUri};i=6102/@Description", plain.Keys);

        var back = InverseDescriptions(ConvertDescriptions(AnnexAExtensions.Descriptions), AnnexAExtensions.Descriptions);
        Assert.Null(Node(back, "ns=1;i=5100").Element(Ua + "Description"));
        Assert.Null(Node(back, "ns=1;i=6102").Element(Ua + "Description"));
    }

    [Fact]
    public void Without_the_switch_neither_side_carries_descriptions()
    {
        var plain = ConvertDescriptions(AnnexAExtensions.None);
        var extended = ConvertDescriptions(AnnexAExtensions.Descriptions);

        Assert.DoesNotContain(plain.Document.CAEXFile.Node.Descendants(), e => e.Name.Namespace == Info);
        // Without the switch the descriptions of the ReferenceType, the DataTypes and the option bits are lost as before (the empty one the AML holds since Opc2Aml patch 0018).
        var lost = Lost(DescriptionFacts(OriginalDescriptions()), DescriptionFacts(InverseDescriptions(extended, AnnexAExtensions.None)));
        Assert.Equal(new[] { "i=3001/@Description", "i=3002/@Description", "i=3002/definition/field[0]", "i=3002/definition/field[0]/locale", "i=3002/definition/field[1]", "i=4001/@Description" }
            .Select(k => $"node:nsu={DescriptionUri};{k}").OrderBy(k => k, StringComparer.Ordinal), lost);
        // The inverse without the switch reads the extended document as the plain one, fact by fact.
        Assert.Empty(new NodeSetComparer().Compare(InverseDescriptions(plain, AnnexAExtensions.None), InverseDescriptions(extended, AnnexAExtensions.None)));
        // The other additions do not read it.
        Assert.Empty(new NodeSetComparer().Compare(InverseDescriptions(plain, AnnexAExtensions.None),
            InverseDescriptions(extended, AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings | AnnexAExtensions.ValueStates)));
    }

    [Fact]
    public void The_Value_and_the_descriptions_of_a_Variable_share_one_OpcUaNodeInfo()
    {
        var both = ConvertDescriptions(AnnexAExtensions.Documentation | AnnexAExtensions.ValueStates | AnnexAExtensions.Descriptions);
        var info = Assert.Single(CarriedDescriptions(both.Document, "i=6102")).Carried.Parent!;
        Assert.Equal("Descriptions", info.Elements().Last().Name.LocalName);
        Assert.Single(info.Parent!.Parent!.Elements(info.Parent.Name));
    }

    [Fact]
    public void The_document_with_descriptions_is_valid_CAEX_3_and_the_engine_reads_the_addition_as_AdditionalInformation()
    {
        var plain = ConvertDescriptions(AnnexAExtensions.None);
        var extended = ConvertDescriptions(AnnexAExtensions.Descriptions);

        Assert.True(extended.Document.Validate(out var messages), string.Join("\n", messages ?? Array.Empty<string>()));
        var before = ((AttributeFamilyType)plain.Document.FindByPath($"[ATL_{DescriptionUri}]/[PumpOptions]")!).AdditionalInformation.Count;
        var options = (AttributeFamilyType)extended.Document.FindByPath($"[ATL_{DescriptionUri}]/[PumpOptions]")!;
        Assert.Equal(before + 1, options.AdditionalInformation.Count);
    }

    [Fact]
    public void The_AML_UA_XSLT_export_of_the_document_with_descriptions_adds_only_the_AdditionalInformation_variables()
    {
        var plain = ConvertDescriptions(AnnexAExtensions.None);
        var extended = ConvertDescriptions(AnnexAExtensions.Descriptions);

        foreach (var compatible in new[] { false, true })
        {
            var options = new NodeSetExportOptions { PublicationDate = new DateTime(2026, 1, 1), XsltCompatibility = compatible };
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
    public async Task The_command_line_carries_descriptions_through_chain_C_and_its_fixed_point()
    {
        using var uaaml = new Uaaml();
        var nodeSet = WriteDescriptionNodeSet(uaaml.Folder);

        var off = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "-o", Path.Combine(uaaml.Folder, "off.md"));
        var on = await uaaml.RunAsync("roundtrip", nodeSet, "--inverse", "--twice", "--load-check", "--annex-a-extension", "descriptions", "-o", Path.Combine(uaaml.Folder, "on.md"));
        Assert.Equal(0, off.Exit);
        Assert.Equal(0, on.Exit);
        // Nine Description facts in the original, six texts and three locales (the comparison counts a locale as a
        // fact since 0.6.0): PumpType's text and locale, Speed's and the empty one alone without the switch, all with it.
        Assert.Contains("Description kept 4/9", off.Out);
        Assert.Contains("Description kept 9/9", on.Out);
        Assert.Matches(@"Fixed point[^\n]*Description kept (\d+)/\1", on.Out);
        Assert.Matches(@"DataType definitions kept \(per field\) (\d+)/\1", on.Out);
        Assert.Contains("loadable", File.ReadAllText(Path.Combine(uaaml.Folder, "on.checks.md")));
    }

    // ── Text of white space only, and xml:space (Opc2Aml patch 0032) ────────

    private const string SpaceUri = "urn:test:white-space";

    /// <summary>
    /// Documentation and Descriptions of white space only, which the converter's
    /// model reads as empty, and a Description and a Value on which the file states
    /// xml:space, beside a Description and a Value of white space only without it.
    /// </summary>
    private static string WriteSpaceNodeSet(string folder)
    {
        var file = Path.Combine(folder, "WhiteSpace.NodeSet2.xml");
        static string Property(string id, string name, string space) => $"""
              <UAVariable NodeId="ns=1;i={id}" BrowseName="1:{name}" ParentNodeId="ns=1;i=1000" DataType="i=12">
                <DisplayName>{name}</DisplayName>
                <Description{space}>  </Description>
                <References>
                  <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                  <Reference ReferenceType="i=40">i=68</Reference>
                  <Reference ReferenceType="i=37">i=78</Reference>
                </References>
                <Value{space}><uax:String>  </uax:String></Value>
              </UAVariable>
            """;
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
              <NamespaceUris><Uri>{SpaceUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{SpaceUri}" Version="1.0.0" PublicationDate="2026-12-14T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
              <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
                <DisplayName>PumpType</DisplayName>
                <Description>  </Description>
                <Documentation>  </Documentation>
                <References>
                  <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                  <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
                  <Reference ReferenceType="i=46">ns=1;i=6002</Reference>
                </References>
              </UAObjectType>
            {Property("6001", "Name", " xml:space=\"preserve\"")}
            {Property("6002", "Label", "")}
            </UANodeSet>
            """);
        return file;
    }

    private const AnnexAExtensions TextAdditions = AnnexAExtensions.Documentation | AnnexAExtensions.ValueStates | AnnexAExtensions.Descriptions;

    /// <summary>The white space test model converted and read back with Documentation, value-states and descriptions.</summary>
    private static XDocument SpaceRoundTrip()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName;
        try
        {
            var converted = NodeSetImporter.Convert(WriteSpaceNodeSet(folder), Catalog, TextAdditions);
            return InverseOf(converted.Document, SpaceUri, TextAdditions);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Documentation_and_Descriptions_of_white_space_only_come_back_with_their_white_space()
    {
        var back = SpaceRoundTrip();

        var pump = Node(back, "ns=1;i=1000");
        Assert.Equal("  ", (string?)pump.Element(Ua + "Documentation"));
        Assert.Equal("  ", (string?)Assert.Single(pump.Elements(Ua + "Description")));
        foreach (var id in new[] { "ns=1;i=6001", "ns=1;i=6002" })
            Assert.Equal("  ", (string?)Assert.Single(Node(back, id).Elements(Ua + "Description")));
        AssertLoads(back);
    }

    [Fact]
    public void An_xml_space_the_file_states_on_a_Description_or_a_Value_stays_and_no_other_is_added()
    {
        var back = SpaceRoundTrip();

        XAttribute? Space(XElement? e) => e?.Attribute(XNamespace.Xml + "space");
        var stated = Node(back, "ns=1;i=6001");
        Assert.Equal("preserve", (string?)Space(stated.Element(Ua + "Description")));
        Assert.Equal("preserve", (string?)Space(stated.Element(Ua + "Value")));
        Assert.Equal("  ", stated.Element(Ua + "Value")!.Value);
        var unstated = Node(back, "ns=1;i=6002");
        Assert.Null(Space(unstated.Element(Ua + "Description")));
        Assert.Null(Space(unstated.Element(Ua + "Value")));
        Assert.Equal("  ", unstated.Element(Ua + "Value")!.Value);
        Assert.Null(Space(Node(back, "ns=1;i=1000").Element(Ua + "Description")));
    }

    // ── The record of the additions a document carries (Opc2Aml patch 0031) ─

    /// <summary>The additions an element's OpcUaModelInfo records as written, by the names of the enum.</summary>
    private static List<string> RecordedOn(XElement holder) =>
        holder.Elements(holder.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaModelInfo").Elements(Info + "Extensions")
            .SelectMany(e => e.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();

    private static XElement TopElement(CAEXDocument document, string name) =>
        document.CAEXFile.Node.Elements().Single(l => (string?)l.Attribute("Name") == name);

    private static XDocument InverseOf(CAEXDocument document, string uri, AnnexAExtensions extensions) =>
        NodeSetExporter.Export(document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = uri, AnnexAExtensions = extensions,
        });

    /// <summary>The note of the inverse on additions asked for that the document does not record.</summary>
    private static bool NotRecorded(string note) => note.Contains("not recorded", StringComparison.Ordinal);

    private const string InstancesOnlyUri = "urn:test:instances-only";

    /// <summary>A model of instances only, as the IRDI dictionary is: Annex A gives it no library.</summary>
    private static string WriteInstancesOnlyNodeSet(string folder)
    {
        var file = Path.Combine(folder, "InstancesOnly.NodeSet2.xml");
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>{InstancesOnlyUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{InstancesOnlyUri}" Version="1.0.0" PublicationDate="2026-12-14T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
              <UAObject NodeId="ns=1;i=5001" BrowseName="1:Station">
                <DisplayName>Station</DisplayName>
                <Documentation>https://example.org/plant/Station</Documentation>
                <References>
                  <Reference ReferenceType="i=35" IsForward="false">i=85</Reference>
                  <Reference ReferenceType="i=40">i=58</Reference>
                </References>
              </UAObject>
            </UANodeSet>
            """);
        return file;
    }

    [Fact]
    public void The_converter_records_the_additions_it_wrote_on_the_library_of_each_model_and_on_its_instance_hierarchy()
    {
        var extended = ConvertDescriptions(AnnexAExtensions.ValueStates | AnnexAExtensions.Descriptions);

        // On the library of each model that has one (the AttributeTypeLib first), in the order of the enum.
        Assert.Equal(new[] { "ValueStates", "Descriptions" }, RecordedOn(TopElement(extended.Document, "ATL_" + DescriptionUri)));
        Assert.Equal(new[] { "ValueStates", "Descriptions" }, RecordedOn(TopElement(extended.Document, "ATL_http://opcfoundation.org/UA/")));
        Assert.Empty(RecordedOn(TopElement(extended.Document, "SUC_" + DescriptionUri)));
        // On the instance hierarchy the converter writes, for the instances of a model without a library.
        Assert.Equal(new[] { "ValueStates", "Descriptions" }, RecordedOn(TopElement(extended.Document, "OPC UA Instance Hierarchy")));
        Assert.True(extended.Document.Validate(out var messages), string.Join("\n", messages ?? Array.Empty<string>()));

        // With the type dictionaries the library holds one OpcUaModelInfo: the record first, the dictionaries after it.
        var dictionaries = ConvertDictionaries(AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries);
        var info = Assert.Single(ModelInfoOf(dictionaries.Document, DictionaryUri));
        Assert.Equal(new[] { "Extensions", "TypeDictionaries" }, info.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("Documentation TypeDictionaries", (string?)info.Element(Info + "Extensions"));
    }

    [Fact]
    public void Additions_asked_for_that_a_plain_document_does_not_carry_are_read_as_switched_off_with_a_note()
    {
        const AnnexAExtensions asked = AnnexAExtensions.Descriptions | AnnexAExtensions.ValueStates;

        // Descriptions: on an AttributeType the switch would take the Description from the carrier only.
        var plain = ConvertDescriptions(AnnexAExtensions.None);
        var off = InverseDescriptions(plain, AnnexAExtensions.None);
        var on = InverseDescriptions(plain, asked);
        Assert.Empty(new NodeSetComparer().Compare(off, on));
        var note = Assert.Single(NodeSetExporter.NotesOf(on), NotRecorded);
        Assert.Contains("value-states", note);
        Assert.Contains("descriptions", note);
        Assert.Contains(DescriptionUri, note);
        Assert.DoesNotContain(NodeSetExporter.NotesOf(off), NotRecorded);

        // Value-states: the switch would drop what the bits of an option set holding nothing are read as.
        var plainValues = ConvertValues(AnnexAExtensions.None);
        var onValues = InverseValues(plainValues, asked);
        Assert.Empty(new NodeSetComparer().Compare(InverseValues(plainValues, AnnexAExtensions.None), onValues));
        Assert.Contains("value-states", Assert.Single(NodeSetExporter.NotesOf(onValues), NotRecorded));
    }

    [Fact]
    public void Carriers_without_the_record_are_not_read()
    {
        // AML another tool wrote, or carriers copied into a document without the record: read as plain Annex A.
        var extended = ConvertDescriptions(AnnexAExtensions.Descriptions);
        var copy = CAEXDocument.LoadFromString(extended.Document.XDocument.ToString());
        copy.XDocument.Descendants(Info + "Extensions").Remove();
        Assert.NotEmpty(copy.XDocument.Descendants(Info + "Descriptions"));

        var on = InverseOf(copy, DescriptionUri, AnnexAExtensions.Descriptions);
        Assert.Empty(new NodeSetComparer().Compare(InverseOf(copy, DescriptionUri, AnnexAExtensions.None), on));
        Assert.Contains(": descriptions", Assert.Single(NodeSetExporter.NotesOf(on), NotRecorded));
    }

    [Fact]
    public void Only_the_additions_the_document_records_are_read()
    {
        var documented = ConvertDescriptions(AnnexAExtensions.Documentation);

        var back = InverseDescriptions(documented, AnnexAExtensions.Documentation | AnnexAExtensions.Descriptions);
        Assert.Empty(new NodeSetComparer().Compare(InverseDescriptions(documented, AnnexAExtensions.Documentation), back));
        var note = Assert.Single(NodeSetExporter.NotesOf(back), NotRecorded);
        Assert.Contains(": descriptions", note);
        Assert.DoesNotContain("documentation", note);
        // What the document records and the inverse is asked for is no note.
        Assert.DoesNotContain(NodeSetExporter.NotesOf(InverseDescriptions(documented, AnnexAExtensions.Documentation)), NotRecorded);
    }

    [Fact]
    public void A_model_of_instances_only_carries_its_additions_through_the_record_on_the_instance_hierarchy()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-extension-").FullName;
        ConversionResult extended, plain;
        try
        {
            extended = NodeSetImporter.Convert(WriteInstancesOnlyNodeSet(folder), Catalog, AnnexAExtensions.Documentation);
            plain = NodeSetImporter.Convert(WriteInstancesOnlyNodeSet(folder), Catalog, AnnexAExtensions.None);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
        Assert.DoesNotContain(extended.Document.CAEXFile.Node.Elements(), l => ((string?)l.Attribute("Name"))?.EndsWith("_" + InstancesOnlyUri, StringComparison.Ordinal) == true);

        var back = InverseOf(extended.Document, InstancesOnlyUri, AnnexAExtensions.Documentation);
        Assert.Equal("https://example.org/plant/Station", (string?)Node(back, "ns=1;i=5001").Element(Ua + "Documentation"));
        Assert.DoesNotContain(NodeSetExporter.NotesOf(back), NotRecorded);

        var notCarried = InverseOf(plain.Document, InstancesOnlyUri, AnnexAExtensions.Documentation);
        Assert.Null(Node(notCarried, "ns=1;i=5001").Element(Ua + "Documentation"));
        Assert.Contains("documentation", Assert.Single(NodeSetExporter.NotesOf(notCarried), NotRecorded));
    }
}
