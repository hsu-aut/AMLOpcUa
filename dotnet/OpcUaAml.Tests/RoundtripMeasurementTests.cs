using System.Xml.Linq;
using OpcUaAml.Export;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;
using OpcUaAml.Roundtrip;

namespace OpcUaAml.Tests;

/// <summary>
/// The checks of the measurement itself (docs/roundtrip.md, "Measurement
/// checks"): the null round trip, the fixed point, the extended criteria, the
/// load check and the switch for the bundled encodings. None of them may
/// change the thirteen criteria of chain C.
/// </summary>
[Trait("Speed", "Slow")]
public class RoundtripMeasurementTests(BundledDiConversion di) : IClassFixture<BundledDiConversion>
{
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;
    private static string DiFile => Path.Combine(NodeSetCatalog.BundledFolder, "Opc.Ua.Di.NodeSet2.xml");

    private static RoundtripOptions All => new() { Extended = true, Twice = true, LoadCheck = true };

    [Fact]
    public void The_null_round_trip_loses_nothing()
    {
        // The writer of the inverse and the comparison without AML: what they lose is not Annex A's.
        var report = RoundtripRunner.Null(DiFile, di.Catalog, new RoundtripOptions { Extended = true });

        Assert.True(report.Completed, report.Error);
        Assert.Equal(RoundtripRunner.ChainNull, report.Chain);
        Assert.Equal(InverseAnalysis.CriterionNames, report.Criteria.Select(c => c.Name));
        Assert.All(report.Criteria, c => Assert.True(c.Kept == c.Total, $"{c.Name}: {c.Kept}/{c.Total} {string.Join(", ", c.LostExamples.Take(3))}"));
        Assert.All(report.Checks!.Single().Criteria, c => Assert.True(c.Kept == c.Total, $"{c.Name}: {c.Kept}/{c.Total}"));
    }

    [Fact]
    public void The_checks_leave_the_thirteen_criteria_as_they_are()
    {
        var plain = RoundtripRunner.UaAmlUaInverse(DiFile, di.Catalog);
        var measured = RoundtripRunner.UaAmlUaInverse(DiFile, di.Catalog, All);

        Assert.True(measured.Completed, measured.Error);
        Assert.Empty(plain.Checks ?? Array.Empty<RoundtripCheck>());
        Assert.Equal(
            plain.Criteria.Select(c => (c.Name, c.Total, c.Kept, c.Note, string.Join("|", c.LostExamples))),
            measured.Criteria.Select(c => (c.Name, c.Total, c.Kept, c.Note, string.Join("|", c.LostExamples))));
        // The report of the criteria is the same text; only the duration differs.
        static string Text(RoundtripReport r) => string.Join("\n", r.ToMarkdown().Split('\n').Where(l => !l.StartsWith("Duration", StringComparison.Ordinal)));
        Assert.Equal(Text(plain), Text(measured));
        Assert.Equal(new[] { RoundtripRunner.CheckExtended, RoundtripRunner.CheckFixedPoint, RoundtripRunner.CheckLoad }, measured.Checks!.Select(c => c.Name));
    }

    [Fact]
    public void Chain_C_on_its_own_result_comes_back_unchanged_for_DI()
    {
        var report = RoundtripRunner.UaAmlUaInverse(DiFile, di.Catalog, new RoundtripOptions { Twice = true });

        var fixedPoint = report.Checks!.Single(c => c.Name == RoundtripRunner.CheckFixedPoint);
        Assert.Equal(InverseAnalysis.CriterionNames, fixedPoint.Criteria.Select(c => c.Name));
        Assert.All(fixedPoint.Criteria, c => Assert.True(c.Kept == c.Total, $"{c.Name}: {c.Kept}/{c.Total} {string.Join(", ", c.LostExamples.Take(3))}"));
    }

    [Fact]
    public void The_written_DI_validates_and_loads_with_the_stack()
    {
        var report = RoundtripRunner.UaAmlUaInverse(DiFile, di.Catalog, new RoundtripOptions { LoadCheck = true });

        var load = report.Checks!.Single(c => c.Name == RoundtripRunner.CheckLoad);
        Assert.Contains("Result: loadable", load.Notes);
    }

    [Fact]
    public void A_check_that_fails_is_reported_as_stopped_and_leaves_the_criteria()
    {
        // A schema that is not there makes the load check throw; the criteria
        // of chain C were measured before and stay in the report.
        var plain = RoundtripRunner.UaAmlUaInverse(DiFile, di.Catalog);
        var missing = Path.Combine(Path.GetTempPath(), "opcuaaml-no-such-schema-" + Guid.NewGuid().ToString("N") + ".xsd");
        var report = RoundtripRunner.UaAmlUaInverse(DiFile, di.Catalog, new RoundtripOptions { Extended = true, LoadCheck = true, Schema = missing });

        Assert.True(report.Completed, report.Error);
        Assert.Equal(
            plain.Criteria.Select(c => (c.Name, c.Total, c.Kept)),
            report.Criteria.Select(c => (c.Name, c.Total, c.Kept)));
        Assert.Equal(new[] { RoundtripRunner.CheckExtended, RoundtripRunner.CheckLoad }, report.Checks!.Select(c => c.Name));
        var load = report.Checks!.Single(c => c.Name == RoundtripRunner.CheckLoad);
        Assert.StartsWith("stopped", Assert.Single(load.Notes));
        Assert.NotEmpty(report.Checks!.Single(c => c.Name == RoundtripRunner.CheckExtended).Criteria);
    }

