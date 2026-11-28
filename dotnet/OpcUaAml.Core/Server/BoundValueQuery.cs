// The document's bound values for an assistant: the AML MCP server (AMLMcp) asks the
// plugin through a pipe of the user's own, named after the document's path, so the
// editor that has this document open answers and no other. One request, one answer,
// each a line of JSON. The pipe name and the JSON are a contract with AMLMcp: the
// golden values of BoundValueQueryTests stand in its tests too.
//
// The values are read fresh from the servers connected, also while live values are
// off; the document is not changed. Reading the document runs where it may be read
// (the editor's UI thread): no ConfigureAwait(false) here.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;

namespace OpcUaAml.Server;

public static class BoundValuePipe
{
    public const int Version = 1;

    /// <summary>
    /// "AMLOpcUa.BoundValues." and the first 16 hex digits of SHA-256 over the document's full
    /// path, backslashes, no trailing one, upper case, UTF-8: the same file however it is written.
    /// </summary>
    public static string NameFor(string documentPath)
    {
        var full = Path.GetFullPath(documentPath).Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(full));
        return "AMLOpcUa.BoundValues." + Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        // Read by a program, never put into HTML: names with umlauts and "+01:00" stay as they are.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>The element asked about: by its ID, else by its path (Hierarchy/Element/Sub).</summary>
public sealed record BoundValueElement(string? Id, string? Path);

/// <summary>What an assistant asks: the values below an element (all without one), at most <paramref name="Limit"/>.</summary>
public sealed record BoundValueRequest(int Version, BoundValueElement? Element, int Limit)
{
    public const int DefaultLimit = 200;
    public const int MaxLimit = 1000;

    /// <summary>The request a line of JSON holds; a missing or useless limit is the default.</summary>
    public static BoundValueRequest Parse(string json)
    {
        var r = JsonSerializer.Deserialize<BoundValueRequest>(json, BoundValuePipe.Json)
            ?? throw new JsonException("The request is empty.");
        var element = r.Element is { } e && string.IsNullOrWhiteSpace(e.Id) && string.IsNullOrWhiteSpace(e.Path) ? null : r.Element;
        return r with { Element = element, Limit = r.Limit is > 0 and <= MaxLimit ? r.Limit : r.Limit > MaxLimit ? MaxLimit : DefaultLimit };
    }

    public string ToJson() => JsonSerializer.Serialize(this, BoundValuePipe.Json);
}

/// <summary>A server connected: the name it shows by, its address.</summary>
public sealed record BoundValueServer(string Name, string Url);

/// <summary>One bound value: its element, the attribute bound, the server and node, the value read (null when it could not be), its unit, the server's status.</summary>
public sealed record BoundValueRow(string Id, string Path, string Attribute, string Server, string Node, string? Value, string? Unit, string Status);

/// <summary>
/// The answer: the values read, or why none (<see cref="Refused"/>: "off", "busy", "not connected",
/// "element", "error"). <see cref="NotRead"/>: bindings in reach without a row, bound to no server connected or not resolvable.
/// </summary>
public sealed class BoundValueAnswer
{
    public int Version { get; init; } = BoundValuePipe.Version;
    public string? Refused { get; init; }
    public string? ReadAt { get; init; }
    public IReadOnlyList<BoundValueServer> Servers { get; init; } = [];
    public IReadOnlyList<BoundValueRow> Values { get; init; } = [];
    public int NotRead { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
    public bool Truncated { get; init; }

    public static BoundValueAnswer Refuse(string why, params string[] problems) => new() { Refused = why, Problems = problems };

    public string ToJson() => JsonSerializer.Serialize(this, BoundValuePipe.Json);

    public static BoundValueAnswer Parse(string json) =>
        JsonSerializer.Deserialize<BoundValueAnswer>(json, BoundValuePipe.Json) ?? throw new JsonException("The answer is empty.");
}

public static class BoundValueQuery
{
    /// <summary>
    /// Reads the bound values below <paramref name="element"/> (all without one) from the servers
    /// connected, each binding from the server it names. Runs where the document may be read.
    /// </summary>
    public static async Task<BoundValueAnswer> ReadAsync(CAEXDocument doc, IReadOnlyList<(UaClient Client, string Name)> servers,
        BoundValueElement? element, int limit, Func<DateTimeOffset> now, CancellationToken ct = default)
    {
        InternalElementType? under = null;
        if (element != null && (under = Find(doc, element)) == null)
            return BoundValueAnswer.Refuse("element", $"'{element.Path ?? element.Id}' is not in the document the editor shows.");

        // Document order, so the answer reads as the tree does.
        var order = BindingSet.Of(doc).Keys
            .Where(k => under == null || k == under.Node || k.Ancestors().Contains(under.Node))
            .Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i);
        var rows = new List<(BoundValueRow Row, XElement? Key)>();
        var problems = new List<string>();
        foreach (var (client, name) in servers)
        {
            if (!client.Reachable)
            {
                problems.Add($"{name} does not answer.");
                continue;
            }
            try
            {
                var unresolved = new List<ValueSnapshot.Unresolved>();
                var (all, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, unresolved, ct);
                var targets = ValueSnapshot.Below(all, under);
                foreach (var u in unresolved.Where(u => under == null || u.Owner.Node == under.Node || u.Owner.Node.Ancestors().Contains(under.Node)))
                    problems.Add($"{u.What}: {u.Reason}");
                if (targets.Count == 0) continue;
                var results = await client.ReadManyAsync(targets.Select(t => t.Address).ToList(), ct);
                for (var i = 0; i < targets.Count; i++)
                {
                    var t = targets[i];
                    var r = results[i];
                    var attribute = t.Attribute();
                    rows.Add((new BoundValueRow(t.Owner.ID, DocumentServers.PathOf(t.Owner), attribute?.Name ?? "Value", name,
                        t.Address.ToString(), r.Good ? r.ValueText : null, string.IsNullOrEmpty(attribute?.Unit) ? null : attribute.Unit, r.Status), t.Key));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                problems.Add($"{name}: {ex.Message}");
            }
        }

        var sorted = rows.OrderBy(r => r.Key != null && order.TryGetValue(r.Key, out var i) ? i : int.MaxValue).ToList();
        var read = sorted.Where(r => r.Key != null).Select(r => r.Key!).Distinct().Count();
        return new BoundValueAnswer
        {
            ReadAt = now().ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            Servers = servers.Select(s => new BoundValueServer(s.Name, s.Client.EndpointUrl)).ToList(),
            Values = sorted.Take(limit).Select(r => r.Row).ToList(),
            NotRead = Math.Max(0, order.Count - read),
            Problems = problems,
            Truncated = sorted.Count > limit,
        };
    }

    /// <summary>The element by its ID, else by its path; null when the document has neither.</summary>
    private static InternalElementType? Find(CAEXDocument doc, BoundValueElement element)
    {
        if (!string.IsNullOrWhiteSpace(element.Id) && doc.FindByID(element.Id, true, null) is InternalElementType byId) return byId;
        if (string.IsNullOrWhiteSpace(element.Path)) return null;
        var names = element.Path.Split('/');
        var ih = doc.CAEXFile.InstanceHierarchy.FirstOrDefault(h => h.Name == names[0]);
        if (ih == null || names.Length < 2) return null;
        IInternalElementContainer container = ih;
        InternalElementType? found = null;
        foreach (var name in names.Skip(1))
        {
            found = container.InternalElement.FirstOrDefault(e => e.Name == name);
            if (found == null) return null;
            container = found;
        }
        return found;
    }
}
