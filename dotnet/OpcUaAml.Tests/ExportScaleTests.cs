using System.Diagnostics;
using System.Text;
using System.Xml.Linq;
using OpcUaAml.Export;

namespace OpcUaAml.Tests;

/// <summary>
/// The export must grow with the document, not with its square. Measured
/// 2026-12-03: an Annex A document of OCT-MSS (64 000 ExternalInterfaces,
/// 51 000 InternalLinks) took 124 s, all of it in ExternalInterface, which
/// went through every InternalLink of the document for each interface; the
/// larger document of CleaningPretreatment did not finish in 32 minutes.
/// </summary>
public class ExportScaleTests
{
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;

    /// <summary>
    /// <paramref name="count"/> elements, each with two interfaces, and one
    /// InternalLink per element from its first interface to the second one of
    /// the next element, CAEX 3.0 style (sides are interface IDs), plus one
    /// CAEX 2.15 style link ("element ID:interface name") per element.
    /// </summary>
    internal static XDocument Linked(int count)
    {
        var sb = new StringBuilder("""<CAEXFile SchemaVersion="3.0" FileName="Scale.aml" xmlns="http://www.dke.de/CAEX"><InstanceHierarchy Name="Plant"><InternalElement Name="Line" ID="line">""");
        for (var i = 0; i < count; i++)
            sb.Append($"""<InternalElement Name="E{i}" ID="e{i}"><ExternalInterface Name="Out" ID="out{i}" /><ExternalInterface Name="In" ID="in{i}" /></InternalElement>""");
        for (var i = 0; i < count; i++)
        {
            sb.Append($"""<InternalLink Name="L{i}" RefPartnerSideA="out{i}" RefPartnerSideB="in{(i + 1) % count}" />""");
            sb.Append($"""<InternalLink Name="M{i}" RefPartnerSideA="e{i}:In" RefPartnerSideB="e{(i + 1) % count}:Out" />""");
        }
        sb.Append("</InternalElement></InstanceHierarchy></CAEXFile>");
        return XDocument.Parse(sb.ToString());
    }

    private static List<(string Target, bool Forward)> Links(XDocument nodeSet, string interfaceId)
    {
        var uris = nodeSet.Root!.Element(Ua + "NamespaceUris")!.Elements().Select(u => u.Value).ToList();
        var ns = uris.IndexOf("http://opcfoundation.org/UA/AML/Plant") + 1;
        return nodeSet.Root.Elements().Single(e => (string?)e.Attribute("NodeId") == $"ns={ns};s={interfaceId}")
            .Element(Ua + "References")!.Elements()
            .Where(r => (string?)r.Attribute("ReferenceType") == "HasAMLInternalLink")
            .Select(r => (r.Value, (string?)r.Attribute("IsForward") != "false"))
            .ToList();
    }

    [Fact]
    public void Each_interface_gets_the_links_of_both_side_forms_in_document_order()
    {
        var nodeSet = NodeSetExporter.Export(Linked(3), new NodeSetExportOptions { PublicationDate = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc) });
        var ns = Links(nodeSet, "out0")[0].Target.Split(';')[0];

        // out0: side A of L0 (by ID), side B of M2 ("e0:Out").
        Assert.Equal([($"{ns};s=in1", true), ($"{ns};s=in2", false)], Links(nodeSet, "out0"));
        // in0: side B of L2 (by ID), side A of M0 ("e0:In").
        Assert.Equal([($"{ns};s=out1", true), ($"{ns};s=out2", false)], Links(nodeSet, "in0"));
        Assert.Empty(ExportConformanceTests.DanglingReferences(nodeSet));
    }

    [Fact]
    public void Exporting_twenty_thousand_linked_interfaces_takes_seconds_not_minutes()
    {
        var document = Linked(10_000);
        var watch = Stopwatch.StartNew();
        var nodeSet = NodeSetExporter.Export(document, new NodeSetExportOptions { PublicationDate = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc) });
        watch.Stop();

        Assert.Equal(2, Links(nodeSet, "out9999").Count);
        // Linear: about 1 s on the development machine; going through every
        // link for every interface (4e8 tests) took over 10 s.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"export took {watch.Elapsed.TotalSeconds:0.0} s");
    }
}
