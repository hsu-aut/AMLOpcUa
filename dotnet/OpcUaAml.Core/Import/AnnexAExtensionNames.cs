// The optional additions to OPC 10000-83 Annex A by name (docs/roundtrip.md, "Additions to Annex A").
//
// Annex A has no place for some of what a NodeSet holds. Each addition carries
// one such kind in the AdditionalInformation of the CAEX elements Annex A
// derives from a node: an element OpcUaNodeInfo in a namespace of its own, one
// child per addition (the Documentation of a node, the encodings of a DataType
// on its AttributeType, the Value of a Variable where the AML holds none of it,
// the Descriptions of a node where the AML does not hold them). What no element stands for (the type dictionaries) goes
// into the AdditionalInformation of the model's library the same way, in an
// element OpcUaModelInfo. A reader that does not know an addition passes it by.
// The converter (Opc2Aml, patch 0026 and later) writes an addition only when
// it is switched on, and records which it wrote (patch 0031); the inverse reads
// it only then, and only where the document records it; off, both do what
// they did before. The names are the ones the command line takes. Planned
// additions are named here already, so the command line can say they are not
// built yet instead of calling them unknown.

using MarkdownProcessor;

namespace OpcUaAml.Import;

public static class AnnexAExtensionNames
{
    /// <summary>The namespace of the OpcUaNodeInfo and OpcUaModelInfo elements in an AdditionalInformation.</summary>
    public const string NodeInfoNamespace = NodeSetToAML.NodeInfoNamespace;

    /// <summary>The additions that are built, by their name.</summary>
    private static readonly (string Name, AnnexAExtensions Value)[] Built =
    {
        ("documentation", AnnexAExtensions.Documentation),
        ("type-dictionaries", AnnexAExtensions.TypeDictionaries),
        ("encodings", AnnexAExtensions.Encodings),
        ("value-states", AnnexAExtensions.ValueStates),
        ("descriptions", AnnexAExtensions.Descriptions),
    };

    /// <summary>The additions that are planned, in the order they are meant to be built.</summary>
    private static readonly string[] Planned = Array.Empty<string>();

    /// <summary>Every name the command line knows, built or planned.</summary>
    public static IReadOnlyList<string> All { get; } = Built.Select(b => b.Name).Concat(Planned).ToList();

    /// <summary>Every addition that is built, as the plugin's switch Additions to Annex A asks for them.</summary>
    public static AnnexAExtensions Every { get; } = Built.Aggregate(AnnexAExtensions.None, (all, b) => all | b.Value);

    /// <summary>
    /// The additions named in <paramref name="values"/>: each value one name or
    /// several separated by commas, case and spaces ignored.
    /// </summary>
    /// <exception cref="ArgumentException">A name is unknown, or names an addition that is not built yet.</exception>
    public static AnnexAExtensions Parse(IEnumerable<string> values)
    {
        var result = AnnexAExtensions.None;
        foreach (var name in values.SelectMany(v => v.Split(',')).Select(n => n.Trim().ToLowerInvariant()).Where(n => n.Length > 0))
        {
            var built = Built.FirstOrDefault(b => b.Name == name);
            if (built.Name != null) result |= built.Value;
            else if (Planned.Contains(name)) throw new ArgumentException($"The addition '{name}' is planned but not built yet.");
            else throw new ArgumentException($"Unknown addition '{name}'. Known: {string.Join(", ", All)}.");
        }
        return result;
    }

    /// <summary>The names of the additions in <paramref name="extensions"/>, separated by commas; "" for none.</summary>
    public static string Format(AnnexAExtensions extensions) =>
        string.Join(",", Built.Where(b => (extensions & b.Value) != 0).Select(b => b.Name));
}
