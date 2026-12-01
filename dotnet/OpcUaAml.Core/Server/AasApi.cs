// The shells read as an AAS repository and a Submodel repository answer reading (idea 29, stage B,
// 2026-11-29; IDTA 01002, Part 2, HTTP/REST): an environment, a method, a path and a query give a
// status and JSON. Pure, no sockets: AasHttpServer serves it.
// Served: GET /shells, /shells/{id}, /shells/{id}/asset-information, /shells/{id}/submodel-refs,
// /shells/{id}/submodels/{sm}[/…], /submodels, /submodels/{id}, /submodels/{id}/$value,
// /submodels/{id}/submodel-elements, …/{idShortPath}, …/{idShortPath}/$value, /description.
// Ids are base64url (unpadded), idShortPaths "A.B" and "List[0]"; lists come as
// {"paging_metadata":{"cursor"?},"result":[…]} with limit and cursor; errors as {"messages":[…]}.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpcUaAml.Server;

public static class AasApi
{
    /// <summary>The answer to a request: its status and its body (JSON).</summary>
    public static (int Status, string Json) Answer(JsonObject environment, string method, string path, string? query)
    {
        try
        {
            if (method != "GET") return Error(405, "Only reading is served.");
            var parameters = Query(query);
            // Part 2's modifiers: a value it does not know is refused (IDTA aas-test-engines, 2026-12-01); the ones it
            // knows are answered alike, deep and without blob values (there are no blobs).
            if (parameters.TryGetValue("level", out var level) && level is not ("deep" or "core"))
                throw new BadRequest($"level '{level}' is neither deep nor core.");
            if (parameters.TryGetValue("extent", out var extent) && extent is not ("withBlobValue" or "withoutBlobValue"))
                throw new BadRequest($"extent '{extent}' is neither withBlobValue nor withoutBlobValue.");
            var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
            var shells = Array(environment, "assetAdministrationShells");
            var submodels = Array(environment, "submodels");
            switch (segments)
            {
                case ["description"]:
                    return Ok(new JsonObject { ["profiles"] = new JsonArray() });
                case ["shells"]:
                    var assets = Assets(query);
                    return Page(shells.Where(s => Matches(s, "idShort", parameters) && assets.All(a => HasAsset(s, a))), parameters);
                case ["shells", var id, .. var rest]:
                {
                    var shell = ById(shells, Decode(id)) ?? throw new NotFound($"No shell has the id '{Decode(id)}'.");
                    switch (rest)
                    {
                        case []: return Ok(shell);
                        case ["asset-information"]: return Ok(shell["assetInformation"]!);
                        case ["submodel-refs"]: return Page(Array(shell, "submodels"), parameters);
                        case ["submodels", var sm, .. var below]:
                        {
                            var smId = Decode(sm);
                            if (!Array(shell, "submodels").Any(r => (string?)r["keys"]?[0]?["value"] == smId))
                                throw new NotFound($"The shell '{Decode(id)}' has no submodel '{smId}'.");
                            return Submodel(submodels, smId, below, parameters);
                        }
                        default: throw new NotFound($"Not served: {path}");
                    }
                }
                case ["submodels"]:
                    return Page(submodels.Where(s => Matches(s, "idShort", parameters) && SemanticMatches(s, parameters)), parameters);
                case ["submodels", var id, .. var rest]:
                    return Submodel(submodels, Decode(id), rest, parameters);
                default:
                    throw new NotFound($"Not served: {path}");
            }
        }
        catch (NotFound ex) { return Error(404, ex.Message); }
        catch (BadRequest ex) { return Error(400, ex.Message); }
    }

    private static (int, string) Submodel(IReadOnlyList<JsonObject> submodels, string id, string[] rest, Dictionary<string, string> parameters)
    {
        var submodel = ById(submodels, id) ?? throw new NotFound($"No submodel has the id '{id}'.");
        var elements = Array(submodel, "submodelElements");
        return rest switch
        {
            [] => Ok(submodel),
            ["$value"] => Ok(ValueOnly(elements)),
            ["submodel-elements"] => Page(elements, parameters),
            ["submodel-elements", "$value"] => Page(elements.Select(e => ValueOnly([e])), parameters),
            ["submodel-elements", var idShortPath] => Ok(Element(elements, idShortPath)),
            // An element without a value is null in the value-only form.
            ["submodel-elements", var idShortPath, "$value"] => (200, Value(Element(elements, idShortPath))?.ToJsonString() ?? "null"),
            _ => throw new NotFound($"Not served: {string.Join("/", rest)}"),
        };
    }

