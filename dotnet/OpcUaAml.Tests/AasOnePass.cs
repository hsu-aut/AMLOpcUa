using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Alarms;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// AasExport.Build as it was before the shells were split into the document's part and the values' part (industry round
/// P3, 2026-12-03): every test of the export builds both ways and finds the same JSON.
/// </summary>
internal static class AasOnePass
{
    /// <summary>The same environment, byte for byte, the same counts and notes.</summary>
    public static void AssertSame(AasExportResult expected, AasExportResult actual)
    {
        Assert.Equal(AasExport.Json(expected.Environment), AasExport.Json(actual.Environment));
        Assert.Equal((expected.Shells, expected.Bindings), (actual.Shells, actual.Bindings));
        Assert.Equal(expected.Notes.Select(n => n.Text), actual.Notes.Select(n => n.Text));
    }

    public static AasExportResult Build(CAEXDocument doc, InternalElementType element, bool shellPerChild, BoundValueAnswer? values, IReadOnlyList<AasServer> servers,
        AimcVersion aimc = AimcVersion.V1_0)
    {
        var set = BindingSet.Of(doc);
        var alarms = AlarmElements.In(doc);
        var remembered = DocumentServers.Of(doc).Named;
        var read = values?.Values.Where(v => v.Key != null).GroupBy(v => v.Key!)
            .ToDictionary(g => g.Key, g => g.OrderBy(v => AasExport.Good(v) ? 0 : 1).First()) ?? new Dictionary<XElement, BoundValueRow>();
        var notes = new List<AasNote>();
        var stations = shellPerChild ? StationProfile.Stations(element, set) : [];
        var pages = new List<(InternalElementType Element, IReadOnlyList<InternalElementType> Elsewhere)>();
        if (stations.Count == 0 || set.Bindings.Any(b => StationProfile.Below(b.Owner, element) && !stations.Any(s => StationProfile.Below(b.Owner, s))))
            pages.Add((element, stations));
        pages.AddRange(stations.Select(s => (s, (IReadOnlyList<InternalElementType>)[])));

        var shells = new JsonArray();
        var assetIds = new List<string>();
        var submodels = new JsonArray();
        var shellNames = new HashSet<string>(StringComparer.Ordinal);
        var bindings = 0;
        var shellCount = 0;
        var unread = 0;
        foreach (var (page, elsewhere) in pages)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var bound = new List<AasExport.Bound>();
            foreach (var b in set.Bindings.Where(b => StationProfile.Below(b.Owner, page) && !elsewhere.Any(s => StationProfile.Below(b.Owner, s))))
                if (Describe(doc, b, page, names, read, values != null, alarms, notes) is { } d)
                {
                    bound.Add(d);
                    if (values != null && !(read.TryGetValue(b.Key, out var r) && AasExport.Good(r))) unread++;
                }
            // A shell without a binding would hold empty submodels: none is written.
            if (bound.Count == 0) continue;
            bindings += bound.Count;
            shellCount++;

            string id;
            if (string.IsNullOrWhiteSpace(page.ID))
            {
                notes.Add(new AasNote(AasNoteTexts.NoId, StationProfile.PathOf(page)));
                id = "urn:aml:path:" + Uri.EscapeDataString(StationProfile.PathOf(page));
            }
            else id = "urn:aml:" + Uri.EscapeDataString(page.ID.Trim());
            var (aidId, valuesId, aimcId) = ($"{id}/sm/AssetInterfacesDescription", $"{id}/sm/BoundValues", $"{id}/sm/AssetInterfacesMappingConfiguration");
            var faces = new JsonArray();
            var sources = new Dictionary<AasExport.Bound, string>();
            var faceNames = new HashSet<string>(StringComparer.Ordinal);
            var unaddressed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in bound.GroupBy(b => b.ServerUri ?? b.Url ?? ""))
            {
                var first = group.First();
                // As the plugin reads them (UaClient.Serves): a server of the ServerUri named, else one whose ServerUri is
                // unknown; a binding naming none by its address, else the first server connected.
                var server = servers.FirstOrDefault(s => first.ServerUri != null && s.ServerUri != null && OwnApplicationUris.Same(first.ServerUri, s.ServerUri))
                             ?? servers.FirstOrDefault(s => first.ServerUri != null && s.ServerUri == null)
                             ?? servers.FirstOrDefault(s => first.ServerUri == null && first.Url != null && AasExport.SameUrl(s.EndpointUrl, first.Url))
                             ?? (first.ServerUri == null && first.Url == null ? servers.FirstOrDefault() : null);
                var url = server?.EndpointUrl ?? first.Url
                          ?? remembered.FirstOrDefault(n => first.ServerUri != null && n.ServerUri != null && OwnApplicationUris.Same(first.ServerUri, n.ServerUri))?.Url;
                var title = server?.Name ?? first.ServerUri ?? first.Url ?? "OPC UA server";
                if (server == null) notes.Add(new AasNote(url == null ? AasNoteTexts.NoAddress : AasNoteTexts.NotConnected, title));
                var face = AasExport.Unique("InterfaceOPCUA", faceNames);
                faces.Add(AasExport.Interface(face, title, url, aidId, group.ToList(), server));
                foreach (var b in group) sources[b] = face;
                if (string.IsNullOrEmpty(url)) unaddressed.Add(face);
            }

