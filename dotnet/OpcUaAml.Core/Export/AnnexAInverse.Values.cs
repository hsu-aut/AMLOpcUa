// The inverse of Annex A: the values of variables, from built-in types to
// structures, enumerations, option sets and arguments.

using System.Globalization;
using System.Xml.Linq;
using OpcUaAml.Addressing;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Export;

public static partial class AnnexAInverse
{
    private sealed partial class Writer
    {
        // ── attributes of variables ─────────────────────────────────────────

        private void VariableAttributes(XElement node, XElement e)
        {
            var value = Attr(e, "Value");
            var (dataType, list) = value == null ? (null, false) : DataTypeOf(value);
            if (dataType != null && !(dataType.NamespaceUri == UaUri && dataType.Identifier == "24"))
                node.Add(new XAttribute("DataType", Text(dataType)));
            var valueRank = Value(e, "ValueRank");
            if (valueRank != null && valueRank != "-1") node.Add(new XAttribute("ValueRank", valueRank));
            if (Dimensions(Attr(e, "ArrayDimensions")) is { Length: > 0 } dims)
                node.Add(new XAttribute("ArrayDimensions", dims));
            if (value != null && Referenced(e, value) is { } target)
                node.Add(new XElement(Ua + "Value", new XElement(Types + "NodeId", new XElement(Types + "Identifier", Text(Assign(target))))));
            else if (value != null && ValueXml(value) is { } xml) node.Add(new XElement(Ua + "Value", xml));
            ExtendValue(node, e);
        }

        /// <summary>
        /// The element a property of DataType NodeId names by ID (refNode, as an
        /// alarm's InputNode does): its value is the NodeId that element gets in
        /// this export, whatever the document wrote, since an element of one's own
        /// model gets its NodeId only here.
        /// </summary>
        private XElement? Referenced(XElement e, XElement value)
        {
            if (((string?)value.Attribute("RefAttributeType"))?.EndsWith("[NodeId]", StringComparison.Ordinal) != true) return null;
            var reference = e.Elements(_caex + "Attribute").FirstOrDefault(a => Name(a) == OpcUaAml.Links.Vdi3682Links.RefNode);
            if ((string?)reference?.Element(_caex + "Value") is not { Length: > 0 } id) return null;
            _byId ??= _root.Descendants(_caex + "InternalElement").Where(x => x.Attribute("ID") != null)
                .GroupBy(x => (string)x.Attribute("ID")!).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return _byId.GetValueOrDefault(id);
        }

        private Dictionary<string, XElement>? _byId;

        /// <summary>The DataType of an attribute: its RefAttributeType; for a "ListOf" helper type, the element type.</summary>
        private (UaNodeAddress? Type, bool List) DataTypeOf(XElement attribute)
        {
            var path = (string?)attribute.Attribute("RefAttributeType");
            var type = Resolve(path);
            if (type != null && NodeIdOf(type) is { } id) return (id, false);
            if (type != null && Name(type).StartsWith("ListOf", StringComparison.Ordinal))
            {
                var elementPath = $"[{_libraryOf[type]}]/[{Name(type)[6..]}]";
                if (Resolve(elementPath) is { } element && NodeIdOf(element) is { } elementId) return (elementId, true);
            }
            return (null, false);
        }

