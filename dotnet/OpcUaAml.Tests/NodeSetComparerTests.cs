using System.Xml.Linq;
using OpcUaAml.Compare;

namespace OpcUaAml.Tests;

public class NodeSetComparerTests
{
    private const string Header = """
        <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
          <NamespaceUris><Uri>urn:a</Uri></NamespaceUris>
          <Models><Model ModelUri="urn:a" Version="1.0" PublicationDate="2026-01-01T00:00:00Z" /></Models>
          <Aliases><Alias Alias="HasComponent">i=47</Alias><Alias Alias="String">i=12</Alias></Aliases>
        """;

    private static XDocument NodeSet(string nodes, string header = Header) => XDocument.Parse(header + nodes + "</UANodeSet>");

    private const string Nodes = """
        <UAObject NodeId="ns=1;s=A" BrowseName="1:A"><DisplayName>A</DisplayName>
          <References><Reference ReferenceType="HasComponent">ns=1;s=B</Reference></References></UAObject>
        <UAVariable NodeId="ns=1;s=B" BrowseName="1:B" ParentNodeId="ns=1;s=A" DataType="String"><DisplayName>B</DisplayName>
          <References><Reference ReferenceType="HasComponent" IsForward="false">ns=1;s=A</Reference></References>
          <Value><uax:String><![CDATA[<Info a="1" b="2"><X>y</X></Info>]]></uax:String></Value></UAVariable>
        """;

    [Fact]
    public void Order_comments_aliases_and_XML_formatting_do_not_count()
    {
        var reordered = """
            <!-- B first -->
            <UAVariable NodeId="ns=1;s=B" ParentNodeId="ns=1;s=A" BrowseName="1:B" DataType="i=12"><DisplayName>B</DisplayName>
              <References><Reference ReferenceType="i=47" IsForward="false">ns=1;s=A</Reference></References>
              <Value><uax:String>&lt;Info b="2" a="1"&gt;
                  &lt;X&gt;y&lt;/X&gt;
                &lt;/Info&gt;</uax:String></Value></UAVariable>
            <UAObject NodeId="ns=1;s=A" BrowseName="1:A"><DisplayName>A</DisplayName>
              <References><Reference ReferenceType="i=47" IsForward="true">ns=1;s=B</Reference></References></UAObject>
            """;
        var other = Header.Replace("2026-01-01", "2027-01-01");

        Assert.Empty(new NodeSetComparer().Compare(NodeSet(Nodes), NodeSet(reordered, other)));
        Assert.NotEmpty(new NodeSetComparer { ComparePublicationDates = true }.Compare(NodeSet(Nodes), NodeSet(reordered, other)));
    }

    [Fact]
    public void Changed_attributes_values_and_references_are_reported()
    {
        var changed = Nodes.Replace("<DisplayName>B</DisplayName>", "<DisplayName>C</DisplayName>")
            .Replace("<X>y</X>", "<X>z</X>")
            .Replace("""<Reference ReferenceType="HasComponent">ns=1;s=B</Reference>""", "");

        var diffs = new NodeSetComparer().Compare(NodeSet(Nodes), NodeSet(changed));

        Assert.Contains(diffs, d => d.Kind == DifferenceKind.Changed && d.Path.EndsWith("s=B/@DisplayName"));
        Assert.Contains(diffs, d => d.Kind == DifferenceKind.Changed && d.Path.EndsWith("s=B/@Value"));
        Assert.Contains(diffs, d => d.Kind == DifferenceKind.OnlyLeft && d.Path == "node:nsu=urn:a;s=A/ref:i=47>nsu=urn:a;s=B");
        Assert.Equal(3, diffs.Count);
    }

    [Fact]
    public void NodeIds_in_values_compare_by_namespace_and_encodings_by_what_they_encode()
    {
        static string Structure(string header, string ns, string encoding) => header + $"""
            <UADataType NodeId="{ns};i=3000" BrowseName="1:T"><DisplayName>T</DisplayName>
              <References><Reference ReferenceType="i=38">{ns};{encoding}</Reference></References></UADataType>
            <UAObject NodeId="{ns};{encoding}" BrowseName="Default XML"><DisplayName>Default XML</DisplayName>
              <References><Reference ReferenceType="i=38" IsForward="false">{ns};i=3000</Reference></References></UAObject>
            <UAVariable NodeId="{ns};i=6000" BrowseName="1:V" DataType="{ns};i=3000"><DisplayName>V</DisplayName>
              <Value><uax:ExtensionObject><uax:TypeId><uax:Identifier>{ns};{encoding}</uax:Identifier></uax:TypeId>
                <uax:Body><T><A>1</A><Description/></T></uax:Body></uax:ExtensionObject></Value></UAVariable>
            </UANodeSet>
            """;
        var twoUris = Header.Replace("<Uri>urn:a</Uri>", "<Uri>urn:b</Uri><Uri>urn:a</Uri>");
        var left = XDocument.Parse(Structure(Header, "ns=1", "i=5001"));
        var right = XDocument.Parse(Structure(twoUris, "ns=2", "i=7001").Replace("<Description/>", ""));

        var diffs = new NodeSetComparer().Compare(left, right);
        Assert.DoesNotContain(diffs, d => d.Path.EndsWith("/@Value", StringComparison.Ordinal));
    }

