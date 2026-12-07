using System.Xml.Linq;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Import;

namespace OpcUaAml.Tests;

public class ImportTests(BundledDiConversion di) : IClassFixture<BundledDiConversion>
{
    private static readonly string[] GeneratedDiLibraries =
    {
        "ATL_OpcAmlMetaModel", "ATL_http://opcfoundation.org/UA/", "ATL_http://opcfoundation.org/UA/DI/",
        "ICL_http://opcfoundation.org/UA/", "ICL_http://opcfoundation.org/UA/DI/",
        "RCL_OpcAmlMetaModel", "RCL_http://opcfoundation.org/UA/", "RCL_http://opcfoundation.org/UA/DI/",
        "SUC_OpcAmlMetaModel", "SUC_http://opcfoundation.org/UA/", "SUC_http://opcfoundation.org/UA/DI/",
    };

    private static IEnumerable<string> LibraryNames(CAEXDocument doc) =>
        doc.CAEXFile.AttributeTypeLib.Select(l => l.Name)
            .Concat(doc.CAEXFile.InterfaceClassLib.Select(l => l.Name))
            .Concat(doc.CAEXFile.RoleClassLib.Select(l => l.Name))
            .Concat(doc.CAEXFile.SystemUnitClassLib.Select(l => l.Name));

    [Fact]
    public void Conversion_yields_one_library_set_per_namespace_in_CAEX_3()
    {
        var doc = di.Result.Document;
        Assert.Equal("3.0", doc.CAEXFile.SchemaVersion);
        Assert.Subset(LibraryNames(doc).ToHashSet(), GeneratedDiLibraries.ToHashSet());
    }

    [Fact]
    public void DI_types_become_system_unit_classes()
    {
        var suc = di.Result.Document.CAEXFile.SystemUnitClassLib["SUC_http://opcfoundation.org/UA/DI/"];
        Assert.NotNull(suc);
        Assert.NotNull(suc.SystemUnitClass["DeviceType"]);
        Assert.NotNull(suc.SystemUnitClass["TopologyElementType"]);
    }

    [Fact]
    public void DI_105_ConnectsTo_placeholders_are_skipped_with_a_warning()
    {
        // DI 1.05.0 made ConnectsTo non-hierarchical; the two placeholders it
        // points at have no element to carry the interface (patch 0001).
        Assert.Equal(2, di.Result.Warnings.Count);
        Assert.All(di.Result.Warnings, w => Assert.Contains("ConnectsTo", w));
        Assert.Contains(di.Result.Warnings, w => w.Contains("<CPIdentifier>"));
        Assert.Contains(di.Result.Warnings, w => w.Contains("<NetworkIdentifier>"));
    }

    [Fact]
    public void An_instance_keeps_its_non_hierarchical_references_to_types()
    {
        // HasCondition points from an instance to a ConditionType, a type
        // node. Patch 0004 skips type nodes below Objects so that a folder
        // organizing ObjectTypes is not taken for instances; it must skip them
        // only where a hierarchical reference would make them children. The
        // base model's certificate groups carry HasCondition to
        // CertificateExpirationAlarmType (i=13225) and
        // TrustListOutOfDateAlarmType (i=19297).
        var hierarchy = di.Result.Document.CAEXFile.InstanceHierarchy["OPC UA Instance Hierarchy"];
        Assert.NotNull(hierarchy);
        var group = hierarchy.Descendants<InternalElementType>()
            .Single(e => e.Name == "DefaultApplicationGroup" && e.CAEXParent is InternalElementType { Name: "CertificateGroups" });

        var hasCondition = Assert.Single(group.ExternalInterface, i => i.Name == "HasCondition");
        var targets = hasCondition.Attribute["ReferenceIds"]?.Attribute.Select(a => a.Value).ToList();
        Assert.NotNull(targets);
        Assert.Contains(targets, t => t.EndsWith("i%3D13225"));
        Assert.Contains(targets, t => t.EndsWith("i%3D19297"));
    }

