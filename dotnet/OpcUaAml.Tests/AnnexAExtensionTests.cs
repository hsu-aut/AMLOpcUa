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
    }

    [Theory]
    [InlineData("documentation", AnnexAExtensions.Documentation)]
    [InlineData("Documentation ,documentation", AnnexAExtensions.Documentation)]
    [InlineData("type-dictionaries", AnnexAExtensions.TypeDictionaries)]
    [InlineData("documentation,Type-Dictionaries", AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries)]
    [InlineData("encodings", AnnexAExtensions.Encodings)]
    [InlineData("documentation,type-dictionaries,encodings", AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings)]
    public void The_names_of_the_additions_are_read_as_given_on_the_command_line(string text, AnnexAExtensions expected)
    {
        Assert.Equal(expected, AnnexAExtensionNames.Parse(new[] { text }));
        Assert.Equal(AnnexAExtensions.None, AnnexAExtensionNames.Parse(Array.Empty<string>()));
        Assert.Equal("documentation", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation));
        Assert.Equal("documentation,type-dictionaries", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries));
        Assert.Equal("documentation,type-dictionaries,encodings", AnnexAExtensionNames.Format(AnnexAExtensions.Documentation | AnnexAExtensions.TypeDictionaries | AnnexAExtensions.Encodings));
    }

    [Theory]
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
        Assert.Contains("encodings", error.Message);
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

        var planned = await uaaml.RunAsync("convert", nodeSet, "--annex-a-extension", "value-states", "-o", In("planned.aml"));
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
}
