// The model's values into the plant: each value of the document bound to this
// client's server beside the variable's value now, whether it may be written
// and why not, and writing those chosen. The counterpart of ValueSnapshot,
// which reads the plant into the model; the bindings are the same.

using Aml.Engine.CAEX;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>Where a value of the model stands against the plant's.</summary>
public enum ModelValueState
{
    /// <summary>The plant holds another value and takes the model's.</summary>
    Differs,
    /// <summary>The plant holds the model's value already.</summary>
    Same,
    /// <summary>The server lets this client only read the variable.</summary>
    ReadOnly,
    /// <summary>The model holds no value for it.</summary>
    NoModelValue,
    /// <summary>The model's text is no value of the variable's type.</summary>
    NotAValue,
    /// <summary>The server cannot say what the variable is (no such node, no variable).</summary>
    Unreadable,
    /// <summary>Several elements bound to the variable hold different values.</summary>
    Conflict,
}

/// <summary>A bound value of the model beside the plant's: as typed for the variable, the plant's value as it would be typed.</summary>
public sealed record ModelValueRow(InternalElementType? Element, string What, UaNodeAddress Address, string? VariablePath,
    string? ModelText, string? PlantText, ModelValueState State, ValueEntryException? Problem, string? Status)
{
    /// <summary>A row that can be written: the plant takes the model's value.</summary>
    public bool Writable => State is ModelValueState.Differs or ModelValueState.Same;

    /// <summary>The ranges the model's value lies outside: the server's EURange and InstrumentRange, the model's own limits.</summary>
    public IReadOnlyList<RangeViolation> Outside { get; init; } = [];

    /// <summary>The unit the model gives the value (the attribute's CAEX Unit); null without one.</summary>
    public string? ModelUnit { get; init; }

    /// <summary>The unit the server states for the variable (EngineeringUnits); null without one.</summary>
    public EngineeringUnit? PlantUnit { get; init; }

    /// <summary>The ranges could not be read from the server: the value was not checked against them.</summary>
    public bool RangesUnknown { get; init; }

    /// <summary>Model and plant name different units: the number would mean another quantity (review 2026-12-02).</summary>
    public bool UnitDiffers => ModelUnit != null && PlantUnit is { } plant && !EngineeringUnit.Same(ModelUnit, plant);
}

/// <summary>Why writing model values stopped before the last row.</summary>
public enum ModelValueStop
{
    /// <summary>Every row was attempted.</summary>
    None,
    /// <summary>The server refused a row, and writing was to stop at the first refusal.</summary>
    Refused,
    /// <summary>The user stopped it.</summary>
    Cancelled,
    /// <summary>The write log could not be written: nothing more was sent.</summary>
    LogUnavailable,
    /// <summary>The administrator locked writing.</summary>
    Locked,
}

/// <summary>What writing model values one after another gave: the rows attempted with the server's answers, the rows not attempted, and why it stopped.</summary>
public sealed record ModelValueWriteReport(IReadOnlyList<(ModelValueRow Row, UaWriteResult Result)> Results, IReadOnlyList<ModelValueRow> NotAttempted,
    ModelValueStop Stopped, string? Problem = null)
{
    public int Written => Results.Count(r => r.Result.Good);
    public int Refused => Results.Count - Written;
}