        /// <summary>
        /// The Value element's content for the values Annex A writes plainly:
        /// built-in types and types derived from them, enumerations (Annex A
        /// writes the name, OPC UA the number), lists of these, and arguments.
        /// </summary>
        private XElement? ValueXml(XElement value)
        {
            var path = (string?)value.Attribute("RefAttributeType") ?? "";
            var typeName = path.Split('/').LastOrDefault()?.Trim('[', ']') ?? "";
            var isList = typeName.StartsWith("ListOf", StringComparison.Ordinal);
            var element = isList ? typeName[6..] : typeName;
            var items = isList ? value.Elements(_caex + "Attribute").ToList() : new List<XElement> { value };
            // Opc2Aml patch 0025: an empty array is its ListOf attribute with an empty
            // Value and no items; without the Value element it is no value.
            var emptyList = isList && items.Count == 0 && value.Element(_caex + "Value") != null;
            // A list of BaseDataType whose items carry their own types: the list a
            // NodeSet gives a Variable of scalar BaseDataType (AML Libraries: a
            // ListOfExtensionObject of Arguments), written as a list since Opc2Aml
            // patch 0015 takes the form from the value.
            if (isList && element == "BaseDataType" && items.Count > 0)
            {
                var own = items.Select(ItemOfItsOwnType).ToList();
                if (own.Any(x => x == null)) return null;
                return own.All(x => x!.Name == Types + "ExtensionObject")
                    ? new XElement(Types + "ListOfExtensionObject", own)
                    : new XElement(Types + "ListOfVariant", own.Select(x => new XElement(Types + "Variant", x)));
            }
            if (element == "Argument")
            {
                if (emptyList) return new XElement(Types + "ListOfExtensionObject");
                if (!isList || items.Count == 0) return null;
                return new XElement(Types + "ListOfExtensionObject", items.Select(Argument));
            }
            var elementType = Resolve(isList ? path.Replace("[" + typeName + "]", "[" + element + "]") : path);
            var enumValues = elementType == null ? null : EnumValues(elementType);
            var builtIn = enumValues != null ? "Int32" : BuiltIn.Contains(element) ? element : elementType == null ? null : BuiltInOf(elementType);
            if (elementType != null && builtIn != null && OptionBits(elementType) is { } bits)
            {
                var numbers = items.Select(i => new XElement(Types + Base(builtIn), OptionSetNumber(i, bits))).ToList();
                if (emptyList) return new XElement(Types + $"ListOf{Base(builtIn)}");
                return numbers.Count == 0 ? null : isList ? new XElement(Types + $"ListOf{Base(builtIn)}", numbers) : numbers[0];
            }
            if (builtIn == null)
            {
                if (elementType == null || !IsStructure(elementType)) return null;
                if (emptyList) return new XElement(Types + "ListOfExtensionObject");
                var objects = items.Select(i => StructureObject(i, elementType)).ToList();
                if (objects.Count == 0 || objects.Any(o => o == null)) return null;
                return isList ? new XElement(Types + "ListOfExtensionObject", objects) : objects[0];
            }
            if (emptyList) return new XElement(Types + $"ListOf{Base(builtIn)}");
            var encoded = items.Select(i => enumValues != null ? EnumScalar(i, enumValues) : Scalar(builtIn, i)).ToList();
            if (encoded.Any(x => x == null) || encoded.Count == 0) return null;
            return isList ? new XElement(Types + $"ListOf{Base(builtIn)}", encoded) : encoded[0];
        }

        /// <summary>An item of a BaseDataType list, by the type its attribute names.</summary>
        private XElement? ItemOfItsOwnType(XElement item)
        {
            var typeName = ((string?)item.Attribute("RefAttributeType") ?? "").Split('/').LastOrDefault()?.Trim('[', ']') ?? "";
            if (typeName == "Argument") return Argument(item);
            return typeName is "" or "BaseDataType" or "ListOfBaseDataType" ? null : ValueXml(item);
        }

        /// <summary>The built-in type a DataType of the base model derives from (NumericRange → String).</summary>
        private string? BuiltInOf(XElement type)
        {
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType")))
                if (_libraryOf.GetValueOrDefault(t) == "ATL_" + UaUri && BuiltIn.Contains(Name(t))) return Name(t);
            return null;
        }

        /// <summary>An enumeration's values by name, from its EnumFieldDefinition or EnumStrings; null for other types.</summary>
        private Dictionary<string, string>? EnumValues(XElement type)
        {
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType")))
            {
                if (Attr(t, "EnumFieldDefinition") is { } fields)
                    return fields.Elements(_caex + "Attribute").ToDictionary(f => Name(f), f => Value(f, "Value") ?? "0", StringComparer.Ordinal);
                if (Attr(t, "EnumStrings") is { } strings)
                    return strings.Elements(_caex + "Attribute").Where(a => Name(a) != "NodeId")
                        .Select((a, i) => ((string?)a.Element(_caex + "Value") ?? "", i.ToString(CultureInfo.InvariantCulture)))
                        .GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().Item2, StringComparer.Ordinal);
            }
            return null;
        }