    /// <summary>The element an idShortPath names: "A.B" steps into collections, "List[0]" into lists.</summary>
    private static JsonObject Element(IReadOnlyList<JsonObject> elements, string idShortPath)
    {
        JsonObject? current = null;
        var level = elements;
        foreach (var step in idShortPath.Split('.'))
        {
            var open = step.IndexOf('[');
            var name = open < 0 ? step : step[..open];
            // Every step names an element; an index alone or an empty step is no idShortPath.
            if (name.Length == 0) throw new BadRequest($"'{idShortPath}' is no idShortPath.");
            current = level.FirstOrDefault(e => (string?)e["idShort"] == name) ?? throw new NotFound($"No element '{name}' in '{idShortPath}'.");
            for (var rest = open < 0 ? "" : step[open..]; rest.Length > 0;)
            {
                var close = rest.IndexOf(']');
                if (rest[0] != '[' || close < 0 || !int.TryParse(rest[1..close], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    throw new BadRequest($"'{idShortPath}' is no idShortPath.");
                // Only a list is indexed.
                if ((string?)current["modelType"] != "SubmodelElementList") throw new BadRequest($"'{name}' in '{idShortPath}' is no list.");
                var items = Array(current, "value");
                current = index < items.Count ? items[index] : throw new NotFound($"'{name}' has no element {index}.");
                rest = rest[(close + 1)..];
            }
            level = Array(current, "value");
        }
        return current ?? throw new BadRequest("The idShortPath is empty.");
    }

    /// <summary>The value-only form of elements: an object of their values by idShort.</summary>
    private static JsonObject ValueOnly(IEnumerable<JsonObject> elements)
    {
        var values = new JsonObject();
        foreach (var e in elements)
            if ((string?)e["idShort"] is { } idShort) values[idShort] = Value(e);
        return values;
    }

    /// <summary>The value-only form of one element (Part 2, value-only serialization).</summary>
    private static JsonNode? Value(JsonObject element) => (string?)element["modelType"] switch
    {
        "Property" => Typed((string?)element["value"], (string?)element["valueType"]),
        "Range" => new JsonObject { ["min"] = Typed((string?)element["min"], (string?)element["valueType"]), ["max"] = Typed((string?)element["max"], (string?)element["valueType"]) },
        "SubmodelElementCollection" => ValueOnly(Array(element, "value")),
        "SubmodelElementList" => new JsonArray(Array(element, "value").Select(Value).ToArray()),
        "ReferenceElement" => element["value"]?.DeepClone(),
        _ => element["value"]?.DeepClone(),
    };

    /// <summary>A value in JSON as its type asks: numbers as numbers, booleans as booleans, the rest as text.</summary>
    private static JsonNode? Typed(string? value, string? valueType)
    {
        if (value == null) return null;
        switch (valueType)
        {
            case "xs:boolean":
                return value switch { "true" or "1" => JsonValue.Create(true), "false" or "0" => JsonValue.Create(false), _ => JsonValue.Create(value) };
            case "xs:double" or "xs:float":
                return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? JsonValue.Create(d) : JsonValue.Create(value);
            case "xs:decimal":
                return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var m) ? JsonValue.Create(m) : JsonValue.Create(value);
            case "xs:int" or "xs:integer" or "xs:long" or "xs:short" or "xs:byte" or "xs:unsignedInt" or "xs:unsignedShort" or "xs:unsignedByte" or "xs:unsignedLong"
                or "xs:nonNegativeInteger" or "xs:positiveInteger" or "xs:negativeInteger" or "xs:nonPositiveInteger":
                // Any size, as its digits: the same field keeps its JSON type.
                return System.Numerics.BigInteger.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)
                    ? JsonNode.Parse(i.ToString(CultureInfo.InvariantCulture)) : JsonValue.Create(value);
            default: return JsonValue.Create(value);
        }
    }