public static class ModelValues
{
    /// <summary>
    /// The units (CAEX Unit) the document gives the attributes bound to <paramref name="variable"/> on this
    /// client's server, each once: what Write value… compares with the plant's unit.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ModelUnitsAsync(CAEXDocument doc, UaClient client, UaNodeAddress variable, CancellationToken ct = default)
    {
        var (targets, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, ct);
        return targets.Where(t => t.Address == variable).Select(t => t.Attribute()?.Unit?.Trim()).OfType<string>()
            .Where(u => u.Length > 0).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Told when the ranges of the variables could not be read: for the plugin's log.</summary>
    public static event Action<string>? RangesUnreadable;

    /// <summary>
    /// Every value bound to this client's server (as Read values into document
    /// finds them), below <paramref name="under"/> and including it when given,
    /// with the plant's value and whether the model's may be written.
    /// </summary>
    public static async Task<IReadOnlyList<ModelValueRow>> CompareAsync(CAEXDocument doc, UaClient client, InternalElementType? under,
        CancellationToken ct = default)
    {
        var (targets, _, _) = await ValueSnapshot.ResolvedTargetsAsync(doc, client, ct);
        targets = ValueSnapshot.Below(targets, under);
        if (targets.Count == 0) return [];

        var reads = await client.ReadManyAsync(targets.Select(t => t.Address).ToList(), ct);
        // The ranges the server states, in one go; a server that cannot say has none, which is no reason to stop.
        var distinct = targets.Select(t => t.Address).Distinct().ToList();
        var ranges = new Dictionary<UaNodeAddress, UaValueRange>();
        var rangesUnknown = false;
        try
        {
            var read = await client.ReadRangesAsync(distinct, ct);
            for (var k = 0; k < distinct.Count; k++) ranges[distinct[k]] = read[k];
        }
        // Said in the window and the log (review 2026-12-02), not a reason to stop the comparison.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            rangesUnknown = true;
            RangesUnreadable?.Invoke($"The ranges of {distinct.Count} variable(s) could not be read from {client.EndpointUrl}: {ex.Message}");
        }
        var variables = new Dictionary<UaNodeAddress, (UaVariableInfo? Info, string? Path, string? Status)>();
        foreach (var address in targets.Select(t => t.Address).Distinct())
        {
            try
            {
                var info = await client.DescribeVariableAsync(address, ct);
                var path = await client.PathAsync(address, ct);
                variables[address] = (info, string.Join("/", path.Skip(1).Select(p => p.DisplayName)), null);
            }
            // No such node, a namespace the server lacks, a lost connection: this row, not the comparison.
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                variables[address] = (null, null, StatusOf(ex));
            }
        }

