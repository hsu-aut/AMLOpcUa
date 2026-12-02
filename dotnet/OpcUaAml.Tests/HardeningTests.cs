using System.IO.Compression;
using System.IO.Packaging;
using System.Text;
using System.Xml.Linq;
using Aml.Engine.CAEX;
using OpcUaAml.Binding;
using OpcUaAml.Compare;
using OpcUaAml.Descriptors;
using OpcUaAml.Import;

namespace OpcUaAml.Tests;

/// <summary>
/// Files from elsewhere (review 2026-12-02, findings 9 to 11 of the security review): no DTD in
/// XML the library reads itself, no archive that unpacks to far more than it holds, no library
/// referenced on another computer opened.
/// </summary>
[Collection("Engine")]
public class HardeningTests
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>A workbook of one sheet whose XML is <paramref name="sheet"/>.</summary>
    private static byte[] Workbook(string sheet)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Entry(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.SmallestSize).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
            Entry("xl/workbook.xml", $"""<workbook xmlns="{Main}" xmlns:r="{Rel}"><sheets><sheet name="ST10" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Entry("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");
            Entry("xl/worksheets/sheet1.xml", sheet);
        }
        return stream.ToArray();
    }

    [Fact]
    public void A_workbook_with_a_DTD_is_not_read()
    {
        var bytes = Workbook($"""<!DOCTYPE worksheet [<!ENTITY e "Swivel">]><worksheet xmlns="{Main}"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>&e;</t></is></c></row></sheetData></worksheet>""");

        Assert.Throws<InvalidDataException>(() => SignalWorkbook.ReadXlsx(bytes));
    }

    [Fact]
    public void A_workbook_that_unpacks_to_far_more_than_it_holds_is_not_read()
    {
        // Two megabytes of blanks pack into a few kilobytes: a ratio no spreadsheet has.
        var bytes = Workbook($"""<worksheet xmlns="{Main}"><sheetData>{new string(' ', 2 * 1024 * 1024)}</sheetData></worksheet>""");

        var error = Assert.Throws<InvalidDataException>(() => SignalWorkbook.ReadXlsx(bytes));
        Assert.Contains("unpack", error.Message);
    }

    [Fact]
    public void A_plain_workbook_is_still_read()
    {
        var bytes = Workbook($"""<worksheet xmlns="{Main}"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Swivel</t></is></c></row></sheetData></worksheet>""");

        Assert.Equal("Swivel", SignalWorkbook.ReadXlsx(bytes).Sheets[0].Rows[0][0]);
    }

    [Fact]
    public void Xml_text_with_a_DTD_is_compared_as_text()
    {
        var value = new XElement("Value", new XElement("String", "<!DOCTYPE a [<!ENTITY e \"x\">]><a>&e;</a>"));

        Assert.DoesNotContain("<a>x</a>", NodeSetComparer.NormalizeValue(value));
    }

    private static CAEXDocument Referencing(string path)
    {
        var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var reference = document.CAEXFile.ExternalReference.Append();
        reference.Alias = "Lib";
        reference.Path = path;
        return document;
    }

    [Fact]
    public void An_external_library_with_a_DTD_is_left_out()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-external-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "lib.aml"),
                """<!DOCTYPE CAEXFile [<!ENTITY n "Motors">]><CAEXFile><SystemUnitClassLib Name="&n;"/></CAEXFile>""");

            var libraries = ExternalLibraries.Read(Referencing("lib.aml"), folder);

            Assert.Empty(libraries);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // Second review 2026-12-02: libraries on a share of the company (\\fileserver\AML\Libs) are what many
    // plants reference; skipped, the import added them again. They are read as the editor reads them;
    // only an address that is no file (http and the like) is left out.
    [Theory]
    [InlineData(@"\\fileserver.example\AML\Libs\lib.aml", false)]
    [InlineData("file://fileserver.example/AML/Libs/lib.aml", false)]
    [InlineData("file://localhost/C:/Libs/lib.aml", false)]
    [InlineData("lib.aml", false)]
    [InlineData(@"C:\Libs\lib.aml", false)]
    [InlineData("http://example.org/lib.aml", true)]
    [InlineData("https://example.org/lib.aml", true)]
    public void Only_an_external_library_that_is_no_file_is_left_out(string path, bool left)
    {
        Assert.Equal(left, ExternalLibraries.NoFile(path));
    }

    [Fact]
    public void An_external_library_at_a_web_address_is_left_out_with_a_note()
    {
        var notes = new List<string>();

        var libraries = ExternalLibraries.Read(Referencing("https://example.org/lib.aml"), null, notes.Add);

        Assert.Empty(libraries);
        Assert.Contains(notes, n => n.Contains("example.org", StringComparison.Ordinal));
    }

    [Fact]
    public void A_container_whose_root_unpacks_to_far_more_than_it_holds_is_not_read()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-amlx-").FullName;
        try
        {
            var path = Path.Combine(folder, "plant.amlx");
            using (var package = Package.Open(path, FileMode.Create))
            {
                var root = package.CreatePart(new Uri("/plant.aml", UriKind.Relative), "model/vnd.automationml+xml", CompressionOption.Maximum);
                using (var s = new StreamWriter(root.GetStream()))
                    s.Write("<CAEXFile FileName=\"plant.aml\" SchemaVersion=\"3.0\">" + new string(' ', 4 * 1024 * 1024) + "</CAEXFile>");
                package.CreateRelationship(root.Uri, TargetMode.Internal, "http://schemas.automationml.org/container/relationship/RootDocument");
            }

            var error = Assert.ThrowsAny<Exception>(() => NodeSetImporter.ReadContainer(path));
            Assert.Contains("unpack", error.Message);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // Second review 2026-12-02: every part of the container was held to the limits, also those never read
    // (geometry, pictures); only the root document is read, so only it is.
    [Fact]
    public void A_container_is_read_whatever_its_other_parts_hold()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-amlx-").FullName;
        try
        {
            var path = Path.Combine(folder, "plant.amlx");
            var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            document.CAEXFile.InstanceHierarchy.Append("Plant");
            using (var package = Package.Open(path, FileMode.Create))
            {
                var root = package.CreatePart(new Uri("/plant.aml", UriKind.Relative), "model/vnd.automationml+xml");
                using (var s = root.GetStream()) document.SaveToStream(true).CopyTo(s);
                package.CreateRelationship(root.Uri, TargetMode.Internal, "http://schemas.automationml.org/container/relationship/RootDocument");
                var blank = package.CreatePart(new Uri("/geometry/blank.dae", UriKind.Relative), "model/vnd.collada+xml", CompressionOption.Maximum);
                using (var s = new StreamWriter(blank.GetStream())) s.Write(new string(' ', 4 * 1024 * 1024));
            }

            var read = NodeSetImporter.ReadContainer(path);

            Assert.NotNull(read.CAEXFile.InstanceHierarchy["Plant"]);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void A_descriptor_that_unpacks_to_far_more_than_it_holds_is_no_package()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        using (var w = new StreamWriter(zip.CreateEntry("big.xml", CompressionLevel.SmallestSize).Open()))
            w.Write("<a>" + new string(' ', 4 * 1024 * 1024) + "</a>");

        var report = DescriptorChecker.Check(stream.ToArray(), "bomb.zip");

        Assert.Contains(report.Findings, f => f.Rule == DescriptorRules.NotAPackage && f.Message.Contains("unpack", StringComparison.Ordinal));
    }
}