        /// <summary>
        /// A structure value as an ExtensionObject in the XML encoding. Annex A
        /// writes the fields as nested attributes; the TypeId is the encoding this
        /// export gave the DataType, or the fixed one of a bundled model (UA, DI);
        /// structures of other models are left out. A structure with optional fields
        /// gets its EncodingMask from the optional fields that hold a value in the AML
        /// (OPC 10000-6, 5.3.6); unions need a switch Annex A does not keep and are left out.
        /// </summary>
        private XElement? StructureObject(XElement item, XElement type)
        {
            if (NodeIdOf(type) is not { } typeId) return null;
            if (!_xmlEncoding.TryGetValue(typeId.ToString(), out var encoding) && !(_options.UseBundledEncodings && BundledEncodings.Value.TryGetValue(typeId.ToString(), out encoding))) return null;
            if (!item.Elements(_caex + "Attribute").Any()) return null;
            // Opc2Aml gives the Value attribute of every structure variable the fields of
            // its type, with a value or not; fields without any value are the skeleton of
            // a variable that has none (n2-diagnosis: written as a value, read back as 0).
            if (!item.Descendants(_caex + "Value").Any()) return null;
            if (StructureBody(item, type, Name(type)) is not { } body) return null;
            return new XElement(Types + "ExtensionObject",
                new XElement(Types + "TypeId", new XElement(Types + "Identifier", Text(encoding))),
                new XElement(Types + "Body", body));
        }

        private XElement? StructureBody(XElement item, XElement type, string elementName)
        {
            if (HasUnionBase(type)) return null;
            var uri = NodeIdOf(type)?.NamespaceUri ?? _ns;
            var ns = uri == UaUri ? Types : XNamespace.Get(uri + "Types.xsd");
            var body = new XElement(ns + XmlName(elementName));
            // OPC 10000-6, 5.3.6: the EncodingMask first, one bit per optional field in the
            // order of the definition, then only the fields present. Annex A keeps no mask;
            // an optional field is present when it holds a value in the AML.
            var optional = OptionalFields(type);
            if (optional.Count > 32) return null;
            uint mask = 0;
            foreach (var field in FieldsInOrder(item, type))
            {
                var path = (string?)field.Attribute("RefAttributeType") ?? "";
                var typeName = path.Split('/').LastOrDefault()?.Trim('[', ']') ?? "";
                var isList = typeName.StartsWith("ListOf", StringComparison.Ordinal);
                var element = isList ? typeName[6..] : typeName;
                var fieldType = Resolve(isList ? path.Replace("[" + typeName + "]", "[" + element + "]") : path);
                if (optional.IndexOf(Name(field)) is var bit and >= 0)
                {
                    if (!field.Descendants(_caex + "Value").Any()) continue;
                    mask |= 1u << bit;
                }
                if (field.Elements(_caex + "Attribute").Any() && AllowsSubTypes(type, Name(field)))
                {
                    // Annex A keeps no subtype: the value is written as one of the field's own DataType.
                    if (isList || SubTypeField(field, fieldType, ns + XmlName(Name(field))) is not { } extension) return null;
                    body.Add(extension);
                    continue;
                }
                if (isList)
                {
                    // The field is an element of the structure's namespace; its items are
                    // those of ListOf<type>, which the namespace of the item type defines:
                    // built-in types and the base model's in the UA Types namespace.
                    var list = new XElement(ns + XmlName(Name(field)));
                    var itemNamespace = BuiltIn.Contains(element) || fieldType == null || NodeIdOf(fieldType)?.NamespaceUri is not { } itemUri || itemUri == UaUri
                        ? Types : XNamespace.Get(itemUri + "Types.xsd");
                    foreach (var i in field.Elements(_caex + "Attribute"))
                    {
                        if (FieldValue(i, element, fieldType, itemNamespace + XmlName(element)) is not { } encoded) return null;
                        list.Add(encoded);
                    }
                    body.Add(list);
                }
                // A number, Boolean, date or Guid without a value is left out: an empty element
                // is not one in the XML encoding, and a field left out is read as its default.
                else if (IsEmptyNonText(field, element, fieldType)) continue;
                else if (FieldValue(field, element, fieldType, ns + XmlName(Name(field))) is { } encoded) body.Add(encoded);
                else return null;
            }
            if (optional.Count > 0) body.AddFirst(new XElement(ns + "EncodingMask", mask.ToString(CultureInfo.InvariantCulture)));
            return body;
        }

