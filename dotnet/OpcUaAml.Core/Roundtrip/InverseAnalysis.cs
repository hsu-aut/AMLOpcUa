// Chain C: an OPC UA NodeSet through OPC 10000-83 Annex A into AML and back
// out through the inverse of Annex A. Unlike chain A the result is meant to be
// the same model, so the analysis compares node by node: every fact of the
// original's own nodes (NodeSetComparer.Flatten) is either kept with the same
// value or lost. A lost fact of a node the AML does not carry at all was lost
// on the way in (Annex A); the others are the inverse's own share.

using System.Xml.Linq;
using OpcUaAml.Compare;
using OpcUaAml.Export;

namespace OpcUaAml.Roundtrip;

public static class InverseAnalysis
{
    // Known is what Annex A itself drops from nodes it does carry (found by
    // reading the AML); the inverse cannot bring it back.
    private static readonly (string Name, Func<string, bool> Matches, string? Known)[] Kinds =
    {
        ("Nodes present, with their node class", s => s == "", null),
        ("BrowseName kept", s => s == "/@BrowseName", null),
        ("DisplayName kept", s => s == "/@DisplayName", null),
        ("Description kept", s => s == "/@Description", null),
        ("ParentNodeId kept", s => s == "/@ParentNodeId", null),
        ("DataType kept", s => s == "/@DataType", null),
        ("ValueRank and ArrayDimensions kept", s => s is "/@ValueRank" or "/@ArrayDimensions", null),
        ("IsAbstract, Symmetric, InverseName kept", s => s is "/@IsAbstract" or "/@Symmetric" or "/@InverseName", null),
        ("MethodDeclarationId kept", s => s == "/@MethodDeclarationId", null),
        ("Values kept", s => s == "/@Value", null),
        ("DataType definitions kept (per field)", s => s.StartsWith("/definition", StringComparison.Ordinal), "Annex A keeps no descriptions of option set bits"),
        ("References kept", s => s.StartsWith("/ref:", StringComparison.Ordinal), "Annex A writes some references between declarations of different types like the copies it makes"),
        ("Documentation kept", s => s == "/@Documentation", "Annex A carries no Documentation"),
    };

    /// <summary>The names of the criteria, in the order they are reported.</summary>
    public static IReadOnlyList<string> CriterionNames => Kinds.Select(k => k.Name).ToList();

