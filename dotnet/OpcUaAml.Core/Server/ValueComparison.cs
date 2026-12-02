// Before and after (idea 27, 2026-11-29): the bound values of a document kept as a state (the
// answer an assistant gets, BoundValueQuery, as a JSON file with the document's name) before work
// on the plant, and compared with the values read afterwards: what changed, what is bound now and
// was not, what is gone, what stayed. A binding is one value of one element at one node; the same
// element bound to another node is gone there and new here; the same binding twice is paired in
// order. What makes a comparison doubtful (servers that did not answer, bindings no server read,
// a state cut short, another document or other servers) is said beside it (review 2026-11-29).

using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpcUaAml.Server;

public enum ValueChangeKind
{
    /// <summary>Both read, and different.</summary>
    Changed,
    /// <summary>Bound and read now, not in the state before.</summary>
    Added,
    /// <summary>In the state before, not among the values now.</summary>
    Missing,
    /// <summary>Bound in both, but not read now or then: nothing to compare.</summary>
    NotRead,
    /// <summary>Both read, and the same.</summary>
    Same,
}

/// <summary>One binding before and after, with the status of each side.</summary>
public sealed record ValueChange(ValueChangeKind Kind, string Path, string Attribute, string Node, string? Before, string? After, string? Unit,
    string? StatusBefore, string? StatusAfter);

public static class ValueComparison
{
    private const string Kind = "AMLOpcUa.State";

    /// <summary>
    /// Compares two states, changed first, then added, missing, not read, same; in document order
    /// within each. Numbers are equal within <paramref name="tolerance"/> (integers exactly), texts without case.
    /// </summary>
    public static IReadOnlyList<ValueChange> Compare(BoundValueAnswer before, BoundValueAnswer after, double tolerance = 0)
    {
        if (!double.IsFinite(tolerance) || tolerance < 0) throw new ArgumentOutOfRangeException(nameof(tolerance), "A tolerance is a number of 0 or more.");
        static (string, string, string) Key(BoundValueRow r) => (r.Path, r.Attribute, r.Node);
        // The same key twice (two siblings of one name on one node) is paired in order.
        var then = new Dictionary<(string, string, string), Queue<BoundValueRow>>();
        foreach (var r in before.Values)
        {
            if (!then.TryGetValue(Key(r), out var queue)) then[Key(r)] = queue = new Queue<BoundValueRow>();
            queue.Enqueue(r);
        }
        var changes = new List<ValueChange>();
        var paired = new HashSet<BoundValueRow>(ReferenceEqualityComparer.Instance);
        foreach (var now in after.Values)
        {
            if (!then.TryGetValue(Key(now), out var queue) || queue.Count == 0)
            {
                changes.Add(new ValueChange(ValueChangeKind.Added, now.Path, now.Attribute, now.Node, null, now.Value, now.Unit, null, now.Status));
                continue;
            }
            var old = queue.Dequeue();
            paired.Add(old);
            var kind = !Good(old) || !Good(now) ? ValueChangeKind.NotRead
                : Same(old.Value, now.Value, tolerance) ? ValueChangeKind.Same : ValueChangeKind.Changed;
            changes.Add(new ValueChange(kind, now.Path, now.Attribute, now.Node, old.Value, now.Value, now.Unit ?? old.Unit, old.Status, now.Status));
        }
        foreach (var old in before.Values)
            if (!paired.Contains(old))
                changes.Add(new ValueChange(ValueChangeKind.Missing, old.Path, old.Attribute, old.Node, old.Value, null, old.Unit, old.Status, null));
        return changes.OrderBy(c => c.Kind).ToList();
    }

    private static bool Good(BoundValueRow r) => r.Value != null && (r.Status ?? "Good").StartsWith("Good", StringComparison.Ordinal);