    [Fact]
    public void The_import_says_what_hangs_off_a_reference_Annex_A_does_not_map()
    {
        // A child held by Organizes or by a reference type of the model does
        // not arrive, and what it holds goes with it. DI has two of them, both
        // held by its own ConnectsTo; AutoID has a file placeholder in a
        // folder. Nothing used to say so.
        var document = CAEXDocument.New_CAEXDocument();
        var result = OpcUaImport.ImportInto(document, di.Catalog.Find(Fixtures.DiUri)!.FilePath, di.Catalog);

        var warning = Assert.Single(result.Warnings, w => w.Contains("hang off their type"));
        Assert.Contains("<CPIdentifier>", warning);
        Assert.Contains("<NetworkIdentifier>", warning);
        // The encodings and the type dictionaries are left out on purpose and
        // are not part of this warning.
        Assert.DoesNotContain("Default Binary", warning);
    }

    [Fact]
    public void A_conversion_made_elsewhere_is_reported_as_an_import_is()
    {
        // The plugin converts in a process of its own and merges the result;
        // its report has to say what the command line's says.
        var document = CAEXDocument.New_CAEXDocument();
        var result = OpcUaImport.MergeConverted(document, di.Result, di.Catalog.Find(Fixtures.DiUri)!.FilePath);

        Assert.True(result.InstancesNotTaken > 0);
        Assert.Contains(result.Warnings, w => w.Contains("hang off their type"));
        Assert.Subset(LibraryNames(document).ToHashSet(), GeneratedDiLibraries.ToHashSet());
    }

