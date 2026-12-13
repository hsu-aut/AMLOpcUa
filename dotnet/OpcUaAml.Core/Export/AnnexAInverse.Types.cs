// The inverse of Annex A: ReferenceTypes, DataTypes, and ObjectTypes and
// VariableTypes with the declarations they hold.

using System.Globalization;
using System.Xml.Linq;
using OpcUaAml.Addressing;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Export;

public static partial class AnnexAInverse
{
    private sealed partial class Writer
    {
        // ── ReferenceTypes ──────────────────────────────────────────────────

        private void ReferenceType(XElement rt)
        {
            var id = Assign(rt);
            var node = Node("UAReferenceType", id, Name(rt), BrowseNamespace(rt));
            Extend(node, rt);
            if (Value(rt, "IsAbstract") == "true" || Value(rt.Elements(_caex + "InterfaceClass").FirstOrDefault(), "IsAbstract") == "true")
                node.Add(new XAttribute("IsAbstract", "true"));
            var connectsTo = Value(rt, "RefClassConnectsToPath");
            var ownPath = $"[{_libraryOf[rt]}]/[{Name(rt)}]";
            if (connectsTo == ownPath) node.Add(new XAttribute("Symmetric", "true"));
            if (Resolve((string?)rt.Attribute("RefBaseClassPath")) is { } super && NodeIdOf(super) is { } superId)
                Reference(node, UaId(45), superId, forward: false);
            if (Value(rt, "InverseName") is { Length: > 0 } inverse) node.Add(new XElement(Ua + "InverseName", inverse));
        }

        // ── DataTypes ───────────────────────────────────────────────────────