    private const string Uri = "urn:test:attributes";

    private static XDocument Attributes(string accessLevel) => XDocument.Parse($"""
        <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
          <NamespaceUris><Uri>{Uri}</Uri></NamespaceUris>
          <Models><Model ModelUri="{Uri}" Version="1.0.0" PublicationDate="2026-12-03T00:00:00Z" /></Models>
          <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:ValveType" WriteMask="4" AccessRestrictions="1">
            <DisplayName>ValveType</DisplayName>
            <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            <RolePermissions><RolePermission Permissions="3">i=15656</RolePermission></RolePermissions>
          </UAObjectType>
          <UAObject NodeId="ns=1;i=5000" BrowseName="1:Valve" EventNotifier="1">
            <DisplayName>Valve</DisplayName>
            <References><Reference ReferenceType="i=40">ns=1;i=1000</Reference></References>
          </UAObject>
          <UAVariable NodeId="ns=1;i=6000" BrowseName="1:Position" DataType="i=11" AccessLevel="{accessLevel}" MinimumSamplingInterval="100" UserAccessLevel="1" Historizing="true">
            <DisplayName>Position</DisplayName>
            <References><Reference ReferenceType="i=40">i=63</Reference></References>
          </UAVariable>
          <UADataType NodeId="ns=1;i=3000" BrowseName="1:Setting">
            <DisplayName>Setting</DisplayName>
            <References>
              <Reference ReferenceType="i=45" IsForward="false">i=22</Reference>
              <Reference ReferenceType="i=38">ns=1;i=5001</Reference>
            </References>
          </UADataType>
          <UAObject NodeId="ns=1;i=5001" BrowseName="Default Binary">
            <DisplayName>Default Binary</DisplayName>
            <References>
              <Reference ReferenceType="i=38" IsForward="false">ns=1;i=3000</Reference>
              <Reference ReferenceType="i=40">i=76</Reference>
            </References>
          </UAObject>
        </UANodeSet>
        """);

    private static Criterion Of(IReadOnlyList<Criterion> criteria, string name) => criteria.Single(c => c.Name.StartsWith(name, StringComparison.Ordinal));

    [Fact]
    public void The_attributes_Annex_A_maps_count_where_the_original_writes_them()
    {
        // AccessLevel 259: AccessLevel 3 in the lower bits, AccessLevelEx 1 above.
        var original = Attributes("259");
        var changed = Attributes("3");

        var same = ExtendedAnalysis.Analyze(original, null, original, Uri);
        var lost = ExtendedAnalysis.Analyze(original, null, changed, Uri);

        foreach (var name in new[] { "WriteMask", "RolePermissions", "AccessRestrictions", "EventNotifier", "AccessLevel kept", "AccessLevelEx", "MinimumSamplingInterval" })
            Assert.Equal((1, 1), (Of(same, name).Total, Of(same, name).Kept));
        // The never-present attributes (UserAccessLevel, Historizing) are not counted at all.
        Assert.DoesNotContain(same, c => c.Name.Contains("UserAccessLevel") || c.Name.Contains("Historizing"));
        Assert.Equal((1, 1), (Of(lost, "AccessLevel kept").Total, Of(lost, "AccessLevel kept").Kept));
        Assert.Equal((1, 0), (Of(lost, "AccessLevelEx").Total, Of(lost, "AccessLevelEx").Kept));
    }

    [Fact]
    public void An_attribute_left_out_counts_as_its_default()
    {
        var original = Attributes("1");
        var without = new XDocument(original);
        without.Root!.Elements(Ua + "UAVariable").Single().Attribute("AccessLevel")!.Remove();

        var criteria = ExtendedAnalysis.Analyze(original, null, without, Uri);

        Assert.Equal((1, 1), (Of(criteria, "AccessLevel kept").Total, Of(criteria, "AccessLevel kept").Kept));
        Assert.Equal(0, Of(criteria, "AccessLevelEx").Total);
    }

    [Fact]
    public void Encodings_and_their_references_are_serialization_artefacts()
    {
        var original = Attributes("1");

        Assert.Equal(new[] { $"nsu={Uri};i=5001" }, ExtendedAnalysis.ArtefactNodes(original, Uri));
        var criteria = ExtendedAnalysis.Analyze(original, null, original, Uri);
        // The encoding node, its BrowseName, DisplayName, its two references and the DataType's HasEncoding.
        Assert.Equal(6, Of(criteria, ExtendedAnalysis.Artefacts).Total);
        var all = InverseAnalysis.Analyze(original, null, original, Uri).Sum(c => c.Total);
        Assert.Equal(all, Of(criteria, ExtendedAnalysis.Artefacts).Total + Of(criteria, ExtendedAnalysis.Content).Total);
    }

