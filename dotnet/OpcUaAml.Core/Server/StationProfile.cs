// A station profile (idea 28, 2026-11-29): a page per station of what the document says of it (its
// path, role, class, description and the properties with a value) and of its bound values: each
// binding below it with unit and node, the limits and alarms the document sets for it, and, when
// servers are connected, the value read now. Built from the document alone (BindingSet, LimitWatch.
// OfBinding), the values from a BoundValueAnswer; as an HTML page for A4 the plugin prints to PDF.

using System.Globalization;
using System.Net;
using System.Text;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Alarms;

namespace OpcUaAml.Server;

/// <summary>A property of a station: an attribute with a value that is not bound.</summary>
public sealed record ProfileProperty(string Name, string Value, string? Unit);

/// <summary>A limit or alarm as a text to translate and its arguments.</summary>
public sealed record ProfileRule(string Format, object?[] Args);

/// <summary>
/// A binding on a page: its path below the page's element, the attribute, unit and node the document
/// says, the limits it sets; the server, value and status when it was read.
/// </summary>
public sealed record ProfileBinding(string Path, string Attribute, string? Unit, string Node, IReadOnlyList<ProfileRule> Limits,
    string? Server, string? Value, string? Status);

/// <summary>A page: one element, what it is and what is bound below it.</summary>
public sealed record ProfilePage(string Name, string Path, string Id, string? Role, string? Class, string? Description,
    IReadOnlyList<ProfileProperty> Properties, IReadOnlyList<ProfileBinding> Bindings);