        private void DataType(XElement dt)
        {
            var id = Assign(dt);
            var node = Node("UADataType", id, Name(dt), BrowseNamespace(dt));
            if (Value(dt, "IsAbstract") == "true") node.Add(new XAttribute("IsAbstract", "true"));
            var super = Resolve((string?)dt.Attribute("RefAttributeType"));
            var superId = super == null ? null : NodeIdOf(super);
            if (superId != null) Reference(node, UaId(45), superId, forward: false);
            Describe(node, dt);
            Extend(node, dt);

            var definition = new XElement(Ua + "Definition", new XAttribute("Name", (string)node.Attribute("BrowseName")!));
            var enumFields = Attr(dt, "EnumFieldDefinition");
            var optionFields = Attr(dt, "OptionSetFieldDefinition");
            if (enumFields != null || optionFields != null)
            {
                if (optionFields != null) definition.Add(new XAttribute("IsOptionSet", "true"));
                foreach (var f in (enumFields ?? optionFields)!.Elements(_caex + "Attribute"))
                {
                    var field = new XElement(Ua + "Field", new XAttribute("Name", Name(f)), new XAttribute("Value", Value(f, "Value") ?? "0"));
                    if (LocalizedTexts(f, "Description") is { } fd && fd.Any(t => t.Text.Length > 0)) field.Add(LocalizedElements(Ua + "Description", fd));
                    definition.Add(field);
                }
            }
            else
            {
                if (HasUnionBase(dt)) definition.Add(new XAttribute("IsUnion", "true"));
                foreach (var f in dt.Elements(_caex + "Attribute").Where(a => Attr(a, "StructureFieldDefinition") != null))
                {
                    var def = Attr(f, "StructureFieldDefinition")!;
                    var fieldType = DataTypeOf(f).Type ?? MetaModelFieldType(f);
                    var field = new XElement(Ua + "Field", new XAttribute("Name", Name(f)));
                    if (fieldType != null) field.Add(new XAttribute("DataType", Text(fieldType)));
                    if (Value(def, "ValueRank") is { } vr && vr != "-1") field.Add(new XAttribute("ValueRank", vr));
                    if (Dimensions(Attr(def, "ArrayDimensions")) is { Length: > 0 } ad) field.Add(new XAttribute("ArrayDimensions", ad));
                    if (Value(def, "IsOptional") == "true") field.Add(new XAttribute("IsOptional", "true"));
                    if (AllowSubTypes(def)) field.Add(new XAttribute("AllowSubTypes", "true"));
                    var fd = LocalizedTexts(def, "Description") is { Count: > 0 } onDefinition ? onDefinition : LocalizedTexts(f, "Description");
                    if (fd.Any(t => t.Text.Length > 0)) field.Add(LocalizedElements(Ua + "Description", fd));
                    definition.Add(field);
                }
            }
            ExtendFields(definition, dt);
            node.Add(definition);

            // The properties that name enumeration values and option bits.
            foreach (var name in new[] { "EnumStrings", "EnumValues", "OptionSetValues" })
            {
                if (Attr(dt, name) is not { } list) continue;
                var items = list.Elements(_caex + "Attribute").Where(a => Name(a) != "NodeId").ToList();
                var propId = NodeIdAttribute(list) ?? Assign(list);
                var prop = Node("UAVariable", propId, name, UaUri);
                var isValues = name == "EnumValues";
                prop.Add(new XAttribute("ParentNodeId", Text(id)),
                    new XAttribute("DataType", isValues ? "i=7594" : "i=21"),
                    new XAttribute("ValueRank", "1"),
                    new XAttribute("ArrayDimensions", items.Count.ToString(CultureInfo.InvariantCulture)));
                Reference(prop, UaId(40), UaId(68));
                Reference(prop, UaId(46), id, forward: false);
                Reference(node, UaId(46), propId);
                // Each text with its locale, as Annex A keeps it.
                XElement EnumValue(XElement i)
                {
                    var display = LocalizedTexts(i, "DisplayName").FirstOrDefault();
                    var description = LocalizedTexts(i, "Description").FirstOrDefault();
                    return new XElement(Types + "ExtensionObject",
                        new XElement(Types + "TypeId", new XElement(Types + "Identifier", "i=7616")),
                        new XElement(Types + "Body", new XElement(Types + "EnumValueType",
                            new XElement(Types + "Value", Value(i, "Value") ?? "0"),
                            LocalizedValue(Types + "DisplayName", display.Text != null ? display : ((string?)null, Name(i))),
                            string.IsNullOrEmpty(description.Text) ? new XElement(Types + "Description") : LocalizedValue(Types + "Description", description))));
                }
                XElement? EnumString(XElement i)
                {
                    var text = LocalizedTextsOf(i).FirstOrDefault();
                    return LocalizedValue(Types + "LocalizedText", text.Text != null ? text : ((string?)null, ""));
                }
                prop.Add(new XElement(Ua + "Value", isValues
                    ? new XElement(Types + "ListOfExtensionObject", items.Select(EnumValue))
                    : new XElement(Types + "ListOfLocalizedText", items.Select(EnumString))));
            }

            // Structures need their encodings to be encodable; Annex A keeps
            // none, so they get new NodeIds. An abstract structure is never
            // encoded and gets none (OPC 10000-3: it is no source of HasEncoding).
            // The addition "encodings" carries a DataType's own (E4): those are
            // taken, of any DataType, and only what they lack is invented.
            Encodings(node, id, CarriedEncodings(dt), invent: IsStructure(dt) && !IsAbstract(dt));
        }

