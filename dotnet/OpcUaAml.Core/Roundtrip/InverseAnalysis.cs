// Chain C: an OPC UA NodeSet through OPC 10000-83 Annex A into AML and back
// out through the inverse of Annex A. Unlike chain A the result is meant to be
// the same model, so the analysis compares node by node: every fact of the
// original's own nodes (NodeSetComparer.Flatten) is either kept with the same
// value or lost. A lost fact of a node the AML does not carry at all was lost
// on the way in (Annex A); the others are the inverse's own share.
// Which loss was which is LossAttribution's decision.

using System.Xml.Linq;
using OpcUaAml.Compare;

namespace OpcUaAml.Roundtrip;

public static class InverseAnalysis
{
    // Known is what Annex A itself drops from nodes it does carry (found by
    // reading the AML); the inverse cannot bring it back.
    private static readonly (string Name, Func<string, bool> Matches, string? Known)[] Kinds =
    {
        ("Nodes present, with their node class", s => s == "", null),
        ("BrowseName kept", s => s == "/@BrowseName", null),
        // A LocalizedText's locale is a fact of its own ("/locale") in the criterion of its text.
        ("DisplayName kept", s => s is "/@DisplayName" or "/@DisplayName/locale", null),
        ("Description kept", s => s is "/@Description" or "/@Description/locale", null),
        ("ParentNodeId kept", s => s == "/@ParentNodeId", null),
        ("DataType kept", s => s == "/@DataType", null),
        ("ValueRank and ArrayDimensions kept", s => s is "/@ValueRank" or "/@ArrayDimensions", null),
        ("IsAbstract, Symmetric, InverseName kept", s => s is "/@IsAbstract" or "/@Symmetric" or "/@InverseName" or "/@InverseName/locale", null),
        ("MethodDeclarationId kept", s => s == "/@MethodDeclarationId", null),
        ("Values kept", s => s is "/@Value" or "/@Value/locale", null),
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
        // String NodeIds may hold slashes themselves; the fact starts at a known marker.
        var slash = new[] { "/@", "/ref:", "/definition" }.Select(m => key.IndexOf(m, own, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        // NodeSetComparer puts the counter of a repeated node ("#2") on the node, before the
        // marker; the fact after it carries none. A '#' there belongs to the fact, as in the
        // target of a reference to an IRDI NodeId ("s=0112/2///61360_7#CBA031#001").
        var node = slash < 0 ? key[5..] : key[5..slash];
        var kindKey = slash < 0 ? "" : key[slash..];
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
        var comparer = new NodeSetComparer();
        var left = comparer.Flatten(original);
        var right = comparer.Flatten(roundtrip);
        var attribution = new LossAttribution(aml, left);
        var totals = Kinds.Select(k => (k.Name, Total: 0, Kept: 0, Lost: new List<string>(), NotInAml: 0)).ToArray();

        foreach (var (key, value) in left)
        {
            if (Classify(key, modelUri) is not (var i, var node, var kindKey)) continue;
            var kept = right.TryGetValue(key, out var other) && other == value;
            totals[i].Total++;
            if (kept) { totals[i].Kept++; continue; }
            if (attribution.IntoAml(node, kindKey, value, other) != null) { totals[i].NotInAml++; continue; }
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
