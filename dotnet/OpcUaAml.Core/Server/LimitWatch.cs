// Watch limits: the limits a document sets for values bound to this client's
// server, checked against what the server reports. A limit is a CAEX
// constraint of the bound attribute (OrdinalScaledType: a minimum, a maximum or
// one value; NominalScaledType: the values allowed) or an alarm element the
// servers would raise (OPC 10000-9, as AlarmElements reads it) whose InputNode
// is a bound element. An UnknownType constraint is free text and not checked.
// Nothing is written into the document or the plant.

using System.ComponentModel;
using System.Globalization;
using System.Text;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Addressing;
using OpcUaAml.Alarms;

namespace OpcUaAml.Server;

/// <summary>What a limit asks of a value: a range, one of the values allowed, or an alarm's rule.</summary>
public enum LimitKind { Range, Allowed, AlarmHigh, AlarmLow, AlarmState }

/// <summary>Whether a value went out of its limit, came back, or neither.</summary>
public enum LimitChange { None, Out, Back }

/// <summary>
/// A limit of a bound value: the element that holds the binding, its path, the variable, and
/// the rule. For a range <see cref="Min"/> and <see cref="Max"/> are included (both the same for
/// one required value); for an alarm <see cref="Name"/> is the alarm element's.
/// </summary>
public sealed record Limit(InternalElementType Owner, string Element, UaNodeAddress Address, LimitKind Kind)
{
    public double? Min { get; init; }
    public double? Max { get; init; }

    /// <summary>The unit of the attribute the limit belongs to (its CAEX Unit); null without one.</summary>
    public string? Unit { get; init; }
    public IReadOnlyList<string> Allowed { get; init; } = [];

    /// <summary>The limit of a limit alarm.</summary>
    public double? Bound { get; init; }

    /// <summary>The normal value of a state alarm.</summary>
    public bool? Normal { get; init; }

    /// <summary>The constraint's name, or the alarm element's.</summary>
    public string Name { get; init; } = "";

    /// <summary>The alarm's message; empty for a constraint.</summary>
    public string Message { get; init; } = "";

    /// <summary>The server's name where several are watched at once; empty otherwise.</summary>
    public string Server { get; init; } = "";

    /// <summary>
    /// Whether <paramref name="value"/> (as the server reports it) is outside the limit; null
    /// where the value cannot tell: no number for a range or a limit alarm, no boolean for a
    /// state alarm, no value at all.
    /// </summary>
    public bool? Outside(object? value)
    {
        switch (Kind)
        {
            case LimitKind.Range:
                if (Reported(value) is not { } n) return null;
                return (Min is { } min && n < min) || (Max is { } max && n > max);
            case LimitKind.Allowed:
                if (value == null || value is Array || ValueFormatting.ToAml(value) is not { } text) return null;
                // An enumeration arrives as its number, its names are allowed (Opc2Aml lists them): no telling which.
                if (value is not (string or bool) && Number(value) != null && !Allowed.Any(a => Number(a) != null)) return null;
                return !Allowed.Any(a => Same(a, text, value));
            case LimitKind.AlarmHigh:
                return Reported(value) is { } high && Bound is { } over ? high > over : null;
            case LimitKind.AlarmLow:
                return Reported(value) is { } low && Bound is { } under ? low < under : null;
            default:
                return value is bool b && Normal is { } normal ? b != normal : null;
        }
    }

    /// <summary>
    /// The rule as a part of a sentence ("allowed 0 to 3000"): an English format and its
    /// arguments, for a list in the plugin's language and for a CSV.
    /// </summary>
    public (string Format, object[] Args) RuleParts => Kind switch
    {
        LimitKind.Range when Min is { } a && Max is { } b && a == b => ("exactly {0}", [Text(a)]),
        LimitKind.Range when Min is { } a && Max is { } b => ("allowed {0} to {1}", [Text(a), Text(b)]),
        LimitKind.Range when Min is { } a => ("at least {0}", [Text(a)]),
        LimitKind.Range => ("at most {0}", [Text(Max ?? 0)]),
        LimitKind.Allowed => ("allowed {0}", [string.Join(", ", Allowed)]),
        LimitKind.AlarmHigh => ("alarm {0} above {1}", [Name, Text(Bound ?? 0)]),
        LimitKind.AlarmLow => ("alarm {0} below {1}", [Name, Text(Bound ?? 0)]),
        _ => ("alarm {0} when not {1}", [Name, Normal == true ? "true" : "false"]),
    };