    /// <summary>
    /// The criterion a fact of <see cref="NodeSetComparer.Flatten"/> counts for, and the
    /// node it belongs to; null for a fact of no criterion or of another namespace.
    /// </summary>
    public static (int Kind, string Node, string KindKey)? Classify(string key, string modelUri)
    {
        var own = OwnPrefix(key, modelUri);
        if (own < 0) return null;
        var slash = new[] { "/@", "/ref:", "/definition" }.Select(m => key.IndexOf(m, own, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        var node = slash < 0 ? key[5..] : key[5..slash];
        var suffix = slash < 0 ? "" : key[slash..];
        var hash = suffix.IndexOf('#');
        var kindKey = hash < 0 ? suffix : suffix[..hash];
        var i = Array.FindIndex(Kinds, k => k.Matches(kindKey));
        return i < 0 ? null : (i, node, kindKey);
    }

    /// <summary>
    /// The length of the node prefix of a fact of <see cref="NodeSetComparer.Flatten"/>
    /// when the fact belongs to a node of the model's own namespace, -1 otherwise.
    /// The base model's NodeIds carry no namespace URI ("node:i=58").
    /// </summary>
    public static int OwnPrefix(string key, string modelUri)
    {
        var prefix = $"node:nsu={modelUri};";
        if (key.StartsWith(prefix, StringComparison.Ordinal)) return prefix.Length;
        return modelUri == OpcUaAml.NodeSets.NodeSetInfo.UaNamespace && key.StartsWith("node:", StringComparison.Ordinal)
               && !key.StartsWith("node:nsu=", StringComparison.Ordinal) ? "node:".Length : -1;
    }

    /// <summary>A NodeId as the comparison writes it ("nsu=uri;i=1", the base model's bare) of the model's own namespace.</summary>
    public static bool IsOwn(string nodeId, string modelUri) =>
        nodeId.StartsWith($"nsu={modelUri};", StringComparison.Ordinal)
        || (modelUri == OpcUaAml.NodeSets.NodeSetInfo.UaNamespace && !nodeId.StartsWith("nsu=", StringComparison.Ordinal));

    /// <summary>
    /// The criteria for a round trip. <paramref name="aml"/> is the AML in
    /// between; without one (the null round trip) no loss is put down to the
    /// way into AML.
    /// </summary>
    public static IReadOnlyList<Criterion> Analyze(XDocument original, XElement? aml, XDocument roundtrip, string modelUri)
    {
        aml ??= new XElement(XName.Get("CAEXFile", "http://www.dke.de/CAEX"));
        var attribute = aml.HasElements;
        var inAml = AnnexAInverse.NodeIdsIn(aml);
        var carried = AnnexAInverse.CarriedReferences(aml);
        var comparer = new NodeSetComparer();
        var left = comparer.Flatten(original);
        var right = comparer.Flatten(roundtrip);
        var withValues = AnnexAInverse.NodesWithValues(aml);
        var withValueAttributes = AnnexAInverse.NodesWithValueAttributes(aml);
        var withDescriptions = AnnexAInverse.NodesWithAttribute(aml, "Description");
        // A structure's fields each carry a StructureFieldDefinition, one level below the type.
        var withDefinitions = AnnexAInverse.NodesWithAttribute(aml, "EnumFieldDefinition", "OptionSetFieldDefinition", "EnumStrings")
            .Concat(aml.Descendants(aml.Name.Namespace + "Attribute")
                .Where(a => (string?)a.Attribute("Name") == "StructureFieldDefinition" && a.Parent?.Parent != null)
                .Select(a => AnnexAInverse.NodeIdsIn(a.Parent!.Parent!).FirstOrDefault())
                .OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        // Attributes Opc2Aml writes for some nodes only: no ArrayDimensions for a VariableType,
        // and the OPC Foundation's libraries (Opc2Aml 1.2.9336) no ValueRank for a VariableType
        // and no IsAbstract for a DataType. What the element does not have was not carried.
        var withAttribute = new[] { "ArrayDimensions", "ValueRank", "IsAbstract" }
            .ToDictionary(n => "/@" + n, n => AnnexAInverse.NodesWithAttribute(aml, n), StringComparer.Ordinal);
        // A structure whose fields the AML does not all carry: a field called NodeId meets the
        // class's NodeId attribute and Opc2Aml leaves it out (UA i=382, i=598); the fields after
        // it then compare at other positions.
        var amlFields = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var definition in aml.Descendants(aml.Name.Namespace + "Attribute").Where(a => (string?)a.Attribute("Name") == "StructureFieldDefinition"))
            if (definition.Parent?.Parent is { } type && AnnexAInverse.NodeIdsIn(type).FirstOrDefault() is { } typeId)
            {
                if (!amlFields.TryGetValue(typeId, out var names)) amlFields[typeId] = names = new HashSet<string>(StringComparer.Ordinal);
                names.Add((string?)definition.Parent.Attribute("Name") ?? "");
            }
        var fieldsLeftOut = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in left)
        {
            var at = key.IndexOf("/definition/field[", StringComparison.Ordinal);
            if (at < 5) continue;
            var typeNode = key[5..at];
            if (amlFields.TryGetValue(typeNode, out var names) && !names.Contains(value.Split(' ')[0])) fieldsLeftOut.Add(typeNode);
        }
        var totals = Kinds.Select(k => (k.Name, Total: 0, Kept: 0, Lost: new List<string>(), NotInAml: 0)).ToArray();

        foreach (var (key, value) in left)
        {
            var own = OwnPrefix(key, modelUri);
            if (own < 0) continue;
            // String NodeIds may hold slashes themselves; the fact starts at a known marker.
            var slash = new[] { "/@", "/ref:", "/definition" }.Select(m => key.IndexOf(m, own, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
            var node = slash < 0 ? key[5..] : key[5..slash];
            var suffix = slash < 0 ? "" : key[slash..];
            // A repeated fact ("#2") belongs to the kind of its first occurrence.
            var hash = suffix.IndexOf('#');
            var kindKey = hash < 0 ? suffix : suffix[..hash];
            var i = Array.FindIndex(Kinds, k => k.Matches(kindKey));
            if (i < 0) continue;
            var kept = right.TryGetValue(key, out var other) && other == value;
            totals[i].Total++;
            if (kept) { totals[i].Kept++; continue; }
            // A reference to a node the AML does not carry (an encoding, a dictionary) was lost on the way in as well.
            var arrow = kindKey.StartsWith("/ref:", StringComparison.Ordinal) ? kindKey.IndexOfAny(new[] { '>', '<' }) : -1;
            var target = arrow < 0 ? null : kindKey[(arrow + 1)..];
            var refType = arrow < 0 ? null : kindKey[5..arrow];
            // A reference whose type appears on neither end in the AML was not carried either.
            var notCarried = refType != null && !carried.Contains($"{node}|{refType}") && !carried.Contains($"{target}|{refType}");
            // Annex A writes an empty Value attribute for no value, an empty one and a matrix alike.
            var emptyValue = (kindKey == "/@Value" && !withValues.Contains(node))
                             // The DataType of a VariableType is the type of its Value attribute; without one it is lost.
                             || (kindKey == "/@DataType" && !withValueAttributes.Contains(node))
                             // Annex A writes no Description, or no field definitions, for some DataTypes.
                             || (kindKey == "/@Description" && !withDescriptions.Contains(node))
                             || (kindKey.StartsWith("/definition", StringComparison.Ordinal) && !withDefinitions.Contains(node))
                             || (kindKey.StartsWith("/definition/field", StringComparison.Ordinal) && fieldsLeftOut.Contains(node))
                             || (withAttribute.TryGetValue(kindKey, out var nodes) && !nodes.Contains(node))
                             // A field that only lost its description: Annex A keeps none for option bits.
                             || (kindKey.StartsWith("/definition/field", StringComparison.Ordinal) && other != null
                                 && System.Text.RegularExpressions.Regex.Replace(value, " description=.*$", "") == other);
            if (attribute && (!inAml.Contains(node) || notCarried || emptyValue || (target != null && target.StartsWith("nsu=", StringComparison.Ordinal) && !inAml.Contains(target)))) { totals[i].NotInAml++; continue; }
            totals[i].Lost.Add(key[5..] + (value.Length > 0 && value.Length < 80 ? $" ({value})" : ""));
        }
        // The examples list what the inverse lost; the note counts what never reached the AML.
        return totals.Select((t, i) =>
        {
            var notes = new List<string>();
            if (t.NotInAml > 0) notes.Add($"{t.NotInAml} of the lost were lost on the way into AML (Annex A)");
            if (t.Lost.Count > 0 && Kinds[i].Known is { } known) notes.Add(known);
            return new Criterion(t.Name, t.Total, t.Kept, t.Lost, notes.Count == 0 ? null : string.Join("; ", notes));
        }).ToList();
    }
}
