using System.Xml.Linq;
using OpcUaAml.ModelDesign;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Tests;

public class ModelDesignTests
{
    private static readonly XNamespace Opc = ModelDesignWriter.DesignNamespace;

    private static ModelDesignResult Bundled(string uri)
    {
        var catalog = NodeSetCatalog.Create(Array.Empty<string>());
        var file = catalog.Find(uri) ?? throw new InvalidOperationException($"{uri} is not bundled.");
        return ModelDesignWriter.FromFile(file.FilePath);
    }

    [Fact]
    public void Writes_the_types_of_a_model_as_a_design()
    {
        var result = Bundled(Fixtures.DiUri);
        var root = result.Design.Root!;

        Assert.Equal(Fixtures.DiUri, (string?)root.Attribute("TargetNamespace"));
        Assert.Equal("1.05.0", (string?)root.Attribute("TargetVersion"));
        var names = root.Element(Opc + "Namespaces")!.Elements(Opc + "Namespace").Select(n => n.Value).ToList();
        Assert.Equal([Fixtures.DiUri, ModelDesignWriter.UaNamespace], names);

        var device = root.Elements(Opc + "ObjectType").Single(t => (string?)t.Attribute("SymbolicName") == "DeviceType");
        Assert.Equal("ComponentType", (string?)device.Attribute("BaseType"));
        Assert.Equal("true", (string?)device.Attribute("IsAbstract"));
        var serial = device.Element(Opc + "Children")!.Elements(Opc + "Property")
            .Single(p => (string?)p.Attribute("SymbolicName") == "SerialNumber");
        Assert.Equal("Mandatory", (string?)serial.Attribute("ModellingRule"));
        Assert.Equal("ua:String", (string?)serial.Attribute("DataType"));
    }

    [Fact]
    public void A_type_stands_after_the_type_it_derives_from()
    {
        // The compiler resolves a BaseType while it reads the file.
        var root = Bundled(Fixtures.DiUri).Design.Root!;
        var own = root.Elements().Where(e => e.Name != Opc + "Namespaces")
            .Select(e => (string?)e.Attribute("SymbolicName")).ToList();

        foreach (var type in root.Elements().Where(e => e.Name.LocalName.EndsWith("Type", StringComparison.Ordinal)))
        {
            var super = (string?)type.Attribute("BaseType");
            if (super is null || super.Contains(':')) continue;            // a type of another model
            Assert.True(own.IndexOf(super) < own.IndexOf((string?)type.Attribute("SymbolicName")),
                $"'{(string?)type.Attribute("SymbolicName")}' stands before its base type '{super}'.");
        }
    }

    [Fact]
    public void Keeps_a_placeholder_name_and_the_namespace_of_a_browse_name()
    {
        var root = Bundled(Fixtures.DiUri).Design.Root!;
        var device = root.Elements(Opc + "ObjectType").Single(t => (string?)t.Attribute("SymbolicName") == "DeviceType");
        var placeholder = device.Element(Opc + "Children")!.Elements(Opc + "Object")
            .Single(o => (string?)o.Attribute("ModellingRule") == "MandatoryPlaceholder");

        // A name XML cannot carry as a QName is kept as a BrowseName element.
        Assert.Equal("_CPIdentifier_", (string?)placeholder.Attribute("SymbolicName"));
        Assert.Equal("<CPIdentifier>", placeholder.Element(Opc + "BrowseName")?.Value);
    }

    [Fact]
    public void Writes_fields_arguments_and_reference_types()
    {
        var root = Bundled(Fixtures.DiUri).Design.Root!;

        var health = root.Elements(Opc + "DataType").Single(d => (string?)d.Attribute("SymbolicName") == "DeviceHealthEnumeration");
        Assert.Equal("ua:Enumeration", (string?)health.Attribute("BaseType"));
        var normal = health.Element(Opc + "Fields")!.Elements(Opc + "Field").First();
        Assert.Equal("NORMAL", (string?)normal.Attribute("Name"));
        Assert.Equal("0", (string?)normal.Attribute("Identifier"));

        // Two types declare GetUpdateBehavior; this is the one of CachedLoadingType.
        var update = root.Elements(Opc + "ObjectType").Single(t => (string?)t.Attribute("SymbolicName") == "CachedLoadingType")
            .Descendants(Opc + "Method").Single(m => (string?)m.Attribute("SymbolicName") == "GetUpdateBehavior");
        var arguments = update.Element(Opc + "InputArguments")!.Elements(Opc + "Argument").ToList();
        Assert.Equal("ManufacturerUri", (string?)arguments[0].Attribute("Name"));
        Assert.Equal("ua:String", (string?)arguments[0].Attribute("DataType"));
        Assert.Equal("Array", (string?)arguments[2].Attribute("ValueRank"));

        var online = root.Elements(Opc + "ReferenceType").Single(r => (string?)r.Attribute("SymbolicName") == "IsOnline");
        Assert.Equal("OnlineOf", online.Element(Opc + "InverseName")?.Value);
    }