    [Fact]
    public void A_NodeSet_that_repeats_an_alias_is_imported_and_reported()
    {
        // Two <Alias Alias="Boolean"> entries: Opc2Aml takes the last one. The
        // report threw on the second after the libraries were already in the
        // document, which the import promises to leave unchanged on failure.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-alias-").FullName;
        try
        {
            var nodeSet = XDocument.Load(di.Catalog.Find(Fixtures.DiUri)!.FilePath);
            XNamespace ua = "http://opcfoundation.org/UA/2011/03/UANodeSet.xsd";
            var aliases = nodeSet.Root!.Element(ua + "Aliases")!;
            aliases.Add(new XElement(ua + "Alias", new XAttribute("Alias", "Boolean"), "i=1"));
            aliases.Add(new XElement(ua + "Alias", new XAttribute("Alias", "Boolean"), "i=1"));
            var file = Path.Combine(folder, "Opc.Ua.Di.NodeSet2.xml");
            nodeSet.Save(file);
            var document = CAEXDocument.New_CAEXDocument();

            var result = OpcUaImport.MergeConverted(document, di.Result, file);

            Assert.Contains(result.Warnings, w => w.Contains("hang off their type"));
            Assert.Subset(LibraryNames(document).ToHashSet(), GeneratedDiLibraries.ToHashSet());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void An_import_says_how_many_instances_it_leaves_behind()
    {
        var document = CAEXDocument.New_CAEXDocument();
        var result = OpcUaImport.ImportInto(document, di.Catalog.Find(Fixtures.DiUri)!.FilePath, di.Catalog);

        Assert.True(result.InstancesNotTaken > 0);
        Assert.Contains("instance(s) of the model not taken", result.Summary);
    }

    [Fact]
    public void Merge_adds_every_library_to_an_empty_document()
    {
        var target = CAEXDocument.New_CAEXDocument();

        var report = LibraryMerger.Merge(target, di.Result.Document);

        Assert.Equal(0, report.Replaced);
        Assert.Subset(LibraryNames(target).ToHashSet(), GeneratedDiLibraries.ToHashSet());
        Assert.Equal(LibraryNames(di.Result.Document).Count(), LibraryNames(target).Count());
    }

    [Fact]
    public void Merge_keeps_IDs_so_a_second_import_hits_the_same_classes()
    {
        var target = CAEXDocument.New_CAEXDocument();
        LibraryMerger.Merge(target, di.Result.Document);

        var original = di.Result.Document.CAEXFile.SystemUnitClassLib["SUC_http://opcfoundation.org/UA/DI/"]
            .SystemUnitClass["DeviceType"].ID;
        var merged = target.CAEXFile.SystemUnitClassLib["SUC_http://opcfoundation.org/UA/DI/"]
            .SystemUnitClass["DeviceType"].ID;

        Assert.Equal(original, merged);
    }

    [Fact]
    public void Importing_twice_replaces_instead_of_duplicating()
    {
        var target = CAEXDocument.New_CAEXDocument();
        LibraryMerger.Merge(target, di.Result.Document);
        var countAfterFirst = LibraryNames(target).Count();

        var second = LibraryMerger.Merge(target, Conversions.Changed(di.Result.Document));

        Assert.Equal(countAfterFirst, LibraryNames(target).Count());
        Assert.Equal(GeneratedDiLibraries.Length, second.Replaced);
        Assert.Equal(0, second.Added);
        Assert.All(LibraryNames(target).GroupBy(n => n), g => Assert.Single(g));
    }

    /// <summary>
    /// Every import of a model that requires DI brings the UA base model and DI
    /// along, converted anew with new IDs. Replacing them although nothing in
    /// them changed made the editor work for 43 to 107 s when instances in the
    /// document used their classes (Machinery after taking the practice plant).
    /// </summary>
    [Fact]
    public void Libraries_that_did_not_change_are_kept_as_they_are()
    {
        var target = CAEXDocument.New_CAEXDocument();
        LibraryMerger.Merge(target, di.Result.Document);
        var before = target.CAEXFile.SystemUnitClassLib["SUC_http://opcfoundation.org/UA/DI/"]!.Node;

        var second = LibraryMerger.Merge(target, Conversions.Reconverted(di.Result.Document));

        Assert.Equal(0, second.Replaced);
        Assert.Equal(0, second.Added);
        Assert.All(second.Changes.Where(c => LibraryMerger.IsGeneratedLibrary(c.Name)), c => Assert.Equal(LibraryAction.Kept, c.Action));
        // Not a word of warning: nothing was left out.
        Assert.All(second.Changes, c => Assert.Null(c.Note));
        Assert.Same(before, target.CAEXFile.SystemUnitClassLib["SUC_http://opcfoundation.org/UA/DI/"]!.Node);
    }

    [Fact]
    public void A_model_that_requires_DI_keeps_the_DI_already_in_the_document()
    {
        // Two conversions of their own: DI alone, then the MPS 500, which brings DI along.
        var target = CAEXDocument.New_CAEXDocument();
        LibraryMerger.Merge(target, di.Result.Document);
        var plant = NodeSetImporter.Convert(Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml"), di.Catalog);

        var report = LibraryMerger.Merge(target, plant.Document);

        Assert.All(report.Changes.Where(c => c.Name.EndsWith("http://opcfoundation.org/UA/DI/") || c.Name.EndsWith("http://opcfoundation.org/UA/")),
            c => Assert.Equal(LibraryAction.Kept, c.Action));
        Assert.Contains(report.Changes, c => c.Name == "SUC_http://hsu-hh.de/UA/MPS500/" && c.Action == LibraryAction.Added);
    }

    [Fact]
    public void AutomationML_base_libraries_are_never_replaced()
    {
        var target = CAEXDocument.New_CAEXDocument();
        LibraryMerger.Merge(target, di.Result.Document);

        var second = LibraryMerger.Merge(target, di.Result.Document);

        Assert.All(second.Changes.Where(c => c.Name.StartsWith("AutomationML")),
            c => Assert.Equal(LibraryAction.Kept, c.Action));
    }

    [Fact]
    public void Keep_policy_leaves_existing_generated_libraries_alone()
    {
        var target = CAEXDocument.New_CAEXDocument();
        LibraryMerger.Merge(target, di.Result.Document);

        var second = LibraryMerger.Merge(target, di.Result.Document, new MergeOptions { ReplaceGeneratedLibraries = false });

        Assert.Equal(0, second.Replaced);
        Assert.All(second.Changes, c => Assert.Equal(LibraryAction.Kept, c.Action));
    }

    [Fact]
    public void A_replaced_library_stays_in_place()
    {
        var target = CAEXDocument.New_CAEXDocument();
        LibraryMerger.Merge(target, di.Result.Document);
        var before = target.CAEXFile.SystemUnitClassLib.Select(l => l.Name).ToList();

        LibraryMerger.Merge(target, Conversions.Changed(di.Result.Document));

        Assert.Equal(before, target.CAEXFile.SystemUnitClassLib.Select(l => l.Name).ToList());
    }

    /// <summary>
    /// A folder with a document's base library file, as the AutomationML Editor
    /// references it: the converter's own base libraries under a newer version,
    /// less the classes named.
    /// </summary>
    private string BaseLibraryFile(params string[] without)
    {
        var folder = Directory.CreateTempSubdirectory("uaaml-base-").FullName;
        var file = CAEXDocument.New_CAEXDocument();
        var source = di.Result.Document.CAEXFile;
        void Take<T>(CAEXSequence<T> from, CAEXSequence<T> into) where T : CAEXObject
        {
            foreach (var lib in from.Where(l => !LibraryMerger.IsGeneratedLibrary(l.Name)).ToList())
            {
                var copy = (T)lib.Copy(deepCopy: true, assignNewIDs: false, includeSubClasses: true);
                ((CAEXBasicObject)(object)copy).Version = "2.11.0";
                into.Insert(copy, asFirst: false, asIs: true);
            }
        }
        Take(source.AttributeTypeLib, file.CAEXFile.AttributeTypeLib);
        Take(source.InterfaceClassLib, file.CAEXFile.InterfaceClassLib);
        Take(source.RoleClassLib, file.CAEXFile.RoleClassLib);
        foreach (var name in without)
            file.CAEXFile.InterfaceClassLib["AutomationMLInterfaceClassLib"].Descendants<InterfaceClassType>().First(c => c.Name == name).Remove();
        file.SaveToFile(Path.Combine(folder, "AutomationML_Base_Libraries_2.11.0.aml"), true);
        return folder;
    }

    private static CAEXDocument ReferencingBaseLibraries()
    {
        var target = CAEXDocument.New_CAEXDocument();
        var reference = target.CAEXFile.ExternalReference.Append();
        reference.Path = "AutomationML_Base_Libraries_2.11.0.aml";
        reference.Alias = "AMLBase";
        return target;
    }

    private static IEnumerable<string> PathsInto(CAEXDocument doc, string library) =>
        doc.CAEXFile.Node.Descendants().Attributes()
            .Where(a => a.Name.LocalName.StartsWith("Ref", StringComparison.Ordinal) && a.Value.Contains(library + "/"))
            .Select(a => a.Value);

    [Fact]
    public void A_base_library_the_document_references_externally_is_not_added_again()
    {
        // The editor warns about a document that holds two versions of a base
        // library: the one it references (2.11.0) and the converter's (2.10.0).
        var folder = BaseLibraryFile();
        var target = ReferencingBaseLibraries();

        var report = LibraryMerger.Merge(target, di.Result.Document, new MergeOptions { DocumentFolder = folder });

        Assert.DoesNotContain(LibraryNames(target), n => n.StartsWith("AutomationML", StringComparison.Ordinal));
        var kept = Assert.Single(report.Changes, c => c.Name == "AutomationMLInterfaceClassLib");
        Assert.Equal(LibraryAction.Kept, kept.Action);
        Assert.Contains("AMLBase", kept.Note);
        var paths = PathsInto(target, "AutomationMLInterfaceClassLib").ToList();
        Assert.NotEmpty(paths);
        Assert.All(paths, p => Assert.StartsWith("AMLBase@AutomationMLInterfaceClassLib/", p));
    }

    [Fact]
    public void A_base_library_that_lacks_a_class_the_import_needs_is_added_after_all()
    {
        var folder = BaseLibraryFile(without: "AutomationMLBaseInterface");
        var target = ReferencingBaseLibraries();

        var report = LibraryMerger.Merge(target, di.Result.Document, new MergeOptions { DocumentFolder = folder });

        var added = Assert.Single(report.Changes, c => c.Name == "AutomationMLInterfaceClassLib");
        Assert.Equal(LibraryAction.Added, added.Action);
        Assert.Contains("AutomationMLBaseInterface", added.Note);
        Assert.All(PathsInto(target, "AutomationMLInterfaceClassLib"), p => Assert.StartsWith("AutomationMLInterfaceClassLib/", p));
    }

    [Fact]
    public void A_CAEX_2_15_document_is_refused_before_any_conversion()
    {
        var target = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX2_15);
        var diFile = di.Catalog.Find(Fixtures.DiUri)!.FilePath;

        var ex = Assert.Throws<ImportException>(() => OpcUaImport.ImportInto(target, diFile, di.Catalog));

        Assert.Contains("CAEX 2.15", ex.Message);
        Assert.Empty(target.CAEXFile.SystemUnitClassLib);
    }

    [Fact]
    public void A_CAEX_2_15_document_converted_to_CAEX_3_takes_the_libraries()
    {
        var original = CAEXDocument.LoadFromFile(Fixtures.Path("aml-ua-xslt", "AML", "3_IE_Attribute.aml"));
        Assert.True(CaexUpgrade.IsNeeded(original));
        var names = original.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()).Select(ie => ie.Name).ToList();

        var upgraded = CaexUpgrade.ToCaex3(original);

        Assert.Equal("3.0", upgraded.CAEXFile.SchemaVersion);
        Assert.Equal("2.15", original.CAEXFile.SchemaVersion);
        Assert.Equal(names, upgraded.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()).Select(ie => ie.Name).ToList());
        OpcUaImport.ImportInto(upgraded, di.Catalog.Find(Fixtures.DiUri)!.FilePath, di.Catalog);
        Assert.NotNull(upgraded.CAEXFile.SystemUnitClassLib["SUC_" + Fixtures.DiUri]);
    }