    /// <summary>A page of a list: up to limit items from the cursor on; a cursor to the next page while there is one.</summary>
    private static (int, string) Page(IEnumerable<JsonObject> items, Dictionary<string, string> parameters)
    {
        var all = items.ToList();
        var from = 0;
        if (parameters.TryGetValue("cursor", out var cursor))
            if (!int.TryParse(Decode(cursor), NumberStyles.None, CultureInfo.InvariantCulture, out from) || from > all.Count)
                throw new BadRequest($"'{cursor}' is no cursor of this list.");
        var limit = all.Count;
        if (parameters.TryGetValue("limit", out var l) && (!int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1))
            throw new BadRequest($"'{l}' is no limit (a number of 1 or more).");
        var page = all.Skip(from).Take(limit).ToList();
        var paging = new JsonObject();
        if (from + page.Count < all.Count) paging["cursor"] = Encode((from + page.Count).ToString(CultureInfo.InvariantCulture));
        return Ok(new JsonObject { ["paging_metadata"] = paging, ["result"] = new JsonArray(page.Select(p => (JsonNode?)p.DeepClone()).ToArray()) });
    }

    private static bool Matches(JsonObject item, string key, Dictionary<string, string> parameters) =>
        !parameters.TryGetValue(key, out var wanted) || (string?)item[key] == wanted;

    /// <summary>The assets asked for: each assetIds parameter a SpecificAssetId (name, value) as base64url JSON.</summary>
    private static List<(string Name, string Value)> Assets(string? query)
    {
        var assets = new List<(string, string)>();
        foreach (var pair in (query ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!pair.StartsWith("assetIds=", StringComparison.Ordinal)) continue;
            var encoded = Uri.UnescapeDataString(pair["assetIds=".Length..]);
            try
            {
                if (JsonNode.Parse(Decode(encoded)) is JsonObject o && (string?)o["name"] is { } name && (string?)o["value"] is { } value)
                {
                    assets.Add((name, value));
                    continue;
                }
            }
            catch (JsonException) { /* said below */ }
            catch (InvalidOperationException) { /* said below */ }
            throw new BadRequest($"'{encoded}' is no SpecificAssetId (name and value, as base64url JSON).");
        }
        return assets;
    }

    private static bool HasAsset(JsonObject shell, (string Name, string Value) asset) =>
        (asset.Name == "globalAssetId" && (string?)shell["assetInformation"]?["globalAssetId"] == asset.Value)
        || (shell["assetInformation"]?["specificAssetIds"] is JsonArray ids && ids.OfType<JsonObject>().Any(i => (string?)i["name"] == asset.Name && (string?)i["value"] == asset.Value));

    private static bool SemanticMatches(JsonObject item, Dictionary<string, string> parameters) =>
        !parameters.TryGetValue("semanticId", out var wanted) || (string?)item["semanticId"]?["keys"]?[0]?["value"] == Decode(wanted);

    private static JsonObject? ById(IEnumerable<JsonObject> items, string id) => items.FirstOrDefault(i => (string?)i["id"] == id);

    private static IReadOnlyList<JsonObject> Array(JsonObject owner, string key) =>
        owner[key] is JsonArray array ? array.OfType<JsonObject>().ToList() : [];

    private static Dictionary<string, string> Query(string? query)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in (query ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq > 0) parameters[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }
        return parameters;
    }

    /// <summary>An identifier from its base64url form (RFC 4648, without padding).</summary>
    public static string Decode(string encoded)
    {
        var s = encoded.Replace('-', '+').Replace('_', '/');
        s += (s.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new BadRequest($"'{encoded}' is no base64url.") };
        try { return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(s)); }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException) { throw new BadRequest($"'{encoded}' is no base64url."); }
    }

    /// <summary>An identifier in base64url form (RFC 4648, without padding), as the API takes it.</summary>
    public static string Encode(string id) => Convert.ToBase64String(Encoding.UTF8.GetBytes(id)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (int, string) Ok(JsonNode body) => (200, body.ToJsonString());

    private static (int, string) Error(int status, string text) => (status, new JsonObject
    {
        ["messages"] = new JsonArray(new JsonObject
        {
            ["code"] = status.ToString(CultureInfo.InvariantCulture),
            ["messageType"] = "Error",
            ["text"] = text,
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        }),
    }.ToJsonString());

    private sealed class NotFound(string message) : Exception(message);

    private sealed class BadRequest(string message) : Exception(message);
}
