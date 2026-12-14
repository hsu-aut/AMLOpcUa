using System.IO;
using System.Xml.Linq;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Engine.CAEX;
using MarkdownProcessor;
using OpcUaAml.Compare;
using OpcUaAml.Export;
using OpcUaAml.Import;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Settings › Additions to Annex A: off, the plugin converts and exports as before;
/// on, every conversion writes the five additions (docs/roundtrip.md, "Additions to
/// Annex A") and every export back to a NodeSet reads them, as far as the document
/// records them.
/// </summary>
public class AnnexAAdditionsTests
{
    private const string Uri = "urn:test:plugin-additions";
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;
    private static readonly XNamespace Info = AnnexAExtensionNames.NodeInfoNamespace;

    /// <summary>
    /// What Annex A has no place for: the Documentation of a type, the Description
    /// of a DataType, a String of white space only.
    /// </summary>
    private static string WriteNodeSet(string folder)
    {
        var file = Path.Combine(folder, "PluginAdditions.NodeSet2.xml");
        File.WriteAllText(file, $"""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd" xmlns:uax="http://opcfoundation.org/UA/2008/02/Types.xsd">
              <NamespaceUris><Uri>{Uri}</Uri></NamespaceUris>
              <Models><Model ModelUri="{Uri}" Version="1.0.0" PublicationDate="2026-12-14T00:00:00Z">
                <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
              <UADataType NodeId="ns=1;i=3001" BrowseName="1:PumpMode">
                <DisplayName>PumpMode</DisplayName>
                <Description>How a pump runs.</Description>
                <References><Reference ReferenceType="i=45" IsForward="false">i=29</Reference></References>
                <Definition Name="1:PumpMode">
                  <Field Name="Off" Value="0" />
                  <Field Name="On" Value="1" />
                </Definition>
              </UADataType>
              <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
                <DisplayName>PumpType</DisplayName>
                <Documentation>https://example.org/docs/PumpType</Documentation>
                <References>
                  <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                  <Reference ReferenceType="i=46">ns=1;i=6001</Reference>
                </References>
              </UAObjectType>
              <UAVariable NodeId="ns=1;i=6001" BrowseName="1:Version" ParentNodeId="ns=1;i=1000" DataType="i=12">
                <DisplayName>Version</DisplayName>
                <References>
                  <Reference ReferenceType="i=46" IsForward="false">ns=1;i=1000</Reference>
                  <Reference ReferenceType="i=40">i=68</Reference>
                  <Reference ReferenceType="i=37">i=78</Reference>
                </References>
                <Value><uax:String>  </uax:String></Value>
              </UAVariable>
            </UANodeSet>
            """);
        return file;
    }

    /// <summary>Runs <paramref name="body"/> with the settings file holding the switch, and leaves no settings behind.</summary>
    private static void WithSwitch(bool on, Func<Task> body)
    {
        new PluginSettings { AnnexAAdditions = on }.Save();
        try { OnUiThread(body); }
        finally { File.Delete(PluginSettings.FilePath); }
    }

