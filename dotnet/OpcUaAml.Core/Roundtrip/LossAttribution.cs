// Why a lost fact of chain C was lost on the way into AML (Annex A) and not by the
// inverse: one decision for InverseAnalysis.Analyze, which counts it, and for the
// measurement's dump of every lost fact, which prints it.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpcUaAml.Export;

namespace OpcUaAml.Roundtrip;

public sealed class LossAttribution
{
    private readonly bool _attribute;
    private readonly IReadOnlySet<string> _inAml;
    private readonly IReadOnlySet<string> _carried;
    private readonly IReadOnlySet<string> _withValues;
    private readonly IReadOnlySet<string> _emptyValuesOnly;
    private readonly IReadOnlySet<string> _withValueAttributes;
    private readonly IReadOnlySet<string> _withDescriptions;
    private readonly HashSet<string> _withDefinitions;
    private readonly Dictionary<string, IReadOnlySet<string>> _withAttribute;
    private readonly HashSet<string> _fieldsLeftOut = new(StringComparer.Ordinal);
    private readonly IReadOnlySet<string> _withDisplayName;

    /// <param name="aml">The AML in between; null or empty for the null round trip, where no loss is put down to the way into AML.</param>
    /// <param name="original">The facts of the original, <see cref="Compare.NodeSetComparer.Flatten"/>.</param>
    public LossAttribution(XElement? aml, IReadOnlyDictionary<string, string> original)
    {
        aml ??= new XElement(XName.Get("CAEXFile", "http://www.dke.de/CAEX"));
        _attribute = aml.HasElements;
        _inAml = AnnexAInverse.NodeIdsIn(aml);
        _carried = AnnexAInverse.CarriedReferences(aml);
        _withValues = AnnexAInverse.NodesWithValues(aml);
        _emptyValuesOnly = AnnexAInverse.NodesWithEmptyValuesOnly(aml);
        _withValueAttributes = AnnexAInverse.NodesWithValueAttributes(aml);
        _withDescriptions = AnnexAInverse.NodesWithAttribute(aml, "Description");
        _withDisplayName = AnnexAInverse.NodesWithAttribute(aml, "DisplayName");
        // A structure's fields each carry a StructureFieldDefinition, one level below the type.
        _withDefinitions = AnnexAInverse.NodesWithAttribute(aml, "EnumFieldDefinition", "OptionSetFieldDefinition", "EnumStrings")
            .Concat(aml.Descendants(aml.Name.Namespace + "Attribute")
                .Where(a => (string?)a.Attribute("Name") == "StructureFieldDefinition" && a.Parent?.Parent != null)
                .Select(a => AnnexAInverse.NodeIdsIn(a.Parent!.Parent!).FirstOrDefault())
                .OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        // Attributes Opc2Aml writes for some nodes only: no ArrayDimensions for a VariableType,
        // and the OPC Foundation's libraries (Opc2Aml 1.2.9336) no ValueRank for a VariableType
        // and no IsAbstract for a DataType. What the element does not have was not carried.
        _withAttribute = new[] { "ArrayDimensions", "ValueRank", "IsAbstract" }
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
        foreach (var (key, value) in original)
        {
            var at = key.IndexOf("/definition/field[", StringComparison.Ordinal);
            if (at < 5 || key.EndsWith("/locale", StringComparison.Ordinal)) continue;
            var typeNode = key[5..at];
            if (amlFields.TryGetValue(typeNode, out var names) && !names.Contains(value.Split(' ')[0])) _fieldsLeftOut.Add(typeNode);
        }
    }

    /// <summary>The NodeIds the AML holds, as the comparison writes them.</summary>
    public IReadOnlySet<string> NodeIdsInAml => _inAml;

    /// <summary>
    /// Why a lost fact was lost on the way into AML, or null when the inverse lost it.
    /// <paramref name="node"/> and <paramref name="kindKey"/> as <see cref="InverseAnalysis.Classify"/>
    /// gives them; <paramref name="roundtripValue"/> null when the round trip has no such fact.
    /// </summary>
    /// <summary>A value of the comparison that holds nothing: "String:;", an empty list, an empty LocalizedText, no value.</summary>
    private static bool EmptyValue(string value) =>
        Regex.IsMatch(value, @"^(\w+:;)?$") || Regex.IsMatch(value, @"^(ListOf\w+):<\1></>;$") || value == "LocalizedText:<LocalizedText></>;";

    public string? IntoAml(string node, string kindKey, string value, string? roundtripValue)
    {
        if (!_attribute) return null;
        // A reference to a node the AML does not carry (an encoding, a dictionary) was lost on the way in as well.
        var arrow = kindKey.StartsWith("/ref:", StringComparison.Ordinal) ? kindKey.IndexOfAny(new[] { '>', '<' }) : -1;
        var target = arrow < 0 ? null : kindKey[(arrow + 1)..];
        var refType = arrow < 0 ? null : kindKey[5..arrow];
        if (!_inAml.Contains(node)) return "node-not-in-aml";
        // A reference whose type appears on neither end in the AML was not carried either.
        if (refType != null && !_carried.Contains($"{node}|{refType}") && !_carried.Contains($"{target}|{refType}")) return "reftype-on-neither-end";
        // Opc2Aml writes an empty Value attribute for no value, a matrix and white space alike (an empty
        // value and an empty array as an empty Value element since patch 0025).
        if (kindKey is "/@Value" or "/@Value/locale" && !_withValues.Contains(node)) return "value-attribute-empty";
        // The AML holds an empty value where the original has another (white space alone, which Opc2Aml reads
        // as empty): lost on the way into AML as well.
        if (kindKey is "/@Value" or "/@Value/locale" && _emptyValuesOnly.Contains(node) && !EmptyValue(value)) return "value-attribute-empty";
        // So does an item of a list: Opc2Aml writes a String item of white space alone as an empty item, and the
        // inverse writes back what the AML holds. The value differs only in those items.
        if (kindKey == "/@Value" && roundtripValue != null && Regex.Replace(value, @"<String>\s+</>", "<String></>") == roundtripValue) return "value-attribute-empty";
        // The DataType of a VariableType is the type of its Value attribute; without one it is lost.
        if (kindKey == "/@DataType" && !_withValueAttributes.Contains(node)) return "no-value-attribute";
        // Annex A writes no Description, or no field definitions, for some DataTypes.
        if (kindKey is "/@Description" or "/@Description/locale" && !_withDescriptions.Contains(node)) return "no-description-attribute";
        if (kindKey.StartsWith("/definition", StringComparison.Ordinal) && !_withDefinitions.Contains(node)) return "no-field-definitions";
        // A field that only lost its description: Annex A keeps none for option bits.
        if (kindKey.StartsWith("/definition/field", StringComparison.Ordinal) && roundtripValue != null
            && Regex.Replace(value, " description=.*$", "") == roundtripValue) return "field-description-only";
        if (kindKey.StartsWith("/definition/field", StringComparison.Ordinal) && _fieldsLeftOut.Contains(node)) return "field-left-out";
        if (_withAttribute.TryGetValue(kindKey, out var nodes) && !nodes.Contains(node)) return $"no-{kindKey[2..].ToLowerInvariant()}-attribute";
        // Opc2Aml writes no DisplayName that is the BrowseName, also when it has a locale (Table A.5
        // asks for every DisplayName). The text comes back from the element's name, the locale not.
        if (kindKey == "/@DisplayName/locale" && !_withDisplayName.Contains(node)) return "no-displayname-attribute";
        if (target != null && target.StartsWith("nsu=", StringComparison.Ordinal) && !_inAml.Contains(target)) return "target-not-in-aml";
        return null;
    }
}
