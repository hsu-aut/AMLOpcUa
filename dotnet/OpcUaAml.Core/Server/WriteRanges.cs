// What a value may be before it is written: the EURange and the InstrumentRange a
// server states for an analog variable (OPC 10000-8, AnalogItemType), and the limits
// the model sets for the bound attribute (the CAEX constraints the limit watch knows).
// Writing outside is not refused (a plant may need it); the plugin names the range and
// its unit and asks a second time.

using System.Globalization;
using Opc.Ua;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>A range of OPC 10000-8 (Range): from <see cref="Low"/> to <see cref="High"/>, both included.</summary>
public sealed record UaRange(double Low, double High)
{
    /// <summary>
    /// Whether the range says something: 0 to 0 (what a PLC leaves unset), a low above the high, or
    /// NaN tell nothing and are not judged.
    /// </summary>
    public bool Meaningful => !double.IsNaN(Low) && !double.IsNaN(High) && Low <= High && !(Low == 0 && High == 0);
}

/// <summary>The ranges and the unit of a variable as its server states them; null where it has none.</summary>
public sealed record UaValueRange(UaRange? EURange, UaRange? InstrumentRange, EngineeringUnit? Unit)
{
    public static readonly UaValueRange None = new(null, null, null);
}

/// <summary>Where a range comes from.</summary>
public enum RangeSource { EURange, InstrumentRange, Model }

/// <summary>A range a value lies outside: from the server, or a limit of the model.</summary>
public sealed record RangeViolation(RangeSource Source, string Name, double? Low, double? High, IReadOnlyList<string> Allowed, string? Unit)
{
    /// <summary>The model's limit, for its rule in the plugin's words.</summary>
    public Limit? Limit { get; init; }

    /// <summary>The range in English: "EURange 0 to 3000 1/min", "Allowed speed: at most 2000 1/min".</summary>
    public string Text
    {
        get
        {
            var unit = Unit is { Length: > 0 } u ? " " + u : "";
            return Source switch
            {
                RangeSource.Model when Limit is { Kind: LimitKind.Allowed } => $"{Name}: {Limit.Rule}",
                RangeSource.Model when Limit != null => $"{Name}: {Limit.Rule}{unit}",
                _ => $"{Source} {Number(Low)} to {Number(High)}{unit}",
            };
        }
    }

    internal static string Number(double? d) => d?.ToString("R", CultureInfo.InvariantCulture) ?? "";
}

public static class WriteRanges
{
    /// <summary>
    /// The ranges <paramref name="value"/> (as typed for the variable) lies outside: the server's
    /// EURange and InstrumentRange, then the model's limits that are ranges or lists of values. Each
    /// element of an array is checked; a value that is no number is judged by a list of values only.
    /// </summary>
    public static IReadOnlyList<RangeViolation> Check(object? value, UaValueRange? server, IEnumerable<Limit> limits)
    {
        var elements = value is Array array and not byte[] ? array.Cast<object?>().ToList() : [value];
        var unit = server?.Unit?.DisplayName is { Length: > 0 } shown ? shown : null;
        var found = new List<RangeViolation>();
        void Range(RangeSource source, UaRange? range)
        {
            if (range is not { Meaningful: true }) return;
            if (elements.Any(e => NotFinite(e) || Limit.Number(e) is { } n && (n < range.Low || n > range.High)))
                found.Add(new RangeViolation(source, source.ToString(), range.Low, range.High, [], unit));
        }
        Range(RangeSource.EURange, server?.EURange);
        Range(RangeSource.InstrumentRange, server?.InstrumentRange);
        foreach (var limit in limits.Where(l => l.Kind is LimitKind.Range or LimitKind.Allowed))
            // NaN and ±Infinity lie outside every range, also one with a single end (review 2026-12-02).
            if (elements.Any(e => limit.Outside(e) == true || limit.Kind == LimitKind.Range && NotFinite(e)))
                // In the unit of the model's attribute, which need not be the server's (review 2026-12-02).
                found.Add(new RangeViolation(RangeSource.Model, limit.Name, limit.Min, limit.Max, limit.Allowed, limit.Unit) { Limit = limit });
        return found;
    }

    /// <summary>A number that is NaN or infinite: no value a range can hold.</summary>
    private static bool NotFinite(object? value) => value switch
    {
        double d => !double.IsFinite(d),
        float f => !float.IsFinite(f),
        _ => false,
    };
}

public sealed partial class UaClient
{
    /// <summary>
    /// The EURange, InstrumentRange and EngineeringUnits of several variables in two requests (the
    /// paths to the properties, then their values); <see cref="UaValueRange.None"/> for a variable
    /// that has none of them, or a node that is gone.
    /// </summary>
    public async Task<IReadOnlyList<UaValueRange>> ReadRangesAsync(IReadOnlyList<UaNodeAddress> variables, CancellationToken ct = default)
    {
        var found = Enumerable.Repeat(UaValueRange.None, variables.Count).ToArray();
        if (variables.Count == 0) return found;
        string[] names = [BrowseNames.EURange, BrowseNames.InstrumentRange, BrowseNames.EngineeringUnits];
        var paths = new BrowsePathCollection();
        var asked = new List<(int Variable, int Property)>();
        for (var i = 0; i < variables.Count; i++)
        {
            NodeId start;
            try { start = ToNodeId(variables[i]); }
            catch (FormatException) { continue; }
            for (var p = 0; p < names.Length; p++)
            {
                paths.Add(new BrowsePath
                {
                    StartingNode = start,
                    RelativePath = new RelativePath
                    {
                        Elements = new RelativePathElementCollection
                        {
                            new RelativePathElement
                            {
                                ReferenceTypeId = ReferenceTypeIds.HasProperty, IsInverse = false, IncludeSubtypes = true,
                                TargetName = new QualifiedName(names[p]),
                            },
                        },
                    },
                });
                asked.Add((i, p));
            }
        }
        if (paths.Count == 0) return found;
        var targets = await _session.TranslateBrowsePathsToNodeIdsAsync(null, paths, ct).ConfigureAwait(false);
        var read = new ReadValueIdCollection();
        var of = new List<(int Variable, int Property)>();
        for (var k = 0; k < targets.Results.Count; k++)
        {
            var result = targets.Results[k];
            if (!StatusCode.IsGood(result.StatusCode) || result.Targets.Count == 0) continue;
            read.Add(new ReadValueId { NodeId = ExpandedNodeId.ToNodeId(result.Targets[0].TargetId, _session.NamespaceUris), AttributeId = Attributes.Value });
            of.Add(asked[k]);
        }
        if (read.Count == 0) return found;
        var values = await _session.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false);
        for (var k = 0; k < values.Results.Count; k++)
        {
            var dv = values.Results[k];
            if (!StatusCode.IsGood(dv.StatusCode)) continue;
            var body = dv.Value is ExtensionObject { Body: { } inner } ? inner : dv.Value;
            var (variable, property) = of[k];
            var now = found[variable];
            found[variable] = (property, body) switch
            {
                (0, Opc.Ua.Range r) => now with { EURange = new UaRange(r.Low, r.High) },
                (1, Opc.Ua.Range r) => now with { InstrumentRange = new UaRange(r.Low, r.High) },
                (2, EUInformation e) => now with { Unit = EngineeringUnit.Of(e.NamespaceUri, e.UnitId, e.DisplayName?.Text, e.Description?.Text) },
                _ => now,
            };
        }
        return found;
    }
}