    [Fact]
    public void Leaves_out_what_the_compiler_writes_itself()
    {
        var root = Bundled(Fixtures.DiUri).Design.Root!;
        var symbols = root.Descendants().Select(e => (string?)e.Attribute("SymbolicName")).ToList();

        // Encodings, the type dictionaries, the namespace metadata and the
        // arguments as a property: the compiler makes all of them from the design.
        Assert.DoesNotContain("Default_Binary", symbols);
        Assert.DoesNotContain("Opc_Ua_Di", symbols);
        Assert.DoesNotContain("InputArguments", symbols);
        Assert.DoesNotContain(root.Descendants(Opc + "Reference"), r =>
            r.Element(Opc + "ReferenceType")?.Value is "ua:HasEncoding" or "ua:HasDescription");
    }

    [Fact]
    public void Keeps_the_NodeIds_in_the_identifier_file()
    {
        var identifiers = Bundled(Fixtures.DiUri).Identifiers
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();

        Assert.Contains("DeviceType,1002,ObjectType", identifiers);
        Assert.Contains("DeviceType_SerialNumber,6001,Variable", identifiers);
        // The nodes the compiler generates keep their ids too, under the names it gives them.
        Assert.Contains("DeviceHealthEnumeration_EnumStrings,6450,Variable", identifiers);
        Assert.Contains("FetchResultDataType_Encoding_DefaultBinary,6551,Object", identifiers);
    }

    [Fact]
    public void Refuses_a_file_that_is_no_NodeSet()
    {
        var ex = Assert.Throws<InvalidDataException>(() => ModelDesignWriter.From(new XDocument(new XElement("Nothing"))));
        Assert.Contains("NodeSet", ex.Message);
    }

