// Asset Administration Shell with the values bound (idea 29, stage A, 2026-11-29): a shell per
// station (cut as the station profile cuts its pages), each with three submodels:
// - AssetInterfacesDescription (IDTA 02017-1-1): an interface per OPC UA server the bindings name,
//   its endpoint and security, and a property per binding with the node in forms.href (Annex C.2:
//   "/?id=<nodeId>", # and & escaped), type, unit and the range the document sets;
// - BoundValues: a property per binding with the value read now (or the document's);
// - AssetInterfacesMappingConfiguration (IDTA 02027) from each AID property to its BoundValues
//   property: as AIMC 1.0 by default, a configuration per interface with a relation per binding (what
//   FA³ST, the AASX Package Explorer and nodered-dmp read), or as 2.0, a configuration per binding with
//   its source and sink (what AAS-Camel-DMP reads; 2026-11-30).
// An AAS runtime that reads AID and AIMC keeps the values live with no second binding. Written as
// AAS v3 JSON (System.Text.Json nodes, no AAS library at run time) and as AASX (IDTA 01005, Part 5).

using System.Globalization;
using System.IO.Packaging;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Alarms;

namespace OpcUaAml.Server;

/// <summary>A server connected: its name, endpoint, whether the connection is secured, its ServerUri.</summary>
public sealed record AasServer(string Name, string EndpointUrl, bool Secured, string? ServerUri)
{
    /// <summary>The connection's security mode (Sign, SignAndEncrypt) and policy (Basic256Sha256 …) when secured; null when not known.</summary>
    public string? SecurityMode { get; init; }
    public string? SecurityPolicy { get; init; }

    /// <summary>The user the session was opened as; null for anonymous.</summary>
    public string? UserName { get; init; }

    /// <summary>The server's namespace table, index by index; null when not known.</summary>
    public IReadOnlyList<string>? Namespaces { get; init; }
}

/// <summary>The environment, how many shells and bindings it holds, and what the export could not do as asked.</summary>
public sealed record AasExportResult(JsonObject Environment, int Shells, int Bindings, IReadOnlyList<AasNote> Notes);

/// <summary>What the export could not do as asked: a text to translate (AasNoteTexts) and what goes into it.</summary>
public sealed record AasNote(string Format, params string[] Args)
{
    public string Text => string.Format(CultureInfo.InvariantCulture, Format, Args);
}

/// <summary>The notes' texts, to translate.</summary>
public static class AasNoteTexts
{
    public const string NoAddress = "{0} is not connected and the document names no address of it: the interface has no base and no mapping.";
    public const string NotConnected = "{0} is not connected: its base is the address the document names, its security is to be chosen (auto_sc).";
    public const string Unreadable = "{0}: {1} Left out.";
    public const string NoNode = "{0}: the binding names no node. Left out.";
    public const string NotReadNow = "{0} binding(s) were not read now: they have no value.";
    public const string IndexNodeId = "{0}: its NodeId names a namespace index of its server ({1}), which an AAS cannot resolve; its href holds on only while the server keeps that index.";
    public const string NoId = "{0} has no ID: its shell is named after its path.";
    public const string BadAssetId = "{0}: its asset ID '{1}' is no identifier (at most 2048 characters, none of them a control character); its shell takes the ID of the element.";
    public const string SharedAssetId = "{1} shells name the asset ID {0}.";

    public static readonly IReadOnlyList<string> All = [NoAddress, NotConnected, Unreadable, NoNode, NotReadNow, IndexNodeId, NoId, BadAssetId, SharedAssetId];
}

/// <summary>The version of the Asset Interfaces Mapping Configuration written (IDTA 02027).</summary>
public enum AimcVersion
{
    /// <summary>1.0 (2024): a configuration per interface with a relation per binding; read by FA³ST, the AASX Package Explorer, nodered-dmp.</summary>
    V1_0,

    /// <summary>2.0 (May 2026): a configuration per binding with its source and sink.</summary>
    V2_0,
}

public static partial class AasExport
{
    public const string AidSubmodel = "https://admin-shell.io/idta/AssetInterfacesDescription/1/1/Submodel";
    public const string AimcSubmodel = "https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/2/0/Submodel";
    public const string AimcSubmodel10 = "https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/1/0/Submodel";
    public const string BoundValuesSubmodel = "urn:hsu-aut:AMLOpcUa:BoundValues:1:0";
    private const string Aid = "https://admin-shell.io/idta/AssetInterfacesDescription/1/0/";
    internal const string Aimc = "https://admin-shell.io/idta/AssetInterfacesMappingConfiguration/";
    private const string Td = "https://www.w3.org/2019/wot/td#";
    private const string UaBinding = "http://opcfoundation.org/UA/WoT-Binding/";
    private const string AasxRelationships = "http://admin-shell.io/aasx/relationships";

    /// <summary>One binding as the export needs it: where it is, which node on which server, its value.</summary>
    internal sealed record Bound(XElement Key, string Title, string Path, string IdShort, string? ServerUri, string? Url, string Node,
        string ValueType, string AidType, double? Min, double? Max, string? Unit, string? Value, BrowsePathNodeId? Browse = null);

