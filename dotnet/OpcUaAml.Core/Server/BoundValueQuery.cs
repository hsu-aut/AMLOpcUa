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
public sealed record BoundValueRow(string Id, string Path, string Attribute, string Server, string Node, string? Value, string? Unit, string Status)
{
    /// <summary>What keeps the binding in the document (BindingSet's key); not in the JSON, for telling apart bindings of one name.</summary>
    internal XElement? Key { get; init; }
}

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

/// <summary>The problems a read of bound values words itself, by their English, for the plugin to say them in its language.</summary>
public static class BoundValueTexts
{
    public const string NoAnswer = "{0} does not answer.";
    public const string Late = "{0} did not answer in time.";
    public static IReadOnlyList<string> All { get; } = [NoAnswer, Late];
}

public static class BoundValueQuery
{
    /// <summary>
    /// Reads the bound values below <paramref name="element"/> (an element or a whole instance hierarchy; all without one)
    /// from the servers connected, each binding from the server it names. Runs where the document may be read.
    /// <paramref name="ct"/> is the deadline: a server not done by then is named in the problems, and what was read is answered.
    /// </summary>
    public static async Task<BoundValueAnswer> ReadAsync(CAEXDocument doc, IReadOnlyList<(UaClient Client, string Name)> servers,
        BoundValueElement? element, int limit, Func<DateTimeOffset> now, CancellationToken ct = default) =>
        await (await BoundValuePlan.PrepareAsync(doc, servers, element, ct)).ReadAsync(limit, now, ct);

    /// <summary>
    /// The element or instance hierarchy asked for    /// <summary>
    /// The element or instance hierarchy asked for: by its ID, else by its path (a hierarchy's name alone is the
    /// hierarchy). Null when the document has neither, or when it lies outside the instance hierarchies (a class's template).
    /// </summary>
    internal static XElement? Find(CAEXDocument doc, BoundValueElement element)
    {
        if (!string.IsNullOrWhiteSpace(element.Id) && doc.FindByID(element.Id, true, null) is CAEXObject found
            && found is InternalElementType or InstanceHierarchyType && InHierarchy(found.Node))
            return found.Node;
        // A hierarchy is not always among what FindByID knows.
        if (!string.IsNullOrWhiteSpace(element.Id) && doc.CAEXFile.InstanceHierarchy.FirstOrDefault(h => h.ID == element.Id) is { } byId)
            return byId.Node;
        if (string.IsNullOrWhiteSpace(element.Path)) return null;
        var names = element.Path.Split('/');
        var ih = doc.CAEXFile.InstanceHierarchy.FirstOrDefault(h => h.Name == names[0]);
        if (ih == null) return null;
        IInternalElementContainer container = ih;
        XElement node = ih.Node;
        foreach (var name in names.Skip(1))
        {
            var next = container.InternalElement.FirstOrDefault(e => e.Name == name);
            if (next == null) return null;
            container = next;
            node = next.Node;
        }
        return node;
    }

    private static bool InHierarchy(XElement node) =>
        node.Name.LocalName == "InstanceHierarchy" || node.Ancestors().Any(a => a.Name.LocalName == "InstanceHierarchy");
}

/// <summary>
/// What a read of bound values takes from the document, taken once: the bindings below the element asked for, each with
/// its node, path, attribute and unit, per server (industry round P3). Reading with it asks the servers only and touches
/// no document, so it may run off the UI thread and be repeated as long as the document did not change.
/// </summary>
public sealed class BoundValuePlan
{
    private sealed record Described(XElement? Key, string Id, string Path, string Attribute, string? Unit, Addressing.UaNodeAddress Address);

    private sealed record Part(UaClient Client, string Name, IReadOnlyList<Described> Targets, IReadOnlyList<string> Problems, string? Failure);

    private readonly IReadOnlyList<(UaClient Client, string Name)> _servers;
    private readonly IReadOnlyDictionary<XElement, int> _order;
    private readonly IReadOnlyList<Part?> _parts;
    private readonly string? _refused;
    private readonly string[] _refusal;

    private BoundValuePlan(IReadOnlyList<(UaClient, string)> servers, IReadOnlyDictionary<XElement, int> order, IReadOnlyList<Part?> parts,
        string? refused = null, params string[] refusal)
    {
        _servers = servers;
        _order = order;
        _parts = parts;
        _refused = refused;
        _refusal = refusal;
    }

