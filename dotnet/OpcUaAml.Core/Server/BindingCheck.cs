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
public sealed class BindingCheckRow(InternalElementType? owner, string element, UaNodeAddress address, string variable) : INotifyPropertyChanged
{
    private bool _checked, _lit, _heard;

    /// <summary>The element that holds the binding.</summary>
    public InternalElementType? Owner { get; } = owner;

    /// <summary>The element's path from its instance hierarchy, with the attribute for a binding of an attribute.</summary>
    public string Element { get; } = element;

    public UaNodeAddress Address { get; } = address;

    /// <summary>The variable's browse path on the server, or its NodeId where the server cannot say.</summary>
    public string Variable { get; } = variable;

    public string Value { get; private set; } = "";
    public bool Good { get; private set; }
    public string Status { get; private set; } = "";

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
    /// A value the server reported. The first one is where the value stands, no change;
    /// after it a change is another value or another state (good or bad). True for a change.
    /// </summary>
    public bool Take(UaReadResult read, DateTime at)
    {
        var value = read.Good ? read.ValueText ?? "" : "";
        var status = read.Good ? "Good" : read.Status;
        var change = _heard && (value != Value || read.Good != Good);
        _heard = true;
        Value = value;
        Good = read.Good;
        Status = status;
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

    /// <summary>What a screen reader says of the row.</summary>
    public override string ToString() => $"{Element}: {Value}";

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class BindingCheck
{
    /// <summary>
    /// A row for every value bound to this client's server, below <paramref name="under"/>
    /// and including it when given, in document order, with the variable's browse path.
    /// </summary>
    public static async Task<IReadOnlyList<BindingCheckRow>> RowsAsync(CAEXDocument doc, UaClient client, InternalElementType? under,
        CancellationToken ct = default)
    {
        var (targets, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, ct);
        targets = ValueSnapshot.Below(targets, under);
        var paths = new Dictionary<UaNodeAddress, string>();
        foreach (var address in targets.Select(t => t.Address).Distinct())
        {
            try { paths[address] = string.Join("/", (await client.PathAsync(address, ct)).Skip(1).Select(p => p.DisplayName)); }
            // No such node or a namespace the server lacks: the row shows the NodeId, and the check tells the rest.
            catch (Exception) when (!ct.IsCancellationRequested) { paths[address] = address.ToString(); }
        }
        return targets.Select(t => new BindingCheckRow(t.Owner, PathOf(t), t.Address, paths[t.Address] is { Length: > 0 } p ? p : t.Address.ToString())).ToList();
    }

    /// <summary>The check as CSV for <paramref name="culture"/>'s spreadsheet: the server and the time, then a line per row.</summary>
    public static string ToCsv(IEnumerable<BindingCheckRow> rows, string server, DateTime at, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var separator = Csv.Separator(culture);
        var text = new StringBuilder();
        Csv.Line(text, separator, ("Server", false), (server, false));
        Csv.Line(text, separator, ("Checked at", false), (Time(at), false));
        text.Append(Environment.NewLine);
        Csv.Line(text, separator, ("Checked", false), ("Element", false), ("Variable", false), ("NodeId", false), ("Value", false),
            ("Last change", false), ("Changes", false));
        foreach (var r in rows)
        {
            var number = double.TryParse(r.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? Csv.Number(d, culture) : null;
            Csv.Line(text, separator, (r.Checked ? "yes" : "no", false), (r.Element, false), (r.Variable, false), (r.Address.ToString(), false),
                (number ?? r.Value, number != null), (r.Last is { } last ? Time(last) : "", false),
                (r.Changes.ToString(CultureInfo.InvariantCulture), true));
        }
        return text.ToString();
    }

    private static string Time(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The element's path from its instance hierarchy; an attribute's binding adds the attribute ("Motor/Speed").</summary>
    private static string PathOf(ValueSnapshot.Target target)
    {
        var parts = new List<string>();
        for (CAEXBasicObject? o = target.Owner; o is CAEXObject c; o = c.CAEXParent as CAEXBasicObject)
        {
            parts.Insert(0, c.Name);
            if (c is InstanceHierarchyType) break;
        }
        var path = string.Join("/", parts);
        var own = target.Owner.Name + "/";
        return target.What.StartsWith(own, StringComparison.Ordinal) ? path + target.What[(own.Length - 1)..] : path;
    }
}