        /// <summary>The optional fields of a structure DataType, base structure first: the bits of its EncodingMask.</summary>
        private List<string> OptionalFields(XElement type)
        {
            var chain = new List<XElement>();
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType"))) chain.Add(t);
            var fields = new List<string>();
            for (var i = chain.Count - 1; i >= 0; i--)
                foreach (var definition in chain[i].Elements(_caex + "Attribute").Where(a => Attr(a, "StructureFieldDefinition") != null))
                    if (!fields.Contains(Name(definition)) && Value(Attr(definition, "StructureFieldDefinition"), "IsOptional") == "true") fields.Add(Name(definition));
            return fields;
        }

        /// <summary>
        /// A field that allows subtypes, as the ExtensionObject the XML encoding writes
        /// for it: the TypeId of the XML encoding of the field's DataType, then its body.
        /// </summary>
        private XElement? SubTypeField(XElement field, XElement? fieldType, XName name)
        {
            if (fieldType == null || !IsStructure(fieldType) || NodeIdOf(fieldType) is not { } typeId) return null;
            if (!_xmlEncoding.TryGetValue(typeId.ToString(), out var encoding) && !(_options.UseBundledEncodings && BundledEncodings.Value.TryGetValue(typeId.ToString(), out encoding))) return null;
            if (StructureBody(field, fieldType, Name(fieldType)) is not { } body) return null;
            return new XElement(name,
                new XElement(Types + "TypeId", new XElement(Types + "Identifier", Text(encoding))),
                new XElement(Types + "Body", body));
        }

