// The null round trip of the measurement (docs/roundtrip.md): a NodeSet
// written again by the writer of the inverse, without AML in between. Every
// node of the model goes through the same Node, Reference, NodeId, namespace
// table, alias and document code as in the export; only what the export
// reads from AML is taken from the NodeSet instead. Whatever the comparison
// counts as lost here is lost by the writer or the comparison themselves.
//
// CopyNodes, which writes the nodes of a NodeSet again, also writes the nodes
// an addition to Annex A carries as a fragment of a UANodeSet (the type
// dictionaries, AnnexAInverse.cs, ExtendModel).

using System.Xml.Linq;
using OpcUaAml.Addressing;

namespace OpcUaAml.Export;

public static partial class AnnexAInverse
{
    /// <summary>The nodes of <paramref name="options"/>' namespace in a NodeSet, written again by the inverse's writer.</summary>
    public static XDocument Rewrite(XDocument nodeSet, AnnexAInverseOptions options)
    {
        var caex = new XElement(XName.Get("CAEXFile", "http://www.dke.de/CAEX"));
        return new Writer(caex, options).Rewrite(nodeSet);
    }

    private sealed partial class Writer
    {
        // The elements a node keeps before its References, in the schema's order.
        private static readonly string[] Head = { "DisplayName", "Description", "Category", "Documentation" };

        public XDocument Rewrite(XDocument nodeSet)
        {
            var root = nodeSet.Root ?? throw new ArgumentException("The NodeSet has no root element.", nameof(nodeSet));
            _deriveSymbolicNames = false;
            var (table, aliases) = SourceTable(root);

            // The base model's aliases, as the export names them after their classes.
            _aliasNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (alias, target) in aliases)
                if (UaNodeAddress.TryParse(target, table, out var id) && id!.NamespaceUri == UaUri && !_aliasNames.ContainsValue(alias))
                    _aliasNames.TryAdd(Text(id), alias);

            CopyNodes(root, id => id.NamespaceUri == _ns, keepReference: null);

            if (_order.Count == 0)
                throw new ArgumentException($"The NodeSet holds no nodes of '{_ns}'.");
            return Document();
        }

