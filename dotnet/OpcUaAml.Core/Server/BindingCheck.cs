// Check bindings: every value of the document bound to this client's server
// beside its variable, so a person can trigger a signal at the plant and see
// which element reacts. The bindings are those Read values into document finds.
// Whether a binding is right is the person's call; nothing here ticks a row,
// and nothing is written into the document.

using System.ComponentModel;
using System.Globalization;
using System.Text;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>
/// A bound value under check: the element, its variable, the value now, when it last
/// changed and how often since the check began, and whether the person ticked it.
/// </summary>
public sealed class BindingCheckRow(InternalElementType? owner, string element, UaNodeAddress? address, string variable, string? problem = null) : INotifyPropertyChanged
{
    private bool _checked, _lit, _heard;

    /// <summary>The element that holds the binding.</summary>
    public InternalElementType? Owner { get; } = owner;

    /// <summary>The element's path from its instance hierarchy, with the attribute for a binding of an attribute.</summary>
    public string Element { get; } = element;

    /// <summary>The variable; null for a binding that could not be resolved.</summary>
    public UaNodeAddress? Address { get; } = address;

    /// <summary>Why the binding could not be resolved (a malformed NodeId, a browse path the server does not know); null for one that was.</summary>
    public string? Problem { get; } = problem;

    /// <summary>The variable's browse path on the server, or its NodeId where the server cannot say.</summary>
    public string Variable { get; } = variable;

    /// <summary>The server's name where several are checked at once; empty otherwise.</summary>
    public string Server { get; set; } = "";

    public string Value { get; private set; } = "";
    public bool Good { get; private set; }
    public string Status { get; private set; } = problem == null ? "" : "Unresolved";

    /// <summary>The quality of the last value the server reported.</summary>
    public UaQuality Quality { get; private set; } = UaQuality.Good;

    /// <summary>When the source gave the last value, UTC; null where the server did not say.</summary>
    public DateTime? SourceTimestamp { get; private set; }

    /// <summary>Since when the value is not current: its server's connection was lost then; null while it is.</summary>
    public DateTime? StaleSince { get; private set; }

    /// <summary>Whether the value is not current (<see cref="StaleSince"/>), for a list to grey it.</summary>
    public bool Stale => StaleSince != null;

    /// <summary><see cref="SourceTimestamp"/> in this computer's time, for a list.</summary>
    public DateTime? SourceTime => SourceTimestamp?.ToLocalTime();

    /// <summary>The connection to the value's server is lost: the value stays, as one not current since <paramref name="since"/>.</summary>
    public void MarkStale(DateTime since)
    {
        if (StaleSince != null) return;
        StaleSince = since;
        Raise(null);
    }

    /// <summary>When the value last changed while checking; null before its first change.</summary>
    public DateTime? Last { get; private set; }

    /// <summary>How often the value changed since the check began.</summary>
    public int Changes { get; private set; }