        var rows = new List<ModelValueRow>();
        var typed = new Dictionary<ModelValueRow, string>();
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var (info, path, status) = variables[target.Address];
            var model = target.Attribute()?.Value;
            if (string.IsNullOrEmpty(model)) model = null;
            if (info == null)
            {
                // The server's status, which a message in the user's language can show; the exception's text is English.
                rows.Add(new ModelValueRow(target.Owner, target.What, target.Address, path, model, null, ModelValueState.Unreadable, null,
                    status));
                continue;
            }
            var plant = reads[i].Good ? ValueEntry.ToText(info.BuiltInType, info.ValueRank, reads[i].Value) : null;
            ModelValueRow Row(ModelValueState state, ValueEntryException? problem = null) =>
                new(target.Owner, target.What, target.Address, path, model, plant, state, problem, reads[i].Good ? null : reads[i].Status);
            if (model == null) { rows.Add(Row(ModelValueState.NoModelValue)); continue; }
            if (!info.Writable) { rows.Add(Row(ModelValueState.ReadOnly)); continue; }
            // As Read values into document wrote it: arrays unquoted, bytes as Base64, which typing would read otherwise.
            if (reads[i].Good && model == reads[i].ValueText)
            {
                var same = Row(ModelValueState.Same);
                // Compared with the other elements of the variable in the plant's typed form.
                typed[same] = plant ?? model;
                rows.Add(same);
                continue;
            }
            string normal;
            try { normal = Typed(info, model); }
            catch (ValueEntryException ex)
            {
                var invalid = Row(ModelValueState.NotAValue, ex);
                // Still a value of the model for the variable: beside another, which is to be written is not clear
                // (review 2026-11-26). Its own text, apart from every typed one.
                typed[invalid] = "\0" + model;
                rows.Add(invalid);
                continue;
            }
            var row = Row(normal == plant ? ModelValueState.Same : ModelValueState.Differs) with
            {
                Outside = WriteRanges.Check(ValueEntry.Parse(info.BuiltInType, info.ValueRank, model), ranges.GetValueOrDefault(target.Address),
                    LimitWatch.OfBinding(target.Owner, target.Attribute(), false, target.Address, [])),
            };
            typed[row] = normal;
            rows.Add(row);
        }

        // One variable, two values of the model: which one the plant is to get is not for the plugin to decide.
        var contradicted = typed.GroupBy(t => t.Key.Address).Where(g => g.Select(t => t.Value).Distinct().Count() > 1)
            .SelectMany(g => g.Select(t => t.Key)).ToHashSet();
        // One row for each target, in its order: each gets the units of its attribute and its variable.
        return rows.Select((r, i) => (contradicted.Contains(r) ? r with { State = ModelValueState.Conflict } : r) with
        {
            ModelUnit = targets[i].Attribute()?.Unit is { Length: > 0 } unit ? unit.Trim() : null,
            PlantUnit = ranges.GetValueOrDefault(targets[i].Address)?.Unit,
            RangesUnknown = rangesUnknown,
        }).ToList();
    }

    /// <summary>
    /// Writes the model's value of each row into the plant; a variable that two
    /// rows share with the same value is written once. A row the server refuses,
    /// or whose text is no value of its type, has a result that is not good.
    /// </summary>
    public static async Task<IReadOnlyList<(ModelValueRow Row, UaWriteResult Result)>> WriteAsync(UaClient client, IReadOnlyList<ModelValueRow> rows,
        CancellationToken ct = default) =>
        (await WriteEachAsync(client, rows, stopAtFirstRefusal: false, stop: ct)).Results;

    /// <summary>
    /// Writes the rows one after another, as <see cref="WriteAsync"/> does, and says what happened to each:
    /// written, refused, or not attempted. <paramref name="stop"/> is looked at between two values only,
    /// never while a write waits for its answer, so a write sent is a write answered. With
    /// <paramref name="stopAtFirstRefusal"/> a refusal leaves the rows after it alone. A write log that
    /// cannot be written, or writing locked by the administrator, stops at once: nothing more is sent.
    /// <paramref name="each"/> hears each answer as it comes.
    /// </summary>
    public static async Task<ModelValueWriteReport> WriteEachAsync(UaClient client, IReadOnlyList<ModelValueRow> rows, bool stopAtFirstRefusal,
        Action<ModelValueRow, UaWriteResult>? each = null, CancellationToken stop = default)
    {
        var written = new Dictionary<(UaNodeAddress, string), UaWriteResult>();
        var results = new List<(ModelValueRow, UaWriteResult)>();
        ModelValueWriteReport Stopped(int at, ModelValueStop why, string? problem = null) => new(results, rows.Skip(at).ToList(), why, problem);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (stop.IsCancellationRequested) return Stopped(i, ModelValueStop.Cancelled);
            var text = row.ModelText ?? "";
            if (!written.TryGetValue((row.Address, text), out var result))
            {
                // A row that fails keeps the answers of those written before it: they are on the plant.
                try { result = await client.WriteValueAsync(row.Address, text, CancellationToken.None); }
                catch (WriteAuditException ex) { return Stopped(i, ModelValueStop.LogUnavailable, ex.Message); }
                catch (PolicyLockedException ex) { return Stopped(i, ModelValueStop.Locked, ex.Message); }
                // No answer: the value may be on the plant; the row says so, comparing again reads it back.
                catch (WriteOutcomeUnknownException ex) { result = new UaWriteResult(false, UaClient.UnknownStatus(ex.Status)) { Unknown = true }; }
                catch (ValueEntryException) { result = new UaWriteResult(false, "BadTypeMismatch"); }
                catch (Exception ex) { result = new UaWriteResult(false, StatusOf(ex)); }
                written[(row.Address, text)] = result;
            }
            results.Add((row, result));
            each?.Invoke(row, result);
            if (!result.Good && stopAtFirstRefusal && i + 1 < rows.Count) return Stopped(i + 1, ModelValueStop.Refused);
        }
        return new ModelValueWriteReport(results, [], ModelValueStop.None);
    }

    /// <summary>
    /// The status code a failure names, for a message in the user's language: the
    /// server's, the one in the client's text ("… is not a variable: BadNodeIdUnknown."),
    /// or BadNodeIdUnknown for an address the server cannot have (an unknown namespace).
    /// </summary>
    private static string StatusOf(Exception ex) => ex switch
    {
        Opc.Ua.ServiceResultException s => Opc.Ua.StatusCode.LookupSymbolicId(s.StatusCode) ?? s.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
        FormatException => "BadNodeIdUnknown",
        _ => System.Text.RegularExpressions.Regex.Match(ex.Message, @"\b(Bad|Uncertain)\w+") is { Success: true } m ? m.Value : ex.GetType().Name,
    };

    /// <summary>The model's text as it is typed for the variable, so that 1200 and 1200.0 are the same.</summary>
    private static string Typed(UaVariableInfo info, string text) =>
        ValueEntry.ToText(info.BuiltInType, info.ValueRank, ValueEntry.Parse(info.BuiltInType, info.ValueRank, text));
}