    [Fact]
    public void QualifiedNames_in_values_compare_by_namespace_and_numbers_by_value()
    {
        static string Values(string header, string ns, string index, string number) => header + $"""
            <UAVariable NodeId="{ns};i=6001" BrowseName="1:Q" DataType="i=20"><DisplayName>Q</DisplayName>
              <Value><uax:QualifiedName><uax:NamespaceIndex>{index}</uax:NamespaceIndex><uax:Name>View</uax:Name></uax:QualifiedName></Value></UAVariable>
            <UAVariable NodeId="{ns};i=6002" BrowseName="1:F" DataType="i=10"><DisplayName>F</DisplayName>
              <Value><uax:Float>{number}</uax:Float></Value></UAVariable>
            </UANodeSet>
            """;
        var twoUris = Header.Replace("<Uri>urn:a</Uri>", "<Uri>urn:b</Uri><Uri>urn:a</Uri>");
        var diffs = new NodeSetComparer().Compare(XDocument.Parse(Values(Header, "ns=1", "1", "0.0")), XDocument.Parse(Values(twoUris, "ns=2", "2", "0")));
        Assert.DoesNotContain(diffs, d => d.Path.EndsWith("/@Value", StringComparison.Ordinal));

        var other = new NodeSetComparer().Compare(XDocument.Parse(Values(Header, "ns=1", "1", "0.0")), XDocument.Parse(Values(twoUris, "ns=2", "1", "0.5")));
        Assert.Equal(2, other.Count(d => d.Path.EndsWith("/@Value", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_repeated_NodeId_is_a_difference()
    {
        var twice = Nodes + """<UAObject NodeId="ns=1;s=A" BrowseName="1:A"><DisplayName>A</DisplayName></UAObject>""";
        Assert.Contains(new NodeSetComparer().Compare(NodeSet(Nodes), NodeSet(twice)), d => d.Path == "node:nsu=urn:a;s=A#2");
    }

    [Fact]
    public void An_absent_ValueRank_is_the_schema_default_minus_one()
    {
        // UANodeSet.xsd gives ValueRank of UAVariable and UAVariableType the default -1 (Scalar).
        // The inverse leaves a -1 out; the comparison counted the original's explicit -1 as lost
        // (journal measurement R2-1: 184 facts).
        string Nodes(string rank) => $"""
            <UAVariable NodeId="ns=1;s=V" BrowseName="1:V" DataType="String"{rank}><DisplayName>V</DisplayName></UAVariable>
            <UAVariableType NodeId="ns=1;s=T" BrowseName="1:T" DataType="String"{rank}><DisplayName>T</DisplayName></UAVariableType>
            """;
        var comparer = new NodeSetComparer();

        Assert.Empty(comparer.Compare(NodeSet(Nodes(" ValueRank=\"-1\"")), NodeSet(Nodes(""))));
        Assert.Equal(2, comparer.Compare(NodeSet(Nodes(" ValueRank=\"1\"")), NodeSet(Nodes(""))).Count);
    }

    [Fact]
    public void A_locale_is_a_fact_of_its_own()
    {
        // The comparison took the text of a DisplayName or Description only, so the inverse could
        // drop every Locale unseen (journal measurement R2-1: 6 716 locales in chain D). The locale
        // counts apart from the text: Annex A (Table A.5) lets a DisplayName come back from the
        // element's name, and then the text is kept and only the locale lost.
        string Node(string locale, string valueLocale) => $"""
            <UADataType NodeId="ns=1;i=3000" BrowseName="1:Mode">
              <DisplayName{locale}>Mode</DisplayName>
              <Description{locale}>The mode</Description>
              <Definition Name="1:Mode"><Field Name="Off" Value="0"><Description{locale}>Switched off</Description></Field></Definition>
            </UADataType>
            <UAVariable NodeId="ns=1;i=3001" BrowseName="EnumStrings" DataType="i=21" ValueRank="1">
              <DisplayName>EnumStrings</DisplayName>
              <Value><uax:ListOfLocalizedText><uax:LocalizedText>{valueLocale}<uax:Text>Off</uax:Text></uax:LocalizedText></uax:ListOfLocalizedText></Value>
            </UAVariable>
            """;

        var paths = new NodeSetComparer().Compare(NodeSet(Node(" Locale=\"en\"", "<uax:Locale>en</uax:Locale>")), NodeSet(Node("", ""))).Select(d => d.Path).ToList();

        Assert.Equal(new[]
        {
            "node:nsu=urn:a;i=3000/@Description/locale",
            "node:nsu=urn:a;i=3000/@DisplayName/locale",
            "node:nsu=urn:a;i=3000/definition/field[0]/locale",
            "node:nsu=urn:a;i=3001/@Value/locale",
        }, paths.OrderBy(x => x, StringComparer.Ordinal));
        // An empty Locale is none.
        Assert.Empty(new NodeSetComparer().Compare(NodeSet(Node(" Locale=\"\"", "<uax:Locale></uax:Locale>")), NodeSet(Node("", ""))));
    }

    /// <summary>A NodeSet read as the round trip reads it: text of white space stays (SafeXml), unlike XDocument.Parse.</summary>
    private static XDocument Read(string nodes) =>
        OpcUaAml.SafeXml.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Header + nodes + "</UANodeSet>")));

    [Fact]
    public void White_space_of_a_String_counts_in_a_list_as_in_a_scalar()
    {
        // Run of record 59413ee: a scalar String of white space only counted as lost (the AML holds
        // it empty: Opc2Aml reads it as empty, Aml.Engine drops it), an item of a ListOfString with
        // the same white space as kept (IMM2MES 7, Pumps 2): the items went through the structural
        // comparison, which trimmed every text. A String or ByteString item is text, as a scalar is.
        string Nodes(string text) => $"""
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:S" DataType="String"><DisplayName>S</DisplayName>
              <Value><uax:String>{text}</uax:String></Value></UAVariable>
            <UAVariable NodeId="ns=1;i=6002" BrowseName="1:L" DataType="String" ValueRank="1"><DisplayName>L</DisplayName>
              <Value><uax:ListOfString>
                <uax:String>{text}</uax:String>
              </uax:ListOfString></Value></UAVariable>
            <UAVariable NodeId="ns=1;i=6003" BrowseName="1:B" DataType="i=15" ValueRank="1"><DisplayName>B</DisplayName>
              <Value><uax:ListOfByteString>
                <uax:ByteString>{text}</uax:ByteString>
              </uax:ListOfByteString></Value></UAVariable>
            """;
        var comparer = new NodeSetComparer();

        foreach (var text in new[] { "\n        ", " ", " a", "a " })
        {
            var expected = new[] { "node:nsu=urn:a;i=6001/@Value", "node:nsu=urn:a;i=6002/@Value", "node:nsu=urn:a;i=6003/@Value" };
            var paths = comparer.Compare(Read(Nodes(text)), Read(Nodes(text.Trim()))).Select(d => d.Path).OrderBy(p => p, StringComparer.Ordinal);
            Assert.Equal(expected, paths);
        }
        // The white space between the items is formatting and does not count.
        Assert.Empty(comparer.Compare(Read(Nodes("a")), Read(Nodes("a").Replace("\r", "").Replace("\n", "").Replace("  ", ""))));
    }

    [Fact]
    public void A_LocalizedText_without_Text_is_the_same_value_as_one_with_an_empty_Text()
    {
        // OPC 10000-6 5.2.2.14: the Text of a LocalizedText is omitted when it is null or empty,
        // so <LocalizedText/> and <LocalizedText><Text/></LocalizedText> are one value (146 values of
        // the run of record are written as <LocalizedText/>). With a Locale, the locale counts apart.
        string Nodes(string scalar, string item) => $"""
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:T" DataType="i=21"><DisplayName>T</DisplayName>
              <Value>{scalar}</Value></UAVariable>
            <UAVariable NodeId="ns=1;i=6002" BrowseName="1:L" DataType="i=21" ValueRank="1"><DisplayName>L</DisplayName>
              <Value><uax:ListOfLocalizedText>{item}<uax:LocalizedText><uax:Text>x</uax:Text></uax:LocalizedText></uax:ListOfLocalizedText></Value></UAVariable>
            """;
        var comparer = new NodeSetComparer();
        const string none = "<uax:LocalizedText />", empty = "<uax:LocalizedText><uax:Text></uax:Text></uax:LocalizedText>";
        const string noneEn = "<uax:LocalizedText><uax:Locale>en</uax:Locale></uax:LocalizedText>";
        const string emptyEn = "<uax:LocalizedText><uax:Locale>en</uax:Locale><uax:Text /></uax:LocalizedText>";

        Assert.Empty(comparer.Compare(Read(Nodes(none, none)), Read(Nodes(empty, empty))));
        Assert.Empty(comparer.Compare(Read(Nodes(noneEn, noneEn)), Read(Nodes(emptyEn, emptyEn))));
        // Still a value: not the same as none, a text, or the same text in another locale.
        Assert.Contains(comparer.Compare(Read(Nodes(none, none)), Read(Nodes("", none))), d => d.Path == "node:nsu=urn:a;i=6001/@Value");
        Assert.Equal(2, comparer.Compare(Read(Nodes(none, none)), Read(Nodes("<uax:LocalizedText><uax:Text>y</uax:Text></uax:LocalizedText>", "<uax:LocalizedText><uax:Text>y</uax:Text></uax:LocalizedText>"))).Count);
        Assert.Equal(new[] { "node:nsu=urn:a;i=6001/@Value/locale", "node:nsu=urn:a;i=6002/@Value/locale" },
            comparer.Compare(Read(Nodes(noneEn, noneEn)), Read(Nodes(none, none))).Select(d => d.Path).OrderBy(p => p, StringComparer.Ordinal));
    }
}