    /// <summary>The test NodeSet converted by the converter the plugin brings, with the additions given.</summary>
    private static ConversionResult Convert(AnnexAExtensions extensions)
    {
        ProvideConverter();
        var folder = Directory.CreateTempSubdirectory("opcuaaml-plugin-additions-").FullName;
        try
        {
            return ConverterProcess.ConvertAsync(WriteNodeSet(folder), Array.Empty<string>(), extensions: extensions).GetAwaiter().GetResult().Result;
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static List<string> Recorded(CAEXDocument document) =>
        document.CAEXFile.Node.Elements()
            .Where(l => (string?)l.Attribute("Name") == "ATL_" + Uri)
            .Elements(document.CAEXFile.Node.Name.Namespace + "AdditionalInformation").Elements(Info + "OpcUaModelInfo").Elements(Info + "Extensions")
            .SelectMany(e => e.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();

    private static XElement Node(XDocument nodeSet, string nodeId) =>
        nodeSet.Root!.Elements().Single(e => (string?)e.Attribute("NodeId") == nodeId);

    /// <summary>Exports the document as the plugin's export window does for the model of the test, and what the status line said.</summary>
    private static (XDocument NodeSet, string Status, List<string> Log) Export(CAEXDocument document, bool on)
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("opcuaaml-plugin-export-").FullName, "back.xml");
        var status = "";
        var log = new List<string>();
        void Heard(string line) { lock (log) log.Add(line); }
        PluginLog.OnLine += Heard;
        try
        {
            WithSwitch(on, async () =>
            {
                var plugin = new OpcUaPlugin();
                plugin.DocumentLoaded(document);
                await plugin.ExportToAsync(ExportMode.AnnexAInverse, Uri, file);
                status = plugin.StatusText.Text;
            });
        }
        finally { PluginLog.OnLine -= Heard; }
        // Read as chain C reads a NodeSet: the white space of a String is part of its value.
        lock (log) return (XDocument.Load(file, LoadOptions.PreserveWhitespace), status, log.ToList());
    }

    [Fact]
    public void The_switch_is_off_for_a_new_installation_and_one_updated_from_0_5_3_and_it_persists()
    {
        Assert.False(new PluginSettings().AnnexAAdditions);
        // A settings file of 0.5.3 has no such key.
        File.WriteAllText(PluginSettings.FilePath, """{ "SaveAfterImport": true, "ReplaceExistingLibraries": true, "AssistantsReadValues": true, "ReceiveEvents": true }""");
        try
        {
            Assert.False(PluginSettings.Load(out var problem).AnnexAAdditions);
            Assert.Null(problem);

            bool shownBefore = true, shownAfter = false;
            OnUiThread(() =>
            {
                var plugin = new OpcUaPlugin();
                shownBefore = plugin.AnnexAToggle.IsChecked == true;
                plugin.AnnexAToggle.IsChecked = true;
                return Task.CompletedTask;
            });
            var after = PluginSettings.Load(out _);
            Assert.True(after.AnnexAAdditions);
            // The other settings of the file stay as they were.
            Assert.True(after.SaveAfterImport);
            Assert.True(after.AssistantsReadValues);
            OnUiThread(() =>
            {
                shownAfter = new OpcUaPlugin().AnnexAToggle.IsChecked == true;
                return Task.CompletedTask;
            });
            Assert.False(shownBefore);
            Assert.True(shownAfter);
        }
        finally { File.Delete(PluginSettings.FilePath); }
    }

    [Fact]
    public void Off_the_converter_runs_with_the_command_line_of_before_and_on_it_writes_all_five_additions()
    {
        Assert.Equal(new[] { "convert", "a.xml", "--search", @"C:\one", "--search", @"C:\two", "-o", "out.aml" },
            ConverterProcess.Arguments("a.xml", new[] { @"C:\one", @"C:\two" }, "out.aml", AnnexAExtensions.None));
        Assert.Equal(new[] { "convert", "a.xml", "--search", @"C:\one", "--annex-a-extension", "documentation,type-dictionaries,encodings,value-states,descriptions", "-o", "out.aml" },
            ConverterProcess.Arguments("a.xml", new[] { @"C:\one" }, "out.aml", AnnexAExtensionNames.Every));
    }

    [Fact]
    public void Off_an_import_writes_no_addition_and_on_it_writes_and_records_all_five()
    {
        foreach (var on in new[] { false, true })
        {
            var folder = Directory.CreateTempSubdirectory("opcuaaml-plugin-additions-").FullName;
            var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var imported = false;
            try
            {
                ProvideConverter();
                WithSwitch(on, async () =>
                {
                    var plugin = new OpcUaPlugin();
                    plugin.DocumentLoaded(document);
                    imported = await plugin.ImportFileAsync(document, WriteNodeSet(folder), Array.Empty<string>());
                });
            }
            finally { Directory.Delete(folder, recursive: true); }

            Assert.True(imported);
            if (!on)
            {
                Assert.DoesNotContain(document.CAEXFile.Node.Descendants(), e => e.Name.Namespace == Info);
                continue;
            }
            Assert.Equal(new[] { "Documentation", "TypeDictionaries", "Encodings", "ValueStates", "Descriptions" }, Recorded(document));
            Assert.Contains(document.CAEXFile.Node.Descendants(Info + "Documentation"), d => d.Value == "https://example.org/docs/PumpType");
        }
    }

    [Fact]
    public void The_cache_keeps_a_conversion_with_the_additions_apart_from_the_plain_one()
    {
        // Each twice, so the second of each comes from the cache.
        var runs = new[] { AnnexAExtensions.None, AnnexAExtensionNames.Every, AnnexAExtensions.None, AnnexAExtensionNames.Every }
            .Select(e => (Extensions: e, Result: Convert(e))).ToList();

        Assert.True(runs[2].Result.FromCache);
        Assert.True(runs[3].Result.FromCache);
        foreach (var (extensions, result) in runs)
        {
            if (extensions == AnnexAExtensions.None) Assert.Empty(Recorded(result.Document));
            else Assert.Equal(5, Recorded(result.Document).Count);
        }
    }

    [Fact]
    public void On_the_export_of_a_document_converted_with_the_additions_keeps_what_they_carry()
    {
        var extended = Convert(AnnexAExtensionNames.Every);

        var (off, _, _) = Export(extended.Document, on: false);
        var (on, status, _) = Export(extended.Document, on: true);

        Assert.Null(Node(off, "ns=1;i=1000").Element(Ua + "Documentation"));
        Assert.Equal("https://example.org/docs/PumpType", (string?)Node(on, "ns=1;i=1000").Element(Ua + "Documentation"));
        Assert.Equal("How a pump runs.", (string?)Node(on, "ns=1;i=3001").Element(Ua + "Description"));
        Assert.Equal("  ", Node(on, "ns=1;i=6001").Element(Ua + "Value")!.Elements().Single().Value);
        Assert.DoesNotContain("note(s)", status);
    }

    [Fact]
    public void On_the_export_of_a_plain_document_gives_the_facts_of_off_and_shows_a_note()
    {
        var plain = Convert(AnnexAExtensions.None);

        var (off, offStatus, _) = Export(plain.Document, on: false);
        var (on, onStatus, log) = Export(plain.Document, on: true);

        Assert.Empty(new NodeSetComparer().Compare(off, on));
        Assert.DoesNotContain("note(s)", offStatus);
        Assert.Contains("1 note(s) in the log", onStatus);
        Assert.Contains(log, l => l.Contains("Export: ", StringComparison.Ordinal) && l.Contains("not recorded", StringComparison.Ordinal));
    }

    [Fact]
    public void The_model_written_as_a_ModelDesign_reads_the_additions_with_the_switch()
    {
        var extended = Convert(AnnexAExtensionNames.Every);

        foreach (var on in new[] { false, true })
        {
            XDocument? nodeSet = null;
            WithSwitch(on, () =>
            {
                var plugin = new OpcUaPlugin();
                plugin.DocumentLoaded(extended.Document);
                nodeSet = plugin.ModelOfDocument(extended.Document, Uri);
                return Task.CompletedTask;
            });
            Assert.Equal(on ? "https://example.org/docs/PumpType" : null, (string?)Node(nodeSet!, "ns=1;i=1000").Element(Ua + "Documentation"));
        }
    }
}
