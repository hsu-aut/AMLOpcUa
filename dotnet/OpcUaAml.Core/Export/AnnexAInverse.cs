// AML to OPC UA for content that came from OPC UA: the inverse of OPC 10000-83
// Annex A. No standard defines this direction; the AML-UA-XSLT rules map any
// AML document into OPC UA and turn every InternalElement into an Object,
// every AttributeType into a VariableType, every InterfaceClass into an
// ObjectType. For the libraries Annex A generated that loses the OPC UA meta
// model (docs/roundtrip.md). This export reads what Annex A wrote and writes
// the nodes back as what they were:
//
//   SUC_<ns> classes          ObjectTypes, VariableTypes (chain to BaseVariableType)
//   their InternalElements    Objects, Variables, Methods (UaMethodNodeClass)
//   ATL_<ns> AttributeTypes   DataTypes with their Definition and EnumStrings,
//                             EnumValues, OptionSetValues (ListOf* are array helpers)
//   ICL_<ns> InterfaceClasses ReferenceTypes with InverseName and Symmetric
//
//   InstanceHierarchy          the namespace's Objects and Variables, found below
//                              the folders Opc2Aml writes (Objects, Server …)
//
// NodeIds come from the elements' IDs and NodeId attributes, so an unchanged
// model comes back with its NodeIds. Elements added in AML without a NodeId
// get the next free numeric one. Below an Object or Variable, Opc2Aml repeats
// the declarations of its type with their NodeIds; a child whose NodeId is a
// declaration of its parent's type (or a supertype) is such a copy and is
// left out.
//
// This file holds the public entry points, the index of the document, the
// NodeIds and the order of the export; AnnexAInverse.Types.cs the
// ReferenceTypes, DataTypes and types with what they hold, AnnexAInverse.Values.cs
// the values of variables.

using System.Globalization;
using System.Net;
using System.Xml.Linq;
using OpcUaAml.Addressing;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Export;

public sealed class AnnexAInverseOptions
{
    /// <summary>The namespace to export; its ATL_, ICL_ and SUC_ libraries must be in the document.</summary>
    public required string NamespaceUri { get; init; }

    /// <summary>Model version and publication date; from the libraries when not given.</summary>
    public string? Version { get; init; }
    public DateTime? PublicationDate { get; init; }

    /// <summary>
    /// Take the XML encodings of the bundled models' structures (UA base model,
    /// DI) from the bundled NodeSets, so values of those structures can be
    /// written. Off, nothing is read from a NodeSet: for measuring UA and DI
    /// themselves, where the bundled file is the original.
    /// </summary>
    public bool UseBundledEncodings { get; init; } = true;

    /// <summary>
    /// The optional additions to Annex A to read back (OpcUaAml.Import.AnnexAExtensionNames),
    /// where the document carries them; none by default, which reads the
    /// document as plain Annex A. Only the additions the document records as
    /// written (Opc2Aml patch 0031) are read; one it does not record is read as
    /// switched off, with a note (NodeSetExporter.NotesOf).
    /// </summary>
    public MarkdownProcessor.AnnexAExtensions Extensions { get; init; }
}

public static partial class AnnexAInverse
{
    private static readonly XNamespace Ua = NodeSetExporter.UaNodeSetNamespace;
    private static readonly XNamespace Types = NodeSetExporter.UaTypesNamespace;
    private static readonly XNamespace NodeInfo = OpcUaAml.Import.AnnexAExtensionNames.NodeInfoNamespace;
    private const string UaUri = "http://opcfoundation.org/UA/";
    private const string MethodClass = "SUC_OpcAmlMetaModel/UaMethodNodeClass";

    /// <summary>
    /// Whether a class path names the method class. Opc2Aml writes it with
    /// brackets in the classes ("[SUC_OpcAmlMetaModel]/[UaMethodNodeClass]")
    /// and without in the instance hierarchy.
    /// </summary>
    private static bool IsMethodClass(string? path) => path != null && PathKey(path) == MethodClass;

    /// <summary>"[Lib]/[A]/[B]" or "Lib/A/B" → "Lib/A/B".</summary>
    private static string PathKey(string path) =>
        path.StartsWith('[') ? string.Join("/", path.Trim('[', ']').Split("]/[", StringSplitOptions.None)) : path;

    private static readonly Dictionary<string, uint> ModellingRules = new()
    {
        ["Mandatory"] = 78, ["Optional"] = 80, ["ExposesItsArray"] = 83,
        ["OptionalPlaceholder"] = 11508, ["MandatoryPlaceholder"] = 11510,
    };

    private static readonly HashSet<string> BuiltIn = new(StringComparer.Ordinal)
    {
        "Boolean", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Float", "Double",
        "String", "DateTime", "Guid", "ByteString", "LocalizedText", "QualifiedName", "Duration", "UtcTime",
        "NodeId", "ExpandedNodeId",
    };

    /// <summary>
    /// The NodeSet of one namespace. What the document holds but the export
    /// leaves out (an instance made in AML of another model's type) is named in
    /// <see cref="NodeSetExporter.NotesOf"/>.
    /// </summary>
    public static XDocument Export(XDocument caex, AnnexAInverseOptions options)
    {
        var writer = new Writer(caex.Root!, options);
        var nodeSet = writer.Write();
        nodeSet.AddAnnotation(new NodeSetExporter.ExportNotes(writer.Notes));
        return nodeSet;
    }

    /// <summary>
    /// The Default XML encodings of the bundled models' DataTypes (UA base
    /// model, DI), by DataType NodeId. Annex A keeps no encodings; for these
    /// models they are fixed, so values of their structures can be written.
    /// </summary>
    private static readonly Lazy<Dictionary<string, UaNodeAddress>> BundledEncodings = new(() =>
    {
        var result = new Dictionary<string, UaNodeAddress>(StringComparer.Ordinal);
        if (!Directory.Exists(NodeSetCatalog.BundledFolder)) return result;
        foreach (var file in Directory.EnumerateFiles(NodeSetCatalog.BundledFolder, "*.xml"))
        {
            try
            {
                var root = SafeXml.Load(file).Root!;
                var uris = new List<string> { UaUri };
                uris.AddRange(root.Element(Ua + "NamespaceUris")?.Elements(Ua + "Uri").Select(u => u.Value.Trim()) ?? Enumerable.Empty<string>());
                string Global(string raw)
                {
                    var id = raw.Trim();
                    if (!id.StartsWith("ns=", StringComparison.Ordinal)) return $"nsu={UaUri};{id}";
                    var semicolon = id.IndexOf(';');
                    return int.TryParse(id[3..semicolon], out var index) && index < uris.Count ? $"nsu={uris[index]};{id[(semicolon + 1)..]}" : id;
                }
                foreach (var encoding in root.Elements(Ua + "UAObject").Where(o => ((string?)o.Attribute("BrowseName"))?.EndsWith("Default XML", StringComparison.Ordinal) == true))
                {
                    var of = encoding.Element(Ua + "References")?.Elements(Ua + "Reference")
                        .FirstOrDefault(r => (string?)r.Attribute("ReferenceType") is "HasEncoding" or "i=38" && (string?)r.Attribute("IsForward") == "false");
                    if (of != null && UaNodeAddress.TryParse(Global((string)encoding.Attribute("NodeId")!), null, out var encodingId))
                        result.TryAdd(Global(of.Value), encodingId);
                }
            }
            catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
            {
                // A broken file only costs the values of its structures.
            }
        }
        return result;
    });