        /// <summary>The namespace table of a NodeSet (the base model's first) and its aliases.</summary>
        private static (List<string> Table, Dictionary<string, string> Aliases) SourceTable(XElement root)
        {
            var table = new List<string> { UaUri };
            table.AddRange(root.Element(Ua + "NamespaceUris")?.Elements(Ua + "Uri").Select(u => u.Value.Trim()) ?? Enumerable.Empty<string>());
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var alias in root.Element(Ua + "Aliases")?.Elements(Ua + "Alias") ?? Enumerable.Empty<XElement>())
                aliases.TryAdd((string?)alias.Attribute("Alias") ?? "", alias.Value.Trim());
            return (table, aliases);
        }

        /// <summary>
        /// The nodes of a NodeSet (or a fragment of one) that <paramref name="take"/>
        /// accepts, written again by this writer: NodeIds, BrowseNames and the
        /// NodeIds in values follow its namespace table, aliases are resolved,
        /// everything else is kept as it stands. A reference whose target
        /// <paramref name="keepReference"/> refuses, given the NodeIds taken, is left out.
        /// </summary>
        private void CopyNodes(XElement root, Func<UaNodeAddress, bool> take, Func<UaNodeAddress, IReadOnlySet<string>, bool>? keepReference)
        {
            var (table, aliases) = SourceTable(root);
            UaNodeAddress Id(string raw) => UaNodeAddress.Parse(aliases.TryGetValue(raw.Trim(), out var target) ? target : raw.Trim(), table);
            string Reindexed(string raw) => Text(Id(raw));
            string Qualified(string raw)
            {
                var colon = raw.IndexOf(':');
                if (colon <= 0 || !int.TryParse(raw[..colon], out var index) || index >= table.Count) return raw;
                var i = IndexOf(table[index]);
                return i == 0 ? raw[(colon + 1)..] : $"{i}:{raw[(colon + 1)..]}";
            }

            var sources = root.Elements().Where(e => e.Name.Namespace == Ua && e.Name.LocalName.StartsWith("UA", StringComparison.Ordinal))
                .Select(e => (Source: e, Id: Id((string)e.Attribute("NodeId")!)))
                .Where(s => take(s.Id))
                .ToList();
            var taken = sources.Select(s => s.Id.ToString()).ToHashSet(StringComparer.Ordinal);

            foreach (var (source, id) in sources)
            {
                var browse = (string?)source.Attribute("BrowseName") ?? "";
                var colon = browse.IndexOf(':');
                var bi = -1;
                var prefixed = colon > 0 && int.TryParse(browse[..colon], out bi) && bi < table.Count;
                var node = Node(source.Name.LocalName, id, prefixed ? browse[(colon + 1)..] : browse, prefixed ? table[bi] : UaUri);

                foreach (var a in source.Attributes())
                {
                    var name = a.Name.LocalName;
                    if (name is "NodeId" or "BrowseName" || a.IsNamespaceDeclaration) continue;
                    // An empty ParentNodeId (AMLBaseTypes) is no parent.
                    if (name is "ParentNodeId" or "DataType" or "MethodDeclarationId" && string.IsNullOrWhiteSpace(a.Value)) continue;
                    node.SetAttributeValue(a.Name, name is "ParentNodeId" or "DataType" or "MethodDeclarationId" ? Reindexed(a.Value) : a.Value);
                }

                var references = node.Element(Ua + "References")!;
                node.Element(Ua + "DisplayName")!.Remove();
                foreach (var e in source.Elements().Where(e => Head.Contains(e.Name.LocalName)))
                    references.AddBeforeSelf(new XElement(e));
                foreach (var r in source.Element(Ua + "References")?.Elements(Ua + "Reference") ?? Enumerable.Empty<XElement>())
                {
                    var target = Id(r.Value);
                    if (keepReference != null && !keepReference(target, taken)) continue;
                    Reference(node, Id((string)r.Attribute("ReferenceType")!), target,
                        !string.Equals((string?)r.Attribute("IsForward"), "false", StringComparison.OrdinalIgnoreCase));
                }
                var tail = references;
                foreach (var e in source.Elements().Where(e => !Head.Contains(e.Name.LocalName) && e.Name.LocalName != "References"))
                {
                    var copy = new XElement(e);
                    switch (copy.Name.LocalName)
                    {
                        case "Value":
                            Reindex(copy, table);
                            break;
                        case "Definition":
                            if ((string?)copy.Attribute("Name") is { } definitionName) copy.SetAttributeValue("Name", Qualified(definitionName));
                            foreach (var field in copy.Elements(Ua + "Field"))
                                if ((string?)field.Attribute("DataType") is { } fieldType) field.SetAttributeValue("DataType", Reindexed(fieldType));
                            break;
                        case "RolePermissions":
                            foreach (var permission in copy.Elements()) permission.Value = Reindexed(permission.Value);
                            break;
                    }
                    tail.AddAfterSelf(copy);
                    tail = copy;
                }
            }
        }

        /// <summary>
        /// A Value element of a NodeSet with the namespace table <paramref name="table"/>:
        /// its NodeIds and the namespaces of its QualifiedNames follow this writer's table.
        /// </summary>
        private void Reindex(XElement value, List<string> table)
        {
            foreach (var identifier in value.Descendants().Where(d => d.Name.LocalName == "Identifier" && !d.HasElements))
                if (UaNodeAddress.TryParse(identifier.Value, table, out var inValue)) identifier.Value = Text(inValue!);
            foreach (var ns in value.Descendants().Where(d => d.Name.LocalName == "NamespaceIndex" && d.Parent?.Name.LocalName == "QualifiedName"))
                if (int.TryParse(ns.Value.Trim(), out var index) && index < table.Count) ns.Value = IndexOf(table[index]).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