    /// <summary>The formats <see cref="RuleParts"/> gives, for the plugin's translations.</summary>
    public static readonly IReadOnlyList<string> RuleFormats =
    [
        "exactly {0}", "allowed {0} to {1}", "at least {0}", "at most {0}", "allowed {0}",
        "alarm {0} above {1}", "alarm {0} below {1}", "alarm {0} when not {1}",
    ];

    /// <summary>The rule in English: "allowed 0 to 3000".</summary>
    public string Rule => string.Format(CultureInfo.InvariantCulture, RuleParts.Format, RuleParts.Args);

    private static string Text(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A value as a finite number: a number of any type, or a text that is one; null otherwise.</summary>
    internal static double? Number(object? value) => Reported(value) is { } n && double.IsFinite(n) ? n : null;

    /// <summary>
    /// A value the server reported as a number, infinity included: an overflowing sensor is
    /// beyond any finite limit (review 2026-11-27). NaN tells nothing and is null.
    /// </summary>
    private static double? Reported(object? value)
    {
        double n;
        switch (value)
        {
            case null or bool or Array:
                return null;
            case string s:
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n)) return null;
                break;
            // Widened as it is written: 0.1f is 0.1, not 0.10000000149.
            case float f:
                n = double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                break;
            case IConvertible c:
                try { n = c.ToDouble(CultureInfo.InvariantCulture); }
                catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException) { return null; }
                break;
            default:
                return null;
        }
        return double.IsNaN(n) ? null : n;
    }

    /// <summary>An allowed value and the value's text: the same text regardless of case, the same number, or a boolean as 1 or 0.</summary>
    private static bool Same(string allowed, string text, object value)
    {
        var a = allowed.Trim();
        if (string.Equals(a, text.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (value is bool b) return a == (b ? "1" : "0");
        return Number(a) is { } x && Number(value) is { } y && x == y;
    }
}

/// <summary>
/// A limit under watch: the value now, whether it is out, since when (the last time it went
/// out), when it came back, and how often it went out since the watch began.
/// </summary>
public sealed class LimitRow(Limit limit) : INotifyPropertyChanged
{
    public Limit Limit { get; private set; } = limit;

    /// <summary>
    /// The same limit under another path, its element renamed or moved (cleanup 2026-12-01): the row
    /// takes it and keeps what it heard.
    /// </summary>
    public void Follow(Limit renamed)
    {
        if (renamed.Element == Limit.Element) return;
        Limit = renamed;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Limit)));
    }

    /// <summary>The server's name where several are watched at once; it follows when a server comes or goes.</summary>
    public string Server { get; set; } = limit.Server;

    /// <summary>The last value that was one (Good or Uncertain), as AML writes it.</summary>
    public string Value { get; private set; } = "";

    public bool Out { get; private set; }

    /// <summary>When the value last went out; null before it ever did.</summary>
    public DateTime? Since { get; private set; }

    /// <summary>When the value came back last; null while it is out, or before it was.</summary>
    public DateTime? Back { get; private set; }

    /// <summary>How often the value went out since the watch began.</summary>
    public int Times { get; private set; }

    /// <summary>The last value was Uncertain: it was judged all the same, and is marked.</summary>
    public bool Uncertain { get; private set; }

    /// <summary>The status of a Bad value, which tells nothing of the limit ("no valid value"); null while the value is usable.</summary>
    public string? NoValidValue { get; private set; }

    /// <summary>The quality of the last value the server reported.</summary>
    public UaQuality Quality { get; private set; } = UaQuality.Good;

    /// <summary>Whether the server reported a value at all since the watch began.</summary>
    public bool Heard { get; private set; }

    /// <summary>When the source gave the last value, UTC; null where the server did not say.</summary>
    public DateTime? SourceTimestamp { get; private set; }

    /// <summary>Since when the value is not current: its server's connection was lost then; null while it is.</summary>
    public DateTime? StaleSince { get; private set; }

    /// <summary>The connection to the value's server is lost: the row stays as it was, as not current since <paramref name="since"/>.</summary>
    public void MarkStale(DateTime since)
    {
        if (StaleSince != null) return;
        StaleSince = since;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// A value the server reported. An Uncertain one is judged and marked; a Bad one judges
    /// nothing and leaves the row without a valid value (its status said); one that cannot tell
    /// the limit (a text for a range) changes nothing; a value out already at the first read went out then.
    /// </summary>
    public LimitChange Take(UaReadResult read, DateTime at)
    {
        Heard = true;
        Quality = read.Quality;
        SourceTimestamp = read.SourceTimestamp;
        StaleSince = null;
        if (read.Quality == UaQuality.Bad)
        {
            NoValidValue = read.Status;
            Uncertain = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
            return LimitChange.None;
        }
        NoValidValue = null;
        Uncertain = read.Quality == UaQuality.Uncertain;
        Value = read.ValueText ?? "";
        var change = LimitChange.None;
        switch (Limit.Outside(read.Value))
        {
            case true when !Out:
                Out = true;
                Since = at;
                Back = null;
                Times++;
                change = LimitChange.Out;
                break;
            case false when Out:
                Out = false;
                Back = at;
                change = LimitChange.Back;
                break;
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        return change;
    }

    /// <summary>What a screen reader says of the row.</summary>
    public override string ToString() => $"{Limit.Element}: {Value}, {Limit.Rule}";
}

public static class LimitWatch
{
    /// <summary>
    /// The limits of the values bound to this client's server, in document order: the
    /// constraints of each bound attribute, then the alarms that watch it. A constraint
    /// whose bounds are no numbers, or that allows no value, is left out, as is an alarm
    /// the servers could not raise.
    /// </summary>
    public static async Task<IReadOnlyList<Limit>> LimitsAsync(CAEXDocument doc, UaClient client, CancellationToken ct = default)
    {
        var (targets, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, ct);
        var alarms = AlarmElements.In(doc).Where(a => AlarmElements.Problem(a) == null).ToList();
        var limits = new List<Limit>();
        foreach (var t in targets)
        {
            var path = BindingCheck.PathOf(t.Owner, t.What);
            if (t.Attribute() is { } attribute)
                foreach (var c in attribute.Constraint)
                    if (FromConstraint(t, path, c) is { } limit) limits.Add(limit);
            // An alarm watches an element, so its binding of the Value, not one of another attribute.
            if (t.What != t.Owner.Name) continue;
            foreach (var a in alarms.Where(a => a.Input!.Node == t.Owner.Node))
            {
                var kind = a.Kind switch { AlarmKind.High => LimitKind.AlarmHigh, AlarmKind.Low => LimitKind.AlarmLow, _ => LimitKind.AlarmState };
                limits.Add(new Limit(t.Owner, path, t.Address, kind) { Bound = a.Limit, Normal = a.Normal, Name = a.Element.Name, Message = a.Message });
            }
        }
        return limits;
    }

    private static Limit? FromConstraint(ValueSnapshot.Target t, string path, AttributeValueRequirementType c) =>
        FromConstraint(t.Owner, path, t.Address, c) is { } limit ? limit with { Unit = UnitOf(t.Attribute()) } : null;

    /// <summary>An attribute's CAEX Unit; null when it has none.</summary>
    private static string? UnitOf(AttributeType? attribute) => attribute?.Unit is { Length: > 0 } unit ? unit.Trim() : null;

    /// <summary>
    /// The limits the document sets for one binding, without a server: the constraints of its
    /// attribute and, for the Value of an element, the alarms that watch the element. The address
    /// is what the document says, unresolved.
    /// </summary>
    public static IReadOnlyList<Limit> OfBinding(InternalElementType owner, AttributeType? attribute, bool elementValue, UaNodeAddress address, IReadOnlyList<AlarmElement> alarms)
    {
        var path = BindingCheck.PathOf(owner, elementValue ? owner.Name : $"{owner.Name}/{attribute?.Name}");
        var limits = new List<Limit>();
        if (attribute != null)
            foreach (var c in attribute.Constraint)
                if (FromConstraint(owner, path, address, c) is { } limit) limits.Add(limit with { Unit = UnitOf(attribute) });
        if (elementValue)
            foreach (var a in alarms.Where(a => a.Input?.Node == owner.Node && AlarmElements.Problem(a) == null))
            {
                var kind = a.Kind switch { AlarmKind.High => LimitKind.AlarmHigh, AlarmKind.Low => LimitKind.AlarmLow, _ => LimitKind.AlarmState };
                limits.Add(new Limit(owner, path, address, kind) { Bound = a.Limit, Normal = a.Normal, Name = a.Element.Name, Message = a.Message });
            }
        return limits;
    }

    private static Limit? FromConstraint(InternalElementType owner, string path, UaNodeAddress address, AttributeValueRequirementType c)
    {
        if (c.OrdinalScaledType is { Node: not null } ordinal)
        {
            var min = Limit.Number(ordinal.RequiredMinValue);
            var max = Limit.Number(ordinal.RequiredMaxValue);
            if (Limit.Number(ordinal.RequiredValue) is { } exactly) min = max = exactly;
            return min == null && max == null ? null : new Limit(owner, path, address, LimitKind.Range) { Min = min, Max = max, Name = c.Name ?? "" };
        }
        if (c.NominalScaledType is { Node: not null } nominal)
        {
            var allowed = nominal.RequiredValue.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            return allowed.Count == 0 ? null : new Limit(owner, path, address, LimitKind.Allowed) { Allowed = allowed, Name = c.Name ?? "" };
        }
        return null;
    }

    /// <summary>
    /// The limits the document defines, whatever is bound, as text: it changes when a constraint
    /// or an alarm does, not when a value does. For following a document without asking the server.
    /// </summary>
    public static string Definitions(CAEXDocument doc)
    {
        var text = new StringBuilder();
        foreach (var ie in doc.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()))
            foreach (var attribute in All(ie.Attribute))
                foreach (var c in attribute.Constraint)
                    text.Append(ie.ID).Append('/').Append(attribute.Name).Append(':')
                        .Append(c.Node.ToString(System.Xml.Linq.SaveOptions.DisableFormatting)).Append('\n');
        foreach (var a in AlarmElements.In(doc))
            text.Append(a.Element.ID).Append('|').Append(a.Kind).Append('|').Append(a.Input?.ID).Append('|')
                .Append(a.Limit?.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(a.Normal).Append('|')
                .Append(a.Element.Name).Append('|').Append(a.Message).Append('\n');
        return text.ToString();
    }

    private static IEnumerable<AttributeType> All(IEnumerable<AttributeType> attributes) =>
        attributes.SelectMany(a => All(a.Attribute).Prepend(a));

    /// <summary>
    /// The limits that were out as CSV for <paramref name="culture"/>'s spreadsheet: the servers and the time, then a
    /// line per row with the value as the server gave it and, last, its server: the row's own, else the one server
    /// watched; with several, a row of none is left empty (review 2026-12-02).
    /// </summary>
    public static string ToCsv(IEnumerable<LimitRow> rows, IReadOnlyList<string> servers, DateTime at, CultureInfo? culture = null,
        Func<string, object?[], string>? t = null)
    {
        (string, bool) C(string text) => FileTexts.Cell(t, text);
        culture ??= CultureInfo.CurrentCulture;
        var separator = Csv.Separator(culture);
        var only = servers.Count == 1 ? servers[0] : "";
        var text = new StringBuilder();
        Csv.Line(text, separator, C(FileTexts.Server), (string.Join(", ", servers), false));
        Csv.Line(text, separator, C(FileTexts.SavedAt), (Time(at), false));
        text.Append(Environment.NewLine);
        Csv.Line(text, separator, C(FileTexts.Since), C(FileTexts.Element), C(FileTexts.Value), C(FileTexts.Limit), C(FileTexts.State),
            C(FileTexts.BackAt), C(FileTexts.Times), C(FileTexts.Server), C(FileTexts.Quality), C(FileTexts.SourceTimestamp));
        foreach (var r in rows)
            Csv.Line(text, separator, (r.Since is { } since ? Time(since) : "", false), (r.Limit.Element, false),
                Csv.Value(r.Value, culture),
                (t != null ? t(r.Limit.RuleParts.Format, r.Limit.RuleParts.Args.Cast<object?>().ToArray()) : r.Limit.Rule, false), C(r.Out ? FileTexts.Out : FileTexts.Back), (r.Back is { } back ? Time(back) : "", false),
                (r.Times.ToString(CultureInfo.InvariantCulture), true), (r.Server is { Length: > 0 } own ? own : only, false),
                // Nothing for a limit never read, "stale" while its connection is lost (review 2026-12-04).
                !r.Heard ? ("", false) : C(r.StaleSince != null ? FileTexts.QualityStale : FileTexts.QualityWord(r.Quality)),
                (FileTexts.Utc(r.SourceTimestamp), true));
        return text.ToString();
    }

    private static string Time(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