            // An interface without an address is described, but not mapped: a runtime would connect to nothing (review 2026-11-30).
            var mapped = bound.Where(b => !unaddressed.Contains(sources[b])).ToList();
            submodels.Add(AasExport.Submodel(aidId, "AssetInterfacesDescription", AasExport.AidSubmodel, faces));
            submodels.Add(AasExport.Submodel(valuesId, "BoundValues", AasExport.BoundValuesSubmodel, new JsonArray(bound.Select(AasExport.ValueProperty).ToArray<JsonNode?>())));
            submodels.Add(aimc == AimcVersion.V1_0
                ? AasExport.Submodel(aimcId, "AssetInterfacesMappingConfiguration", AasExport.AimcSubmodel10, new JsonArray(
                    AasExport.List("MappingConfigurations", AasExport.Aimc + "1/0/MappingConfigurations", AasExport.Aimc + "1/0/MappingConfiguration", "SubmodelElementCollection",
                        mapped.GroupBy(b => sources[b]).Select(g => AasExport.Mapping10(g.Key, g.ToList(), aidId, valuesId)))))
                : AasExport.Submodel(aimcId, "AssetInterfacesMappingConfiguration", AasExport.AimcSubmodel, new JsonArray(
                    AasExport.List("MappingConfigurations", AasExport.Aimc + "1/0/MappingConfigurations", AasExport.Aimc + "2/0/MappingConfiguration", "SubmodelElementCollection",
                        mapped.Select(b => AasExport.Mapping(b, aidId, sources[b], valuesId))))));
            if (AasExport.SaidId(page) is { } said && !AasExport.Identifier(said)) notes.Add(new AasNote(AasNoteTexts.BadAssetId, StationProfile.PathOf(page), said.Length > 60 ? said[..60] + "…" : said));
            assetIds.Add(AasExport.AssetIdOf(page));
            shells.Add(new JsonObject
            {
                ["modelType"] = "AssetAdministrationShell",
                ["id"] = $"{id}/aas",
                ["idShort"] = AasExport.Unique(AasExport.IdShort(page.Name), shellNames),
                ["description"] = AasExport.Text(StationProfile.PathOf(page)),
                ["assetInformation"] = AasExport.AssetInformation(page),
                ["submodels"] = new JsonArray(new[] { aidId, valuesId, aimcId }.Select(s => (JsonNode?)new JsonObject
                {
                    ["type"] = "ModelReference",
                    ["keys"] = new JsonArray(AasExport.Key("Submodel", s)),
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

    private static AasExport.Bound? Describe(CAEXDocument doc, BoundBinding b, InternalElementType page, HashSet<string> names,
        Dictionary<XElement, BoundValueRow> read, bool readNow, IReadOnlyList<AlarmElement> alarms, List<AasNote> notes)
    {
        var path = StationProfile.RelativePath(b.Owner, page) + (b.ElementValue || b.Attribute == null ? "" : "/" + StationProfile.AttributePathOf(b.Attribute));
        string? serverUri = null, url = null, node = null;
        BrowsePathNodeId? browse = null;
        try
        {
            if (b.ElementValue)
            {
                // An alias or a browse path names its node through the server: known only once read (below).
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
            return null;
        }
        read.TryGetValue(b.Key, out var row);
        // An indirect NodeId is resolved by the server: the node it led to when the values were read.
        if (node == null && row != null) node = AasExport.StripServer(row.Node);
        if (node == null)
        {
            notes.Add(new AasNote(AasNoteTexts.NoNode, path));
            return null;
        }
        var type = b.Attribute?.AttributeDataType;
        var (valueType, aidType) = AasExport.Types(type);
        var range = LimitWatch.OfBinding(b.Owner, b.Attribute, b.ElementValue, StationProfile.Unresolved, alarms).FirstOrDefault(l => l.Kind == LimitKind.Range);
        // Asked for the values read now, a binding not read has none: the document's would pass for live.
        var value = row != null && AasExport.Good(row) ? row.Value : readNow ? null : b.Attribute?.Value;
        return new AasExport.Bound(b.Key, b.ElementValue ? b.Owner.Name : $"{b.Owner.Name} {b.Attribute?.Name}", path, AasExport.Unique(AasExport.IdShort(path), names), serverUri, url, node, valueType, aidType,
            aidType is "number" or "integer" ? range?.Min : null, aidType is "number" or "integer" ? range?.Max : null,
            string.IsNullOrEmpty(b.Attribute?.Unit) ? row?.Unit : b.Attribute.Unit, AasExport.Fit(value, valueType), browse);
    }

}