    /// <summary>
    /// Takes from the document what reading <paramref name="element"/> (all without one) from <paramref name="servers"/> needs:
    /// runs where the document may be read, and asks a server only to resolve browse paths and aliases. A server that does not
    /// answer now is left out: <see cref="ReadAsync"/> says so.
    /// </summary>
    public static async Task<BoundValuePlan> PrepareAsync(CAEXDocument doc, IReadOnlyList<(UaClient Client, string Name)> servers,
        BoundValueElement? element, CancellationToken ct = default)
    {
        XElement? under = null;
        if (element != null && (under = BoundValueQuery.Find(doc, element)) == null)
            return new BoundValuePlan(servers, new Dictionary<XElement, int>(), [], "element",
                $"'{element.Path ?? element.Id}' is not in an instance hierarchy of the document the editor shows.");
        bool Within(XElement node) => under == null || node == under || node.Ancestors().Contains(under);

        // Document order, so the answer reads as the tree does.
        var order = BindingSet.Of(doc).Keys.Where(Within).Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i);
        var parts = new List<Part?>();
        foreach (var (client, name) in servers)
        {
            if (ct.IsCancellationRequested || !client.Reachable) { parts.Add(null); continue; }
            try
            {
                var unresolved = new List<ValueSnapshot.Unresolved>();
                // Only what is asked for is resolved: an indirect NodeId costs the server a request.
                var (targets, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, unresolved, ie => Within(ie.Node), ct);
                var described = targets.Select(t =>
                {
                    var attribute = t.Attribute();
                    return new Described(t.Key, t.Owner.ID, DocumentServers.PathOf(t.Owner), attribute?.Name ?? "Value",
                        string.IsNullOrEmpty(attribute?.Unit) ? null : attribute.Unit, t.Address);
                }).ToList();
                parts.Add(new Part(client, name, described, unresolved.Select(u => $"{u.What}: {u.Reason}").ToList(), null));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { parts.Add(null); }
            catch (Exception ex) { parts.Add(new Part(client, name, [], [], ex.Message)); }
        }
        return new BoundValuePlan(servers, order, parts);
    }

    /// <summary>
    /// Whether every server asked could be planned for completely: none failed, and every browse path and alias was
    /// resolved. A plan that is not complete is no plan to keep: the server may have the node a moment later (a PLC after
    /// a download), while the document stays as it is (review 2026-12-03, I2).
    /// </summary>
    public bool Complete => _refused == null && _parts.All(p => p == null || (p.Failure == null && p.Problems.Count == 0));

    /// <summary>Whether this plan was made for these servers, each as reachable as now; else a read needs a new one.</summary>
    public bool Fits(IReadOnlyList<(UaClient Client, string Name)> servers) =>
        servers.Count == _servers.Count
        && servers.Select((s, i) => ReferenceEquals(s.Client, _servers[i].Client) && s.Name == _servers[i].Name
                                    && (_parts.Count == 0 || (_parts[i] != null) == s.Client.Reachable)).All(x => x);

    /// <summary>
    /// The values now, read from the servers as planned; touches no document. <paramref name="ct"/> is the deadline: a server
    /// not done by then is named in the problems, and what was read is answered. <paramref name="say"/> words the problems
    /// that are the plan's own ("{0} does not answer."), for the live page in the plugin's language (whole-branch review,
    /// M8); English without it, as the pipe for assistants answers.
    /// </summary>
    public async Task<BoundValueAnswer> ReadAsync(int limit, Func<DateTimeOffset> now, CancellationToken ct = default,
        Func<string, object?[], string>? say = null)
    {
        if (_refused != null) return BoundValueAnswer.Refuse(_refused, _refusal);
        string Say(string format, params object?[] args) => say != null ? say(format, args) : string.Format(CultureInfo.InvariantCulture, format, args);
        var rows = new List<(BoundValueRow Row, XElement? Key)>();
        var problems = new List<string>();
        for (var s = 0; s < _servers.Count; s++)
        {
            var (client, name) = _servers[s];
            if (ct.IsCancellationRequested)
            {
                problems.Add(Say(BoundValueTexts.Late, name));
                continue;
            }
            if (_parts[s] is not { } part || !client.Reachable)
            {
                problems.Add(Say(BoundValueTexts.NoAnswer, name));
                continue;
            }
            if (part.Failure != null)
            {
                problems.Add($"{name}: {part.Failure}");
                continue;
            }
            problems.AddRange(part.Problems);
            if (part.Targets.Count == 0) continue;
            try
            {
                var results = await client.ReadManyAsync(part.Targets.Select(t => t.Address).ToList(), ct);
                for (var i = 0; i < part.Targets.Count; i++)
                {
                    var d = part.Targets[i];
                    var r = results[i];
                    rows.Add((new BoundValueRow(d.Id, d.Path, d.Attribute, name, d.Address.ToString(), r.Quality != UaQuality.Bad ? r.ValueText : null, d.Unit, r.Status) { Key = d.Key }, d.Key));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                problems.Add(Say(BoundValueTexts.Late, name));
            }
            catch (Exception ex)
            {
                problems.Add($"{name}: {ex.Message}");
            }
        }

        var sorted = rows.OrderBy(r => r.Key != null && _order.TryGetValue(r.Key, out var i) ? i : int.MaxValue).ToList();
        var read = sorted.Where(r => r.Key != null).Select(r => r.Key!).Distinct().Count();
        return new BoundValueAnswer
        {
            ReadAt = now().ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            Servers = _servers.Select(s => new BoundValueServer(s.Name, s.Client.EndpointUrl)).ToList(),
            Values = sorted.Take(limit).Select(r => r.Row).ToList(),
            NotRead = Math.Max(0, _order.Count - read),
            // What the document holds wrong is the same for every server: named once.
            Problems = problems.Distinct().ToList(),
            Truncated = sorted.Count > limit,
        };
    }
}
