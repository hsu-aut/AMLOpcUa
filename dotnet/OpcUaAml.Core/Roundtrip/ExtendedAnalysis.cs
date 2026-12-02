// Criteria of chain C beyond the thirteen of InverseAnalysis, reported apart
// so that those stay as they are (docs/roundtrip.md, "Measurement checks"):
//
//   node present and node class equal, which the first criterion counts as one;
//   the attributes Tables A.5 to A.7 of OPC 10000-83 Annex A mark as mapped
//   ("X") and the thirteen do not count: WriteMask, RolePermissions,
//   AccessRestrictions (A.5), EventNotifier (A.6), AccessLevel, AccessLevelEx,
//   MinimumSamplingInterval (A.7). The attributes the tables mark as never
//   present (UserWriteMask, UserRolePermissions, Executable, UserExecutable,
//   UserAccessLevel, Historizing) are not counted;
//   every fact of the thirteen in two groups: serialization artefacts (type
//   dictionaries and their descriptions, DataType encodings, references to or
//   from them, Documentation) and model content (all others).
//
// An attribute counts where the original NodeSet writes it; it is kept when
// the round trip has the same value, an attribute left out counting as the
// default UANodeSet.xsd gives it. A lost one counts as lost on the way into
// AML when the node's element there has no attribute of that name. AccessLevel is an unsigned integer in a
// NodeSet that carries AccessLevelEx in its upper bits: the lower eight bits
// count for AccessLevel, the others, where set, for AccessLevelEx.

using System.Globalization;
using System.Xml.Linq;
using OpcUaAml.Compare;
using OpcUaAml.Export;

namespace OpcUaAml.Roundtrip;

public static class ExtendedAnalysis
{
    private static readonly XNamespace Ua = "http://opcfoundation.org/UA/2011/03/UANodeSet.xsd";
    private const string UaUri = "http://opcfoundation.org/UA/";

    public const string NodePresent = "Node present";
    public const string NodeClassEqual = "NodeClass equal (of the nodes present)";
    public const string Artefacts = "All facts of the 13 criteria: serialization artefacts";
    public const string Content = "All facts of the 13 criteria: model content";

    /// <summary>The attributes of Tables A.5 to A.7 marked "X" that the thirteen criteria do not count, with the table and the default of UANodeSet.xsd.</summary>
    public static readonly IReadOnlyList<(string Name, string Table, string Default)> Attributes = new[]
    {
        ("WriteMask", "A.5", "0"),
        ("RolePermissions", "A.5", ""),
        ("AccessRestrictions", "A.5", "0"),
        ("EventNotifier", "A.6", "0"),
        ("AccessLevel", "A.7", "1"),
        ("AccessLevelEx", "A.7", "0"),
        ("MinimumSamplingInterval", "A.7", "0"),
    };

    public static string AttributeCriterion(string name, string table) => $"{name} kept (Annex A Table {table})";

    public static IReadOnlyList<Criterion> Analyze(XDocument original, XElement? aml, XDocument roundtrip, string modelUri)
    {
        var inAml = aml is { HasElements: true } ? AnnexAInverse.NodeIdsIn(aml) : null;
        var result = new List<Criterion>();

        // Node present, node class equal.
        var comparer = new NodeSetComparer();
        var left = comparer.Flatten(original);
        var right = comparer.Flatten(roundtrip);
        var present = new Tally(NodePresent);
        var nodeClass = new Tally(NodeClassEqual);
        foreach (var (key, value) in left)
        {
            if (InverseAnalysis.Classify(key, modelUri) is not { Kind: 0 } c) continue;
            var there = right.TryGetValue(key, out var other);
            present.Count(there, c.Node, inAml);
            if (there) nodeClass.Count(other == value, c.Node + $" ({value} -> {other})", null);
        }
        result.Add(present.Criterion());
        result.Add(nodeClass.Criterion());

        // The attributes of A.5 to A.7.
        var originalNodes = Nodes(original, modelUri);
        var roundtripNodes = Nodes(roundtrip, modelUri);
        foreach (var (name, table, defaultValue) in Attributes)
        {
            var tally = new Tally(AttributeCriterion(name, table));
            // A node whose element in the AML has no such attribute lost it on the way in.
            var carried = inAml == null ? null : AnnexAInverse.NodesWithAttribute(aml!, name).Where(inAml.Contains).ToHashSet(StringComparer.Ordinal);
            foreach (var (id, node) in originalNodes)
            {
                if (Read(node.Element, node.Table, name) is not { } value) continue;
                var back = roundtripNodes.TryGetValue(id, out var r) ? Read(r.Element, r.Table, name) ?? defaultValue : null;
                tally.Count(back != null && Same(name, value, back), $"{id}/@{name} ({value} -> {back ?? "no node"})", carried, id);
            }
            result.Add(tally.Criterion());
        }

        // Every fact of the thirteen, as serialization artefact or model content.
        var artefactNodes = ArtefactNodes(original, modelUri);
        var artefacts = new Tally(Artefacts);
        var content = new Tally(Content);
        foreach (var (key, value) in left)
        {
            if (InverseAnalysis.Classify(key, modelUri) is not { } c) continue;
            var kept = right.TryGetValue(key, out var other) && other == value;
            var target = c.KindKey.StartsWith("/ref:", StringComparison.Ordinal) && c.KindKey.IndexOfAny(new[] { '>', '<' }) is var arrow and >= 0
                ? c.KindKey[(arrow + 1)..] : null;
            var isArtefact = c.KindKey == "/@Documentation" || artefactNodes.Contains(c.Node) || (target != null && artefactNodes.Contains(target));
            (isArtefact ? artefacts : content).Count(kept, key[5..], null);
        }
        result.Add(artefacts.Criterion());
        result.Add(content.Criterion());
        return result;
    }

