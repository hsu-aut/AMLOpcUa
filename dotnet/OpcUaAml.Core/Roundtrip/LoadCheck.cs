// Whether a NodeSet the inverse wrote can be used (docs/roundtrip.md,
// "Measurement checks"): it is valid against UANodeSet.xsd, the OPC UA .NET
// stack imports it into a system context after the models it requires, and
// every NodeId it refers to (reference targets, type definitions, supertypes,
// DataTypes, ModellingRules) is a node of the file, of a required model or of
// the UA base model.

using System.Xml.Linq;
using System.Xml.Schema;
using Opc.Ua;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Roundtrip;

public sealed record LoadCheckResult(
    string? Schema,
    int SchemaErrors,
    string? FirstSchemaError,
    bool Imported,
    string? ImportError,
    int Nodes,
    int Unresolved,
    IReadOnlyList<string> UnresolvedExamples)
{
    public bool SchemaValid => SchemaErrors == 0;

    /// <summary>Valid (where a schema was given), imported, and nothing it refers to is missing.</summary>
    public bool Loadable => SchemaValid && Imported && Unresolved == 0;

    /// <summary>What kept it from loading: schema, import, unresolved; "loadable" otherwise.</summary>
    public string Kind => !SchemaValid ? "schema" : !Imported ? "import" : Unresolved > 0 ? "unresolved" : "loadable";
}

public static class LoadCheck
{
    private const string UaUri = "http://opcfoundation.org/UA/";

    /// <summary>The schema that ships with the tool (UA-Nodeset 4b79bcf, 1.05.04); another one can be given.</summary>
    public static string DefaultSchema => Path.Combine(AppContext.BaseDirectory, "schema", "UANodeSet.xsd");

    public static LoadCheckResult Check(XDocument nodeSet, IReadOnlyList<string> requiredFiles, NodeSetCatalog catalog, string? schemaPath = null)
    {
        schemaPath ??= File.Exists(DefaultSchema) ? DefaultSchema : null;
        var schemaErrors = new List<string>();
        if (schemaPath != null)
        {
            var schemas = new XmlSchemaSet();
            schemas.Add(Export.NodeSetExporter.UaNodeSetNamespace, schemaPath);
            // Validate a copy: validation annotates the tree it is given.
            new XDocument(nodeSet).Validate(schemas, (_, e) => schemaErrors.Add(e.Message));
        }

        var context = new SystemContext(DefaultTelemetry.Create(_ => { }))
        {
            NamespaceUris = new NamespaceTable(),
            ServerUris = new StringTable(),
        };
        var known = new HashSet<NodeId>();
        var own = new NodeStateCollection();
        try
        {
            if (catalog.Find(UaUri) is { } ua) known.UnionWith(BaseNodes(ua.FilePath));
            foreach (var file in requiredFiles)
            {
                var nodes = new NodeStateCollection();
                using var stream = File.OpenRead(file);
                Opc.Ua.Export.UANodeSet.Read(stream).Import(context, nodes);
                foreach (var n in nodes) known.Add(n.NodeId);
            }
            using (var stream = new MemoryStream())
            {
                nodeSet.Save(stream);
                stream.Position = 0;
                Opc.Ua.Export.UANodeSet.Read(stream).Import(context, own);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new LoadCheckResult(schemaPath, schemaErrors.Count, schemaErrors.FirstOrDefault(), false, $"{ex.GetType().Name}: {ex.Message}", 0, 0, Array.Empty<string>());
        }
        foreach (var n in own) known.Add(n.NodeId);

        var unresolved = new List<string>();
        void Need(NodeState node, NodeId? target, string what)
        {
            if (NodeId.IsNull(target) || known.Contains(target!)) return;
            unresolved.Add($"{Text(context, node.NodeId)} {what} {Text(context, target!)}");
        }
        foreach (var node in own)
        {
            var references = new List<IReference>();
            node.GetReferences(context, references);
            foreach (var r in references)
                if (!r.TargetId.IsAbsolute) Need(node, ExpandedNodeId.ToNodeId(r.TargetId, context.NamespaceUris), "references");
            switch (node)
            {
                case BaseInstanceState instance:
                    Need(node, instance.TypeDefinitionId, "has the type definition");
                    Need(node, instance.ModellingRuleId, "has the ModellingRule");
                    if (instance is BaseVariableState variable) Need(node, variable.DataType, "has the DataType");
                    break;
                case BaseTypeState type:
                    Need(node, type.SuperTypeId, "has the supertype");
                    if (type is BaseVariableTypeState variableType) Need(node, variableType.DataType, "has the DataType");
                    break;
            }
        }
        return new LoadCheckResult(schemaPath, schemaErrors.Count, schemaErrors.FirstOrDefault(), true, null, own.Count, unresolved.Count, unresolved.Take(20).ToList());
    }

    private static readonly Dictionary<string, HashSet<NodeId>> Bases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The NodeIds of the UA base model, read once per file.</summary>
    private static HashSet<NodeId> BaseNodes(string path)
    {
        lock (Bases)
        {
            if (Bases.TryGetValue(path, out var known)) return known;
            known = new HashSet<NodeId>();
            foreach (var id in SafeXml.Load(path).Root!.Elements().Select(e => (string?)e.Attribute("NodeId")).OfType<string>())
                known.Add(NodeId.Parse(id));
            return Bases[path] = known;
        }
    }

    private static string Text(ISystemContext context, NodeId id) =>
        id.NamespaceIndex == 0 ? id.ToString() : $"nsu={context.NamespaceUris.GetString(id.NamespaceIndex)};{new NodeId(id.Identifier, 0)}";
}