    /// <summary>Ticked by the person: the binding is right.</summary>
    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Raise(nameof(Checked)); }
    }

    /// <summary>Lit for a moment after a change, for the list to show.</summary>
    public bool Lit
    {
        get => _lit;
        set { if (_lit == value) return; _lit = value; Raise(nameof(Lit)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// A value the server reported. The first good one is where the value stands, no change
    /// (a server may report BadWaitingForInitialData before it); after it a change is another
    /// value or another state (good or bad). True for a change.
    /// </summary>
    public bool Take(UaReadResult read, DateTime at)
    {
        // An Uncertain value is a value: shown, with its status.
        var usable = read.Quality != UaQuality.Bad;
        var value = usable ? read.ValueText ?? "" : "";
        var status = read.Good ? "Good" : read.Status;
        var change = _heard && (value != Value || read.Good != Good);
        if (read.Good) _heard = true;
        Value = value;
        Good = read.Good;
        Status = status;
        Quality = read.Quality;
        SourceTimestamp = read.SourceTimestamp;
        StaleSince = null;
        if (change)
        {
            Last = at;
            Changes++;
        }
        Raise(null);
        return change;
    }

    /// <summary>Begins again: no change counted, the value and the tick stay.</summary>
    public void Restart()
    {
        Last = null;
        Changes = 0;
        Raise(null);
    }

    /// <summary>What a screen reader says of the row, the quality in words where it is not Good (review 2026-12-04).</summary>
    public override string ToString() =>
        StaleSince is { } since ? $"{Element}: {Value}, stale since {since.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}"
        : Quality == UaQuality.Bad && Status.Length > 0 && Problem == null ? $"{Element}: bad ({Status})"
        : Quality == UaQuality.Uncertain ? $"{Element}: {Value}, uncertain ({Status})"
        : $"{Element}: {Value}";

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class BindingCheck
{
    /// <summary>
    /// A row for every value bound to this client's server, below <paramref name="under"/>
    /// and including it when given, in document order, with the variable's browse path; and a
    /// row, after them, for every binding that could not be resolved, saying why.
    /// <paramref name="paths"/> keeps the browse paths read, for the next call.
    /// </summary>
    public static async Task<IReadOnlyList<BindingCheckRow>> RowsAsync(CAEXDocument doc, UaClient client, InternalElementType? under,
        IDictionary<UaNodeAddress, string>? paths = null, CancellationToken ct = default)
    {
        var unresolved = new List<ValueSnapshot.Unresolved>();
        var (targets, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, unresolved, ct);
        targets = ValueSnapshot.Below(targets, under);
        paths ??= new Dictionary<UaNodeAddress, string>();
        // The paths of all variables not known yet in a few requests, not several each (industry round P3).
        var open = targets.Select(t => t.Address).Distinct().Where(a => !paths.ContainsKey(a)).ToList();
        IReadOnlyDictionary<UaNodeAddress, string> found;
        try { found = await client.PathTextsAsync(open, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { found = new Dictionary<UaNodeAddress, string>(); }
        // No such node or a namespace the server lacks: the row shows the NodeId, and the check tells the rest.
        foreach (var address in open) paths[address] = found.TryGetValue(address, out var path) ? path : address.ToString();
        var rows = targets.Select(t => new BindingCheckRow(t.Owner, PathOf(t.Owner, t.What), t.Address,
            paths[t.Address] is { Length: > 0 } p ? p : t.Address.ToString())).ToList();
        foreach (var u in unresolved.Where(u => under == null || u.Owner.Node == under.Node || u.Owner.Node.Ancestors().Contains(under.Node)))
            rows.Add(new BindingCheckRow(u.Owner, PathOf(u.Owner, u.What), null, "", u.Reason));
        return rows;
    }

    /// <summary>
    /// The check as CSV for <paramref name="culture"/>'s spreadsheet: the servers and the time, then a line per row
    /// with the value as the server gave it and, last, its server: the row's own, else the one server checked;
    /// with several, a row of none is left empty (review 2026-12-02). Last, so a spreadsheet reading by position
    /// finds the columns where they were before the column came (review 2026-12-02).
    /// </summary>
    public static string ToCsv(IEnumerable<BindingCheckRow> rows, IReadOnlyList<string> servers, DateTime at, CultureInfo? culture = null,
        Func<string, object?[], string>? t = null)
    {
        (string, bool) C(string text) => FileTexts.Cell(t, text);
        culture ??= CultureInfo.CurrentCulture;
        var separator = Csv.Separator(culture);
        var only = servers.Count == 1 ? servers[0] : "";
        var text = new StringBuilder();
        Csv.Line(text, separator, C(FileTexts.Server), (string.Join(", ", servers), false));
        Csv.Line(text, separator, C(FileTexts.CheckedAt), (Time(at), false));
        text.Append(Environment.NewLine);
        Csv.Line(text, separator, C(FileTexts.Checked), C(FileTexts.Element), C(FileTexts.Variable), C(FileTexts.NodeId), C(FileTexts.Value),
            C(FileTexts.LastChange), C(FileTexts.Changes), C(FileTexts.Status), C(FileTexts.Server), C(FileTexts.Quality), C(FileTexts.SourceTimestamp));
        foreach (var r in rows)
            Csv.Line(text, separator, C(r.Checked ? FileTexts.Yes : FileTexts.No), (r.Element, false),
                (r.Variable, false), (r.Address?.ToString() ?? "", false), Csv.Value(r.Value, culture), (r.Last is { } last ? Time(last) : "", false),
                (r.Changes.ToString(CultureInfo.InvariantCulture), true), (r.Problem ?? r.Status, false), (r.Server is { Length: > 0 } own ? own : only, false),
                r.Problem != null || r.Status.Length == 0 ? ("", false) : C(r.Stale ? FileTexts.QualityStale : FileTexts.QualityWord(r.Quality)), (FileTexts.Utc(r.SourceTimestamp), true));
        return text.ToString();
    }

    private static string Time(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The element's path from its instance hierarchy; an attribute's binding adds the attribute ("Motor/Speed").</summary>
    internal static string PathOf(InternalElementType owner, string what)
    {
        var parts = new List<string>();
        for (CAEXBasicObject? o = owner; o is CAEXObject c; o = c.CAEXParent as CAEXBasicObject)
        {
            parts.Insert(0, c.Name);
            if (c is InstanceHierarchyType) break;
        }
        var path = string.Join("/", parts);
        var own = owner.Name + "/";
        return what.StartsWith(own, StringComparison.Ordinal) ? path + what[(own.Length - 1)..] : path;
    }
}