    /// <summary>Whether the original value and the round trip's are the same value of the attribute.</summary>
    private static bool Same(string name, string a, string b)
    {
        if (name is "RolePermissions") return a == b;
        return double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
               && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ? x == y : a == b;
    }

    /// <summary>The value of an attribute as the original writes it; null where it does not.</summary>
    private static string? Read(XElement node, Table table, string name)
    {
        switch (name)
        {
            case "RolePermissions":
                var list = node.Element(Ua + "RolePermissions");
                return list == null ? null : string.Join(";", list.Elements(Ua + "RolePermission")
                    .Select(p => $"{table.NodeId(p.Value)}={(string?)p.Attribute("Permissions") ?? "0"}").OrderBy(s => s, StringComparer.Ordinal));
            case "AccessLevel":
                return Unsigned(node, "AccessLevel") is { } level ? (level & 0xFF).ToString(CultureInfo.InvariantCulture) : null;
            case "AccessLevelEx":
                return Unsigned(node, "AccessLevel") is { } ex && ex >> 8 != 0 ? (ex >> 8).ToString(CultureInfo.InvariantCulture) : null;
            default:
                return (string?)node.Attribute(name);
        }
    }

    private static ulong? Unsigned(XElement node, string name) =>
        ulong.TryParse((string?)node.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private sealed record Table(List<string> Uris, Dictionary<string, string> Aliases)
    {
        /// <summary>A NodeId with its namespace URI, as NodeSetComparer writes it.</summary>
        public string NodeId(string raw)
        {
            var id = raw.Trim();
            if (Aliases.TryGetValue(id, out var target)) id = target;
            if (!id.StartsWith("ns=", StringComparison.Ordinal)) return id;
            var semicolon = id.IndexOf(';');
            return semicolon > 3 && int.TryParse(id[3..semicolon], out var index) && index > 0 && index <= Uris.Count
                ? $"nsu={Uris[index - 1]};{id[(semicolon + 1)..]}" : id[(semicolon + 1)..];
        }
    }

    /// <summary>The nodes of the model, by NodeId with namespace URI.</summary>
    private static Dictionary<string, (XElement Element, Table Table)> Nodes(XDocument nodeSet, string modelUri)
    {
        var root = nodeSet.Root!;
        var table = new Table(
            root.Element(Ua + "NamespaceUris")?.Elements(Ua + "Uri").Select(u => u.Value.Trim()).ToList() ?? new List<string>(),
            (root.Element(Ua + "Aliases")?.Elements(Ua + "Alias") ?? Enumerable.Empty<XElement>())
                .GroupBy(a => (string?)a.Attribute("Alias") ?? "").ToDictionary(g => g.Key, g => g.First().Value.Trim(), StringComparer.Ordinal));
        var result = new Dictionary<string, (XElement, Table)>(StringComparer.Ordinal);
        foreach (var node in root.Elements().Where(e => e.Name.Namespace == Ua && e.Name.LocalName.StartsWith("UA", StringComparison.Ordinal)))
        {
            var id = table.NodeId((string?)node.Attribute("NodeId") ?? "");
            if (id.StartsWith($"nsu={modelUri};", StringComparison.Ordinal)) result.TryAdd(id, (node, table));
        }
        return result;
    }

    /// <summary>
    /// The nodes of the model that only serialize DataTypes: encodings
    /// (DataTypeEncodingType, or a HasEncoding target), type dictionaries and
    /// their descriptions (DataTypeDictionaryType, DataTypeDescriptionType),
    /// and what such a node holds.
    /// </summary>
    public static IReadOnlySet<string> ArtefactNodes(XDocument nodeSet, string modelUri)
    {
        var nodes = Nodes(nodeSet, modelUri);
        var result = new HashSet<string>(StringComparer.Ordinal);
        var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (id, (node, table)) in nodes)
        {
            foreach (var r in node.Element(Ua + "References")?.Elements(Ua + "Reference") ?? Enumerable.Empty<XElement>())
            {
                var type = table.NodeId((string?)r.Attribute("ReferenceType") ?? "");
                var forward = !string.Equals((string?)r.Attribute("IsForward"), "false", StringComparison.OrdinalIgnoreCase);
                var target = table.NodeId(r.Value);
                if (type == "i=40" && forward && target is "i=76" or "i=72" or "i=69") result.Add(id);
                if (type == "i=38") result.Add(forward ? target : id);
                // What a node holds, for the closure below.
                if (type is "i=46" or "i=47")
                {
                    var (parent, child) = forward ? (id, target) : (target, id);
                    if (!children.TryGetValue(parent, out var list)) children[parent] = list = new List<string>();
                    list.Add(child);
                }
            }
        }
        var queue = new Queue<string>(result);
        while (queue.Count > 0)
            foreach (var child in children.GetValueOrDefault(queue.Dequeue()) ?? new List<string>())
                if (nodes.ContainsKey(child) && result.Add(child)) queue.Enqueue(child);
        result.IntersectWith(nodes.Keys);
        return result;
    }

    private sealed class Tally(string name)
    {
        private int _total, _kept, _notInAml;
        private readonly List<string> _lost = new();

        public void Count(bool kept, string example, IReadOnlySet<string>? inAml, string? node = null)
        {
            _total++;
            if (kept) { _kept++; return; }
            var id = node ?? example.Split(' ')[0];
            if (inAml != null && !inAml.Contains(id)) { _notInAml++; return; }
            _lost.Add(example);
        }

        public Criterion Criterion() =>
            new(name, _total, _kept, _lost, _notInAml > 0 ? $"{_notInAml} of the lost were lost on the way into AML (Annex A)" : null);
    }
}