    [Fact]
    public void Node_present_and_node_class_are_counted_apart()
    {
        var original = Attributes("1");
        var changed = new XDocument(original);
        var valve = changed.Root!.Elements(Ua + "UAObject").First();
        valve.Name = Ua + "UAVariable";
        changed.Root!.Elements(Ua + "UADataType").Single().Remove();

        var criteria = ExtendedAnalysis.Analyze(original, null, changed, Uri);

        Assert.Equal((5, 4), (Of(criteria, ExtendedAnalysis.NodePresent).Total, Of(criteria, ExtendedAnalysis.NodePresent).Kept));
        Assert.Equal((4, 3), (Of(criteria, "NodeClass equal").Total, Of(criteria, "NodeClass equal").Kept));
    }

    [Fact]
    public void The_load_check_names_what_keeps_a_NodeSet_from_loading()
    {
        var catalog = NodeSetCatalog.Create(Array.Empty<string>());
        var good = Attributes("1");
        Assert.Equal("loadable", LoadCheck.Check(good, Array.Empty<string>(), catalog).Kind);

        var dangling = new XDocument(good);
        dangling.Root!.Elements(Ua + "UAObject").First().Element(Ua + "References")!
            .Add(new XElement(Ua + "Reference", new XAttribute("ReferenceType", "i=47"), "ns=1;i=9999"));
        var unresolved = LoadCheck.Check(dangling, Array.Empty<string>(), catalog);
        Assert.Equal("unresolved", unresolved.Kind);
        Assert.Contains(unresolved.UnresolvedExamples, e => e.Contains("i=9999"));

        var invalid = new XDocument(good);
        invalid.Root!.Elements(Ua + "UAVariable").Single().SetAttributeValue("AccessLevel", "many");
        Assert.Equal("schema", LoadCheck.Check(invalid, Array.Empty<string>(), catalog).Kind);
    }

    [Fact]
    public void Without_bundled_encodings_no_encoding_is_taken_from_the_bundled_files()
    {
        // An EUInformation of the base model: its XML encoding (i=888) is a node of
        // the bundled base NodeSet. Arguments and EnumValueTypes keep the fixed
        // encodings of OPC 10000-6, which come from no file.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-encodings-").FullName;
        try
        {
            var file = Path.Combine(folder, "Units.NodeSet2.xml");
            File.WriteAllText(file, """
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>urn:test:units</Uri></NamespaceUris>
                  <Models><Model ModelUri="urn:test:units" Version="1.0.0" PublicationDate="2026-12-03T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                  <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
                    <DisplayName>PumpType</DisplayName>
                    <References>
                      <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                      <Reference ReferenceType="i=46">ns=1;i=6000</Reference>
                    </References>
                  </UAObjectType>
                  <UAVariable NodeId="ns=1;i=6000" BrowseName="1:Unit" ParentNodeId="ns=1;i=1000" DataType="i=887">
                    <DisplayName>Unit</DisplayName>
                    <References>
                      <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                      <Reference ReferenceType="i=40">i=68</Reference>
                      <Reference ReferenceType="i=37">i=78</Reference>
                    </References>
                    <Value>
                      <ExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                        <TypeId><Identifier>i=888</Identifier></TypeId>
                        <Body><EUInformation><NamespaceUri>http://www.opcfoundation.org/UA/units/un/cefact</NamespaceUri><UnitId>4408652</UnitId>
                          <DisplayName><Text>°C</Text></DisplayName><Description><Text>degree Celsius</Text></Description></EUInformation></Body>
                      </ExtensionObject>
                    </Value>
                  </UAVariable>
                </UANodeSet>
                """);
            var document = NodeSetImporter.Convert(file, di.Catalog).Document;
            static IEnumerable<string> TypeIds(XDocument nodeSet) =>
                nodeSet.Descendants().Where(e => e.Name.LocalName == "TypeId").Select(t => t.Value.Trim());

            var with = NodeSetExporter.Export(document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = "urn:test:units" });
            var without = NodeSetExporter.Export(document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = "urn:test:units", UseBundledEncodings = false });

            Assert.Contains("i=888", TypeIds(with));
            Assert.DoesNotContain("i=888", TypeIds(without));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private const string NoiseUri = "urn:test:noise";