        /// <summary>
        /// The fields of a structure value in the order of the XML encoding: the
        /// fields of the base structure first, down the DataType chain, each in
        /// the order of its definition. Opc2Aml writes a value's own fields
        /// before the inherited ones. A field no definition names stays at the end.
        /// </summary>
        private IEnumerable<XElement> FieldsInOrder(XElement item, XElement type)
        {
            var chain = new List<XElement>();
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType"))) chain.Add(t);
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = chain.Count - 1; i >= 0; i--)
                foreach (var definition in chain[i].Elements(_caex + "Attribute").Where(a => Attr(a, "StructureFieldDefinition") != null))
                    order.TryAdd(Name(definition), order.Count);
            // OrderBy is stable: fields of one rank keep the order they have.
            return item.Elements(_caex + "Attribute").OrderBy(f => order.TryGetValue(Name(f), out var rank) ? rank : int.MaxValue).ToList();
        }

        private static readonly HashSet<string> NonText = new(StringComparer.Ordinal)
        {
            "Boolean", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Float", "Double",
            "DateTime", "Guid", "Duration", "UtcTime",
        };

        /// <summary>A field of a built-in type other than text, with no value and nothing below it.</summary>
        private bool IsEmptyNonText(XElement field, string typeName, XElement? type)
        {
            if (!string.IsNullOrEmpty((string?)field.Element(_caex + "Value")) || field.Elements(_caex + "Attribute").Any()) return false;
            if (type != null && (EnumValues(type) != null || OptionBits(type) != null)) return false;
            var builtIn = BuiltIn.Contains(typeName) ? typeName : type == null ? null : BuiltInOf(type);
            return builtIn != null && NonText.Contains(builtIn);
        }

        /// <summary>One field or list item: built-in, enumeration ("Name_Value"), or a nested structure.</summary>
        private XElement? FieldValue(XElement a, string typeName, XElement? type, XName name)
        {
            var text = (string?)a.Element(_caex + "Value");
            if (type != null && EnumValues(type) is { } values)
                return new XElement(name, text == null ? "" : EnumText(text, values));
            var builtIn = BuiltIn.Contains(typeName) ? typeName : type == null ? null : BuiltInOf(type);
            if (type != null && builtIn != null && OptionBits(type) is { } bits)
                return new XElement(name, OptionSetNumber(a, bits));
            if (builtIn != null)
            {
                // Annex A leaves empty strings out; an empty element says the same.
                if (Scalar(builtIn, a) is not { } scalar) return new XElement(name);
                scalar.Name = name;
                return scalar;
            }
            if (type == null || !IsStructure(type)) return null;
            return StructureBody(a, type, name.LocalName) is { } body ? new XElement(name, body.Elements()) : null;
        }

        /// <summary>The bit of each option of an option set DataType; null for other types.</summary>
        private Dictionary<string, int>? OptionBits(XElement type)
        {
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType")))
                if (Attr(t, "OptionSetFieldDefinition") is { } fields)
                    return fields.Elements(_caex + "Attribute").GroupBy(Name)
                        .ToDictionary(g => g.Key, g => int.TryParse(Value(g.First(), "Value"), out var bit) ? bit : 0, StringComparer.Ordinal);
            return null;
        }

        /// <summary>Annex A writes an option set value as one boolean per option; unset options carry no value.</summary>
        private string OptionSetNumber(XElement a, Dictionary<string, int> bits)
        {
            if ((string?)a.Element(_caex + "Value") is { Length: > 0 } plain && ulong.TryParse(plain, out _)) return plain;
            ulong number = 0;
            foreach (var option in a.Elements(_caex + "Attribute"))
                if ((string?)option.Element(_caex + "Value") == "true" && bits.TryGetValue(Name(option), out var bit) && bit is >= 0 and < 64)
                    number |= 1UL << bit;
            return number.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A type or field name as an XML element name. The XML encoding spells the
        /// base model's 3D types out (ThreeDFrame); other invalid names are escaped.
        /// </summary>
        private static string XmlName(string name)
        {
            if (name.StartsWith("3D", StringComparison.Ordinal)) name = "ThreeD" + name[2..];
            return System.Xml.XmlConvert.EncodeLocalName(name);
        }

        private static string EnumText(string text, Dictionary<string, string> values)
        {
            if (values.TryGetValue(text, out var number)) return $"{text}_{number}";
            if (int.TryParse(text, out _) && values.FirstOrDefault(v => v.Value == text).Key is { } byNumber) return $"{byNumber}_{text}";
            return text;
        }

        /// <summary>
        /// A field that allows subtypes holds ExtensionObjects whose type Annex A
        /// does not keep; it can only be written while it is empty.
        /// </summary>
        private bool AllowsSubTypes(XElement type, string field)
        {
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType")))
                if (t.Elements(_caex + "Attribute").FirstOrDefault(f => Name(f) == field) is { } definition)
                    return AllowSubTypes(Attr(definition, "StructureFieldDefinition"));
            return false;
        }

        private bool HasUnionBase(XElement type)
        {
            var seen = new HashSet<XElement>();
            for (var t = type; t != null && seen.Add(t); t = Resolve((string?)t.Attribute("RefAttributeType")))
                if (NodeIdOf(t) is { NamespaceUri: UaUri, Identifier: "12756" }) return true;
            return false;
        }

        /// <summary>
        /// An ArrayDimensions list attribute as the comma separated NodeSet form.
        /// Opc2Aml 1.2.9336, which made the libraries the OPC Foundation publishes,
        /// writes the list into every StructureFieldDefinition with one UInt32 and
        /// no value; an item without a value is that placeholder, not a dimension,
        /// and a list of placeholders only is no ArrayDimensions.
        /// </summary>
        private string? Dimensions(XElement? list)
        {
            if (list == null) return null;
            var items = list.Elements(_caex + "Attribute").Select(d => (string?)d.Element(_caex + "Value")).ToList();
            if (items.Count == 0) return (string?)list.Element(_caex + "Value");
            return items.All(v => v == null) ? null : string.Join(",", items.Select(v => v ?? "0"));
        }

        /// <summary>The field flag; Opc2Aml 1.2.9336 spells it AllowSubtypes, ours AllowSubTypes.</summary>
        private bool AllowSubTypes(XElement? definition) =>
            Value(definition, "AllowSubTypes") == "true" || Value(definition, "AllowSubtypes") == "true";

        /// <summary>
        /// The type of a field Annex A gives a class of the meta model instead of
        /// its DataType: a BuiltInType field (Byte, OPC 10000-83 A.3.6), an
        /// AttributeId field (IntegerId) and RelativePathElement's ReferenceTypeId
        /// (ExplicitNodeId for a NodeId), all in the base model.
        /// </summary>
        private static UaNodeAddress? MetaModelFieldType(XElement field) =>
            ((string?)field.Attribute("RefAttributeType") is { } path ? PathKey(path) : null) switch
            {
                "ATL_OpcAmlMetaModel/BuiltInType" => UaId(3),
                "ATL_OpcAmlMetaModel/AttributeId" => UaId(288),
                "ATL_OpcAmlMetaModel/ExplicitNodeId" => UaId(17),
                _ => null,
            };

        private XElement? EnumScalar(XElement attribute, Dictionary<string, string> values)
        {
            var text = (string?)attribute.Element(_caex + "Value");
            if (text == null) return null;
            // A name, or "Name_Value" as the XML encoding writes enumerations.
            if (values.TryGetValue(text, out var number)) return new XElement(Types + "Int32", number);
            var underscore = text.LastIndexOf('_');
            if (underscore > 0 && int.TryParse(text[(underscore + 1)..], out _)) return new XElement(Types + "Int32", text[(underscore + 1)..]);
            return int.TryParse(text, out _) ? new XElement(Types + "Int32", text) : null;
        }

        private static string Base(string element) => element switch { "Duration" => "Double", "UtcTime" => "DateTime", _ => element };

        private XElement? Scalar(string type, XElement attribute)
        {
            var text = (string?)attribute.Element(_caex + "Value");
            var name = Types + Base(type);
            switch (type)
            {
                case "NodeId" or "ExpandedNodeId":
                    // Annex A writes a NodeId value as a NodeId attribute (RootNodeId, NamespaceUri, identifier).
                    return ReadNodeId(attribute) is { } nodeId ? new XElement(name, new XElement(Types + "Identifier", Text(nodeId))) : null;
                case "LocalizedText":
                {
                    // Annex A writes the locale as a LocalizedAttribute named after it.
                    var locale = attribute.Elements(_caex + "Attribute")
                        .FirstOrDefault(a => ((string?)a.Attribute("RefAttributeType"))?.EndsWith("LocalizedAttribute", StringComparison.Ordinal) == true);
                    if (text == null) return null;
                    return new XElement(name,
                        locale == null ? null : new XElement(Types + "Locale", Name(locale)),
                        new XElement(Types + "Text", text));
                }
                case "QualifiedName":
                    var uri = Value(attribute, "NamespaceUri");
                    var qn = Value(attribute, "Name");
                    return qn == null ? null : new XElement(name, new XElement(Types + "NamespaceIndex", uri == null ? 0 : IndexOf(uri)), new XElement(Types + "Name", qn));
                case "Guid":
                    return text == null ? null : new XElement(name, new XElement(Types + "String", text));
                case "DateTime" or "UtcTime":
                    // OPC UA times are UTC. Opc2Aml before patch 0034 wrote them with the local
                    // offset but the UTC clock time (00:00:00+01:00 for 00:00:00Z), and documents
                    // converted then hold that; the clock time counts. Patch 0034 writes UTC.
                    // Fractions of a second stay; a whole second is written without one.
                    if (text == null) return null;
                    return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)
                        ? new XElement(name, dto.DateTime.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + "Z")
                        : new XElement(name, text);
                default:
                    return text == null ? null : new XElement(name, text);
            }
        }

        private XElement Argument(XElement a)
        {
            var dataType = Attr(a, "DataType") is { } dt ? ReadNodeId(dt) : null;
            var dims = Attr(a, "ArrayDimensions")?.Elements(_caex + "Attribute").Select(d => (string?)d.Element(_caex + "Value") ?? "0").ToList() ?? new List<string>();
            var description = LocalizedTexts(a, "Description").FirstOrDefault();
            return new XElement(Types + "ExtensionObject",
                new XElement(Types + "TypeId", new XElement(Types + "Identifier", "i=297")),
                new XElement(Types + "Body", new XElement(Types + "Argument",
                    new XElement(Types + "Name", Value(a, "Name") ?? ""),
                    new XElement(Types + "DataType", new XElement(Types + "Identifier", dataType == null ? "i=24" : Text(dataType))),
                    new XElement(Types + "ValueRank", Value(a, "ValueRank") ?? "-1"),
                    new XElement(Types + "ArrayDimensions", dims.Select(d => new XElement(Types + "UInt32", d))),
                    string.IsNullOrEmpty(description.Text) ? null : LocalizedValue(Types + "Description", description))));
        }
    }
}
