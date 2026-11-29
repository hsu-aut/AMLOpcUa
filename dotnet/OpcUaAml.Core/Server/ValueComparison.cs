// Before and after (idea 27, 2026-11-29): the bound values of a document kept as a state (the
// answer an assistant gets, BoundValueQuery, as a JSON file) before work on the plant, and
// compared with the values read afterwards: what changed, what is bound now and was not, what
// is gone, what stayed. A binding is one value of one element at one node; the same element
// bound to another node is gone there and new here.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpcUaAml.Server;

public enum ValueChangeKind
{
    /// <summary>Both read, and different.</summary>
    Changed,
    /// <summary>Bound and read now, not in the state before.</summary>
    Added,
    /// <summary>In the state before, not bound now.</summary>
    Missing,
    /// <summary>Bound in both, but not read now (or then): nothing to compare.</summary>
    NotRead,
    /// <summary>Both read, and the same.</summary>
    Same,
}

/// <summary>One binding before and after.</summary>
public sealed record ValueChange(ValueChangeKind Kind, string Path, string Attribute, string Node, string? Before, string? After, string? Unit, string? Status);

public static class ValueComparison
{
    /// <summary>
    /// Compares two states, changed first, then added, missing, not read, same; in document order
    /// within each. Numbers are equal within <paramref name="tolerance"/>, texts without case.
    /// </summary>
    public static IReadOnlyList<ValueChange> Compare(BoundValueAnswer before, BoundValueAnswer after, double tolerance = 0)
    {
        static (string, string, string) Key(BoundValueRow r) => (r.Path, r.Attribute, r.Node);
        var then = new Dictionary<(string, string, string), BoundValueRow>();
        foreach (var r in before.Values) then.TryAdd(Key(r), r);
        var changes = new List<ValueChange>();
        var seen = new HashSet<(string, string, string)>();
        foreach (var now in after.Values)
        {
            if (!seen.Add(Key(now))) continue;
            if (!then.TryGetValue(Key(now), out var old))
            {
                changes.Add(new ValueChange(ValueChangeKind.Added, now.Path, now.Attribute, now.Node, null, now.Value, now.Unit, now.Status));
                continue;
            }
            var kind = !Good(old) || !Good(now) ? ValueChangeKind.NotRead
                : Same(old.Value, now.Value, tolerance) ? ValueChangeKind.Same : ValueChangeKind.Changed;
            changes.Add(new ValueChange(kind, now.Path, now.Attribute, now.Node, old.Value, now.Value, now.Unit ?? old.Unit,
                Good(now) ? old.Status : now.Status));
        }
        foreach (var old in before.Values)
            if (!seen.Contains(Key(old)) && seen.Add(Key(old)))
                changes.Add(new ValueChange(ValueChangeKind.Missing, old.Path, old.Attribute, old.Node, old.Value, null, old.Unit, old.Status));
        return changes.OrderBy(c => c.Kind).ToList();
    }

    private static bool Good(BoundValueRow r) => r.Value != null && (r.Status ?? "Good").StartsWith("Good", StringComparison.Ordinal);

    private static bool Same(string? a, string? b, double tolerance)
    {
        if (a == null || b == null) return a == b;
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            return Math.Abs(x - y) <= tolerance + 1e-12;
        return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keeps a state as a JSON file.</summary>
    public static void Save(BoundValueAnswer state, string path) => File.WriteAllText(path, state.ToJson(), new UTF8Encoding(false));

    /// <summary>Reads a state kept before; a file that is none says so.</summary>
    public static BoundValueAnswer Load(string path)
    {
        BoundValueAnswer state;
        try { state = BoundValueAnswer.Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or NotSupportedException)
        {
            throw new FormatException($"'{Path.GetFileName(path)}' is no state of bound values: {ex.Message}", ex);
        }
        if (state.ReadAt == null && state.Values.Count == 0) throw new FormatException($"'{Path.GetFileName(path)}' is no state of bound values.");
        return state;
    }

    /// <summary>The comparison as CSV with semicolons, a line per binding; <paramref name="before"/> and <paramref name="after"/> name the two states.</summary>
    public static string Csv(IReadOnlyList<ValueChange> changes, string before, string after)
    {
        var text = new StringBuilder();
        Server.Csv.Line(text, ";", ("Change", false), ("Element", false), ("Attribute", false), ($"Before ({before})", false), ($"After ({after})", false),
            ("Unit", false), ("Node", false), ("Status", false));
        foreach (var c in changes)
            Server.Csv.Line(text, ";", (Word(c.Kind), false), (c.Path, false), (c.Attribute, false), (c.Before ?? "", IsNumber(c.Before)), (c.After ?? "", IsNumber(c.After)),
                (c.Unit ?? "", false), (c.Node, false), (c.Status ?? "", false));
        return text.ToString();
    }

    private static bool IsNumber(string? s) => s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static string Word(ValueChangeKind kind) => kind switch
    {
        ValueChangeKind.Changed => "changed",
        ValueChangeKind.Added => "added",
        ValueChangeKind.Missing => "missing",
        ValueChangeKind.NotRead => "not read",
        _ => "same",
    };
}