    /// <summary>The null round trip of a NodeSet of <see cref="NoiseUri"/> made of <paramref name="nodes"/>.</summary>
    private static RoundtripReport NullOf(string nodes)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-null-").FullName;
        try
        {
            var file = Path.Combine(folder, "Noise.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{NoiseUri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{NoiseUri}" Version="1.0.0" PublicationDate="2026-12-03T00:00:00Z" /></Models>
                  <Aliases><Alias Alias="EUInformation">i=887</Alias></Aliases>
                {nodes}
                </UANodeSet>
                """);
            return RoundtripRunner.Null(file, NodeSetCatalog.Create(Array.Empty<string>()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void NothingLost(RoundtripReport report)
    {
        Assert.True(report.Completed, report.Error);
        Assert.All(report.Criteria, c => Assert.True(c.Kept == c.Total, $"{c.Name}: {c.Kept}/{c.Total} {string.Join(", ", c.LostExamples.Take(3))}"));
    }

    [Fact]
    public void A_string_of_white_space_comes_back_in_the_null_round_trip()
    {
        // ADI, CNC and others: a String value of a line break and spaces, and in
        // DEXPI an EUInformation whose Description holds only white space. The
        // text is data; the written NodeSet was read back without it.
        var report = NullOf("""
            <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Note" DataType="i=12">
              <DisplayName>Note</DisplayName>
              <References><Reference ReferenceType="i=40">i=63</Reference></References>
              <Value>
                <String xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">
                </String>
              </Value>
            </UAVariable>
            <UAVariable NodeId="ns=1;i=6002" BrowseName="1:EngineeringUnits" DataType="EUInformation">
              <DisplayName>EngineeringUnits</DisplayName>
              <References><Reference ReferenceType="i=40">i=68</Reference></References>
              <Value>
                <uax:ExtensionObject xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
                  <uax:TypeId><uax:Identifier>i=888</uax:Identifier></uax:TypeId>
                  <uax:Body>
                    <uax:EUInformation>
                      <uax:NamespaceUri />
                      <uax:UnitId>-1</uax:UnitId>
                      <uax:DisplayName><uax:Text>Length</uax:Text></uax:DisplayName>
                      <uax:Description>
                      </uax:Description>
                    </uax:EUInformation>
                  </uax:Body>
                </uax:ExtensionObject>
              </Value>
            </UAVariable>
            """);

        NothingLost(report);
        Assert.Equal(2, report.Criteria.Single(c => c.Name == "Values kept").Total);
    }

    [Fact]
    public void A_reference_written_twice_is_one_reference()
    {
        // MachineVision.AMCM lists the HasSubtype of IVisionInfoType eight times.
        // A reference is its source, type, target and direction; the comparison
        // counted each copy, and no writer can keep copies of one reference.
        var nodes = """
            <UAObjectType NodeId="ns=1;i=1002" BrowseName="1:IVisionInfoType" IsAbstract="true">
              <DisplayName>IVisionInfoType</DisplayName>
              <References>
                <Reference ReferenceType="i=45" IsForward="false">i=17602</Reference>
                <Reference ReferenceType="i=45" IsForward="false">i=17602</Reference>
                <Reference ReferenceType="i=45" IsForward="false">i=17602</Reference>
              </References>
            </UAObjectType>
            """;
        var report = NullOf(nodes);

        NothingLost(report);
        Assert.Equal(1, report.Criteria.Single(c => c.Name == "References kept").Total);
    }

    [Fact]
    public void An_empty_ParentNodeId_is_no_parent()
    {
        // AML/Opc.Ua.AMLBaseTypes writes ParentNodeId="" on its folders; the writer
        // stopped at it (FormatException: Empty NodeId).
        var report = NullOf("""
            <UAObject NodeId="ns=1;i=5006" BrowseName="1:AutomationMLFiles" ParentNodeId="">
              <DisplayName>AutomationMLFiles</DisplayName>
              <References><Reference ReferenceType="i=40">i=61</Reference></References>
            </UAObject>
            """);

        NothingLost(report);
    }

    [Fact]
    public void The_criteria_count_the_nodes_of_the_base_model_when_it_is_measured()
    {
        // The base model's NodeIds have no namespace URI ("i=58"); the criteria
        // took only "nsu=<model URI>;" for the model's own, so chain C over the
        // UA NodeSet itself counted nothing.
        var ua = XDocument.Parse("""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <Models><Model ModelUri="http://opcfoundation.org/UA/" Version="1.05.07" PublicationDate="2026-07-30T00:00:00Z" /></Models>
              <UAObjectType NodeId="i=58" BrowseName="BaseObjectType" IsAbstract="true">
                <DisplayName>BaseObjectType</DisplayName>
                <References />
              </UAObjectType>
              <UAObjectType NodeId="i=61" BrowseName="FolderType">
                <DisplayName>FolderType</DisplayName>
                <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
              </UAObjectType>
            </UANodeSet>
            """);

        var criteria = InverseAnalysis.Analyze(ua, null, ua, NodeSetInfo.UaNamespace);
        var extended = ExtendedAnalysis.Analyze(ua, null, ua, NodeSetInfo.UaNamespace);

        Assert.Equal(2, criteria.Single(c => c.Name.StartsWith("Nodes present", StringComparison.Ordinal)).Total);
        Assert.Equal(1, criteria.Single(c => c.Name == "References kept").Total);
        Assert.Equal(2, Of(extended, ExtendedAnalysis.NodePresent).Total);
    }

    [Fact]
    public void A_fact_of_the_base_model_the_AML_carries_is_lost_by_the_inverse_when_lost()
    {
        // The comparison writes the base model's NodeIds bare, the set of NodeIds in
        // the AML kept "nsu=http://opcfoundation.org/UA/;": for the base model every
        // lost fact counted as lost on the way into AML.
        const string ua = """
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <Models><Model ModelUri="http://opcfoundation.org/UA/" Version="1.05.07" PublicationDate="2026-07-30T00:00:00Z" /></Models>
              <UAObjectType NodeId="i=61" BrowseName="FolderType">
                <DisplayName>DISPLAY</DisplayName>
                <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
              </UAObjectType>
            </UANodeSet>
            """;
        var aml = XElement.Parse("""
            <CAEXFile xmlns="http://www.dke.de/CAEX">
              <SystemUnitClassLib Name="SUC_http://opcfoundation.org/UA/">
                <SystemUnitClass Name="FolderType" ID="nsu%3Dhttp%3A%2F%2Fopcfoundation.org%2FUA%2F%3Bi%3D61" />
              </SystemUnitClassLib>
            </CAEXFile>
            """);

        var criteria = InverseAnalysis.Analyze(XDocument.Parse(ua.Replace("DISPLAY", "FolderType")), aml, XDocument.Parse(ua.Replace("DISPLAY", "Folder")), NodeSetInfo.UaNamespace);

        var displayName = criteria.Single(c => c.Name == "DisplayName kept");
        Assert.Equal(1, displayName.Total - displayName.Kept);
        Assert.Contains(displayName.LostExamples, e => e.StartsWith("i=61/@DisplayName", StringComparison.Ordinal));
    }

    private const string IrdiUri = "http://example.com/Irdi/";
    private const string Irdi = "0112/2///61360_7#CBA031#001";

    [Fact]
    public void A_lost_reference_to_an_IRDI_node_is_attributed_by_its_whole_target()
    {
        // The criteria cut a fact at its first '#' to drop a repeat counter; an IRDI
        // NodeId holds '#' itself ("0112/2///61360_7#CBA031#001"), so the target read
        // "...61360_7", no element of the AML, and the lost reference counted as lost
        // on the way into AML (PADIM, Powertrain, MetalForming).
        string NodeSet(string reference) => $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>{IrdiUri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{IrdiUri}" Version="1.0.0" PublicationDate="2026-12-03T00:00:00Z" /></Models>
              <UAObject NodeId="ns=1;i=5001" BrowseName="1:Motor">
                <DisplayName>Motor</DisplayName>
                <References>{reference}</References>
              </UAObject>
              <UAObject NodeId="ns=1;s={Irdi}" BrowseName="1:RatedPower">
                <DisplayName>RatedPower</DisplayName>
                <References />
              </UAObject>
            </UANodeSet>
            """;
        static string Id(string nodeId) => System.Net.WebUtility.UrlEncode(nodeId);
        var aml = XElement.Parse($"""
            <CAEXFile xmlns="http://www.dke.de/CAEX">
              <InterfaceClassLib Name="ATL_http://opcfoundation.org/UA/">
                <InterfaceClass Name="HasDictionaryEntry" ID="{Id("f;nsu=http://opcfoundation.org/UA/;i=17597")}" />
              </InterfaceClassLib>
              <InstanceHierarchy Name="Irdi">
                <InternalElement Name="Motor" ID="{Id($"nsu={IrdiUri};i=5001")}" />
                <InternalElement Name="RatedPower" ID="{Id($"nsu={IrdiUri};s={Irdi}")}">
                  <ExternalInterface Name="HasDictionaryEntry" ID="1" RefBaseClassPath="[ATL_http://opcfoundation.org/UA/]/[HasDictionaryEntry]" />
                </InternalElement>
              </InstanceHierarchy>
            </CAEXFile>
            """);

        var criteria = InverseAnalysis.Analyze(
            XDocument.Parse(NodeSet($"""<Reference ReferenceType="i=17597">ns=1;s={Irdi}</Reference>""")), aml,
            XDocument.Parse(NodeSet("")), IrdiUri);

        var references = criteria.Single(c => c.Name == "References kept");
        Assert.Equal((1, 0), (references.Total, references.Kept));
        Assert.Equal($"nsu={IrdiUri};i=5001/ref:i=17597>nsu={IrdiUri};s={Irdi}", Assert.Single(references.LostExamples));
        Assert.DoesNotContain("on the way into AML", references.Note ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void The_reason_of_each_lost_fact_splits_as_the_criteria_do()
    {
        // The dump of every lost fact (dataset lossdump) copied the split of Analyze and fell
        // behind it: what an element in AML does not have (ArrayDimensions of a VariableType,
        // ValueRank and IsAbstract the OPC Foundation's libraries leave out) and a structure
        // field Opc2Aml leaves out went to the inverse there. Both now ask LossAttribution.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-attribution-").FullName;
        try
        {
            var file = Path.Combine(folder, "Noise.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{NoiseUri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{NoiseUri}" Version="1.0.0" PublicationDate="2026-12-03T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" /></Model></Models>
                  <UAVariableType NodeId="ns=1;i=2000" BrowseName="1:ListType" DataType="i=6" ValueRank="1" ArrayDimensions="0">
                    <DisplayName>ListType</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
                  </UAVariableType>
                  <UAVariableType NodeId="ns=1;i=2001" BrowseName="1:BlankType" DataType="i=12">
                    <DisplayName>BlankType</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
                    <Value><String xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd">   </String></Value>
                  </UAVariableType>
                  <UAVariableType NodeId="ns=1;i=2002" BrowseName="1:BlankItemType" DataType="i=12" ValueRank="1">
                    <DisplayName>BlankItemType</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
                    <Value><ListOfString xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><String>a</String><String>   </String></ListOfString></Value>
                  </UAVariableType>
                  <UADataType NodeId="ns=1;i=3000" BrowseName="1:DeleteItem" IsAbstract="true">
                    <DisplayName>DeleteItem</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
                    <Definition Name="1:DeleteItem">
                      <Field Name="NodeId" DataType="i=17" />
                      <Field Name="DeleteTarget" DataType="i=1" />
                    </Definition>
                  </UADataType>
                </UANodeSet>
                """);
            var conversion = NodeSetImporter.Convert(file, NodeSetCatalog.Create(Array.Empty<string>()));
            var aml = conversion.Document.CAEXFile.Node;
            // As Opc2Aml 1.2.9336 writes the OPC Foundation's libraries: no ValueRank for a VariableType, no IsAbstract for a DataType.
            foreach (var a in aml.Descendants(aml.Name.Namespace + "Attribute").Where(a => (string?)a.Attribute("Name") is "ValueRank" or "IsAbstract").ToList())
                if (a.Parent?.Name.LocalName is "SystemUnitClass" or "AttributeType" or "InterfaceClass" or "RoleClass") a.Remove();
            var exported = NodeSetExporter.Export(conversion.Document, new NodeSetExportOptions { Mode = ExportMode.AnnexAInverse, NamespaceUri = NoiseUri });
            var original = OpcUaAml.SafeXml.Load(file);   // as chain C reads it: white space alone stays

            var criteria = InverseAnalysis.Analyze(original, aml, exported, NoiseUri);
            var comparer = new OpcUaAml.Compare.NodeSetComparer();
            var left = comparer.Flatten(original);
            var right = comparer.Flatten(exported);
            var attribution = new LossAttribution(aml, left);
            var reasons = new Dictionary<string, string?>(StringComparer.Ordinal);
            var into = new int[criteria.Count];
            var inverse = new int[criteria.Count];
            foreach (var (key, value) in left)
            {
                if (InverseAnalysis.Classify(key, NoiseUri) is not (var i, var node, var kindKey)) continue;
                if (right.TryGetValue(key, out var other) && other == value) continue;
                var reason = attribution.IntoAml(node, kindKey, value, other);
                reasons[key[5..]] = reason;
                if (reason == null) inverse[i]++; else into[i]++;
            }

            static int NotInAml(Criterion c) => c.Note is { } note && System.Text.RegularExpressions.Regex.Match(note, @"^(\d+) of the lost were lost on the way into AML") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
            Assert.Equal(criteria.Select(c => (c.Name, c.LostExamples.Count, NotInAml(c))), criteria.Select((c, i) => (c.Name, inverse[i], into[i])));
            Assert.Equal("no-arraydimensions-attribute", reasons[$"nsu={NoiseUri};i=2000/@ArrayDimensions"]);
            Assert.Equal("no-valuerank-attribute", reasons[$"nsu={NoiseUri};i=2000/@ValueRank"]);
            Assert.Equal("no-isabstract-attribute", reasons[$"nsu={NoiseUri};i=3000/@IsAbstract"]);
            Assert.Equal("field-left-out", reasons[$"nsu={NoiseUri};i=3000/definition/field[0]"]);
            // Opc2Aml reads a value of white space alone as empty and writes <Value/> since patch 0025:
            // the AML holds an empty value, so the loss happened on the way into AML, not in the inverse.
            Assert.Equal("value-attribute-empty", reasons[$"nsu={NoiseUri};i=2001/@Value"]);
            // So does an item of a list: the AML holds the item empty, the list itself is not empty.
            Assert.Equal("value-attribute-empty", reasons[$"nsu={NoiseUri};i=2002/@Value"]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A stand-in for the ModelCompiler that says what the real one says when a required NodeSet is
    /// held by another process (journal measurement R2-2, probe E1): the IOException, then a stack
    /// trace longer than the last lines the verdict looked at, exit code 0, no NodeSet.
    /// </summary>
    private static string FakeCompilerWithIOException(string folder)
    {
        const string message = "System.IO.IOException: The process cannot access the file 'X:\\uan\\DI\\Opc.Ua.Di.NodeSet2.xml' because it is being used by another process.";
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(folder, "fake-compiler.cmd");
            File.WriteAllText(cmd, "@echo off\r\necho Reading the NodeSets\r\necho " + message + "\r\n"
                                   + "for /L %%i in (1,1,20) do echo    at Opc.Ua.ModelCompiler.Frame%%i()\r\nexit /b 0\r\n");
            return cmd;
        }
        var sh = Path.Combine(folder, "fake-compiler.sh");
        File.WriteAllText(sh, "#!/bin/sh\necho 'Reading the NodeSets'\necho \"" + message.Replace("\\", "\\\\") + "\"\n"
                              + "for i in $(seq 1 20); do echo \"   at Opc.Ua.ModelCompiler.Frame$i()\"; done\nexit 0\n");
        File.SetUnixFileMode(sh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return sh;
    }

    [Fact]
    public void The_line_that_says_why_the_compiler_failed_reaches_the_verdict()
    {
        // The verdict took the first line with "exception" from the last 12 lines of the output; the
        // compiler's stack trace pushed the IOException out of them, and the verdict read "wrote no NodeSet".
        var folder = Directory.CreateTempSubdirectory("opcuaaml-mc-verdict-").FullName;
        try
        {
            var file = Path.Combine(folder, "Noise.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{NoiseUri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{NoiseUri}" Version="1.0.0" PublicationDate="2026-12-04T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" /></Model></Models>
                  <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:NoiseType">
                    <DisplayName>NoiseType</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
                  </UAObjectType>
                </UANodeSet>
                """);
            var log = Path.Combine(folder, "report.modelcompiler");
            var options = new RoundtripOptions { LoadCheck = true, ModelCompiler = FakeCompilerWithIOException(folder), ModelCompilerLog = log };

            var report = RoundtripRunner.UaAmlUaInverse(file, NodeSetCatalog.Create(Array.Empty<string>()), options);

            var verdict = Assert.Single(report.Checks!.Single(c => c.Name == RoundtripRunner.CheckLoad).Notes, n => n.StartsWith("ModelCompiler: ", StringComparison.Ordinal));
            Assert.StartsWith("ModelCompiler: failed: System.IO.IOException: The process cannot access the file", verdict);
            // The whole output is kept, one file per NodeSet and side, the verdict first.
            var kept = File.ReadAllText(Assert.Single(Directory.GetFiles(log)));
            Assert.EndsWith("Noise.NodeSet2.xml.result.txt", Directory.GetFiles(log)[0]);
            Assert.StartsWith("failed: System.IO.IOException", kept);
            Assert.Contains("Frame20()", kept);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    // The version suffix of an IRDI NodeId is part of the target.
    [InlineData("node:nsu=" + IrdiUri + ";i=5001/ref:i=17597>nsu=" + IrdiUri + ";s=" + Irdi, "nsu=" + IrdiUri + ";i=5001", "/ref:i=17597>nsu=" + IrdiUri + ";s=" + Irdi)]
    // A string NodeId may end in what looks like a counter; the fact carries none.
    [InlineData("node:nsu=" + IrdiUri + ";i=5001/ref:i=47>nsu=" + IrdiUri + ";s=Part#2", "nsu=" + IrdiUri + ";i=5001", "/ref:i=47>nsu=" + IrdiUri + ";s=Part#2")]
    // The repeat counter of a node written twice stays with the node.
    [InlineData("node:nsu=" + IrdiUri + ";i=5001#2/ref:i=17597>nsu=" + IrdiUri + ";s=" + Irdi, "nsu=" + IrdiUri + ";i=5001#2", "/ref:i=17597>nsu=" + IrdiUri + ";s=" + Irdi)]
    [InlineData("node:nsu=" + IrdiUri + ";i=5001#2/@BrowseName", "nsu=" + IrdiUri + ";i=5001#2", "/@BrowseName")]
    public void A_fact_keeps_its_whole_target_and_a_repeated_node_its_counter(string key, string node, string kindKey)
    {
        // NodeSetComparer.Unique puts the counter ("#2", "#3", ...) on the node only;
        // the fact after it (attribute, definition, reference) never carries one.
        var c = InverseAnalysis.Classify(key, IrdiUri);

        Assert.NotNull(c);
        Assert.Equal((node, kindKey), (c!.Value.Node, c.Value.KindKey));
    }

    /// <summary>Chain C over a NodeSet of <see cref="NoiseUri"/> made of <paramref name="nodes"/>.</summary>
    private static RoundtripReport ChainCOf(string nodes)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-chainc-").FullName;
        try
        {
            var file = Path.Combine(folder, "Noise.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{NoiseUri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{NoiseUri}" Version="1.0.0" PublicationDate="2026-12-03T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" /></Model></Models>
                {nodes}
                </UANodeSet>
                """);
            return RoundtripRunner.UaAmlUaInverse(file, NodeSetCatalog.Create(Array.Empty<string>()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void What_the_AML_does_not_carry_is_not_put_down_to_the_inverse()
    {
        // UA i=2164, i=12047: Opc2Aml writes no ArrayDimensions for a VariableType.
        // UA i=382, i=598: a field called NodeId meets the class's NodeId attribute,
        // and Opc2Aml leaves the field out. Both were counted as lost by the inverse.
        var report = ChainCOf("""
            <UAVariableType NodeId="ns=1;i=2000" BrowseName="1:ListType" DataType="i=6" ValueRank="1" ArrayDimensions="0">
              <DisplayName>ListType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=63</Reference></References>
            </UAVariableType>
            <UADataType NodeId="ns=1;i=3000" BrowseName="1:DeleteItem">
              <DisplayName>DeleteItem</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=22</Reference></References>
              <Definition Name="1:DeleteItem">
                <Field Name="NodeId" DataType="i=17" />
                <Field Name="DeleteTarget" DataType="i=1" />
              </Definition>
            </UADataType>
            """);

        Assert.True(report.Completed, report.Error);
        var dims = report.Criteria.Single(c => c.Name == "ValueRank and ArrayDimensions kept");
        Assert.True(dims.Total > dims.Kept, "the ArrayDimensions are lost");
        Assert.Empty(dims.LostExamples);
        Assert.Empty(report.Criteria.Single(c => c.Name == "DataType definitions kept (per field)").LostExamples);
    }

    [Fact]
    public void A_DisplayName_Opc2Aml_does_not_write_loses_its_locale_on_the_way_in()
    {
        // Opc2Aml writes no DisplayName that is the BrowseName, also when it has a locale
        // (CNC 679 times, 744 in 33 models of the corpus). Annex A (Table A.5) lets the
        // DisplayName come back from the element's name, and the inverse does so: the text is
        // kept, the locale, a fact of its own, is lost on the way into AML.
        var report = ChainCOf("""
            <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
              <DisplayName Locale="en">PumpType</DisplayName>
              <References><Reference ReferenceType="i=45" IsForward="false">i=58</Reference></References>
            </UAObjectType>
            """);

        Assert.True(report.Completed, report.Error);
        var display = report.Criteria.Single(c => c.Name == "DisplayName kept");
        Assert.Equal((2, 1), (display.Total, display.Kept));
        Assert.Empty(display.LostExamples);
        Assert.StartsWith("1 of the lost were lost on the way into AML", display.Note);
    }

    [Fact]
    public void A_field_compares_with_the_defaults_the_schema_gives_it()
    {
        // UANodeSet.xsd: a field's DataType is i=24 (BaseDataType) and its Value -1
        // unless written. The inverse writes DataType="i=24"; most models leave it out.
        static XDocument With(string field) => XDocument.Parse($"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>{NoiseUri}</Uri></NamespaceUris>
              <UADataType NodeId="ns=1;i=3000" BrowseName="1:Pair">
                <DisplayName>Pair</DisplayName>
                <Definition Name="1:Pair">{field}</Definition>
              </UADataType>
            </UANodeSet>
            """);

        var comparer = new OpcUaAml.Compare.NodeSetComparer();
        var left = comparer.Flatten(With("""<Field Name="Value" />"""));
        var right = comparer.Flatten(With("""<Field Name="Value" DataType="i=24" Value="-1" />"""));

        var key = $"node:nsu={NoiseUri};i=3000/definition/field[0]";
        Assert.Equal(left[key], right[key]);
    }

    [Fact]
    public void A_TypeId_of_the_base_model_names_its_DataType_also_where_the_file_lacks_the_encoding()
    {
        // The UA NodeSet holds Argument's encoding i=297, so its Arguments compare as
        // "encoding of i=296: Default XML"; a NodeSet written without that node kept
        // "i=297", and some 500 values of the base model (Arguments) counted as lost.
        static XDocument With(string encoding) => XDocument.Parse($"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              {encoding}
              <UAVariable NodeId="i=11490" BrowseName="InputArguments" DataType="i=296" ValueRank="1">
                <DisplayName>InputArguments</DisplayName>
                <Value><ListOfExtensionObject xmlns="http://opcfoundation.org/UA/2008/02/Types.xsd"><ExtensionObject>
                  <TypeId><Identifier>i=297</Identifier></TypeId>
                  <Body><Argument><Name>SubscriptionId</Name><DataType><Identifier>i=7</Identifier></DataType><ValueRank>-1</ValueRank><ArrayDimensions /></Argument></Body>
                </ExtensionObject></ListOfExtensionObject></Value>
              </UAVariable>
            </UANodeSet>
            """);

        var comparer = new OpcUaAml.Compare.NodeSetComparer();
        var left = comparer.Flatten(With("""
            <UAObject NodeId="i=297" BrowseName="Default XML">
              <DisplayName>Default XML</DisplayName>
              <References><Reference ReferenceType="i=38" IsForward="false">i=296</Reference></References>
            </UAObject>
            """));
        var right = comparer.Flatten(With(""));

        Assert.Equal(left["node:i=11490/@Value"], right["node:i=11490/@Value"]);
        Assert.Contains("encoding of i=296", right["node:i=11490/@Value"]);
    }

    [Fact]
    public void The_load_check_can_check_the_original_as_well()
    {
        // A NodeSet that does not load as published is no finding of the round trip.
        var report = RoundtripRunner.UaAmlUaInverse(DiFile, di.Catalog, new RoundtripOptions { LoadCheck = true, LoadCheckOriginal = true });

        Assert.Equal(new[] { RoundtripRunner.CheckLoad, RoundtripRunner.CheckLoadOriginal }, report.Checks!.Select(c => c.Name));
        Assert.Contains("Result: loadable", report.Checks!.Single(c => c.Name == RoundtripRunner.CheckLoadOriginal).Notes);
    }
}