    /// <summary>
    /// The asset id of the shell of <paramref name="element"/> (user, 2026-12-01): its GlobalAssetId, else its
    /// ProductInstanceUri, each an attribute or a child element with a Value (as OPC UA DI comes into a document);
    /// else urn:aml:&lt;ID&gt;, or urn:aml:path:&lt;path&gt; for an element without ID.
    /// </summary>
    public static string AssetIdOf(InternalElementType element) =>
        SaidId(element) is { } said && Identifier(said) ? said
        : string.IsNullOrWhiteSpace(element.ID) ? "urn:aml:path:" + Uri.EscapeDataString(StationProfile.PathOf(element)) : "urn:aml:" + Uri.EscapeDataString(element.ID.Trim());

    internal static string? SaidId(InternalElementType element) => Said(element, "GlobalAssetId") ?? Said(element, "ProductInstanceUri");

    /// <summary>An Identifier of Part 1: at most 2048 characters, none a control character (review 2026-12-01).</summary>
    internal static bool Identifier(string text) => text.Length <= 2048 && !text.Any(char.IsControl);

    /// <summary>
    /// What the element says under <paramref name="name"/>: an attribute's value, else (also past an empty attribute,
    /// review 2026-12-01) a child element's Value.
    /// </summary>
    internal static string? Said(InternalElementType element, string name)
    {
        var text = element.Attribute[name]?.Value;
        if (string.IsNullOrWhiteSpace(text)) text = element.InternalElement[name]?.Attribute["Value"]?.Value;
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>
    /// The shells of <paramref name="element"/>: one for it, or with <paramref name="shellPerChild"/> one for each child that
    /// holds bindings (after one for the element itself when it holds bindings of its own). <paramref name="values"/> are the
    /// values read now (null: the document's); <paramref name="servers"/> those connected.
    /// </summary>
    public static AasExportResult Build(CAEXDocument doc, InternalElementType element, bool shellPerChild, BoundValueAnswer? values, IReadOnlyList<AasServer> servers,
        AimcVersion aimc = AimcVersion.V1_0) =>
        Build(Plan(doc, element, shellPerChild), values, servers, aimc);

    /// <summary>
    /// What the shells of <paramref name="element"/> take from the document (industry round P3): the pages, and for each binding
    /// its path, node, type, range, unit and the document's value. Taken where the document may be read; kept while the
    /// document does not change, so shells served live are built per request without reading it.
    /// </summary>
    public static AasShellPlan Plan(CAEXDocument doc, InternalElementType element, bool shellPerChild)
    {
        var set = BindingSet.Of(doc);
        var alarms = AlarmElements.In(doc);
        var remembered = DocumentServers.Of(doc).Named;
        var stations = shellPerChild ? StationProfile.Stations(element, set) : [];
        var pages = new List<(InternalElementType Element, IReadOnlyList<InternalElementType> Elsewhere)>();
        if (stations.Count == 0 || set.Bindings.Any(b => StationProfile.Below(b.Owner, element) && !stations.Any(s => StationProfile.Below(b.Owner, s))))
            pages.Add((element, stations));
        pages.AddRange(stations.Select(s => (s, (IReadOnlyList<InternalElementType>)[])));
        var planned = new List<AasShellPlan.Page>();
        foreach (var (page, elsewhere) in pages)
        {
            var drafts = set.Bindings.Where(b => StationProfile.Below(b.Owner, page) && !elsewhere.Any(s => StationProfile.Below(b.Owner, s)))
                .Select(b => Draft(doc, b, page, alarms)).ToList();
            var path = StationProfile.PathOf(page);
            var noId = string.IsNullOrWhiteSpace(page.ID);
            var id = noId ? "urn:aml:path:" + Uri.EscapeDataString(path) : "urn:aml:" + Uri.EscapeDataString(page.ID.Trim());
            var badAssetId = SaidId(page) is { } said && !Identifier(said) ? new AasNote(AasNoteTexts.BadAssetId, path, said.Length > 60 ? said[..60] + "…" : said) : null;
            planned.Add(new AasShellPlan.Page(id, noId, path, page.Name ?? "", badAssetId, AssetIdOf(page), AssetInformation(page).ToJsonString(), drafts));
        }
        return new AasShellPlan(planned, remembered);
    }

    /// <summary>
    /// The shells from what <paramref name="plan"/> took from the document and the values read now (null: the document's):
    /// reads no document, so it may run off the UI thread.
    /// </summary>
    public static AasExportResult Build(AasShellPlan plan, BoundValueAnswer? values, IReadOnlyList<AasServer> servers, AimcVersion aimc = AimcVersion.V1_0)
    {
        var remembered = plan.Remembered;
        var read = values?.Values.Where(v => v.Key != null).GroupBy(v => v.Key!)
            .ToDictionary(g => g.Key, g => g.OrderBy(v => Good(v) ? 0 : 1).First()) ?? new Dictionary<XElement, BoundValueRow>();
        var notes = new List<AasNote>();
        var shells = new JsonArray();
        var assetIds = new List<string>();
        var submodels = new JsonArray();
        var shellNames = new HashSet<string>(StringComparer.Ordinal);
        var bindings = 0;
        var shellCount = 0;
        var unread = 0;
        foreach (var page in plan.Pages)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var bound = new List<Bound>();
            foreach (var draft in page.Drafts)
                if (Describe(draft, names, read, values != null, notes) is { } d)
                {
                    bound.Add(d);
                    if (values != null && !(read.TryGetValue(draft.Key, out var r) && Good(r))) unread++;
                }
            // A shell without a binding would hold empty submodels: none is written.
            if (bound.Count == 0) continue;
            bindings += bound.Count;
            shellCount++;

            if (page.NoId) notes.Add(new AasNote(AasNoteTexts.NoId, page.Path));
            var id = page.Id;
            var (aidId, valuesId, aimcId) = ($"{id}/sm/AssetInterfacesDescription", $"{id}/sm/BoundValues", $"{id}/sm/AssetInterfacesMappingConfiguration");
            var faces = new JsonArray();
            var sources = new Dictionary<Bound, string>();
            var faceNames = new HashSet<string>(StringComparer.Ordinal);
            var unaddressed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in bound.GroupBy(b => b.ServerUri ?? b.Url ?? ""))
            {
                var first = group.First();
                // As the plugin reads them (UaClient.Serves): a server of the ServerUri named, else one whose ServerUri is
                // unknown; a binding naming none by its address, else the first server connected.
                var server = servers.FirstOrDefault(s => first.ServerUri != null && s.ServerUri != null && OwnApplicationUris.Same(first.ServerUri, s.ServerUri))
                             ?? servers.FirstOrDefault(s => first.ServerUri != null && s.ServerUri == null)
                             ?? servers.FirstOrDefault(s => first.ServerUri == null && first.Url != null && SameUrl(s.EndpointUrl, first.Url))
                             ?? (first.ServerUri == null && first.Url == null ? servers.FirstOrDefault() : null);
                var url = server?.EndpointUrl ?? first.Url
                          ?? remembered.FirstOrDefault(n => first.ServerUri != null && n.ServerUri != null && OwnApplicationUris.Same(first.ServerUri, n.ServerUri))?.Url;
                var title = server?.Name ?? first.ServerUri ?? first.Url ?? "OPC UA server";
                if (server == null) notes.Add(new AasNote(url == null ? AasNoteTexts.NoAddress : AasNoteTexts.NotConnected, title));
                var face = Unique("InterfaceOPCUA", faceNames);
                faces.Add(Interface(face, title, url, aidId, group.ToList(), server));
                foreach (var b in group) sources[b] = face;
                if (string.IsNullOrEmpty(url)) unaddressed.Add(face);
            }

            // An interface without an address is described, but not mapped: a runtime would connect to nothing (review 2026-11-30).
            var mapped = bound.Where(b => !unaddressed.Contains(sources[b])).ToList();
            submodels.Add(Submodel(aidId, "AssetInterfacesDescription", AidSubmodel, faces));
            submodels.Add(Submodel(valuesId, "BoundValues", BoundValuesSubmodel, new JsonArray(bound.Select(ValueProperty).ToArray<JsonNode?>())));
            submodels.Add(aimc == AimcVersion.V1_0
                ? Submodel(aimcId, "AssetInterfacesMappingConfiguration", AimcSubmodel10, new JsonArray(
                    List("MappingConfigurations", Aimc + "1/0/MappingConfigurations", Aimc + "1/0/MappingConfiguration", "SubmodelElementCollection",
                        mapped.GroupBy(b => sources[b]).Select(g => Mapping10(g.Key, g.ToList(), aidId, valuesId)))))
                : Submodel(aimcId, "AssetInterfacesMappingConfiguration", AimcSubmodel, new JsonArray(
                    List("MappingConfigurations", Aimc + "1/0/MappingConfigurations", Aimc + "2/0/MappingConfiguration", "SubmodelElementCollection",
                        mapped.Select(b => Mapping(b, aidId, sources[b], valuesId))))));
            if (page.BadAssetId is { } bad) notes.Add(bad);
            assetIds.Add(page.AssetId);
            shells.Add(new JsonObject
            {
                ["modelType"] = "AssetAdministrationShell",
                ["id"] = $"{id}/aas",
                ["idShort"] = Unique(IdShort(page.Name), shellNames),
                ["description"] = Text(page.Path),
                ["assetInformation"] = JsonNode.Parse(page.AssetInformation),
                ["submodels"] = new JsonArray(new[] { aidId, valuesId, aimcId }.Select(s => (JsonNode?)new JsonObject
                {
                    ["type"] = "ModelReference",
                    ["keys"] = new JsonArray(Key("Submodel", s)),
                }).ToArray()),
            });
        }
        if (unread > 0)
            notes.Add(new AasNote(AasNoteTexts.NotReadNow, unread.ToString(CultureInfo.InvariantCulture)));
        // Nothing bound, nothing written: an environment holds no empty lists.
        var environment = new JsonObject();
        if (shells.Count > 0) environment["assetAdministrationShells"] = shells;
        if (submodels.Count > 0) environment["submodels"] = submodels;
        // Shells of one asset are valid, but a registry lookup by the asset finds them alike (review 2026-12-01).
        foreach (var shared in assetIds.GroupBy(a => a, StringComparer.Ordinal).Where(g => g.Count() > 1))
            notes.Add(new AasNote(AasNoteTexts.SharedAssetId, shared.Key, shared.Count().ToString(CultureInfo.InvariantCulture)));
        return new AasExportResult(environment, shellCount, bindings, notes.DistinctBy(n => n.Text).ToList());
    }

    internal static bool Good(BoundValueRow r) => r.Value != null && r.Status.StartsWith("Good", StringComparison.Ordinal);

    internal static bool SameUrl(string a, string b) => Normalize(a) == Normalize(b);

    internal static string Normalize(string u) => u.TrimEnd('/').ToLowerInvariant().Replace("://127.0.0.1", "://localhost");

    /// <summary>What a binding gives the shells from the document: everything but what the values read now decide.</summary>
    internal static AasShellPlan.Draft Draft(CAEXDocument doc, BoundBinding b, InternalElementType page, IReadOnlyList<AlarmElement> alarms)
    {
        var path = StationProfile.RelativePath(b.Owner, page) + (b.ElementValue || b.Attribute == null ? "" : "/" + StationProfile.AttributePathOf(b.Attribute));
        var title = b.ElementValue ? b.Owner.Name : $"{b.Owner.Name} {b.Attribute?.Name}";
        var notes = new List<AasNote>();
        string? serverUri = null, url = null, node = null;
        BrowsePathNodeId? browse = null;
        try
        {
            if (b.ElementValue)
            {
                // An alias or a browse path names its node through the server: known only once read (Describe).
                if (AnnexANodeId.IndirectOf(b.Owner) is { } indirect) (serverUri, browse) = (indirect.ServerUri, indirect as BrowsePathNodeId);
                else if (AnnexANodeId.Of(b.Owner) is { } address) (serverUri, node) = (address.ServerUri, (address with { ServerUri = null }).ToString());
            }
            else if (b.Attribute != null && LegacyOpcUaVariable.IsBound(b.Attribute))
            {
                (url, node) = LegacyOpcUaVariable.Read(b.Attribute);
                if (!node.StartsWith("nsu=", StringComparison.Ordinal)) notes.Add(new AasNote(AasNoteTexts.IndexNodeId, path, node));
            }
            else if (b.Attribute != null)
            {
                var (address, source) = BprDataVariable.Read(b.Attribute, doc);
                (serverUri, url, node) = (address.ServerUri, source.EndpointUrl, (address with { ServerUri = null }).ToString());
            }
        }
        catch (Exception ex) when (ex is AddressingException or FormatException)
        {
            notes.Add(new AasNote(AasNoteTexts.Unreadable, path, ex.Message));
            return new AasShellPlan.Draft(b.Key, title, path, notes, true, null, null, null, null, "", "", null, null, null, null);
        }
        var (valueType, aidType) = Types(b.Attribute?.AttributeDataType);
        var range = LimitWatch.OfBinding(b.Owner, b.Attribute, b.ElementValue, StationProfile.Unresolved, alarms).FirstOrDefault(l => l.Kind == LimitKind.Range);
        var numeric = aidType is "number" or "integer";
        return new AasShellPlan.Draft(b.Key, title, path, notes, false, serverUri, url, node, browse, valueType, aidType,
            numeric ? range?.Min : null, numeric ? range?.Max : null,
            string.IsNullOrEmpty(b.Attribute?.Unit) ? null : b.Attribute.Unit, b.Attribute?.Value);
    }

    /// <summary>A binding as a shell gives it, with the values read now; null (and a note) when it has no node.</summary>
    internal static Bound? Describe(AasShellPlan.Draft d, HashSet<string> names, Dictionary<XElement, BoundValueRow> read, bool readNow, List<AasNote> notes)
    {
        notes.AddRange(d.Notes);
        if (d.Unreadable) return null;
        read.TryGetValue(d.Key, out var row);
        // An indirect NodeId is resolved by the server: the node it led to when the values were read.
        var node = d.Node;
        if (node == null && row != null) node = StripServer(row.Node);
        if (node == null)
        {
            notes.Add(new AasNote(AasNoteTexts.NoNode, d.Path));
            return null;
        }
        // Asked for the values read now, a binding not read has none: the document's would pass for live.
        var value = row != null && Good(row) ? row.Value : readNow ? null : d.DocumentValue;
        return new Bound(d.Key, d.Title, d.Path, Unique(IdShort(d.Path), names), d.ServerUri, d.Url, node, d.ValueType, d.AidType,
            d.Min, d.Max, d.Unit ?? row?.Unit, Fit(value, d.ValueType), d.Browse);
    }

    internal static string StripServer(string node) => Regex.Replace(node, "^svu=[^;]*;", "");

    /// <summary>The XSD type of the value in AAS and its type in AID, from the attribute's data type; anything else is a string.</summary>
    internal static (string ValueType, string AidType) Types(string? type) => (type ?? "").Trim() switch
    {
        "xs:double" or "xs:float" or "xs:decimal" => (type!.Trim(), "number"),
        "xs:int" or "xs:integer" or "xs:long" or "xs:short" or "xs:byte" or "xs:unsignedInt" or "xs:unsignedLong" or "xs:unsignedShort" or "xs:unsignedByte"
            or "xs:nonNegativeInteger" or "xs:positiveInteger" or "xs:negativeInteger" or "xs:nonPositiveInteger" => (type!.Trim(), "integer"),
        "xs:boolean" => ("xs:boolean", "boolean"),
        _ => ("xs:string", "string"),
    };

    /// <summary>The value in the lexical form of its type, or null when it is none (an AAS value must fit its type).</summary>
    internal static string? Fit(string? value, string valueType)
    {
        if (value == null) return null;
        var v = value.Trim();
        switch (valueType)
        {
            case "xs:string": return value.Length == 0 ? null : value;
            case "xs:boolean":
                return v.ToLowerInvariant() switch { "true" or "1" => "true", "false" or "0" => "false", _ => null };
            case "xs:double" or "xs:float":
                return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)
                    && (valueType == "xs:double" || float.IsFinite((float)d)) ? v : null;
            case "xs:decimal":
                return decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) ? v : null;
        }
        if (!BigInteger.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)) return null;
        var (min, max) = valueType switch
        {
            "xs:int" => (int.MinValue, int.MaxValue),
            "xs:long" => (long.MinValue, long.MaxValue),
            "xs:short" => (short.MinValue, short.MaxValue),
            "xs:byte" => (sbyte.MinValue, sbyte.MaxValue),
            "xs:unsignedInt" => (0, uint.MaxValue),
            "xs:unsignedLong" => (0, (BigInteger)ulong.MaxValue),
            "xs:unsignedShort" => (0, ushort.MaxValue),
            "xs:unsignedByte" => (0, byte.MaxValue),
            "xs:nonNegativeInteger" => (0, (BigInteger?)null),
            "xs:positiveInteger" => (1, (BigInteger?)null),
            "xs:negativeInteger" => ((BigInteger?)null, -1),
            "xs:nonPositiveInteger" => ((BigInteger?)null, 0),
            _ => ((BigInteger?)null, (BigInteger?)null),
        };
        return (min == null || i >= min) && (max == null || i <= max) ? i.ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// A name as an idShort (AAS: a letter first, then letters, digits, underscores, two characters at least): every run of
    /// other characters one underscore, "B_" before a name that starts otherwise, an underscore after a single letter.
    /// </summary>
    public static string IdShort(string name)
    {
        var s = InvalidRun().Replace(name, "_");
        if (s.Length == 0 || !char.IsAsciiLetter(s[0])) s = "B_" + s;
        if (s.Length == 1) s += "_";
        return s.Length > 128 ? s[..128] : s;
    }

    [GeneratedRegex("[^A-Za-z0-9_]+")]
    internal static partial Regex InvalidRun();

    internal static string Unique(string name, HashSet<string> taken)
    {
        // Room for the number: an idShort has 128 characters at most.
        if (name.Length > 120) name = name[..120];
        var candidate = name;
        for (var n = 2; !taken.Add(candidate); n++) candidate = $"{name}_{n}";
        return candidate;
    }

    /// <summary>
    /// An interface. Its security is nosec_sc when the plugin is connected to the server without security, which proves an
    /// endpoint without (AAS-Camel-DMP applies nothing else to OPC UA, 2026-11-30); the channel (and a user name) of a
    /// secured connection (2026-12-01); else, not connected, auto_sc: the client chooses the endpoint (AID 2.26).
    /// </summary>
    internal static JsonObject Interface(string idShort, string title, string? url, string aidId, IReadOnlyList<Bound> bound, AasServer? server)
    {
        const string Wot = "https://www.w3.org/2019/wot/security#";
        // Secured with mode and policy known: the channel as connected (AID Table 44), and a user name as its token
        // (Table 45), both asked for (2026-12-01); else as above.
        var schemes = new List<JsonObject>();
        if (server is { Secured: true, SecurityMode: { Length: > 0 } mode, SecurityPolicy: { Length: > 0 } policy })
        {
            schemes.Add(Collection("opcua_channel_sc", UaBinding + "OPCUASecurityChannelScheme", null,
                Prop("scheme", Wot + "SecurityScheme", "uav_channelsec"),
                Prop("uav_securityMode", UaBinding + "securityMode", mode),
                Prop("uav_securityPolicy", UaBinding + "securityPolicy", policy)));
            if (server.UserName != null)
                schemes.Add(Collection("opcua_authentication_sc", UaBinding + "OPCUASecurityAuthenticationScheme", null,
                    Prop("scheme", Wot + "SecurityScheme", "uav_authentication"),
                    Prop("uav_userIdentityToken", UaBinding + "userIdentityToken", "UserName")));
        }
        else
        {
            var scheme = server is { Secured: false } ? "nosec" : "auto";
            schemes.Add(Collection(scheme + "_sc", Wot + (scheme == "nosec" ? "NoSecurityScheme" : "AutoSecurityScheme"), null,
                Prop("scheme", Wot + "SecurityScheme", scheme)));
        }
        var endpoint = new JsonArray(
            Prop("base", Td + "baseURI", url is { Length: > 0 } ? url : null),
            List("security", Td + "hasSecurityConfiguration", Td + "definesSecurityScheme", "ReferenceElement",
                schemes.Select(c => new JsonObject
                {
                    ["modelType"] = "ReferenceElement",
                    ["semanticId"] = Semantic(Td + "definesSecurityScheme"),
                    ["value"] = Reference(aidId, ("SubmodelElementCollection", idShort), ("SubmodelElementCollection", "EndpointMetadata"),
                        ("SubmodelElementCollection", "securityDefinitions"), ("SubmodelElementCollection", (string)c["idShort"]!)),
                })),
            Collection("securityDefinitions", Td + "definesSecurityScheme", null, schemes.ToArray<JsonNode>()));
        var properties = new JsonArray(bound.Select(b => (JsonNode?)AidProperty(b, server)).ToArray());
        return Collection(idShort, Aid + "Interface", [UaBinding, "https://www.w3.org/2019/wot/td"],
            Prop("title", Td + "title", title),
            Collection("EndpointMetadata", Aid + "EndpointMetadata", null, endpoint.Select(e => e!.DeepClone()).ToArray()),
            Collection("InteractionMetadata", Aid + "InteractionMetadata", [Td + "InteractionAffordance"],
                // AID 1.1 names it twice: Table 5 PropertyAffordance, as the IDTA template and AAS-Camel-DMP have it (which
                // found no property otherwise, 2026-11-30); Table 7 hasPropertyAffordance, kept as supplemental.
                Collection("properties", Td + "PropertyAffordance", [Td + "hasPropertyAffordance"], properties.Select(e => e!.DeepClone()).ToArray())));
    }

    internal static JsonObject AidProperty(Bound b, AasServer? server)
    {
        var forms = new List<JsonNode> { Prop("href", "https://www.w3.org/2019/wot/hypermedia#hasTarget", "/?id=" + b.Node.Replace("#", "%23").Replace("&", "%26")) };
        if (BrowsePathText(b.Browse, server?.Namespaces) is { } path) forms.Add(Prop("uav_browsePath", UaBinding + "browsePath", path));
        var children = new List<JsonNode>
        {
            Prop("key", Aid + "key", b.Path),
            Prop("title", Td + "title", b.Title),
            Prop("observable", Td + "isObservable", "true", "xs:boolean"),
            Collection("forms", Td + "hasForm", null, forms.ToArray()),
            Prop("type", "https://www.w3.org/1999/02/22-rdf-syntax-ns#type", b.AidType),
        };
        if (b.Unit != null) children.Add(Prop("unit", "https://schema.org/unitCode", b.Unit));
        if (b.Min != null || b.Max != null)
        {
            var supplemental = new List<string>();
            if (b.Min != null) supplemental.Add("https://www.w3.org/2019/wot/json-schema#minimum");
            if (b.Max != null) supplemental.Add("https://www.w3.org/2019/wot/json-schema#maximum");
            // AID 2.11: a float for a number, an integer for an integer; in digits, never "1E+18".
            var rangeType = b.AidType == "integer" ? "xs:integer" : "xs:float";
            string? Bound(double? x) => x is not { } v || !double.IsFinite(v) ? null
                : rangeType == "xs:integer" ? new BigInteger(Math.Round(v)).ToString(CultureInfo.InvariantCulture)
                : float.IsFinite((float)v) ? ((float)v).ToString("R", CultureInfo.InvariantCulture) : null;
            var range = new JsonObject
            {
                ["modelType"] = "Range",
                ["idShort"] = "min_max",
                ["semanticId"] = Semantic(Aid + "minMaxRange"),
                ["supplementalSemanticIds"] = new JsonArray(supplemental.Select(s => (JsonNode?)Semantic(s)).ToArray()),
                ["valueType"] = rangeType,
            };
            if (Bound(b.Min) is { } min) range["min"] = min;
            if (Bound(b.Max) is { } max) range["max"] = max;
            children.Add(range);
        }
        return Collection(b.IdShort, Aid + "PropertyDefinition", [Td + "name"], children.ToArray());
    }

    internal static JsonObject ValueProperty(Bound b)
    {
        var property = new JsonObject
        {
            ["modelType"] = "Property",
            ["idShort"] = b.IdShort,
            ["description"] = Text(b.Path),
            ["valueType"] = b.ValueType,
        };
        if (b.Value != null) property["value"] = b.Value;
        return property;
    }

    /// <summary>
    /// AIMC 1.0: the configuration of an interface, referenced, with a relation per binding from its AID property (first)
    /// to its BoundValues property (second).
    /// </summary>
    internal static JsonObject Mapping10(string face, IReadOnlyList<Bound> bound, string aidId, string valuesId)
    {
        var a = Aimc + "1/0/";
        return new JsonObject
        {
            ["modelType"] = "SubmodelElementCollection",
            ["semanticId"] = Semantic(a + "MappingConfiguration"),
            ["value"] = new JsonArray(
                ReferenceElement("InterfaceReference", a + "InterfaceReference", Reference(aidId, ("SubmodelElementCollection", face))),
                List("MappingSourceSinkRelations", a + "MappingSourceSinkRelations", a + "MappingSourceSinkRelation", "RelationshipElement",
                    bound.Select(b => new JsonObject
                    {
                        ["modelType"] = "RelationshipElement",
                        ["semanticId"] = Semantic(a + "MappingSourceSinkRelation"),
                        ["first"] = AidPropertyReference(b, aidId, face),
                        ["second"] = Reference(valuesId, ("Property", b.IdShort)),
                    }))),
        };
    }

    /// <summary>
    /// A browse path as AID's uav_browsePath (Table 28, "/Root/Objects/1:Machine"): only from the Root node (i=84), as
    /// A.3.7.3 suggests and AID asks, forward along each step, every namespace an index of the server's table (base
    /// namespace without one); null otherwise (2026-12-01).
    /// </summary>
    internal static string? BrowsePathText(BrowsePathNodeId? path, IReadOnlyList<string>? namespaces)
    {
        if (path == null || namespaces == null || path.Root != new UaNodeAddress("http://opcfoundation.org/UA/", UaIdType.Numeric, "84")) return null;
        var text = new System.Text.StringBuilder("/Root");
        foreach (var step in path.Steps)
        {
            // Forward along hierarchical references only, every name free of what the path syntax reserves (OPC 10000-4
            // A.2: / . < > : # ! &), as Table 28's form carries neither reference types nor escapes (review 2026-12-01).
            if (step.IsInverse || step.TargetName.IndexOfAny(['/', '.', '<', '>', ':', '#', '!', '&']) >= 0) return null;
            if (step.ReferenceType is { } type && !(type.NamespaceUri == "http://opcfoundation.org/UA/" && type.IdType == UaIdType.Numeric
                    && type.Identifier is "33" or "34" or "35" or "44" or "46" or "47" or "48" or "49")) return null;
            var index = step.TargetNamespace is null or "http://opcfoundation.org/UA/" ? 0 : namespaces.ToList().IndexOf(step.TargetNamespace);
            if (index < 0) return null;
            text.Append('/').Append(index == 0 ? "" : index.ToString(CultureInfo.InvariantCulture) + ":").Append(step.TargetName);
        }
        return text.ToString();
    }

    internal static JsonObject AidPropertyReference(Bound b, string aidId, string face) =>
        Reference(aidId, ("SubmodelElementCollection", face), ("SubmodelElementCollection", "InteractionMetadata"),
            ("SubmodelElementCollection", "properties"), ("SubmodelElementCollection", b.IdShort));

    /// <summary>AIMC 2.0: the configuration of a binding, with its source (the AID property) and its sink (the BoundValues property).</summary>
    internal static JsonObject Mapping(Bound b, string aidId, string face, string valuesId)
    {
        var mapping = Aimc + "2/0/MappingConfiguration";
        return new JsonObject
        {
            ["modelType"] = "SubmodelElementCollection",
            ["semanticId"] = Semantic(mapping),
            ["value"] = new JsonArray(
                Prop("DefaultPollingInterval", mapping + "/DefaultPollingInterval", "1", "xs:double"),
                List("Sources", mapping + "/Sources", mapping + "/Source", "SubmodelElementCollection",
                [
                    new JsonObject
                    {
                        ["modelType"] = "SubmodelElementCollection",
                        ["semanticId"] = Semantic(mapping + "/Source"),
                        ["value"] = new JsonArray(
                            ReferenceElement("Source", mapping + "/Source/Source", AidPropertyReference(b, aidId, face)),
                            Prop("SourceId", mapping + "/Source/SourceId", b.IdShort)),
                    },
                ]),
                List("Sinks", mapping + "/Sinks", mapping + "/Sink", "SubmodelElementCollection",
                [
                    new JsonObject
                    {
                        ["modelType"] = "SubmodelElementCollection",
                        ["semanticId"] = Semantic(mapping + "/Sink"),
                        ["value"] = new JsonArray(
                            ReferenceElement("Sink", mapping + "/Sink/Sink", Reference(valuesId, ("Property", b.IdShort))),
                            Prop("SinkId", mapping + "/Sink/SinkId", b.IdShort)),
                    },
                ])),
        };
    }

    /// <summary>The asset: its id, and a SerialNumber the element says as a specific asset id beside it.</summary>
    internal static JsonObject AssetInformation(InternalElementType element)
    {
        var information = new JsonObject { ["assetKind"] = "Instance", ["globalAssetId"] = AssetIdOf(element) };
        if (Said(element, "SerialNumber") is { } serial && Identifier(serial))
            information["specificAssetIds"] = new JsonArray(new JsonObject { ["name"] = "SerialNumber", ["value"] = serial });
        return information;
    }

    internal static JsonObject Submodel(string id, string idShort, string semantic, JsonArray elements) => new()
    {
        ["modelType"] = "Submodel",
        ["id"] = id,
        ["idShort"] = idShort,
        ["kind"] = "Instance",
        ["semanticId"] = Semantic(semantic),
        ["submodelElements"] = elements,
    };

    internal static JsonObject Prop(string idShort, string semantic, string? value, string valueType = "xs:string")
    {
        var property = new JsonObject { ["modelType"] = "Property", ["idShort"] = idShort, ["semanticId"] = Semantic(semantic), ["valueType"] = valueType };
        if (value != null) property["value"] = value;
        return property;
    }

    internal static JsonObject Collection(string idShort, string semantic, string[]? supplemental, params JsonNode[] children)
    {
        var collection = new JsonObject { ["modelType"] = "SubmodelElementCollection", ["idShort"] = idShort, ["semanticId"] = Semantic(semantic) };
        if (supplemental != null) collection["supplementalSemanticIds"] = new JsonArray(supplemental.Select(s => (JsonNode?)Semantic(s)).ToArray());
        if (children.Length > 0) collection["value"] = new JsonArray(children.Select(c => (JsonNode?)c).ToArray());
        return collection;
    }

    internal static JsonObject List(string idShort, string semantic, string listElement, string type, IEnumerable<JsonObject> children)
    {
        var list = new JsonObject
        {
            ["modelType"] = "SubmodelElementList",
            ["idShort"] = idShort,
            ["semanticId"] = Semantic(semantic),
            ["orderRelevant"] = false,
            ["semanticIdListElement"] = Semantic(listElement),
            ["typeValueListElement"] = type,
        };
        var items = children.Select(c => (JsonNode?)c).ToArray();
        if (items.Length > 0) list["value"] = new JsonArray(items);
        return list;
    }

    internal static JsonObject ReferenceElement(string idShort, string semantic, JsonObject reference) => new()
    {
        ["modelType"] = "ReferenceElement",
        ["idShort"] = idShort,
        ["semanticId"] = Semantic(semantic),
        ["value"] = reference,
    };

    internal static JsonObject Reference(string submodel, params (string Type, string Value)[] path) => new()
    {
        ["type"] = "ModelReference",
        ["keys"] = new JsonArray(new[] { Key("Submodel", submodel) }.Concat(path.Select(p => Key(p.Type, p.Value))).Select(k => (JsonNode?)k).ToArray()),
    };

    internal static JsonObject Key(string type, string value) => new() { ["type"] = type, ["value"] = value };

    internal static JsonObject Semantic(string iri) => new()
    {
        ["type"] = "ExternalReference",
        ["keys"] = new JsonArray(Key("GlobalReference", iri)),
    };

    internal static JsonArray Text(string text) => new(new JsonObject { ["language"] = "en", ["text"] = text });

    /// <summary>The environment as indented JSON.</summary>
    public static string Json(JsonObject environment) => environment.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// <summary>
    /// The environment as an AASX package (IDTA 01005, Part 5): the origin aasx/aasx-origin, from it the aas-spec
    /// relationship to aasx/data.json.
    /// </summary>
    public static void WriteAasx(JsonObject environment, Stream to)
    {
        using var package = Package.Open(to, FileMode.Create, FileAccess.ReadWrite);
        var originUri = PackUriHelper.CreatePartUri(new Uri("/aasx/aasx-origin", UriKind.Relative));
        var origin = package.CreatePart(originUri, "text/plain", CompressionOption.Maximum);
        using (var s = origin.GetStream(FileMode.Create)) s.Write(Encoding.UTF8.GetBytes("Intentionally empty."));
        package.CreateRelationship(originUri, TargetMode.Internal, AasxRelationships + "/aasx-origin");
        var dataUri = PackUriHelper.CreatePartUri(new Uri("/aasx/data.json", UriKind.Relative));
        var data = package.CreatePart(dataUri, "application/json", CompressionOption.Maximum);
        using (var s = data.GetStream(FileMode.Create)) s.Write(new UTF8Encoding(false).GetBytes(Json(environment)));
        origin.CreateRelationship(dataUri, TargetMode.Internal, AasxRelationships + "/aas-spec");
    }
}

/// <summary>What the shells of an element take from the document (AasExport.Plan): built from it with the values read now (AasExport.Build).</summary>
public sealed class AasShellPlan
{
    internal sealed record Draft(XElement Key, string Title, string Path, IReadOnlyList<AasNote> Notes, bool Unreadable, string? ServerUri, string? Url,
        string? Node, BrowsePathNodeId? Browse, string ValueType, string AidType, double? Min, double? Max, string? Unit, string? DocumentValue);

    internal sealed record Page(string Id, bool NoId, string Path, string Name, AasNote? BadAssetId, string AssetId, string AssetInformation,
        IReadOnlyList<Draft> Drafts);

    internal AasShellPlan(IReadOnlyList<Page> pages, IReadOnlyList<NamedServer> remembered)
    {
        Pages = pages;
        Remembered = remembered;
    }

    internal IReadOnlyList<Page> Pages { get; }

    internal IReadOnlyList<NamedServer> Remembered { get; }
}