        private bool IsStructure(XElement dt)
        {
            var seen = new HashSet<XElement>();
            for (var t = dt; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType")))
                if (NodeIdOf(t) is { NamespaceUri: UaUri, Identifier: "22" or "12756" }) return true;
            return false;
        }

        private bool IsAbstract(XElement dt) =>
            string.Equals((string?)dt.Attribute("IsAbstract"), "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Value(dt, "IsAbstract"), "true", StringComparison.OrdinalIgnoreCase);

        private void Encodings(XElement dataType, UaNodeAddress id, List<(UaNodeAddress Id, string Name)> carried, bool invent)
        {
            // The carried encodings, written with the other carried nodes at the
            // end (ExtendModel); the DataType points to each, as to invented ones.
            foreach (var (encodingId, name) in carried)
            {
                Reference(dataType, UaId(38), encodingId);
                if (name == "Default XML") _xmlEncoding.TryAdd(id.ToString(), encodingId);
            }
            if (!invent) return;
            // Binary and XML are the encodings OPC 10000-3 names for a
            // structure; JSON is younger and a model that had none should not
            // be given one here.
            foreach (var name in new[] { "Default Binary", "Default XML" })
            {
                if (carried.Any(c => c.Name == name)) continue;
                if (_next == 0) _next = FirstFree();
                var encodingId = new UaNodeAddress(_ns, UaIdType.Numeric, (_next++).ToString(CultureInfo.InvariantCulture));
                var encoding = Node("UAObject", encodingId, name, UaUri);
                encoding.Add(new XAttribute("SymbolicName", name.Replace(" ", "")));
                Reference(encoding, UaId(38), id, forward: false);
                Reference(encoding, UaId(40), UaId(76));
                Reference(dataType, UaId(38), encodingId);
                if (name == "Default XML") _xmlEncoding[id.ToString()] = encodingId;
            }
        }

        // ── ObjectTypes, VariableTypes and what they hold ───────────────────

        private void Type(XElement type)
        {
            var id = Assign(type);
            var isVariable = ChainHas(type, "BaseVariableType");
            var node = Node(isVariable ? "UAVariableType" : "UAObjectType", id, Name(type), BrowseNamespace(type));
            if (Value(type, "IsAbstract") == "true") node.Add(new XAttribute("IsAbstract", "true"));
            if (Resolve((string?)type.Attribute("RefBaseClassPath")) is { } super && NodeIdOf(super) is { } superId)
                Reference(node, UaId(45), superId, forward: false);
            Describe(node, type);
            Extend(node, type);
            ListedReferences(type, id);
            Interfaces(id, type);
            if (isVariable) VariableAttributes(node, type);
            foreach (var child in type.Elements(_caex + "InternalElement")) Declaration(child, node, id, null);
        }

        /// <summary>
        /// An element of an instance hierarchy: exported when it is a node of the
        /// namespace; otherwise (Objects, Server …) searched for nodes of the namespace.
        /// An element made in AML has no NodeId and gets one. It belongs to the
        /// model at the top of the model's own hierarchy (<paramref name="own"/>),
        /// whatever its type, and in any hierarchy when its type is one of the
        /// model's: "New instance…" puts it where the user chose (OpcUaInstances,
        /// Plant …). One that belongs to no model exported here is named in the
        /// notes rather than left out silently; what lies below it is not
        /// named again (<paramref name="noted"/>).
        /// </summary>
        private void Instance(XElement e, XElement? parentNode, UaNodeAddress? parentId, XElement? parentType,
            string hierarchy, string path, bool own = false, bool noted = false)
        {
            if (IsCopy(e, parentType)) return;
            var id = NodeIdOf(e);
            var type = Resolve((string?)e.Attribute("RefBaseSystemUnitPath"));
            var library = type == null ? null : _libraryOf.GetValueOrDefault(type);
            if (id?.NamespaceUri == _ns || (id == null && (own || library == "SUC_" + _ns)))
            {
                if (parentId != null) Declaration(e, parentNode, parentId, parentType);
                else Root(e);
                return;
            }
            if (id == null && !noted && library != null && library.StartsWith("SUC_", StringComparison.Ordinal) && library != "SUC_OpcAmlMetaModel")
            {
                _notes.Add($"'{path}' in '{hierarchy}' is not written: its type {Name(type!)} is of {library[4..]}, not of {_ns}. "
                           + $"At the top of '{OpcUaAml.Import.InstanceTransfer.HierarchyName(_ns)}' an element is written whatever its type.");
                noted = true;
            }
            foreach (var child in e.Elements(_caex + "InternalElement")) Instance(child, null, id, type, hierarchy, path + "/" + Name(child), noted: noted);
        }

        /// <summary>
        /// An instance with no node of the file above it: the Apply puts the
        /// instances of a model into a hierarchy of their own or below an element
        /// of the user's, without the Objects folder they hung below. Written
        /// below Objects again.
        ///
        /// A copy the Apply placed below an element has IDs of its own but the
        /// NodeId attributes of the instance it was copied from. When that
        /// instance is in the document too, or an earlier copy took its NodeIds,
        /// the copy is another instance and gets NodeIds of its own.
        /// </summary>
        private void Root(XElement e)
        {
            Dictionary<string, UaNodeAddress>? renewed = null;
            if (NodeIdInId(e) == null && NodeIdOf(e) is { } id
                && (_nodes.ContainsKey(id.ToString()) || CarriedByInstances().Contains(id.ToString())))
                renewed = new Dictionary<string, UaNodeAddress>(StringComparer.Ordinal);
            Declaration(e, null, UaId(85), null, renewed, heldBy: UaId(35));
        }

        private void Declaration(XElement e, XElement? parent, UaNodeAddress parentId, XElement? parentType,
            Dictionary<string, UaNodeAddress>? renewed = null, UaNodeAddress? heldBy = null)
        {
            if (IsCopy(e, parentType)) return;
            var id = Assign(e, renewed);
            var typePath = (string?)e.Attribute("RefBaseSystemUnitPath");
            var isMethod = IsMethodClass(typePath);
            var type = isMethod ? null : Resolve(typePath);
            var nodeClass = isMethod ? "UAMethod" : type != null && ChainHas(type, "BaseVariableType") ? "UAVariable" : "UAObject";
            // Below Objects an instance is organized, whatever held it before, and follows no ModellingRule.
            var (reference, rule) = heldBy != null ? (heldBy, (string?)null) : HeldBy(e);

            // A node of another model that one of this model holds (Powertrain: DI's
            // <ImageIdentifier> below DeviceTypeImage): that model has it; this one
            // references it. Nodes of this model below it are still searched for.
            if (id.NamespaceUri != _ns)
            {
                if (parent != null) Reference(parent, reference, id);
                // Searched only: nothing below it is named in the notes, as before for a declaration.
                foreach (var child in e.Elements(_caex + "InternalElement")) Instance(child, null, id, type, "", Name(child), noted: true);
                return;
            }

            // ParentNodeId names the node that holds this one: one of the file, or a node of the base
            // model (Objects, Server) an instance hangs below. A folder organizes, it holds nothing;
            // a declaration a folder of its type organizes (with a ModellingRule) is held by it.
            var organizes = reference.NamespaceUri == UaUri && reference.Identifier == "35";
            var names = (parent != null || parentId.NamespaceUri == UaUri) && (!organizes || rule != null);
            Held(id, parentId, reference, names);

            // A node held by two parents: Opc2Aml writes it below each, the NodeSet once,
            // with a reference from each parent. Which one is its ParentNodeId is decided
            // when all are known (ParentNodeIds).
            if (_nodes.TryGetValue(id.ToString(), out var written))
            {
                if (parent != null) Reference(parent, reference, id);
                Reference(written, reference, parentId, forward: false);
                return;
            }
            var node = Node(nodeClass, id, Name(e), BrowseNamespace(e));
            if (names) node.Add(new XAttribute("ParentNodeId", Text(parentId)));
            if (isMethod && MethodDeclaration(Name(e), parentType) is { } declaration && declaration.ToString() != id.ToString())
                node.Add(new XAttribute("MethodDeclarationId", Text(declaration)));
            ListedReferences(e, id, renewed);
            Interfaces(id, e);
            if (parent != null) Reference(parent, reference, id);
            Reference(node, reference, parentId, forward: false);
            if (type != null && NodeIdOf(type) is { } typeId) Reference(node, UaId(40), typeId);
            if (rule != null && ModellingRules.TryGetValue(rule, out var ruleId)) Reference(node, UaId(37), UaId(ruleId));
            Describe(node, e);
            Extend(node, e);
            if (nodeClass == "UAVariable") VariableAttributes(node, e);

            foreach (var child in e.Elements(_caex + "InternalElement")) Declaration(child, node, id, type, renewed);
        }

        // The holders of each node, in the order they were met, and the nodes each holds.
        private readonly Dictionary<string, List<(UaNodeAddress Parent, UaNodeAddress Reference, bool Names)>> _holders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _held = new(StringComparer.Ordinal);

        private void Held(UaNodeAddress id, UaNodeAddress parentId, UaNodeAddress reference, bool names)
        {
            var key = id.ToString();
            if (!_holders.TryGetValue(key, out var holders)) _holders[key] = holders = new();
            if (holders.Any(h => h.Parent.ToString() == parentId.ToString())) return;
            holders.Add((parentId, reference, names));
            if (!_held.TryGetValue(parentId.ToString(), out var children)) _held[parentId.ToString()] = children = new();
            children.Add(key);
        }

        /// <summary>
        /// The ParentNodeId of a node held by two or more parents (Mining.General
        /// i=5012: by its type through HasComponent and by MachineryBuildingBlocks
        /// through HasAddIn). Opc2Aml writes the node below each holder, so the AML
        /// does not say which one the original named; the first one met is not it
        /// where a type lists its building blocks before the declaration. Chosen as
        /// most originals do: a holder through a hierarchical reference before one
        /// that organizes; through HasComponent, HasProperty … before one through
        /// HasAddIn, which adds a shortcut; then a holder no other holder of the node
        /// holds, at any depth (the type before its building blocks); then the first
        /// one met. In the 146 NodeSets of the OPC Foundation the round trip measures,
        /// 212 such ParentNodeIds differed from the original with the first one met,
        /// 28 with this rule (LADS, for one, names the building blocks). A ParentNodeId
        /// into the building blocks made the ModelCompiler add the child twice ("Key
        /// already exists").
        /// </summary>
        private void ParentNodeIds()
        {
            foreach (var (key, holders) in _holders)
            {
                if (holders.Count < 2 || !_nodes.TryGetValue(key, out var node)) continue;
                var chosen = holders
                    .Select((h, i) => (h, i))
                    .OrderBy(x => IsUa(x.h.Reference, "35"))
                    .ThenBy(x => IsUa(x.h.Reference, "17604"))
                    .ThenBy(x => holders.Any(o => o.Parent.ToString() != x.h.Parent.ToString() && Holds(o.Parent.ToString(), x.h.Parent.ToString())))
                    .ThenBy(x => x.i)
                    .First();
                if (chosen.i == 0) continue;
                if (chosen.h.Names) node.SetAttributeValue("ParentNodeId", Text(chosen.h.Parent));
            }
        }

        private static bool IsUa(UaNodeAddress id, string identifier) => id.NamespaceUri == UaUri && id.Identifier == identifier;

        /// <summary>Whether <paramref name="ancestor"/> holds <paramref name="node"/>, at any depth.</summary>
        private bool Holds(string ancestor, string node)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var open = new Stack<string>();
            open.Push(ancestor);
            while (open.Count > 0)
                foreach (var child in _held.GetValueOrDefault(open.Pop()) ?? new List<string>())
                {
                    if (child == node) return true;
                    if (seen.Add(child)) open.Push(child);
                }
            return false;
        }

        /// <summary>OPC UA Interfaces become role classes in Annex A: HasInterface from SupportedRoleClass and RoleRequirements.</summary>
        private void Interfaces(UaNodeAddress id, XElement e)
        {
            var paths = e.Elements(_caex + "SupportedRoleClass").Select(r => (string?)r.Attribute("RefRoleClassPath"))
                .Concat(e.Elements(_caex + "RoleRequirements").Select(r => (string?)r.Attribute("RefBaseRoleClassPath")));
            foreach (var path in paths)
            {
                if (path == null || path.StartsWith("RCL_OpcAmlMetaModel", StringComparison.Ordinal)) continue;
                if (Resolve(path) is { } role && NodeIdOf(role) is { } interfaceId) _listed.Add((id, UaId(17603), interfaceId, null, true, null));
            }
        }

        /// <summary>The method a method of an instance or declaration instantiates: the one of the same name in the holder's type.</summary>
        private UaNodeAddress? MethodDeclaration(string name, XElement? holderType)
        {
            var seen = new HashSet<XElement>();
            for (var t = holderType; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefBaseClassPath")))
            {
                var method = t.Elements(_caex + "InternalElement")
                    .FirstOrDefault(m => Name(m) == name && IsMethodClass((string?)m.Attribute("RefBaseSystemUnitPath")));
                if (method != null && NodeIdOf(method) is { } id) return id;
            }
            return null;
        }

        /// <summary>
        /// The reference that holds an element, from the interface on its end
        /// ([ICL]/[HasComponent]/[ComponentOf] → HasComponent), and its ModellingRule.
        /// </summary>
        private (UaNodeAddress Type, string? Rule) HeldBy(XElement e)
        {
            foreach (var ei in e.Elements(_caex + "ExternalInterface"))
            {
                var path = (string?)ei.Attribute("RefBaseClassPath");
                if (path == null) continue;
                var segments = path.Trim('[', ']').Split("]/[", StringSplitOptions.None);
                if (segments.Length < 3 || !segments[0].StartsWith("ICL_", StringComparison.Ordinal)) continue;
                var forward = Resolve($"[{segments[0]}]/[{string.Join("]/[", segments[1..^1])}]");
                if (forward == null || NodeIdOf(forward) is not { } refId) continue;
                return (refId, Value(ei, "ModellingRule"));
            }
            return (UaId(47), null);
        }

        /// <summary>
        /// Non-hierarchical references between declarations, from the InternalLinks
        /// of a type or an instance hierarchy. In an instance hierarchy, a node two
        /// parents hold is written below one of them only, and the other holds it
        /// by an InternalLink (Machinery.Examples: Identification below the machine,
        /// which adds it in, and linked from the component that holds it); with
        /// <paramref name="hierarchical"/> such links are written as references too,
        /// and their source counts among the node's holders (ParentNodeIds).
        /// </summary>
        private void Links(XElement type, bool hierarchical = false)
        {
            foreach (var link in type.Descendants(_caex + "InternalLink"))
            {
                var a = Interface((string?)link.Attribute("RefPartnerSideA"));
                var b = Interface((string?)link.Attribute("RefPartnerSideB"));
                if (a == null || b == null) continue;
                // The forward end names the reference type directly; the other end is its inverse.
                var (source, target) = IsInverseEnd(a.Value.Interface) ? (b.Value, a.Value) : (a.Value, b.Value);
                var refPath = (string?)source.Interface.Attribute("RefBaseClassPath");
                if (Resolve(refPath) is not { } refClass || NodeIdOf(refClass) is not { } refId) continue;
                var isHierarchical = IsHierarchicalClass(refClass);
                if (isHierarchical && !hierarchical) continue;
                if (!_assigned.TryGetValue(source.Owner, out var from) || !_assigned.TryGetValue(target.Owner, out var to)) continue;
                if (!_nodes.TryGetValue(from.ToString(), out var fromNode) || !_nodes.TryGetValue(to.ToString(), out var toNode)) continue;
                Reference(fromNode, refId, to);
                Reference(toNode, refId, from, forward: false);
                if (isHierarchical) Held(to, from, refId, !IsUa(refId, "35"));
            }
        }

        private Dictionary<string, XElement>? _interfaces;

        /// <summary>An ExternalInterface by ID, and its owner; the index is built once (a document may hold tens of thousands of links).</summary>
        private (XElement Interface, XElement Owner)? Interface(string? id)
        {
            if (id == null) return null;
            _interfaces ??= _root.Descendants(_caex + "ExternalInterface")
                .Where(x => x.Attribute("ID") != null)
                .GroupBy(x => (string)x.Attribute("ID")!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return _interfaces.TryGetValue(id, out var ei) && ei.Parent != null ? (ei, ei.Parent) : null;
        }

        private bool IsInverseEnd(XElement ei)
        {
            var path = (string?)ei.Attribute("RefBaseClassPath") ?? "";
            return Resolve(path) is { } c && System.Net.WebUtility.UrlDecode((string?)c.Attribute("ID") ?? "").StartsWith("r;", StringComparison.Ordinal);
        }

        private bool IsHierarchicalClass(XElement refClass)
        {
            var seen = new HashSet<XElement>();
            for (var c = refClass; c != null && seen.Add(c); c = Resolve((string?)c.Attribute("RefBaseClassPath")))
                if (NodeIdOf(c) is { NamespaceUri: UaUri, Identifier: "33" }) return true;
            return false;
        }

        private bool ChainHas(XElement type, string name)
        {
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefBaseClassPath")))
                if (Name(t) == name && _libraryOf.GetValueOrDefault(t) == "SUC_" + UaUri) return true;
            return false;
        }
    }
}