    private static bool Same(string? a, string? b, double tolerance)
    {
        if (a == null || b == null) return a == b;
        // Integers as they are: a double does not tell 2^53 + 1 from 2^53.
        if (BigInteger.TryParse(a, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)
            && BigInteger.TryParse(b, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var j))
            return BigInteger.Abs(i - j) <= new BigInteger(Math.Floor(tolerance));
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            return x.Equals(y) || Math.Abs(x - y) <= tolerance + 1e-12;
        return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What makes the comparison doubtful: servers that did not answer, bindings no server connected
    /// read, a state cut short, other servers or another document. Each a text to translate (DoubtTexts).
    /// </summary>
    public static IReadOnlyList<Doubt> Doubts(BoundValueAnswer before, BoundValueAnswer after, string? beforeDocument, string? afterDocument)
    {
        var doubts = new List<Doubt>();
        foreach (var (state, kept) in new[] { (before, true), (after, false) })
        {
            foreach (var p in state.Problems) doubts.Add(new(kept ? DoubtTexts.ProblemKept : DoubtTexts.ProblemNow, p));
            if (state.NotRead > 0) doubts.Add(new(kept ? DoubtTexts.NotReadKept : DoubtTexts.NotReadNow, state.NotRead.ToString(CultureInfo.InvariantCulture)));
            if (state.Truncated) doubts.Add(new(kept ? DoubtTexts.CutKept : DoubtTexts.CutNow));
        }
        static string Names(BoundValueAnswer s) => string.Join(", ", s.Servers.Select(v => v.Name).OrderBy(n => n, StringComparer.Ordinal));
        if (before.Servers.Count > 0 && after.Servers.Count > 0 && Names(before) != Names(after))
            doubts.Add(new(DoubtTexts.OtherServers, Names(before), Names(after)));
        if (!string.IsNullOrEmpty(beforeDocument) && !string.IsNullOrEmpty(afterDocument) && !string.Equals(beforeDocument, afterDocument, StringComparison.OrdinalIgnoreCase))
            doubts.Add(new(DoubtTexts.OtherDocument, beforeDocument, afterDocument));
        return doubts;
    }

    /// <summary>Keeps a state as a JSON file, with the document it is of.</summary>
    public static void Save(BoundValueAnswer state, string path, string? document = null)
    {
        var json = JsonNode.Parse(state.ToJson())!.AsObject();
        json["kind"] = Kind;
        if (document != null) json["document"] = document;
        File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    /// <summary>Reads a state kept before; a file that is none says so.</summary>
    public static BoundValueAnswer Load(string path) => LoadWithDocument(path).State;

    /// <summary>Reads a state kept before, and the document it names (null for a state that names none).</summary>
    public static (BoundValueAnswer State, string? Document) LoadWithDocument(string path)
    {
        var name = Path.GetFileName(path);
        FormatException Refused(string why, Exception? inner = null) => new($"'{name}' is no state of bound values: {why}", inner);
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw Refused("no JSON object.");
            var version = node["version"]?.GetValue<int>() ?? BoundValuePipe.Version;
            if (version != BoundValuePipe.Version) throw Refused($"version {version}, this plugin reads {BoundValuePipe.Version}.");
            if (node["values"] is not JsonArray values) throw Refused("it has no values.");
            if (values.Any(v => v is not JsonObject o || o["path"] is null || o["attribute"] is null || o["node"] is null))
                throw Refused("a value lacks its path, attribute or node.");
            var state = BoundValueAnswer.Parse(node.ToJsonString());
            return (state, node["document"]?.GetValue<string>());
        }
        catch (FormatException ex) when (ex.Message.StartsWith($"'{name}' is no state", StringComparison.Ordinal)) { throw; }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or NotSupportedException or InvalidOperationException or FormatException)
        {
            throw Refused(ex.Message, ex);
        }
    }

    /// <summary>
    /// The comparison as CSV for the spreadsheet of <paramref name="culture"/>: its list separator and
    /// decimal sign; a line per binding. <paramref name="before"/> and <paramref name="after"/> name the two states.
    /// </summary>
    public static string Csv(IReadOnlyList<ValueChange> changes, string before, string after, CultureInfo? culture = null,
        Func<string, object?[], string>? t = null)
    {
        (string, bool) C(string text, params object?[] args) => FileTexts.Cell(t, text, args);
        culture ??= CultureInfo.CurrentCulture;
        var separator = Server.Csv.Separator(culture);
        var text = new StringBuilder();
        Server.Csv.Line(text, separator, C(FileTexts.Change), C(FileTexts.Element), C(FileTexts.Attribute), C(FileTexts.Before, before), C(FileTexts.After, after),
            C(FileTexts.Unit), C(FileTexts.Node), C(FileTexts.StatusBefore), C(FileTexts.StatusAfter));
        foreach (var c in changes)
            Server.Csv.Line(text, separator, C(Word(c.Kind)), (c.Path ?? "", false), (c.Attribute ?? "", false), Cell(c.Before, culture), Cell(c.After, culture),
                (c.Unit ?? "", false), (c.Node ?? "", false), (c.StatusBefore ?? "", false), (c.StatusAfter ?? "", false));
        return text.ToString();
    }

    /// <summary>A finite number in the culture's notation (integers as their digits), anything else as text.</summary>
    private static (string, bool) Cell(string? value, CultureInfo culture)
    {
        if (value == null) return ("", false);
        if (BigInteger.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)) return (i.ToString(culture), true);
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)) return (d.ToString("R", culture), true);
        return (value, false);
    }

    private static string Word(ValueChangeKind kind) => kind switch
    {
        ValueChangeKind.Changed => FileTexts.Changed,
        ValueChangeKind.Added => FileTexts.Added,
        ValueChangeKind.Missing => FileTexts.Missing,
        ValueChangeKind.NotRead => FileTexts.NotRead,
        _ => FileTexts.Same,
    };
}

/// <summary>A doubt about a comparison: a text to translate and what goes into it.</summary>
public sealed record Doubt(string Format, params string[] Args)
{
    public string Text => string.Format(CultureInfo.InvariantCulture, Format, Args);
}

/// <summary>The doubts' texts, to translate.</summary>
public static class DoubtTexts
{
    public const string ProblemKept = "When the state was kept: {0}";
    public const string ProblemNow = "Now: {0}";
    public const string NotReadKept = "When the state was kept, {0} binding(s) were read by no server: they may show as added now.";
    public const string NotReadNow = "Now {0} binding(s) are read by no server connected: they may show as missing.";
    public const string CutKept = "The state kept was cut short: not every bound value is in it.";
    public const string CutNow = "The values read now were cut short: not every bound value is among them.";
    public const string OtherServers = "The state was kept from {0}, the values are read from {1}.";
    public const string OtherDocument = "The state was kept of '{0}', the values are of '{1}'.";

    public static readonly IReadOnlyList<string> All = [ProblemKept, ProblemNow, NotReadKept, NotReadNow, CutKept, CutNow, OtherServers, OtherDocument];
}
