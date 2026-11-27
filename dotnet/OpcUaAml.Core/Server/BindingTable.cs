// The document's bindings to this client's server as a table: element, the
// attribute that holds the value, NodeId, the variable's path on the server,
// data type and unit. A signal list read from it finds its columns by their
// headings, so the table goes to a spreadsheet and comes back.

using System.Globalization;
using System.Text;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public static class BindingTable
{
    /// <summary>The bindings as CSV for <paramref name="culture"/>'s spreadsheet, in document order.</summary>
    public static async Task<string> ToCsvAsync(CAEXDocument doc, UaClient client, CultureInfo? culture = null, CancellationToken ct = default)
    {
        culture ??= CultureInfo.CurrentCulture;
        var (targets, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, ct);
        var paths = new Dictionary<UaNodeAddress, string>();
        foreach (var address in targets.Select(t => t.Address).Distinct())
        {
            try { paths[address] = string.Join("/", (await client.PathAsync(address, ct)).Skip(1).Select(p => p.DisplayName)); }
            catch (Exception) when (!ct.IsCancellationRequested) { paths[address] = ""; }
        }
        var separator = Csv.Separator(culture);
        var text = new StringBuilder();
        Csv.Line(text, separator, ("Element", false), ("Attribute", false), ("NodeId", false), ("Server path", false), ("Data type", false), ("Unit", false));
        foreach (var t in targets)
        {
            var own = t.Owner.Name + "/";
            var attribute = t.What.StartsWith(own, StringComparison.Ordinal) ? t.What[own.Length..] : "Value";
            var a = t.Attribute();
            Csv.Line(text, separator, (ElementPath(t.Owner), false), (attribute, false), (t.Address.ToString(), false), (paths[t.Address], false),
                (a?.AttributeDataType ?? "", false), (a?.Unit ?? "", false));
        }
        return text.ToString();
    }

    private static string ElementPath(InternalElementType element)
    {
        var parts = new List<string>();
        for (CAEXBasicObject? o = element; o is CAEXObject c; o = c.CAEXParent as CAEXBasicObject)
        {
            parts.Insert(0, c.Name);
            if (c is InstanceHierarchyType) break;
        }
        return string.Join("/", parts);
    }
}