    [Fact]
    public void A_structure_containing_itself_is_converted()
    {
        // Patch 0006: a tree node with a list of tree nodes used to overflow the stack.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-tree-").FullName;
        try
        {
            var file = Path.Combine(folder, "Tree.NodeSet2.xml");
            File.WriteAllText(file, """
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>urn:test:tree</Uri></NamespaceUris>
                  <Models><Model ModelUri="urn:test:tree" Version="1.0.0" PublicationDate="2026-09-19T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                  <Aliases><Alias Alias="HasSubtype">i=45</Alias><Alias Alias="String">i=12</Alias></Aliases>
                  <UADataType NodeId="ns=1;i=3000" BrowseName="1:TreeNode">
                    <DisplayName>TreeNode</DisplayName>
                    <References><Reference ReferenceType="HasSubtype" IsForward="false">i=22</Reference></References>
                    <Definition Name="1:TreeNode">
                      <Field Name="Label" DataType="String" />
                      <Field Name="Children" DataType="ns=1;i=3000" ValueRank="1" ArrayDimensions="0" />
                    </Definition>
                  </UADataType>
                </UANodeSet>
                """);
            var result = NodeSetImporter.Convert(file, di.Catalog);

            var tree = result.Document.CAEXFile.AttributeTypeLib["ATL_urn:test:tree"]!.AttributeType["TreeNode"]!;
            Assert.NotNull(tree.Attribute["Label"]);
            Assert.NotNull(tree.Attribute["Children"]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_reference_to_a_node_no_model_defines_is_skipped_with_a_warning()
    {
        // Patch 0007: dictionary entries of IRDI live outside every NodeSet.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-dangling-").FullName;
        try
        {
            var file = Path.Combine(folder, "Dangling.NodeSet2.xml");
            File.WriteAllText(file, """
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>urn:test:dangling</Uri></NamespaceUris>
                  <Models><Model ModelUri="urn:test:dangling" Version="1.0.0" PublicationDate="2026-09-19T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                  <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
                    <DisplayName>PumpType</DisplayName>
                    <References>
                      <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                      <Reference ReferenceType="i=17597">ns=1;s=0112/2///61987#ABB271#007</Reference>
                    </References>
                  </UAObjectType>
                </UANodeSet>
                """);
            var result = NodeSetImporter.Convert(file, di.Catalog);

            Assert.NotNull(result.Document.CAEXFile.SystemUnitClassLib["SUC_urn:test:dangling"]!.SystemUnitClass["PumpType"]);
            Assert.Contains(result.Warnings, w => w.Contains("0112/2///61987#ABB271#007", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_symmetric_reference_between_declarations_is_converted()
    {
        // Patch 0008: a symmetric reference type has no InverseName.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-symmetric-").FullName;
        try
        {
            var file = Path.Combine(folder, "Symmetric.NodeSet2.xml");
            File.WriteAllText(file, """
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>urn:test:symmetric</Uri></NamespaceUris>
                  <Models><Model ModelUri="urn:test:symmetric" Version="1.0.0" PublicationDate="2026-09-19T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                  <UAReferenceType NodeId="ns=1;i=4000" BrowseName="1:PairedWith" Symmetric="true">
                    <DisplayName>PairedWith</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">i=32</Reference></References>
                  </UAReferenceType>
                  <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:CellType">
                    <DisplayName>CellType</DisplayName>
                    <References>
                      <Reference ReferenceType="i=45" IsForward="false">i=58</Reference>
                      <Reference ReferenceType="i=47">ns=1;i=5001</Reference>
                      <Reference ReferenceType="i=47">ns=1;i=5002</Reference>
                    </References>
                  </UAObjectType>
                  <UAObject NodeId="ns=1;i=5001" BrowseName="1:Left" ParentNodeId="ns=1;i=1000">
                    <DisplayName>Left</DisplayName>
                    <References>
                      <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                      <Reference ReferenceType="i=40">i=58</Reference>
                      <Reference ReferenceType="i=37">i=78</Reference>
                      <Reference ReferenceType="ns=1;i=4000">ns=1;i=5002</Reference>
                    </References>
                  </UAObject>
                  <UAObject NodeId="ns=1;i=5002" BrowseName="1:Right" ParentNodeId="ns=1;i=1000">
                    <DisplayName>Right</DisplayName>
                    <References>
                      <Reference ReferenceType="i=47" IsForward="false">ns=1;i=1000</Reference>
                      <Reference ReferenceType="i=40">i=58</Reference>
                      <Reference ReferenceType="i=37">i=78</Reference>
                    </References>
                  </UAObject>
                </UANodeSet>
                """);
            var result = NodeSetImporter.Convert(file, di.Catalog);

            var cell = result.Document.CAEXFile.SystemUnitClassLib["SUC_urn:test:symmetric"]!.SystemUnitClass["CellType"]!;
            Assert.Contains(cell.InternalElement["Right"]!.ExternalInterface, ei => ei.Name == "PairedWith");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A NodeSet without Models whose only namespace is its own.</summary>
    internal const string LegacyOneNamespace = """
        <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
          <NamespaceUris><Uri>urn:test:legacy</Uri></NamespaceUris>
          <Aliases><Alias Alias="HasSubtype">i=45</Alias></Aliases>
          <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:PumpType">
            <DisplayName>PumpType</DisplayName>
            <References><Reference ReferenceType="HasSubtype" IsForward="false">i=58</Reference></References>
          </UAObjectType>
        </UANodeSet>
        """;

    [Fact]
    public void A_NodeSet_without_Models_and_one_namespace_is_converted()
    {
        // Valid in the 1.03 era; Opc2Aml takes the first namespace as its
        // model. The import refused it as declaring no model.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-legacy-").FullName;
        try
        {
            var file = Path.Combine(folder, "Legacy.NodeSet2.xml");
            File.WriteAllText(file, LegacyOneNamespace);

            var result = NodeSetImporter.Convert(file, di.Catalog);

            Assert.NotNull(result.Document.CAEXFile.SystemUnitClassLib["SUC_urn:test:legacy"]!.SystemUnitClass["PumpType"]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_NodeSet_without_Models_that_lists_other_namespaces_is_refused_naming_them()
    {
        // Pumps/instanceexample.xml of UA-Nodeset: no Models, but types of
        // Pumps, Machinery and DI. Opc2Aml then loads only the UA base model
        // and ends in a NullReferenceException; refused before it runs.
        var folder = Directory.CreateTempSubdirectory("opcuaaml-legacy-").FullName;
        try
        {
            var file = Path.Combine(folder, "Legacy.NodeSet2.xml");
            File.WriteAllText(file, NodeSetCatalogTests.LegacyNodeSet);

            var ex = Assert.Throws<ImportException>(() => NodeSetImporter.Convert(file, di.Catalog));

            Assert.Null(ex.InnerException);
            Assert.Contains("'Legacy.NodeSet2.xml' declares no models (no <Models> element)", ex.Message);
            Assert.Contains("urn:test:legacy, urn:test:other", ex.Message);
            Assert.Contains("add a <Models> element with the model and its RequiredModels", ex.Message);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Two_same_named_AddIns_keep_their_own_children()
    {
        // Opc2Aml names the class of a declaration after the path of
        // BrowseNames up to its type, following only HasComponent and
        // HasProperty. A declaration held through HasAddIn (or any other
        // subtype of Aggregates) got its bare BrowseName, the second
        // "Monitoring" found the class made for the first and was written
        // with its children (patch 0012; Machinery.Examples lost 221 nodes).
        // Its own non hierarchical references were looked for below the bare
        // name too and dropped.
        const string uri = "urn:test:addins";
        var folder = Directory.CreateTempSubdirectory("opcuaaml-addins-").FullName;
        try
        {
            static string Type(int type, string name, int addIn, int child, string childName) => $"""
                <UAObjectType NodeId="ns=1;i={type}" BrowseName="1:{name}">
                  <DisplayName>{name}</DisplayName>
                  <References>
                    <Reference ReferenceType="HasSubtype" IsForward="false">i=58</Reference>
                    <Reference ReferenceType="HasAddIn">ns=1;i={addIn}</Reference>
                  </References>
                </UAObjectType>
                <UAObject NodeId="ns=1;i={addIn}" BrowseName="1:Monitoring" ParentNodeId="ns=1;i={type}">
                  <DisplayName>Monitoring</DisplayName>
                  <References>
                    <Reference ReferenceType="HasTypeDefinition">i=61</Reference>
                    <Reference ReferenceType="HasModellingRule">i=78</Reference>
                    <Reference ReferenceType="HasAddIn" IsForward="false">ns=1;i={type}</Reference>
                    <Reference ReferenceType="HasComponent">ns=1;i={child}</Reference>
                  </References>
                </UAObject>
                <UAObject NodeId="ns=1;i={child}" BrowseName="1:{childName}" ParentNodeId="ns=1;i={addIn}">
                  <DisplayName>{childName}</DisplayName>
                  <References>
                    <Reference ReferenceType="HasTypeDefinition">i=58</Reference>
                    <Reference ReferenceType="HasModellingRule">i=78</Reference>
                    <Reference ReferenceType="HasComponent" IsForward="false">ns=1;i={addIn}</Reference>
                    <Reference ReferenceType="GeneratesEvent">i=2041</Reference>
                  </References>
                </UAObject>
                """;
            var file = Path.Combine(folder, "AddIns.NodeSet2.xml");
            File.WriteAllText(file, $"""
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>{uri}</Uri></NamespaceUris>
                  <Models><Model ModelUri="{uri}" Version="1.0.0" PublicationDate="2026-12-02T00:00:00Z">
                    <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.02" PublicationDate="2022-11-01T00:00:00Z" /></Model></Models>
                  <Aliases>
                    <Alias Alias="HasModellingRule">i=37</Alias>
                    <Alias Alias="HasTypeDefinition">i=40</Alias>
                    <Alias Alias="GeneratesEvent">i=41</Alias>
                    <Alias Alias="HasSubtype">i=45</Alias>
                    <Alias Alias="HasComponent">i=47</Alias>
                    <Alias Alias="HasAddIn">i=17604</Alias>
                  </Aliases>
                {Type(1000, "FirstType", 5000, 5001, "Alpha")}
                {Type(1001, "SecondType", 5002, 5003, "Beta")}
                </UANodeSet>
                """);

            var result = NodeSetImporter.Convert(file, di.Catalog);

            var library = result.Document.CAEXFile.SystemUnitClassLib["SUC_" + uri];
            Assert.NotNull(library);
            var cases = new[] { ("FirstType", "Alpha"), ("SecondType", "Beta") };
            static string Tail(string id) => id[id.LastIndexOf("i%3D")..];
            var held = cases.Select(c => library.SystemUnitClass[c.Item1]!.InternalElement["Monitoring"]!)
                .Select(m => Tail(m.ID) + ": " + string.Join(", ", m.InternalElement.Select(e => e.Name + " " + Tail(e.ID))));
            Assert.Equal(new[] { "i%3D5000: Alpha i%3D5001", "i%3D5002: Beta i%3D5003" }, held);
            // The child's own GeneratesEvent is found below the path of its type.
            foreach (var (type, child) in cases)
            {
                var own = library.SystemUnitClass[type]!.InternalElement["Monitoring"]!.InternalElement[child]!;
                Assert.Contains(own.ExternalInterface, i => i.Name == "GeneratesEvent");
            }
            Assert.DoesNotContain(result.Warnings, w => w.Contains("GeneratesEvent"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_file_that_is_not_a_NodeSet_is_refused()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "<root/>");
            var ex = Assert.Throws<ImportException>(() => NodeSetImporter.Convert(file, di.Catalog));
            Assert.Contains("not an OPC UA NodeSet", ex.Message);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_missing_dependency_is_named_before_Opc2Aml_runs()
    {
        var ac = Fixtures.Path("uafx", "opc.ua.fx.ac.nodeset2.xml");

        var ex = Assert.Throws<ImportException>(() => NodeSetImporter.Convert(ac, di.Catalog));

        Assert.Contains("http://opcfoundation.org/UA/FX/Data/", ex.Message);
    }
}