    /// <summary>
    /// A design of a model that builds on DI did not compile without DI's
    /// NodeSet given with --include: the compiler stopped with a stack trace.
    /// The NodeSets of the models a design requires are given to it now, from
    /// the catalog (the bundled models, folders searched).
    /// </summary>
    [Fact]
    public void A_design_is_compiled_with_the_NodeSets_of_the_models_it_requires()
    {
        var folder = Directory.CreateTempSubdirectory("uaaml-design-includes-");
        try
        {
            var design = Path.Combine(folder.FullName, "MPS500.xml");
            ModelDesignWriter.FromFile(Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml")).Save(design);

            var included = ModelCompilerTool.Includes(design, new CompileOptions());

            Assert.Equal([NodeSetCatalog.Create(Array.Empty<string>()).Find(Fixtures.DiUri)!.FilePath], included);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_model_given_with_include_is_not_given_twice()
    {
        var folder = Directory.CreateTempSubdirectory("uaaml-design-includes-");
        try
        {
            var design = Path.Combine(folder.FullName, "MPS500.xml");
            ModelDesignWriter.FromFile(Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml")).Save(design);
            var own = Path.Combine(folder.FullName, "Di.NodeSet2.xml");
            File.Copy(NodeSetCatalog.Create(Array.Empty<string>()).Find(Fixtures.DiUri)!.FilePath, own);

            var included = ModelCompilerTool.Includes(design, new CompileOptions { Included = [own] });

            Assert.Equal([Path.GetFullPath(own)], included);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_design_that_needs_a_model_nobody_has_says_which()
    {
        var folder = Directory.CreateTempSubdirectory("uaaml-design-includes-");
        try
        {
            var design = Path.Combine(folder.FullName, "Pump.xml");
            new XDocument(new XElement(Opc + "ModelDesign",
                new XAttribute("TargetNamespace", "http://example.org/Pump/"),
                new XElement(Opc + "Namespaces",
                    new XElement(Opc + "Namespace", new XAttribute("Name", "Pump"), "http://example.org/Pump/"),
                    new XElement(Opc + "Namespace", new XAttribute("Name", "OpcUa"), "http://opcfoundation.org/UA/"),
                    new XElement(Opc + "Namespace", new XAttribute("Name", "Valves"), "http://example.org/Valves/")))).Save(design);

            var ex = Assert.Throws<ModelCompilerException>(() => ModelCompilerTool.Includes(design, new CompileOptions()));

            Assert.Contains("http://example.org/Valves/", ex.Message);
            Assert.Contains("--include", ex.Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Says_how_to_get_the_compiler_when_it_is_missing()
    {
        var missing = Path.Combine(Path.GetTempPath(), "no-such-compiler.exe");
        Assert.NotEqual(missing, ModelCompilerTool.Locate(missing));
        Assert.Contains("dotnet tool install", ModelCompilerTool.InstallHint);
        Assert.Contains(ModelCompilerTool.PackageId, ModelCompilerTool.InstallHint);
    }

    /// <summary>
    /// The whole way with the real compiler: a small NodeSet becomes a design,
    /// the compiler makes a NodeSet of it again, and the types come back with
    /// the ids they had. Where the compiler is not installed there is nothing
    /// to run, and the test passes without having checked anything.
    /// </summary>
    /// <summary>
    /// The compiler opens every NodeSet it reads with File.Open(FileMode.Open): read and write
    /// access, no sharing. A required NodeSet another process reads at the same time (four round
    /// trips at once, all reading DI) made it fail at random; it exits with code 0 and writes no
    /// NodeSet (journal measurement R2-2, probe E1).
    /// </summary>
    [Fact]
    public async Task A_required_NodeSet_another_reader_holds_open_does_not_stop_the_compile()
    {
        if (ModelCompilerTool.Locate() is null) return;

        var folder = Directory.CreateTempSubdirectory("uaaml-held-test-");
        try
        {
            var nodeSet = Path.Combine(folder.FullName, "Held.NodeSet2.xml");
            File.WriteAllText(nodeSet, """
                <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
                  <NamespaceUris><Uri>http://example.com/Held/</Uri><Uri>http://opcfoundation.org/UA/DI/</Uri></NamespaceUris>
                  <Models>
                    <Model ModelUri="http://example.com/Held/" Version="1.0.0" PublicationDate="2026-12-04T00:00:00Z">
                      <RequiredModel ModelUri="http://opcfoundation.org/UA/" Version="1.05.04" PublicationDate="2025-01-08T00:00:00Z" />
                      <RequiredModel ModelUri="http://opcfoundation.org/UA/DI/" Version="1.05.0" PublicationDate="2025-11-15T00:00:00Z" />
                    </Model>
                  </Models>
                  <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:HeldDeviceType">
                    <DisplayName>HeldDeviceType</DisplayName>
                    <References><Reference ReferenceType="i=45" IsForward="false">ns=2;i=1002</Reference></References>
                  </UAObjectType>
                </UANodeSet>
                """);
            var di = ModelCompilerTool.Includes(nodeSet, new CompileOptions())
                .Single(p => p.EndsWith("Opc.Ua.Di.NodeSet2.xml", StringComparison.OrdinalIgnoreCase));

            // Held for reading as uaaml and Opc2Aml read it.
            using (File.Open(di, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    var result = await ModelCompilerTool.CompileAsync(nodeSet, Path.Combine(folder.FullName, "out"),
                        new CompileOptions { SpecificationVersion = "v105" });
                    Assert.True(File.Exists(result.NodeSetPath));
                }
                catch (ModelCompilerException ex)
                {
                    Assert.Fail(ex.Output ?? ex.Message);
                }
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public async Task A_small_model_survives_the_way_through_the_compiler()
    {
        if (ModelCompilerTool.Locate() is null) return;

        var folder = Directory.CreateTempSubdirectory("uaaml-design-test-");
        try
        {
            var design = Path.Combine(folder.FullName, "Mini.xml");
            ModelDesignWriter.FromFile(Fixtures.Path("modeldesign", "Mini.NodeSet2.xml")).Save(design);
            var result = await ModelCompilerTool.CompileAsync(design, Path.Combine(folder.FullName, "out"));

            var back = SafeXml.Load(result.NodeSetPath);
            XNamespace ua = "http://opcfoundation.org/UA/2011/03/UANodeSet.xsd";
            var nodes = back.Root!.Elements()
                .Where(e => (string?)e.Attribute("NodeId") is { } id && id.StartsWith("ns=", StringComparison.Ordinal))
                .ToDictionary(e => (string)e.Attribute("NodeId")!, e => (e.Name.LocalName, (string?)e.Attribute("BrowseName")));

            Assert.Equal(("UAObjectType", "1:PumpType"), nodes["ns=1;i=1000"]);
            Assert.Equal(("UAVariable", "1:SerialNumber"), nodes["ns=1;i=1001"]);
            Assert.Equal(("UAMethod", "1:Start"), nodes["ns=1;i=1002"]);
            Assert.Equal(("UADataType", "1:PumpState"), nodes["ns=1;i=1010"]);
            // The method keeps its InputArguments, though the compiler leaves
            // the argument list itself to the code it generates: the compiled
            // NodeSet carries the property without its value.
            Assert.Equal(("UAVariable", "InputArguments"), nodes["ns=1;i=1003"]);
            Assert.Null(back.Root.Elements(ua + "UAVariable")
                .First(v => (string?)v.Attribute("BrowseName") == "InputArguments").Element(ua + "Value"));
        }
        finally
        {
            try { folder.Delete(recursive: true); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// A finite state machine, the way the modeler writes one (OPC
    /// 10000-16): its states and transitions are children with a type
    /// definition, their numbers are properties of the UA namespace, and the
    /// ends of a transition are references between them. All of it has to
    /// arrive in the design, or the machine is gone after a compile.
    /// </summary>
    [Fact]
    public void A_state_machine_keeps_its_states_transitions_and_ends()
    {
        var result = ModelDesignWriter.FromFile(Fixtures.Path("modeldesign", "Machine.NodeSet2.xml"));
        var machine = result.Design.Root!.Elements(Opc + "ObjectType")
            .Single(t => (string?)t.Attribute("SymbolicName") == "PumpStateMachineType");
        var children = machine.Element(Opc + "Children")!;

        Assert.Equal("ua:FiniteStateMachineType", (string?)machine.Attribute("BaseType"));
        var idle = children.Elements(Opc + "Object").Single(o => (string?)o.Attribute("SymbolicName") == "Idle");
        Assert.Equal("ua:StateType", (string?)idle.Attribute("TypeDefinition"));
        Assert.Equal("ua:StateNumber", (string?)idle.Element(Opc + "Children")!.Elements().Single().Attribute("SymbolicName"));

        var transition = children.Elements(Opc + "Object").Single(o => (string?)o.Attribute("SymbolicName") == "IdleToRunning");
        Assert.Equal("ua:TransitionType", (string?)transition.Attribute("TypeDefinition"));
        var ends = transition.Element(Opc + "References")!.Elements(Opc + "Reference")
            .ToDictionary(r => r.Element(Opc + "ReferenceType")!.Value, r => r.Element(Opc + "TargetId")!.Value);
        // A reference names its target by the symbolic id, the path through its parents.
        Assert.Equal("PumpStateMachineType_Idle", ends["ua:FromState"]);
        Assert.Equal("PumpStateMachineType_Running", ends["ua:ToState"]);
        Assert.Equal("PumpStateMachineType_Start", ends["ua:HasCause"]);

        var identifiers = result.Identifiers.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList();
        Assert.Contains("PumpStateMachineType_Idle_StateNumber,1005,Variable", identifiers);
        Assert.Contains("PumpStateMachineType_IdleToRunning_TransitionNumber,1011,Variable", identifiers);
    }

    /// <summary>A QName of the design ("ns1:DeviceType") as the namespace URI and the name it stands for.</summary>
    private static (string? Uri, string Name) Resolve(XElement context, string qname)
    {
        var colon = qname.IndexOf(':');
        return colon < 0
            ? (context.GetDefaultNamespace().NamespaceName, qname)
            : (context.GetNamespaceOfPrefix(qname[..colon])?.NamespaceName, qname[(colon + 1)..]);
    }

    /// <summary>
    /// A model built on DI (the Plant fixture: PumpType derives from DI's
    /// DeviceType). The compiler finds DI's nodes by symbolic name in DI's
    /// namespace, given DI's design or NodeSet with -d2; a NodeId such as
    /// "ns=2;i=1002" it cannot read, and the design does not compile.
    /// </summary>
    [Fact]
    public void Nodes_of_a_model_it_depends_on_are_named_by_their_symbolic_names()
    {
        var root = ModelDesignWriter.FromFile(Fixtures.Path("instances", "Plant.NodeSet2.xml")).Design.Root!;

        var pump = root.Elements(Opc + "ObjectType").Single(t => (string?)t.Attribute("SymbolicName") == "PumpType");
        Assert.Equal((Fixtures.DiUri, "DeviceType"), Resolve(pump, (string)pump.Attribute("BaseType")!));
        Assert.DoesNotContain(root.DescendantsAndSelf().Attributes(), a => a.Value.StartsWith("ns=", StringComparison.Ordinal));
        Assert.DoesNotContain(root.Descendants(Opc + "TargetId"), t => t.Value.StartsWith("ns=", StringComparison.Ordinal));
    }

    [Fact]
    public void A_reference_to_a_node_of_another_model_is_kept()
    {
        // Pump1 is ConnectsTo (DI) the pump of another model; before, the reference was dropped silently.
        var nodeSet = XDocument.Load(Fixtures.Path("instances", "Plant.NodeSet2.xml"));
        XNamespace ua = "http://opcfoundation.org/UA/2011/03/UANodeSet.xsd";
        // A child is named by its parent's symbolic id, a placeholder as the compiler names it.
        var references = nodeSet.Root!.Elements(ua + "UAObject").Single(o => (string?)o.Attribute("BrowseName") == "1:Pump1").Element(ua + "References")!;
        foreach (var target in new[] { "ns=2;i=5001", "ns=2;i=6001", "ns=2;i=6571" })
            references.Add(new XElement(ua + "Reference", new XAttribute("ReferenceType", "ns=2;i=6030"), target));

        var root = ModelDesignWriter.From(nodeSet).Design.Root!;

        var pump = root.Elements(Opc + "Object").Single(o => (string?)o.Attribute("SymbolicName") == "Pump1");
        var targets = pump.Element(Opc + "References")!.Elements(Opc + "Reference")
            .Where(r => Resolve(r, r.Element(Opc + "ReferenceType")!.Value) == (Fixtures.DiUri, "ConnectsTo"))
            .Select(r => Resolve(r, r.Element(Opc + "TargetId")!.Value)).ToList();
        Assert.Equal([(Fixtures.DiUri, "DeviceSet"), (Fixtures.DiUri, "DeviceType_SerialNumber"), (Fixtures.DiUri, "DeviceType_CPIdentifier_Placeholder")], targets);
    }

    [Fact]
    public void A_node_of_a_model_no_NodeSet_is_at_hand_for_is_refused_by_name()
    {
        var nodeSet = XDocument.Parse("""
            <UANodeSet xmlns="http://opcfoundation.org/UA/2011/03/UANodeSet.xsd">
              <NamespaceUris><Uri>http://example.org/Own/</Uri><Uri>urn:example:nowhere</Uri></NamespaceUris>
              <Models><Model ModelUri="http://example.org/Own/" Version="1.0.0" PublicationDate="2026-01-01T00:00:00Z" /></Models>
              <UAObjectType NodeId="ns=1;i=1000" BrowseName="1:MachineType">
                <DisplayName>MachineType</DisplayName>
                <References><Reference ReferenceType="i=45" IsForward="false">ns=2;i=77</Reference></References>
              </UAObjectType>
            </UANodeSet>
            """);

        var ex = Assert.Throws<InvalidDataException>(() => ModelDesignWriter.From(nodeSet));
        Assert.Contains("urn:example:nowhere", ex.Message);
        Assert.Contains("i=77", ex.Message);
        Assert.Contains("MachineType", ex.Message);
    }

    [Fact]
    public async Task Names_a_design_that_does_not_exist()
    {
        var ex = await Assert.ThrowsAsync<ModelCompilerException>(
            () => ModelCompilerTool.CompileAsync("no-such-design.xml", Path.GetTempPath()));
        Assert.Contains("no-such-design.xml", ex.Message);
    }
}
