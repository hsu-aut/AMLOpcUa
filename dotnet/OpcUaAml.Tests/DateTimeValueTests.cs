using System.Globalization;
using System.Xml.Linq;
using OpcUaAml.Export;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Tests;

/// <summary>
/// A DateTime value of a NodeSet is an instant in UTC (OPC 10000-6 5.3.1.6). The
/// AML holds the same instant, written in UTC, whatever the time zone of the
/// machine that converts; the inverse writes it back unchanged.
/// </summary>
[Trait("Speed", "Slow")]
public class DateTimeValueTests
{
    private const string Uri = "urn:test:datetime";
    private const string Source = "2026-05-01T00:00:00Z";
    private static readonly NodeSetCatalog Catalog = NodeSetCatalog.Create(Array.Empty<string>());

    private static ConversionResult Convert()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-datetime-").FullName;
        try
        {
            var file = Path.Combine(folder, "Dated.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{Uri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{Uri}" Version="1.0.0" PublicationDate="2026-12-21T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                  <UAVariableType NodeId="ns=1;i=2001" BrowseName="1:StampType" DataType="i=13" ValueRank="-1">
                    <DisplayName>StampType</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
                    <Value><DateTime xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">{Source}</DateTime></Value>
                  </UAVariableType>
                </UANodeSet>
                """);
            return NodeSetImporter.Convert(file, Catalog);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_DateTime_value_is_written_in_UTC_as_the_NodeSet_holds_it()
    {
        var aml = Convert().Document.CAEXFile.Node;
        var stamp = aml.Descendants().Single(e => e.Name.LocalName == "SystemUnitClass"
            && System.Net.WebUtility.UrlDecode((string?)e.Attribute("ID") ?? "").EndsWith("i=2001", StringComparison.Ordinal));
        var value = stamp.Elements().Single(e => e.Name.LocalName == "Attribute" && (string?)e.Attribute("Name") == "Value")
            .Elements().Single(e => e.Name.LocalName == "Value").Value;

        Assert.Equal(Source, value);
    }

    [Fact]
    public void The_inverse_writes_the_DateTime_value_back_as_the_same_instant()
    {
        var nodeSet = NodeSetExporter.Export(Convert().Document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse, NamespaceUri = Uri,
        });
        var back = nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("NodeId") == "ns=1;i=2001")
            .Descendants().Single(e => e.Name.LocalName == "DateTime").Value;

        Assert.Equal(DateTimeOffset.Parse(Source, CultureInfo.InvariantCulture), DateTimeOffset.Parse(back, CultureInfo.InvariantCulture));
    }
}