/// <summary>The profile: its pages, the document, and when and from where the values were read (null: not read).</summary>
public sealed record StationProfile(string Document, IReadOnlyList<ProfilePage> Pages, string? ReadAt, IReadOnlyList<string> Servers,
    IReadOnlyList<string> Notes, int NotRead = 0)
{
    /// <summary>Whether a page for each child fits: two or more children hold bindings.</summary>
    public static bool PagePerChildFits(InternalElementType element) => Stations(element, BindingSet.Of(element.CAEXDocument)).Count >= 2;

    /// <summary>How many children of the element hold bindings: the pages a page for each child gives.</summary>
    public static int StationsOf(InternalElementType element) => Stations(element, BindingSet.Of(element.CAEXDocument)).Count;

    /// <summary>The element's path from its instance hierarchy ("Plant/Line").</summary>
    public static string PathOf(InternalElementType element) => DocumentServers.PathOf(element);

    internal static List<InternalElementType> Stations(InternalElementType element, BindingSet set) =>
        element.InternalElement.Where(child => set.Bindings.Any(b => Below(b.Owner, child))).ToList();

    internal static bool Below(InternalElementType owner, InternalElementType element) =>
        owner.Node == element.Node || owner.Node.Ancestors().Contains(element.Node);

    /// <summary>
    /// The profile of <paramref name="element"/>: a page for it, or with <paramref name="pagePerChild"/> a page for each
    /// child that holds bindings, after a page for the element itself when it holds bindings or properties of its own
    /// (the element alone when no child holds bindings). <paramref name="values"/> are the values read now, or null.
    /// </summary>
    public static StationProfile Build(CAEXDocument doc, InternalElementType element, bool pagePerChild, BoundValueAnswer? values, string document)
    {
        var set = BindingSet.Of(doc);
        var alarms = AlarmElements.In(doc);
        var stations = pagePerChild ? Stations(element, set) : [];
        // The value of a binding read from several servers (one that names none serves all): a good one first.
        var read = values?.Values.Where(v => v.Key != null).GroupBy(v => v.Key!)
            .ToDictionary(g => g.Key, g => g.OrderBy(v => v.Value != null && v.Status.StartsWith("Good", StringComparison.Ordinal) ? 0 : 1).First()) ?? [];
        var pages = new List<ProfilePage>();
        var own = Page(element, set, alarms, read, stations);
        if (stations.Count == 0 || own.Bindings.Count > 0 || own.Properties.Count > 0) pages.Add(own);
        pages.AddRange(stations.Select(s => Page(s, set, alarms, read, [])));
        return new StationProfile(document, pages, values?.ReadAt, values?.Servers.Select(s => s.Name).ToList() ?? [], values?.Problems ?? [],
            values?.NotRead ?? 0);
    }

    internal static readonly UaNodeAddress Unresolved = new("", UaIdType.String, "");

    /// <summary>The page of an element: what is bound below it, but not below the stations that have pages of their own.</summary>
    private static ProfilePage Page(InternalElementType element, BindingSet set, IReadOnlyList<AlarmElement> alarms,
        Dictionary<System.Xml.Linq.XElement, BoundValueRow> read, IReadOnlyList<InternalElementType> elsewhere)
    {
        var bindings = new List<ProfileBinding>();
        foreach (var b in set.Bindings.Where(b => Below(b.Owner, element) && !elsewhere.Any(s => Below(b.Owner, s))))
        {
            var attribute = b.ElementValue || b.Attribute == null ? "Value" : AttributePathOf(b.Attribute);
            var limits = LimitWatch.OfBinding(b.Owner, b.Attribute, b.ElementValue, Unresolved, alarms)
                .Select(l => new ProfileRule(l.RuleParts.Format, l.RuleParts.Args)).ToList();
            read.TryGetValue(b.Key, out var row);
            bindings.Add(new ProfileBinding(RelativePath(b.Owner, element), attribute, string.IsNullOrEmpty(b.Attribute?.Unit) ? row?.Unit : b.Attribute.Unit,
                b.Binding, limits, row?.Server, row?.Value, row?.Status));
        }
        // Bound attributes, and what holds a binding inside, are no properties: their values are the bound values'.
        var bound = set.Bindings.Where(b => b.Owner.Node == element.Node).Select(b => b.ElementValue ? b.Attribute?.Node : b.Key)
            .Where(n => n != null).ToHashSet();
        var properties = element.Attribute
            .Where(a => a.Name != AnnexANodeId.AttributeName && !BprDataVariable.IsDataVariable(a))
            .SelectMany(a => Flat(a, a.Name, bound!))
            .ToList();
        return new ProfilePage(element.Name, DocumentServers.PathOf(element), element.ID,
            element.RoleRequirements.FirstOrDefault()?.RefBaseRoleClassPath is { Length: > 0 } role ? role : null,
            string.IsNullOrEmpty(element.RefBaseSystemUnitPath) ? null : element.RefBaseSystemUnitPath,
            string.IsNullOrWhiteSpace(element.Description) ? null : element.Description, properties, bindings);
    }

    /// <summary>An attribute and those inside it that have a value, by their path ("Dimensions/Width").</summary>
    private static IEnumerable<ProfileProperty> Flat(AttributeType a, string path, HashSet<System.Xml.Linq.XElement> bound)
    {
        if (bound.Contains(a.Node) || a.Name == LegacyOpcUaVariable.SubAttribute) yield break;
        if (!string.IsNullOrWhiteSpace(a.Value)) yield return new ProfileProperty(path, a.Value, string.IsNullOrEmpty(a.Unit) ? null : a.Unit);
        foreach (var inner in a.Attribute)
            foreach (var p in Flat(inner, path + "/" + inner.Name, bound)) yield return p;
    }

    /// <summary>An attribute's path within its element ("Axis1/Position").</summary>
    internal static string AttributePathOf(AttributeType attribute)
    {
        var parts = new List<string>();
        for (CAEXBasicObject? o = attribute; o is AttributeType a; o = a.CAEXParent as CAEXBasicObject) parts.Insert(0, a.Name);
        return string.Join("/", parts);
    }

    internal static string RelativePath(InternalElementType owner, InternalElementType page)
    {
        var parts = new List<string>();
        for (CAEXBasicObject? o = owner; o is InternalElementType ie && ie.Node != page.Node; o = ie.CAEXParent as CAEXBasicObject)
            parts.Insert(0, ie.Name);
        return parts.Count == 0 ? owner.Name : string.Join("/", parts);
    }

    /// <summary>
    /// The profile as an HTML page for A4, a page break before each station; the texts through
    /// <paramref name="t"/> (an English format and its arguments, ProfileTexts), <paramref name="version"/> the plugin's.
    /// </summary>
    public static string Html(StationProfile profile, Func<string, object?[], string> t, string version)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string T(string format, params object?[] args) => t(format, args);
        var when = DateTimeOffset.TryParse(profile.ReadAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null;
        var read = when == null ? T(ProfileTexts.NotRead) : T(ProfileTexts.ReadFrom, when, string.Join(", ", profile.Servers));

        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(E(T(ProfileTexts.Title))).Append(": ")
            .Append(E(string.Join(", ", profile.Pages.Select(p => p.Name)))).Append("</title><style>")
            .Append("@page{size:A4;margin:16mm 14mm}")
            .Append("body{font-family:'Segoe UI',Arial,sans-serif;font-size:10pt;color:#1a1a1a;margin:0}")
            .Append(".page{page-break-before:always;break-before:page}.page:first-child{page-break-before:auto;break-before:auto}")
            .Append(".kind{font-size:9pt;color:#666;text-transform:uppercase;letter-spacing:.06em;margin:0}")
            .Append("h1{font-size:20pt;margin:2pt 0 2pt}h2{font-size:12pt;margin:14pt 0 4pt;border-bottom:1px solid #bbb;padding-bottom:2pt}")
            .Append(".path{color:#444;margin:0 0 8pt}.desc{margin:0 0 8pt}")
            .Append("table{border-collapse:collapse;width:100%}th,td{text-align:left;vertical-align:top;padding:3pt 5pt;border-bottom:1px solid #ddd}")
            .Append("th{font-size:8.5pt;color:#555;font-weight:600}td.num{text-align:right;white-space:nowrap}td.node{font-size:8pt;color:#555;word-break:break-all}")
            .Append("dl{display:grid;grid-template-columns:max-content 1fr;gap:2pt 12pt;margin:0}dt{color:#555}dd{margin:0}")
            .Append(".bad{color:#b00020}.foot{margin-top:14pt;font-size:8pt;color:#666;border-top:1px solid #bbb;padding-top:4pt}")
            .Append("</style></head><body>");
        for (var i = 0; i < profile.Pages.Count; i++)
        {
            var p = profile.Pages[i];
            html.Append("<section class=\"page\">");
            html.Append("<p class=\"kind\">").Append(E(T(ProfileTexts.Title))).Append("</p>");
            html.Append("<h1>").Append(E(p.Name)).Append("</h1><p class=\"path\">").Append(E(p.Path)).Append("</p>");
            if (p.Description != null) html.Append("<p class=\"desc\">").Append(E(p.Description)).Append("</p>");
            html.Append("<dl>");
            void Fact(string label, string? value) { if (value != null) html.Append("<dt>").Append(E(label)).Append("</dt><dd>").Append(E(value)).Append("</dd>"); }
            Fact(T(ProfileTexts.Role), p.Role);
            Fact(T(ProfileTexts.Class), p.Class);
            Fact(T(ProfileTexts.Id), p.Id);
            html.Append("</dl>");

            if (p.Properties.Count > 0)
            {
                html.Append("<h2>").Append(E(T(ProfileTexts.Properties))).Append("</h2><dl>");
                foreach (var prop in p.Properties) Fact(prop.Name, prop.Unit == null ? prop.Value : $"{prop.Value} {prop.Unit}");
                html.Append("</dl>");
            }

            html.Append("<h2>").Append(E(T(ProfileTexts.BoundValues))).Append("</h2>");
            if (p.Bindings.Count == 0) html.Append("<p>").Append(E(T(ProfileTexts.NoneBound))).Append("</p>");
            else
            {
                html.Append("<table><thead><tr>");
                foreach (var h in new[] { ProfileTexts.Element, ProfileTexts.Value, ProfileTexts.Unit, ProfileTexts.Limits, ProfileTexts.Node })
                    html.Append("<th>").Append(E(T(h))).Append("</th>");
                html.Append("</tr></thead><tbody>");
                foreach (var b in p.Bindings)
                {
                    var bad = b.Status != null && !b.Status.StartsWith("Good", StringComparison.Ordinal);
                    var value = b.Value ?? (b.Status != null ? b.Status : "–");
                    html.Append("<tr><td>").Append(E(b.Attribute == "Value" ? b.Path : $"{b.Path} ({b.Attribute})")).Append("</td>")
                        .Append("<td class=\"num").Append(bad ? " bad" : "").Append("\">").Append(E(value)).Append("</td>")
                        .Append("<td>").Append(E(b.Unit)).Append("</td><td>")
                        .Append(string.Join("<br>", b.Limits.Select(l => E(t(l.Format, l.Args))))).Append("</td>")
                        .Append("<td class=\"node\">").Append(E(b.Server == null ? b.Node : $"{b.Node} ({b.Server})")).Append("</td></tr>");
                }
                html.Append("</tbody></table>");
            }

            if (i == profile.Pages.Count - 1 && (profile.Notes.Count > 0 || profile.NotRead > 0))
            {
                html.Append("<h2>").Append(E(T(ProfileTexts.Notes))).Append("</h2><ul>");
                if (profile.NotRead > 0) html.Append("<li>").Append(E(T(ProfileTexts.NotReadCount, profile.NotRead))).Append("</li>");
                foreach (var n in profile.Notes) html.Append("<li>").Append(E(n)).Append("</li>");
                html.Append("</ul>");
            }
            html.Append("<p class=\"foot\">").Append(E(T(ProfileTexts.DocumentIs, profile.Document))).Append(" · ").Append(E(read))
                .Append(" · ").Append(E(T(ProfileTexts.MadeWith, version))).Append(" · ").Append(E(T(ProfileTexts.StationOf, i + 1, profile.Pages.Count)))
                .Append("</p></section>");
        }
        return html.Append("</body></html>").ToString();
    }
}

/// <summary>The texts of a profile, to translate; the limits' come from Limit.RuleFormats.</summary>
public static class ProfileTexts
{
    public const string Title = "Station profile";
    public const string Role = "Role";
    public const string Class = "Class";
    public const string Id = "ID";
    public const string Properties = "Properties";
    public const string BoundValues = "Bound values";
    public const string NoneBound = "No value of it is bound.";
    public const string Element = "Element";
    public const string Value = "Value";
    public const string Unit = "Unit";
    public const string Limits = "Limits and alarms";
    public const string Node = "Node";
    public const string Notes = "Notes";
    public const string NotRead = "Values not read: no server connected.";
    public const string ReadFrom = "Values read {0} from {1}.";
    public const string DocumentIs = "Document {0}";
    public const string MadeWith = "AMLOpcUa {0}";
    public const string StationOf = "Station {0} of {1}";
    public const string NotReadCount = "{0} binding(s) were read by no server connected: their values are missing.";

    public static readonly IReadOnlyList<string> All =
        [Title, Role, Class, Id, Properties, BoundValues, NoneBound, Element, Value, Unit, Limits, Node, Notes, NotRead, ReadFrom, DocumentIs, MadeWith, StationOf, NotReadCount];
}
