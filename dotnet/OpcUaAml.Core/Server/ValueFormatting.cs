// Values as AML attributes hold them: text in the invariant culture, the
// lexical forms of XML Schema (true/false, ISO 8601 dates). An array is its
// elements separated by spaces, an element with a space or a quote in quotes,
// a quote in it doubled (as ValueEntry reads it back). A structure (an UDT of a
// PLC, a Range, an EUInformation) is written field by field, JSON-like:
// {"Running":true,"Mode":1,"LastCycleEnd":{"YEAR":2026,…}} (industry round P2b).

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using Opc.Ua.Client.ComplexTypes;

namespace OpcUaAml.Server;

public static class ValueFormatting
{
    /// <summary>What a structure shows whose type the server does not describe, so it could not be decoded.</summary>
    public const string Undecoded = "(structure not decoded)";

    public static string? ToAml(object? value) => value switch
    {
        null => null,
        string s => s,
        bool b => b ? "true" : "false",
        DateTime d => XmlConvert.ToString(d, XmlDateTimeSerializationMode.RoundtripKind),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToBase64String(bytes),
        Opc.Ua.LocalizedText t => t.Text,
        Opc.Ua.QualifiedName q => q.Name,
        // Before IFormattable: an ExtensionObject is one, and printed itself as "Byte[31]".
        Opc.Ua.ExtensionObject e => e.Body is Opc.Ua.IEncodeable body ? Json(body) : e.Body == null ? null : Undecoded,
        Opc.Ua.IEncodeable e => Json(e),
        IEnumerable e when e is Opc.Ua.ExtensionObject[] or Opc.Ua.IEncodeable[] => Json(e),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable e => string.Join(" ", e.Cast<object?>().Select(x => Quoted(ToAml(x) ?? ""))),
        _ => value.ToString(),
    };

    /// <summary>An element of an array as it is written: in quotes where it has a space or a quote, or is empty.</summary>
    internal static string Quoted(string element) =>
        element.Length == 0 || element.Any(c => char.IsWhiteSpace(c) || c == '"') ? "\"" + element.Replace("\"", "\"\"") + "\"" : element;

    /// <summary>A value as JSON, the invariant culture's numbers; a structure field by field in the order its type declares.</summary>
    private static string Json(object? value)
    {
        var text = new StringBuilder();
        Write(text, value);
        return text.ToString();
    }

    private static void Write(StringBuilder text, object? value)
    {
        switch (value)
        {
            case null:
                text.Append("null");
                break;
            case string s:
                String(text, s);
                break;
            case bool b:
                text.Append(b ? "true" : "false");
                break;
            case float f when float.IsFinite(f):
                text.Append(f.ToString("R", CultureInfo.InvariantCulture));
                break;
            case double d when double.IsFinite(d):
                text.Append(d.ToString("R", CultureInfo.InvariantCulture));
                break;
            case float or double:
                // NaN and Infinity are no JSON numbers.
                String(text, Convert.ToString(value, CultureInfo.InvariantCulture)!);
                break;
            case DateTime d:
                String(text, XmlConvert.ToString(d, XmlDateTimeSerializationMode.RoundtripKind));
                break;
            case byte[] bytes:
                String(text, Convert.ToBase64String(bytes));
                break;
            case Opc.Ua.LocalizedText t:
                if (t.Text == null) text.Append("null");
                else String(text, t.Text);
                break;
            case Opc.Ua.QualifiedName q:
                String(text, q.Name ?? "");
                break;
            case Opc.Ua.Variant v:
                Write(text, v.Value);
                break;
            case Opc.Ua.ExtensionObject e:
                if (e.Body is Opc.Ua.IEncodeable inner) Write(text, inner);
                else if (e.Body == null) text.Append("null");
                else String(text, Undecoded);
                break;
            case BaseComplexType complex:
                Fields(text, complex.GetPropertyNames().Select(name => (name, complex[name])));
                break;
            case Opc.Ua.IEncodeable encodeable:
                Fields(text, Members(encodeable.GetType()).Select(m => (m.Name, m.Property.GetValue(encodeable))));
                break;
            case Enum e:
                text.Append(Convert.ToInt64(e, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                break;
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal:
                text.Append(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
                break;
            case IEnumerable list:
                text.Append('[');
                var first = true;
                foreach (var item in list)
                {
                    if (!first) text.Append(',');
                    first = false;
                    Write(text, item);
                }
                text.Append(']');
                break;
            case IFormattable f:
                String(text, f.ToString(null, CultureInfo.InvariantCulture));
                break;
            default:
                String(text, value.ToString() ?? "");
                break;
        }
    }

    private static void Fields(StringBuilder text, IEnumerable<(string Name, object? Value)> fields)
    {
        text.Append('{');
        var first = true;
        foreach (var (name, value) in fields)
        {
            if (!first) text.Append(',');
            first = false;
            String(text, name);
            text.Append(':');
            Write(text, value);
        }
        text.Append('}');
    }

    /// <summary>The fields of a structure type of the stack (Range, EUInformation …): its data members, in their order.</summary>
    private static IReadOnlyList<(string Name, PropertyInfo Property)> Members(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => (Property: p, Member: p.GetCustomAttribute<DataMemberAttribute>()))
            .Where(p => p.Member != null && p.Property.GetIndexParameters().Length == 0)
            .OrderBy(p => p.Member!.Order)
            .Select(p => (p.Member!.Name ?? p.Property.Name, p.Property))
            .ToList();

    private static void String(StringBuilder text, string s)
    {
        text.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                case < ' ': text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                default: text.Append(c); break;
            }
        }
        text.Append('"');
    }
}