    /// <summary>
    /// The NodeIds of all nodes an Annex A document carries as elements or
    /// classes, written as the comparison writes them: those of the base model
    /// bare ("i=85"), as the other sets here.
    /// </summary>
    public static IReadOnlySet<string> NodeIdsIn(XElement caexRoot) =>
        caexRoot.DescendantsAndSelf()
            .Where(e => e.Name.LocalName is "InternalElement" or "SystemUnitClass" or "AttributeType" or "InterfaceClass" or "RoleClass")
            .Select(Writer.NodeIdOf).Where(id => id != null).Select(id => Compared(id!))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>A NodeId as NodeSetComparer writes it: the base model's without its namespace.</summary>
    private static string Compared(UaNodeAddress id) => id.NamespaceUri == UaUri ? id.ToString()[(UaUri.Length + 5)..] : id.ToString();

    /// <summary>
    /// The references an Annex A document carries at all, as "node|referenceType"
    /// for every ExternalInterface: a reference type that never appears on
    /// either end of a reference was not carried into AML. NodeIds of the base
    /// model are written without their namespace, as NodeSetComparer writes them.
    /// </summary>
    public static IReadOnlySet<string> CarriedReferences(XElement caexRoot)
    {
        var caex = caexRoot.Name.Namespace;
        var classes = new Dictionary<string, XElement>(StringComparer.Ordinal);
        void Index(XElement c, string path)
        {
            classes[path] = c;
            foreach (var nested in c.Elements(caex + "InterfaceClass")) Index(nested, $"{path}/[{(string?)nested.Attribute("Name")}]");
        }
        foreach (var lib in caexRoot.Elements(caex + "InterfaceClassLib"))
            foreach (var c in lib.Elements(caex + "InterfaceClass"))
                Index(c, $"[{(string?)lib.Attribute("Name")}]/[{(string?)c.Attribute("Name")}]");
        static string Short(string id) => id.StartsWith("nsu=" + UaUri + ";", StringComparison.Ordinal) ? id[(UaUri.Length + 5)..] : id;

        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ei in caexRoot.Descendants(caex + "ExternalInterface"))
        {
            if (ei.Parent == null || Writer.NodeIdOf(ei.Parent) is not { } owner) continue;
            var path = (string?)ei.Attribute("RefBaseClassPath") ?? "";
            if (!classes.TryGetValue(path, out var refClass) || Writer.NodeIdOf(refClass) is not { } type) continue;
            result.Add($"{Short(owner.ToString())}|{Short(type.ToString())}");
        }
        return result;
    }

    /// <summary>
    /// The nodes whose Value an Annex A document carries with content: a value,
    /// or fields, items or a locale below it. Opc2Aml writes an empty Value
    /// attribute for no value and a matrix alike; an empty value it writes as an
    /// empty Value element (patch 0025), which counts as carried.
    /// </summary>
    public static IReadOnlySet<string> NodesWithValues(XElement caexRoot)
    {
        var caex = caexRoot.Name.Namespace;
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in caexRoot.Descendants(caex + "Attribute").Where(a => (string?)a.Attribute("Name") == "Value"))
        {
            if (value.Parent == null || value.Parent.Name.LocalName is "Attribute") continue;
            // Fields, items or a locale count when a value is below them; the bare fields
            // Opc2Aml writes for a structure variable without a value carry none.
            if (!value.Elements(caex + "Value").Any() && !value.Elements(caex + "Attribute").Descendants(caex + "Value").Any()) continue;
            if (Writer.NodeIdOf(value.Parent) is { } id)
                result.Add(id.NamespaceUri == UaUri ? id.ToString()[(UaUri.Length + 5)..] : id.ToString());
        }
        return result;
    }

    /// <summary>
    /// The nodes whose Value attribute holds an empty value only: an empty Value
    /// element (patch 0025) and no text in it or below it. Opc2Aml writes a value
    /// of white space alone so as well, since it reads it as empty.
    /// </summary>
    public static IReadOnlySet<string> NodesWithEmptyValuesOnly(XElement caexRoot)
    {
        var caex = caexRoot.Name.Namespace;
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in caexRoot.Descendants(caex + "Attribute").Where(a => (string?)a.Attribute("Name") == "Value"))
        {
            if (value.Parent == null || value.Parent.Name.LocalName is "Attribute") continue;
            if (!value.Elements(caex + "Value").Any()) continue;
            if (value.Elements(caex + "Value").Any(v => v.Value.Length > 0) || value.Elements(caex + "Attribute").Descendants(caex + "Value").Any(v => v.Value.Length > 0)) continue;
            if (Writer.NodeIdOf(value.Parent) is { } id)
                result.Add(id.NamespaceUri == UaUri ? id.ToString()[(UaUri.Length + 5)..] : id.ToString());
        }
        return result;
    }

    /// <summary>The nodes that have a Value attribute at all; a VariableType without one has no DataType in AML.</summary>
    public static IReadOnlySet<string> NodesWithValueAttributes(XElement caexRoot) => NodesWithAttribute(caexRoot, "Value");

    /// <summary>
    /// The nodes whose element or class has one of the named attributes directly:
    /// "Description", or the field definitions of a DataType. What Annex A does
    /// not write there cannot come back.
    /// </summary>
    public static IReadOnlySet<string> NodesWithAttribute(XElement caexRoot, params string[] names)
    {
        var caex = caexRoot.Name.Namespace;
        var wanted = new HashSet<string>(names, StringComparer.Ordinal);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in caexRoot.Descendants(caex + "Attribute").Where(a => wanted.Contains((string?)a.Attribute("Name") ?? "")))
            if (attribute.Parent is { } owner && owner.Name.LocalName != "Attribute" && Writer.NodeIdOf(owner) is { } id)
                result.Add(id.NamespaceUri == UaUri ? id.ToString()[(UaUri.Length + 5)..] : id.ToString());
        return result;
    }

    /// <summary>The namespaces a document holds Annex A libraries of, besides the UA base model's.</summary>
    public static IReadOnlyList<string> Namespaces(XElement caexRoot) =>
        caexRoot.Elements()
            .Where(e => e.Name.LocalName is "SystemUnitClassLib" or "AttributeTypeLib" or "InterfaceClassLib")
            .Select(e => (string?)e.Attribute("Name") ?? "")
            .Where(n => n.Length > 4 && n[3] == '_' && n[4..] != UaUri && Uri.IsWellFormedUriString(n[4..], UriKind.Absolute))
            .Select(n => n[4..]).Distinct().ToList();

    /// <summary>The one namespace to export when none is named.</summary>
    public static string SingleNamespace(XElement caexRoot)
    {
        var namespaces = Namespaces(caexRoot);
        return namespaces.Count switch
        {
            1 => namespaces[0],
            0 => throw new ArgumentException("The document holds no Annex A libraries besides the UA base model's."),
            _ => throw new ArgumentException($"The document holds several namespaces; name one of: {string.Join(", ", namespaces)}."),
        };
    }

    private sealed partial class Writer
    {
        private readonly XElement _root;
        private readonly XNamespace _caex;
        private readonly AnnexAInverseOptions _options;
        private readonly string _ns;
        private readonly Dictionary<string, XElement> _byPath = new(StringComparer.Ordinal);
        private readonly Dictionary<XElement, string> _libraryOf = new();
        private readonly List<string> _table = new();
        private readonly Dictionary<string, XElement> _nodes = new(StringComparer.Ordinal);
        private readonly List<XElement> _order = new();
        private readonly Dictionary<XElement, UaNodeAddress> _assigned = new();
        private readonly Dictionary<string, UaNodeAddress> _byInterfaceId = new(StringComparer.Ordinal);
        private readonly HashSet<string> _used = new(StringComparer.Ordinal);
        private readonly Dictionary<string, UaNodeAddress> _xmlEncoding = new(StringComparer.Ordinal);
        private readonly List<string> _notes = new();
        /// <summary>The additions to read: those asked for that the document records (<see cref="Recorded"/>).</summary>
        private readonly MarkdownProcessor.AnnexAExtensions _extensions;
        /// <summary>The fragments of the encodings the DataTypes carry (E4), in the order the DataTypes are written.</summary>
        private readonly List<XElement> _carriedEncodings = new();
        private Dictionary<string, string>? _aliasNames;
        private uint _next;

        /// <summary>What the export left out of the document, one sentence each.</summary>
        public IReadOnlyList<string> Notes => _notes;

        public Writer(XElement root, AnnexAInverseOptions options)
        {
            _root = root;
            _caex = root.Name.Namespace;
            _options = options;
            _ns = options.NamespaceUri;
            _table.Add(_ns);
            foreach (var lib in root.Elements().Where(e => e.Name.LocalName.EndsWith("Lib", StringComparison.Ordinal)))
                Index(lib, Name(lib), lib);
            _extensions = Recorded(options.Extensions);
        }

        /// <summary>
        /// The additions asked for that the document records as written for the
        /// namespace (Opc2Aml patch 0031: an element Extensions of OpcUaModelInfo):
        /// on a library of the namespace, or, for a namespace without a library (a
        /// model of instances only), on every instance hierarchy. Without the record
        /// a missing carrier cannot be told from one never written (a plain
        /// conversion, AML another tool wrote), and an addition switched on would
        /// drop what the AML holds. So an addition asked for but not recorded is
        /// read as with the switch off, and a note says so.
        /// </summary>
        private MarkdownProcessor.AnnexAExtensions Recorded(MarkdownProcessor.AnnexAExtensions asked)
        {
            if (asked == MarkdownProcessor.AnnexAExtensions.None) return asked;
            var libraries = new[] { "ATL_", "SUC_", "ICL_", "RCL_" }
                .SelectMany(prefix => _root.Elements().Where(l => Name(l) == prefix + _ns)).ToList();
            var hierarchies = _root.Elements(_caex + "InstanceHierarchy").ToList();
            var recorded = libraries.Count > 0
                ? libraries.Aggregate(MarkdownProcessor.AnnexAExtensions.None, (r, l) => r | RecordOn(l))
                : hierarchies.Count > 0
                    ? hierarchies.Aggregate((MarkdownProcessor.AnnexAExtensions)~0, (r, h) => r & RecordOn(h))
                    : MarkdownProcessor.AnnexAExtensions.None;
            var missing = asked & ~recorded;
            if (missing != MarkdownProcessor.AnnexAExtensions.None)
                _notes.Add($"Additions to Annex A not recorded in the document for '{_ns}': {OpcUaAml.Import.AnnexAExtensionNames.Format(missing)}. "
                           + "Read as without them; the converter records the additions it writes (uaaml convert --annex-a-extension).");
            return asked & recorded;
        }

        /// <summary>The additions the OpcUaModelInfo of a library or instance hierarchy records, by the names of the enum.</summary>
        private MarkdownProcessor.AnnexAExtensions RecordOn(XElement holder)
        {
            var result = MarkdownProcessor.AnnexAExtensions.None;
            foreach (var name in holder.Elements(_caex + "AdditionalInformation").Elements(NodeInfo + "OpcUaModelInfo").Elements(NodeInfo + "Extensions")
                         .SelectMany(e => e.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
                if (name.All(char.IsAsciiLetter) && Enum.TryParse<MarkdownProcessor.AnnexAExtensions>(name, out var value))
                    result |= value;
            return result;
        }

        // ── index of the document's classes by path ────────────────────────

        private void Index(XElement parent, string path, XElement lib)
        {
            foreach (var c in parent.Elements().Where(e => e.Name.LocalName is "SystemUnitClass" or "AttributeType" or "InterfaceClass" or "RoleClass"))
            {
                var p = path + "/" + Name(c);
                _byPath.TryAdd(p, c);
                _libraryOf[c] = Name(lib);
                Index(c, p, lib);
            }
        }

        private static string Name(XElement e) => (string?)e.Attribute("Name") ?? "";

        /// <summary>"[Lib]/[A]/[B]" or "Lib/A/B" → the element.</summary>
        private XElement? Resolve(string? path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            return _byPath.GetValueOrDefault(PathKey(path));
        }

        // ── NodeIds ─────────────────────────────────────────────────────────

        /// <summary>The NodeId Annex A gave an element: its ID ("f;"/"r;" for reference types), else its NodeId attribute.</summary>
        internal static UaNodeAddress? NodeIdOf(XElement e) => NodeIdInId(e) ?? NodeIdAttribute(e);

        /// <summary>The NodeId an element's ID carries, as Annex A derives IDs from NodeIds; null for any other ID.</summary>
        private static UaNodeAddress? NodeIdInId(XElement e)
        {
            if ((string?)e.Attribute("ID") is not { } id) return null;
            // Opc2Aml encodes IDs with WebUtility.UrlEncode: a space is '+', which Uri.UnescapeDataString keeps.
            var decoded = WebUtility.UrlDecode(id);
            // Reference types carry "f;" (forward) or "r;" (inverse), role classes of Interfaces "rc;".
            foreach (var prefix in new[] { "f;", "r;", "rc;" })
                if (decoded.StartsWith(prefix, StringComparison.Ordinal)) { decoded = decoded[prefix.Length..]; break; }
            return decoded.StartsWith("nsu=", StringComparison.Ordinal) && UaNodeAddress.TryParse(decoded, null, out var fromId) ? fromId : null;
        }

        private static UaNodeAddress? NodeIdAttribute(XElement e)
        {
            var attribute = e.Elements().FirstOrDefault(a => a.Name.LocalName == "Attribute" && Name(a) == "NodeId");
            return attribute == null ? null : ReadNodeId(attribute);
        }

        /// <summary>An Annex A NodeId attribute: RootNodeId with NamespaceUri and one identifier.</summary>
        private static UaNodeAddress? ReadNodeId(XElement attribute)
        {
            var root = Child(attribute, "RootNodeId") ?? attribute;
            var uri = Text(Child(root, "NamespaceUri"));
            if (uri == null) return null;
            foreach (var (name, type) in new[] { ("NumericId", UaIdType.Numeric), ("StringId", UaIdType.String), ("GuidId", UaIdType.Guid), ("OpaqueId", UaIdType.Opaque) })
                if (Text(Child(root, name)) is { Length: > 0 } value) return new UaNodeAddress(uri, type, value);
            return null;
        }

        private readonly Dictionary<XElement, Dictionary<string, XElement>> _declarations = new();
        // Renewed: the new NodeIds of the copy the source belongs to (see Root), read when the
        // references are written, after every node of the copy has its NodeId.
        // To: the NodeId listed; Element: the element listed by an ID that is no NodeId, written with what Assign gives it.
        private readonly List<(UaNodeAddress From, UaNodeAddress Type, UaNodeAddress? To, XElement? Element, bool Forward, Dictionary<string, UaNodeAddress>? Renewed)> _listed = new();

        private Dictionary<string, XElement>? _elementsById;

        /// <summary>An InternalElement by its ID; the index is built once.</summary>
        private XElement? ElementById(string id)
        {
            _elementsById ??= _root.Descendants(_caex + "InternalElement")
                .Where(x => x.Attribute("ID") != null)
                .GroupBy(x => (string)x.Attribute("ID")!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return _elementsById.GetValueOrDefault(id);
        }

        /// <summary>
        /// References Annex A keeps on the source's interface as a list of the
        /// elements at the other end ("ReferenceIds"): FromState, HasEffect,
        /// HasInterface … An interface of an inverse class ([FromState]/[…])
        /// lists the other direction. Opc2Aml derives most IDs from NodeIds; the
        /// copies it repeats below a typed declaration and the elements made in
        /// AML have other IDs, and are found as elements.
        /// </summary>
        private void ListedReferences(XElement e, UaNodeAddress id, Dictionary<string, UaNodeAddress>? renewed = null)
        {
            foreach (var ei in e.Elements(_caex + "ExternalInterface"))
            {
                var targets = Attr(ei, "ReferenceIds")?.Elements(_caex + "Attribute").Select(a => (string?)a.Element(_caex + "Value")).ToList();
                if (targets == null || targets.Count == 0) continue;
                if (Resolve((string?)ei.Attribute("RefBaseClassPath")) is not { } cls) continue;
                var inverse = WebUtility.UrlDecode((string?)cls.Attribute("ID") ?? "").StartsWith("r;", StringComparison.Ordinal);
                var refClass = inverse ? cls.Parent : cls;
                if (refClass == null || NodeIdOf(refClass) is not { } refId) continue;
                foreach (var target in targets)
                {
                    if (string.IsNullOrEmpty(target)) continue;
                    // Opc2Aml writes these NodeIds URL-encoded, like its IDs.
                    if (UaNodeAddress.TryParse(WebUtility.UrlDecode(target), null, out var to) && to != null)
                        _listed.Add((id, refId, to, null, !inverse, renewed));
                    else if (ElementById(target) is { } element)
                        _listed.Add((id, refId, null, element, !inverse, renewed));
                }
            }
        }

        /// <summary>
        /// The declarations below a type and its supertypes, at any depth, by
        /// NodeId: the element where Opc2Aml wrote the node itself. The copies it
        /// repeats below a typed child are left out: a child that is a copy of a
        /// declaration of its holder's type, with everything below it. Two types
        /// may hold each other (Robotics: AxisType a PowerTrainType, PowerTrainType
        /// an AxisType); taking every descendant, the copy of a declaration of the
        /// one inside the other was taken for the declaration, and the real one
        /// was dropped as a copy. While a type is being collected, what it has so
        /// far answers for it; its direct children come first.
        /// </summary>
        private Dictionary<string, XElement> DeclarationsOf(XElement type)
        {
            if (_declarations.TryGetValue(type, out var known)) return known;
            var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
            _declarations[type] = result;
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefBaseClassPath")))
                OwnDeclarations(t, null, result);
            return result;
        }

        private void OwnDeclarations(XElement parent, XElement? parentType, Dictionary<string, XElement> result)
        {
            var own = new List<XElement>();
            foreach (var child in parent.Elements(_caex + "InternalElement"))
            {
                if (IsCopy(child, parentType)) continue;
                own.Add(child);
                if (NodeIdOf(child) is { } id) result.TryAdd(id.ToString(), child);
            }
            foreach (var child in own)
                OwnDeclarations(child, Resolve((string?)child.Attribute("RefBaseSystemUnitPath")), result);
        }

        /// <summary>
        /// A child Opc2Aml repeated from the type of the element holding it: its
        /// NodeId is declared in that type by another element. A type may hold a
        /// declaration of its own type (FunctionalGroupType does); the declaration
        /// itself is then no copy.
        /// </summary>
        private bool IsCopy(XElement e, XElement? holderType) =>
            holderType != null && NodeIdOf(e) is { } id && DeclarationsOf(holderType).TryGetValue(id.ToString(), out var declared) && declared != e;

        /// <summary>
        /// The NodeId an element is written with: the one Annex A gave it, else a
        /// new one. Within a copy that is another instance (<paramref name="renewed"/>),
        /// every NodeId it carries is replaced by a new one, the same one wherever
        /// it occurs in the copy.
        /// </summary>
        private UaNodeAddress Assign(XElement e, Dictionary<string, UaNodeAddress>? renewed = null)
        {
            if (_assigned.TryGetValue(e, out var known)) return known;
            var id = NodeIdOf(e);
            if (id != null && renewed != null)
            {
                if (!renewed.TryGetValue(id.ToString(), out var replaced)) renewed[id.ToString()] = replaced = NewId();
                id = replaced;
            }
            id ??= NewId();
            _assigned[e] = id;
            return id;
        }

        private UaNodeAddress NewId()
        {
            if (_next == 0) _next = FirstFree();
            return new UaNodeAddress(_ns, UaIdType.Numeric, (_next++).ToString(CultureInfo.InvariantCulture));
        }

        private HashSet<string>? _carriedByInstances;

        /// <summary>
        /// The NodeIds of the namespace that elements of the instance hierarchies
        /// carry in their IDs: the instances as Opc2Aml wrote them and as the
        /// Apply takes them into the model's own hierarchy.
        /// </summary>
        private HashSet<string> CarriedByInstances() =>
            _carriedByInstances ??= _root.Elements(_caex + "InstanceHierarchy").SelectMany(ih => ih.Descendants(_caex + "InternalElement"))
                .Select(NodeIdInId).Where(id => id?.NamespaceUri == _ns).Select(id => id!.ToString())
                .ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// Where invented NodeIds start. Annex A keeps no encodings and no type
        /// dictionaries, so the ids those nodes had in the original model are
        /// free again and lie right above the highest id that survived. Handing
        /// them out would give official ids of a published model to other
        /// nodes, so the invented ones start a round distance further up and
        /// are recognisable as ours.
        /// </summary>
        private uint FirstFree()
        {
            uint max = 0;
            foreach (var e in _root.Descendants())
                if (NodeIdOf(e) is { NamespaceUri: var uri, IdType: UaIdType.Numeric, Identifier: var n } && uri == _ns && uint.TryParse(n, out var v))
                    max = Math.Max(max, v);
            // The nodes the additions switched on carry keep their ids, so the invented ones start above them too.
            foreach (var fragment in CarriedFragments())
                foreach (var id in FragmentNodeIds(fragment))
                    if (id is { IdType: UaIdType.Numeric, Identifier: var n } && id.NamespaceUri == _ns && uint.TryParse(n, out var v))
                        max = Math.Max(max, v);
            var start = max + InventedIdGap;
            return Math.Max(start - start % InventedIdGap, InventedIdGap);
        }

        /// <summary>Invented ids start at a multiple of this, clear of the model's own.</summary>
        private const uint InventedIdGap = 100000;

        private string Text(UaNodeAddress id)
        {
            var index = IndexOf(id.NamespaceUri);
            var prefix = id.IdType switch { UaIdType.Numeric => "i", UaIdType.String => "s", UaIdType.Guid => "g", _ => "b" };
            return (index == 0 ? "" : $"ns={index};") + $"{prefix}={id.Identifier}";
        }

        private int IndexOf(string uri)
        {
            if (uri == UaUri) return 0;
            var i = _table.IndexOf(uri);
            if (i < 0) { _table.Add(uri); i = _table.Count - 1; }
            return i + 1;
        }

        private static UaNodeAddress UaId(uint i) => new(UaUri, UaIdType.Numeric, i.ToString(CultureInfo.InvariantCulture));

        // ── nodes and references ────────────────────────────────────────────

        private XElement Node(string nodeClass, UaNodeAddress id, string browseName, string? browseNamespace = null)
        {
            var key = id.ToString();
            if (_nodes.TryGetValue(key, out var existing)) return existing;
            var index = IndexOf(browseNamespace ?? id.NamespaceUri);
            var node = new XElement(Ua + nodeClass,
                new XAttribute("NodeId", Text(id)),
                new XAttribute("BrowseName", index == 0 ? browseName : $"{index}:{browseName}"),
                _deriveSymbolicNames ? SymbolicName(browseName) : null,
                new XElement(Ua + "DisplayName", browseName),
                new XElement(Ua + "References"));
            _nodes[key] = node;
            _order.Add(node);
            _used.Add(key);
            return node;
        }

        // Off in the null round trip, which copies the SymbolicNames a NodeSet has.
        private bool _deriveSymbolicNames = true;

        /// <summary>
        /// A SymbolicName for a BrowseName that is no identifier because it starts
        /// with a digit (Pumps: 1XPhase, IRDI: 0112/2///61987#ABA827#003): "S" before
        /// it and "_" for every character an identifier cannot hold, as the models
        /// of the OPC Foundation write it (S1XPhase, S0112_2___61987_ABA827_003).
        /// Annex A carries no SymbolicName; this one is derived, not carried back.
        /// Without it the ModelCompiler derives one of its own and gives 1XPhase
        /// and 2XPhase the same.
        /// </summary>
        private static XAttribute? SymbolicName(string browseName) =>
            browseName.Length > 0 && char.IsAsciiDigit(browseName[0])
                ? new XAttribute("SymbolicName", "S" + new string(browseName.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray()))
                : null;

        private void Reference(XElement from, UaNodeAddress type, UaNodeAddress to, bool forward = true)
        {
            var refs = from.Element(Ua + "References")!;
            var target = Text(to);
            var typeText = Text(type);
            if (refs.Elements().Any(r => r.Value == target && (string?)r.Attribute("ReferenceType") == typeText
                                         && ((string?)r.Attribute("IsForward") != "false") == forward)) return;
            refs.Add(new XElement(Ua + "Reference", new XAttribute("ReferenceType", typeText),
                forward ? null : new XAttribute("IsForward", "false"), target));
        }

        // ── the export ──────────────────────────────────────────────────────

        public XDocument Write()
        {
            XElement? Lib(string kind) => _root.Elements(_caex + kind).FirstOrDefault(l => Name(l) == $"{kind switch { "SystemUnitClassLib" => "SUC", "AttributeTypeLib" => "ATL", _ => "ICL" }}_{_ns}");
            var suc = Lib("SystemUnitClassLib");
            var atl = Lib("AttributeTypeLib");
            var icl = Lib("InterfaceClassLib");
            // A model may hold instances only (a dictionary such as IRDI); then there are no libraries.

            foreach (var rt in icl?.Elements(_caex + "InterfaceClass") ?? Enumerable.Empty<XElement>()) ReferenceType(rt);
            foreach (var dt in atl?.Elements(_caex + "AttributeType") ?? Enumerable.Empty<XElement>())
                if (!Name(dt).StartsWith("ListOf", StringComparison.Ordinal)) DataType(dt);
            foreach (var type in suc?.Descendants(_caex + "SystemUnitClass") ?? Enumerable.Empty<XElement>()) Type(type);
            foreach (var ih in _root.Elements(_caex + "InstanceHierarchy"))
            {
                // The hierarchy the Apply makes for the model (IH_<name>): what stands at its top belongs to the model.
                var own = Name(ih) == OpcUaAml.Import.InstanceTransfer.HierarchyName(_ns);
                foreach (var e in ih.Elements(_caex + "InternalElement")) Instance(e, null, null, null, Name(ih), Name(e), own);
            }
            foreach (var type in suc?.Descendants(_caex + "SystemUnitClass") ?? Enumerable.Empty<XElement>()) Links(type);
            foreach (var ih in _root.Elements(_caex + "InstanceHierarchy")) Links(ih, hierarchical: true);
            foreach (var (from, type, listed, element, forward, renewed) in _listed)
            {
                // An element listed by ID counts when it was written.
                var to = element != null ? _assigned.GetValueOrDefault(element) : renewed?.GetValueOrDefault(listed!.ToString()) ?? listed;
                if (to == null) continue;
                if (_nodes.TryGetValue(from.ToString(), out var fromNode)) Reference(fromNode, type, to, forward);
                if (_nodes.TryGetValue(to.ToString(), out var toNode)) Reference(toNode, type, from, !forward);
            }
            ExtendModel();

            ParentNodeIds();

            if (_order.Count == 0)
                throw new ArgumentException($"The document holds no types or instances of '{_ns}'.");
            return Document();
        }

        private XDocument Document()
        {
            var models = new XElement(Ua + "Models");
            var model = new XElement(Ua + "Model", new XAttribute("ModelUri", _ns));
            var (version, date) = LibraryInfo(_ns);
            if ((_options.Version ?? version) is { } v) model.Add(new XAttribute("Version", v));
            if ((_options.PublicationDate ?? date) is { } d) model.Add(new XAttribute("PublicationDate", d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
            foreach (var uri in RequiredModels())
            {
                var required = new XElement(Ua + "RequiredModel", new XAttribute("ModelUri", uri));
                var (rv, rd) = LibraryInfo(uri);
                if (rv != null) required.Add(new XAttribute("Version", rv));
                if (rd != null) required.Add(new XAttribute("PublicationDate", rd.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
                model.Add(required);
            }
            models.Add(model);
            foreach (var node in _order)
            {
                var refs = node.Element(Ua + "References")!;
                if (!refs.HasElements) refs.Remove();
            }
            return new XDocument(new XElement(Ua + "UANodeSet",
                new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
                new XElement(Ua + "NamespaceUris", _table.Select(u => new XElement(Ua + "Uri", u))),
                models,
                Aliases(),
                _order));
        }

        /// <summary>
        /// Aliases for the base model's ReferenceTypes and DataTypes the file
        /// uses, named as their classes, and written in their place, as
        /// NodeSets usually are.
        /// </summary>
        private XElement? Aliases()
        {
            var names = _aliasNames ?? new Dictionary<string, string>(StringComparer.Ordinal);
            if (_aliasNames == null)
            foreach (var (path, element) in _byPath)
            {
                if (!(path.StartsWith("ICL_" + UaUri + "/", StringComparison.Ordinal) || path.StartsWith("ATL_" + UaUri + "/", StringComparison.Ordinal))) continue;
                if (NodeIdOf(element) is { NamespaceUri: UaUri } id && !Name(element).StartsWith("ListOf", StringComparison.Ordinal))
                {
                    var text = Text(id);
                    if (!names.ContainsKey(text) && !names.ContainsValue(Name(element))) names[text] = Name(element);
                }
            }
            var used = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var node in _order)
            {
                foreach (var r in node.Element(Ua + "References")?.Elements() ?? Enumerable.Empty<XElement>())
                {
                    var type = (string)r.Attribute("ReferenceType")!;
                    if (names.TryGetValue(type, out var alias)) { used[alias] = type; r.SetAttributeValue("ReferenceType", alias); }
                }
                if ((string?)node.Attribute("DataType") is { } dt && names.TryGetValue(dt, out var dtAlias))
                {
                    used[dtAlias] = dt;
                    node.SetAttributeValue("DataType", dtAlias);
                }
            }
            return used.Count == 0 ? null : new XElement(Ua + "Aliases", used.Select(a => new XElement(Ua + "Alias", new XAttribute("Alias", a.Key), a.Value)));
        }

        /// <summary>
        /// The models this one requires, each after the models it requires. Annex A
        /// keeps no RequiredModel list, but Opc2Aml converts a model together with
        /// every model it requires and writes their libraries in the order it
        /// processes the models: by the number of models each requires, so each
        /// after its own. Those before the model's own libraries are the ones it
        /// requires; the UA base model comes first, then models of instances only. A namespace the written nodes
        /// use without a library in the document is added at the end. Before, the
        /// list held only the namespaces of the written nodes, in the order they
        /// were met (Extrusion_v2 Corrugator: HaulOff, without DI and Machinery,
        /// which the ModelCompiler then met after HaulOff).
        /// </summary>
        private List<string> RequiredModels()
        {
            var order = LibraryOrder();
            var own = order.IndexOf(_ns);
            var result = new List<string> { UaUri };
            // A model of instances only (the IRDI dictionary, which PADIM requires) has no
            // libraries; Opc2Aml writes its nodes into the instance hierarchy. Such a model
            // defines no types and requires the base model only, so it comes right after it.
            foreach (var uri in _root.Elements(_caex + "InstanceHierarchy").SelectMany(ih => ih.Descendants(_caex + "InternalElement"))
                         .Select(NodeIdInId).Where(id => id != null).Select(id => id!.NamespaceUri).Distinct())
                if (uri != _ns && !order.Contains(uri) && !result.Contains(uri)) result.Add(uri);
            foreach (var uri in own < 0 ? order : order.Take(own))
                if (uri != _ns && !result.Contains(uri)) result.Add(uri);
            foreach (var uri in _table.Skip(1))
                if (!result.Contains(uri)) result.Add(uri);
            return result;
        }

        /// <summary>
        /// The namespaces of the document's Annex A libraries in the order Opc2Aml
        /// wrote them. Each kind of library (ICL, RCL, SUC, ATL) follows that order
        /// but only for the models that have one of that kind; the orders of the
        /// kinds are merged, a namespace first where it comes first in a list.
        /// </summary>
        private List<string> LibraryOrder()
        {
            var lists = new List<List<string>>();
            foreach (var kind in new[] { "InterfaceClassLib", "RoleClassLib", "SystemUnitClassLib", "AttributeTypeLib" })
                lists.Add(_root.Elements(_caex + kind).Select(Name)
                    .Where(n => n.Length > 4 && n[3] == '_' && Uri.IsWellFormedUriString(n[4..], UriKind.Absolute))
                    .Select(n => n[4..]).Distinct().ToList());
            var first = new List<string>();
            foreach (var uri in _root.Elements().Where(e => e.Name.LocalName.EndsWith("Lib", StringComparison.Ordinal)).Select(Name)
                         .Where(n => n.Length > 4 && n[3] == '_' && Uri.IsWellFormedUriString(n[4..], UriKind.Absolute)).Select(n => n[4..]))
                if (!first.Contains(uri)) first.Add(uri);
            // Kahn's algorithm over "comes before" in a list, ties by first appearance.
            var before = first.ToDictionary(u => u, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
            foreach (var list in lists)
                for (var i = 1; i < list.Count; i++) before[list[i]].Add(list[i - 1]);
            var result = new List<string>();
            while (result.Count < first.Count)
            {
                var next = first.FirstOrDefault(u => !result.Contains(u) && before[u].All(result.Contains))
                           ?? first.First(u => !result.Contains(u)); // a contradiction between lists: take the earliest
                result.Add(next);
            }
            return result;
        }

        /// <summary>Version and publication date Opc2Aml wrote into the libraries of a namespace.</summary>
        private (string? Version, DateTime? Date) LibraryInfo(string uri)
        {
            var lib = _root.Elements().FirstOrDefault(l => Name(l) == "SUC_" + uri) ?? _root.Elements().FirstOrDefault(l => Name(l).EndsWith("_" + uri, StringComparison.Ordinal));
            var info = lib?.Descendants().FirstOrDefault(e => e.Name.LocalName == "OpcUaLibInfo");
            if (info == null) return (null, null);
            string? Value(string local) => info.Elements().FirstOrDefault(e => e.Name.LocalName == local)?.Value;
            var date = DateTime.TryParse(Value("ModelPublicationDate"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : (DateTime?)null;
            return (Value("ModelVersion"), date);
        }

        // ── small helpers ───────────────────────────────────────────────────

        /// <summary>The BrowseName's namespace, from the BrowseName attribute Annex A writes when it is not the node's.</summary>
        private string? BrowseNamespace(XElement e) => Text(Child(Attr(e, "BrowseName"), "NamespaceUri"));

        private void Describe(XElement node, XElement e)
        {
            // Annex A writes a DisplayName only when it is not the BrowseName.
            if (LocalizedTexts(e, "DisplayName") is { } display && display.Any(t => t.Text.Length > 0))
                node.Element(Ua + "DisplayName")!.ReplaceWith(LocalizedElements(Ua + "DisplayName", display));
            // An empty text is a Description too (<Description/>): Opc2Aml patch 0018
            // writes it as an empty value, where it wrote "(null)" before.
            if (LocalizedTexts(e, "Description") is { Count: > 0 } description)
                node.Elements(Ua + "DisplayName").Last().AddAfterSelf(LocalizedElements(Ua + "Description", description));
        }

        /// <summary>
        /// The additions to Annex A switched on (OpcUaAml.Import.AnnexAExtensionNames),
        /// read from the OpcUaNodeInfo in the element's AdditionalInformation where
        /// the converter wrote one. Off, or where there is none, nothing is read.
        /// </summary>
        private void Extend(XElement node, XElement e)
        {
            if (_extensions == MarkdownProcessor.AnnexAExtensions.None) return;
            var info = e.Elements(_caex + "AdditionalInformation").Elements(NodeInfo + "OpcUaNodeInfo").FirstOrDefault();
            ExtendDescriptions(node, e, info);
            if (info == null) return;
            // E1: the Documentation, before the References as UANodeSet.xsd orders a node's elements.
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.Documentation) != 0
                && info.Element(NodeInfo + "Documentation") is { } documentation && node.Element(Ua + "Documentation") == null)
                node.Element(Ua + "References")!.AddBeforeSelf(new XElement(Ua + "Documentation", documentation.Value));
        }

        /// <summary>
        /// E5 (descriptions): where the Description an element holds is not the
        /// node's (a DataType or ReferenceType, for which Annex A as implemented
        /// writes none; one the element took from its class), the converter
        /// carries the node's Description elements as the NodeSet file states
        /// them, with their locales, in the child
        /// Descriptions of OpcUaNodeInfo; none for a node without one. They
        /// replace what was read from the attribute. With the switch on, a
        /// DataType's Description comes from the carrier only: a child attribute
        /// of its AttributeType is a field. Off, nothing is read.
        /// </summary>
        private void ExtendDescriptions(XElement node, XElement e, XElement? info)
        {
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.Descriptions) == 0) return;
            var carried = info?.Element(NodeInfo + "Descriptions");
            if (carried == null && e.Name.LocalName != "AttributeType") return;
            node.Elements(Ua + "Description").Remove();
            if (carried != null) node.Element(Ua + "DisplayName")!.AddAfterSelf(CarriedDescriptions(carried));
        }

        /// <summary>
        /// E5 (descriptions): the descriptions of the fields of a DataType that
        /// its AttributeType carries (the bits of an option set, which Annex A has
        /// no place for), in place of what was read for those fields.
        /// </summary>
        private void ExtendFields(XElement definition, XElement dt)
        {
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.Descriptions) == 0) return;
            var carried = dt.Elements(_caex + "AdditionalInformation").Elements(NodeInfo + "OpcUaNodeInfo").Elements(NodeInfo + "Descriptions").FirstOrDefault();
            foreach (var f in carried?.Elements(NodeInfo + "Field") ?? Enumerable.Empty<XElement>())
            {
                var field = definition.Elements(Ua + "Field").FirstOrDefault(x => (string?)x.Attribute("Name") == (string?)f.Attribute("Name"));
                if (field == null) continue;
                field.Elements(Ua + "Description").Remove();
                // UANodeSet.xsd orders a field's DisplayName before its Description.
                if (field.Elements(Ua + "DisplayName").LastOrDefault() is { } display) display.AddAfterSelf(CarriedDescriptions(f));
                else field.AddFirst(CarriedDescriptions(f));
            }
        }

        /// <summary>
        /// The Description elements of a carrier as the NodeSet file stated them, with the
        /// attributes it stated, xml:space too; the converter puts the xml:space that keeps
        /// text of white space only through Aml.Engine on the carrier (Opc2Aml patch 0032).
        /// </summary>
        private static IEnumerable<XElement> CarriedDescriptions(XElement carried) =>
            carried.Elements(Ua + "Description").Select(d => new XElement(d)).ToList();

        /// <summary>
        /// E3 (value-states): where the Value attribute of an element holds none
        /// of the node's Value (empty, white space only, a matrix, a value the
        /// converter could not write), the converter carries the Value element as
        /// the NodeSet file states it, in the child Value of OpcUaNodeInfo, with
        /// the file's namespace table when the value names a namespace by index.
        /// It replaces what was read from the attribute. With the switch on, an
        /// attribute that holds none and no carried Value mean the node has no
        /// value: what the attribute's bare fields or bits were read as is
        /// dropped. Off, nothing is read.
        /// </summary>
        private void ExtendValue(XElement node, XElement e)
        {
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.ValueStates) == 0) return;
            var carried = e.Elements(_caex + "AdditionalInformation").Elements(NodeInfo + "OpcUaNodeInfo").Elements(NodeInfo + "Value").FirstOrDefault();
            if (carried?.Element(Ua + "Value") is { } value)
            {
                node.Elements(Ua + "Value").Remove();
                // With the attributes the file stated on it; the converter's xml:space is on the carrier (patch 0032).
                var copy = WithoutIndentation(new XElement(value));
                var table = new List<string> { UaUri };
                table.AddRange(carried.Element(Ua + "NamespaceUris")?.Elements(Ua + "Uri").Select(u => u.Value.Trim()) ?? Enumerable.Empty<string>());
                Reindex(copy, table);
                node.Add(copy);
            }
            else if (!HoldsValue(Attr(e, "Value"))) node.Elements(Ua + "Value").Remove();
        }

        /// <summary>
        /// A carried Value without the white space between its elements. The converter puts
        /// xml:space="preserve" on a carrier whose text of white space only must survive
        /// Aml.Engine, the AML is written indented, and so the indentation inside the carrier is
        /// read back as text. A value of OPC UA holds text or elements, never both: white space
        /// beside elements is no part of it.
        /// </summary>
        private static XElement WithoutIndentation(XElement value)
        {
            foreach (var text in value.DescendantNodes().OfType<XText>()
                         .Where(t => t.Parent is { HasElements: true } && string.IsNullOrWhiteSpace(t.Value)).ToList())
                text.Remove();
            return value;
        }

        /// <summary>
        /// Whether a Value attribute holds a value: a Value element on it or below its fields,
        /// items or locale. An empty one is an empty value (Opc2Aml patch 0025), which the
        /// plain inverse writes back; a value of white space only, which Opc2Aml writes the
        /// same way, the converter carries.
        /// </summary>
        private bool HoldsValue(XElement? attribute) =>
            attribute != null && (attribute.Elements(_caex + "Value").Any()
                                  || attribute.Elements(_caex + "Attribute").Descendants(_caex + "Value").Any());

        /// <summary>
        /// The encodings a DataType's AttributeType carries (E4): a fragment of a
        /// UANodeSet in the child Encodings of its OpcUaNodeInfo, with the
        /// encodings of the DataType as the NodeSet file states them. Their
        /// NodeIds and names; the fragment is written with the other carried
        /// nodes (ExtendModel). Empty when the switch is off or there is none.
        /// </summary>
        private List<(UaNodeAddress Id, string Name)> CarriedEncodings(XElement dt)
        {
            var result = new List<(UaNodeAddress, string)>();
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.Encodings) == 0) return result;
            foreach (var fragment in EncodingFragments(dt))
            {
                _carriedEncodings.Add(fragment);
                var (table, aliases) = SourceTable(fragment);
                foreach (var e in fragment.Elements().Where(e => e.Name.Namespace == Ua && e.Name.LocalName.StartsWith("UA", StringComparison.Ordinal)))
                {
                    var raw = ((string?)e.Attribute("NodeId") ?? "").Trim();
                    var id = UaNodeAddress.Parse(aliases.TryGetValue(raw, out var target) ? target : raw, table);
                    if (id.NamespaceUri != _ns) continue;
                    var browse = (string?)e.Attribute("BrowseName") ?? "";
                    var colon = browse.IndexOf(':');
                    var name = colon > 0 && int.TryParse(browse[..colon], out _) ? browse[(colon + 1)..] : browse;
                    result.Add((id, name));
                }
            }
            return result;
        }

        private IEnumerable<XElement> EncodingFragments(XElement dt) =>
            dt.Elements(_caex + "AdditionalInformation").Elements(NodeInfo + "OpcUaNodeInfo").Elements(NodeInfo + "Encodings").Elements(Ua + "UANodeSet");

        /// <summary>The fragment of the type dictionaries on a library of the namespace (E7), or null.</summary>
        private XElement? TypeDictionaryFragment() =>
            new[] { "ATL_", "SUC_", "ICL_", "RCL_" }
                .SelectMany(prefix => _root.Elements().Where(l => Name(l) == prefix + _ns))
                .SelectMany(l => l.Elements(_caex + "AdditionalInformation").Elements(NodeInfo + "OpcUaModelInfo")
                    .Elements(NodeInfo + "TypeDictionaries").Elements(Ua + "UANodeSet"))
                .FirstOrDefault();

        /// <summary>Every fragment of the namespace that an addition switched on carries.</summary>
        private IEnumerable<XElement> CarriedFragments()
        {
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.Encodings) != 0)
                foreach (var atl in _root.Elements(_caex + "AttributeTypeLib").Where(l => Name(l) == "ATL_" + _ns))
                    foreach (var dt in atl.Descendants(_caex + "AttributeType"))
                        foreach (var fragment in EncodingFragments(dt))
                            yield return fragment;
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.TypeDictionaries) != 0 && TypeDictionaryFragment() is { } dictionaries)
                yield return dictionaries;
        }

        /// <summary>The NodeIds of the nodes of a fragment, read with its namespace table and aliases.</summary>
        private static IEnumerable<UaNodeAddress> FragmentNodeIds(XElement fragment)
        {
            var (table, aliases) = SourceTable(fragment);
            foreach (var e in fragment.Elements().Where(e => e.Name.Namespace == Ua && e.Name.LocalName.StartsWith("UA", StringComparison.Ordinal)))
            {
                var raw = ((string?)e.Attribute("NodeId") ?? "").Trim();
                if (UaNodeAddress.TryParse(aliases.TryGetValue(raw, out var target) ? target : raw, table, out var id)) yield return id!;
            }
        }

        /// <summary>
        /// The nodes the additions carry as fragments of a UANodeSet, written as
        /// they state them after the nodes read from AML; a node the export
        /// already has stays as it is. E4: the encodings of the DataTypes
        /// (collected while the DataTypes were written). E7: the type
        /// dictionaries, from the OpcUaModelInfo the converter wrote into the
        /// AdditionalInformation of a library of the namespace (AttributeTypeLib
        /// first). A reference to a node of the namespace that the result does
        /// not have is left out: the result would not load with it. With both
        /// on, the encodings and the descriptions keep their references to each
        /// other; with one, the references to the other's nodes are left out, as
        /// are, in the base model, those to the folders OPC Binary and XML Schema.
        /// </summary>
        private void ExtendModel()
        {
            var fragments = new List<XElement>(_carriedEncodings);
            if ((_extensions & MarkdownProcessor.AnnexAExtensions.TypeDictionaries) != 0 && TypeDictionaryFragment() is { } dictionaries)
                fragments.Add(dictionaries);
            if (fragments.Count == 0) return;
            bool Take(UaNodeAddress id) => id.NamespaceUri == _ns && !_nodes.ContainsKey(id.ToString());
            var carried = fragments.SelectMany(FragmentNodeIds).Where(Take).Select(id => id.ToString()).ToHashSet(StringComparer.Ordinal);
            foreach (var fragment in fragments)
                CopyNodes(fragment, Take,
                    (target, _) => target.NamespaceUri != _ns || _nodes.ContainsKey(target.ToString()) || carried.Contains(target.ToString()));
        }

        private XElement? Attr(XElement? e, string name) =>
            e?.Elements(_caex + "Attribute").FirstOrDefault(a => Name(a) == name);

        private string? Value(XElement? e, string name) => (string?)Attr(e, name)?.Element(_caex + "Value");

        /// <summary>
        /// The LocalizedTexts of an attribute as Annex A writes them: a LocalizedAttribute
        /// for each text, named after its locale, or the value alone for one text without a
        /// locale. Opc2Aml names a text without a locale among several "qaa", "qab", ...
        /// (ISO 639-2, reserved for local use); it has none again.
        /// </summary>
        private List<(string? Locale, string Text)> LocalizedTexts(XElement? e, string name) => LocalizedTextsOf(Attr(e, name));

        private List<(string? Locale, string Text)> LocalizedTextsOf(XElement? a)
        {
            if (a == null) return new List<(string?, string)>();
            var localized = a.Elements(_caex + "Attribute")
                .Where(c => ((string?)c.Attribute("RefAttributeType"))?.EndsWith("LocalizedAttribute", StringComparison.Ordinal) == true).ToList();
            if (localized.Count > 0)
                return localized.Select(c => (LocalUse(Name(c)) ? null : Name(c), (string?)c.Element(_caex + "Value") ?? "")).ToList();
            if ((string?)a.Element(_caex + "Value") is { } text) return new List<(string?, string)> { (null, text) };
            // A list of them (the Description of a DataType field, ListOfLocalizedText): each entry
            // ("0", "1", ...) is a LocalizedText of its own, with its locale below it.
            return a.Elements(_caex + "Attribute").SelectMany(LocalizedTextsOf).ToList();
        }

        private static bool LocalUse(string locale) =>
            locale.Length == 3 && locale[0] == 'q' && locale[1] is >= 'a' and <= 't' && locale[2] is >= 'a' and <= 'z';

        /// <summary>LocalizedTexts as NodeSet elements: the text, the locale as attribute.</summary>
        private static XElement[] LocalizedElements(XName name, IEnumerable<(string? Locale, string Text)> texts) =>
            texts.Select(t => new XElement(name, t.Locale == null ? null : new XAttribute("Locale", t.Locale), t.Text)).ToArray();

        /// <summary>LocalizedTexts as values (Types.xsd): Locale and Text elements.</summary>
        private static XElement? LocalizedValue(XName name, (string? Locale, string Text)? text) =>
            text is not { } t ? null : new XElement(name, t.Locale == null ? null : new XElement(Types + "Locale", t.Locale), new XElement(Types + "Text", t.Text));

        private static XElement? Child(XElement? e, string name) =>
            e?.Elements().FirstOrDefault(a => a.Name.LocalName == "Attribute" && Name(a) == name);

        private static string? Text(XElement? attribute) =>
            attribute?.Elements().FirstOrDefault(v => v.Name.LocalName == "Value")?.Value;
    }
}
