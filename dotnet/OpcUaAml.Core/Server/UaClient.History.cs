// The history of a variable (OPC 10000-11 HistoryRead, raw values): whether
// the server keeps one, and its values between two times, read page by page.
// Where the server keeps them, on the PLC or in a database beside it, is its
// own business; a history in another server (a historian with NodeIds of its
// own) is not read here.

using System.Globalization;
using System.Text;
using Opc.Ua;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>A value of a history, at the time its source gave it (UTC).</summary>
public sealed record UaHistoryValue(DateTime Time, object? Value, bool Good, string Status)
{
    /// <summary>The value as AML stores it.</summary>
    public string? ValueText => ValueFormatting.ToAml(Value);
}

/// <summary>
/// What a history read gave: the values, whether the limit cut it off, and the
/// server's status (Good, or why it gave none, such as BadHistoryOperationUnsupported;
/// with values, why it stopped partway).
/// </summary>
public sealed record UaHistory(IReadOnlyList<UaHistoryValue> Values, bool Truncated, string Status)
{
    public bool Good => Status == "Good";

    /// <summary>A bad status after values: the server stopped partway, the values are those it gave before.</summary>
    public bool Stopped => !Good && Values.Count > 0;

    /// <summary>How many values the server gave without any time, left out.</summary>
    public int Untimed { get; init; }

    /// <summary>
    /// The values as CSV for <paramref name="culture"/>'s spreadsheet: time in ISO 8601 UTC, value, status. A history
    /// the server stopped partway, or with values without a time left out, says so after an empty line at the end,
    /// where a spreadsheet keeps the columns above as they are (review 2026-12-02); the note through
    /// <paramref name="t"/> (<see cref="FileTexts"/>).
    /// </summary>
    public string ToCsv(CultureInfo? culture = null, Func<string, object?[], string>? t = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var separator = Csv.Separator(culture);
        var text = new StringBuilder();
        Csv.Line(text, separator, FileTexts.Cell(t, FileTexts.Time), FileTexts.Cell(t, FileTexts.Value), FileTexts.Cell(t, FileTexts.Status));
        foreach (var v in Values)
        {
            var number = Csv.Number(v.Value, culture);
            Csv.Line(text, separator, (v.Time.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture), false),
                (number ?? v.ValueText ?? "", number != null), (v.Status, false));
        }
        if (Stopped || Untimed > 0) text.Append(Environment.NewLine);
        if (Stopped) Csv.Line(text, separator, (FileTexts.T(t, FileTexts.HistoryStopped, Values.Count, Status), false));
        if (Untimed > 0) Csv.Line(text, separator, (FileTexts.T(t, FileTexts.HistoryUntimed, Untimed), false));
        return text.ToString();
    }
}

public sealed partial class UaClient
{
    /// <summary>Whether the server lets this client read the variable's history (HistoryRead in AccessLevel and UserAccessLevel).</summary>
    public async Task<bool> KeepsHistoryAsync(UaNodeAddress variable, CancellationToken ct = default)
    {
        var id = ToNodeId(variable);
        var read = new ReadValueIdCollection
        {
            new ReadValueId { NodeId = id, AttributeId = Attributes.AccessLevel },
            new ReadValueId { NodeId = id, AttributeId = Attributes.UserAccessLevel },
        };
        var r = (await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false)).Results;
        if (r[0].Value is not byte access) return false;
        var user = r[1].Value is byte u ? u : access;
        return (access & AccessLevels.HistoryRead) != 0 && (user & AccessLevels.HistoryRead) != 0;
    }

    /// <summary>The times a history read asks for: the source's, and the server's where the source gives none.</summary>
    internal const TimestampsToReturn HistoryTimestamps = TimestampsToReturn.Both;

    /// <summary>
    /// The raw values of the variable's history between <paramref name="fromUtc"/> and
    /// <paramref name="toUtc"/>; the newest first when <paramref name="fromUtc"/> is the
    /// later. At most <paramref name="max"/>, read <paramref name="pageSize"/> at a time;
    /// a continuation point left when stopping at the limit is given back to the server.
    /// </summary>
    public async Task<UaHistory> ReadHistoryAsync(UaNodeAddress variable, DateTime fromUtc, DateTime toUtc, int max = 10_000, int pageSize = 1000,
        CancellationToken ct = default)
    {
        var details = new ExtensionObject(new ReadRawModifiedDetails
        {
            StartTime = fromUtc, EndTime = toUtc, NumValuesPerNode = (uint)Math.Max(1, pageSize), IsReadModified = false, ReturnBounds = false,
        });
        var id = ToNodeId(variable);
        var values = new List<UaHistoryValue>();
        byte[]? point = null;
        HistoryReadValueIdCollection Nodes() => new() { new HistoryReadValueId { NodeId = id, ContinuationPoint = point } };
        // A server may give pages without values (a historian reads by time slices); so many rounds and no more.
        var rounds = Math.Max(10, 4 * max / Math.Max(1, pageSize));
        var cut = false;
        var untimed = 0;
        try
        {
            var page = 0;
            while (true)
            {
                page++;
                HistoryReadResponse response;
                try
                {
                    response = await Online.HistoryReadAsync(null, details, HistoryTimestamps, false, Nodes(), ct).ConfigureAwait(false);
                }
                // A later page that fails as a call (a timeout, the connection lost) keeps the pages before, as a bad
                // status does (review 2026-12-02). The continuation point is given back in finally: after a timeout
                // on this side the session may live on, and a PLC holds few (second review).
                catch (Exception ex) when (ex is ServiceResultException or UaConnectionException { Reconnecting: true } && page > 1 && !ct.IsCancellationRequested)
                {
                    var why = ex is ServiceResultException s ? Symbol(s.StatusCode) : Symbol(StatusCodes.BadNotConnected);
                    return new UaHistory(values.Count > max ? values.GetRange(0, max) : values, false, why) { Untimed = untimed };
                }
                var result = response.Results[0];
                if (StatusCode.IsBad(result.StatusCode))
                {
                    // Partway (an expired continuation point, say): the values read before stay, with the status that cut them off.
                    point = null;
                    return new UaHistory(values.Count > max ? values.GetRange(0, max) : values, false, Symbol(result.StatusCode)) { Untimed = untimed };
                }
                if (ExtensionObject.ToEncodeable(result.HistoryData) is HistoryData data)
                    untimed += Collect(data, _session.NamespaceUris, values);
                point = result.ContinuationPoint is { Length: > 0 } next ? next : null;
                if (values.Count >= max || point == null) break;
                if (--rounds == 0) { cut = true; break; }
            }
        }
        finally
        {
            // Stopped early, cancelled or failed: the server may free what it holds for the rest.
            if (point != null)
            {
                // Best effort, and not for long: a session that is gone does not hold the answer up.
                using var giveBack = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await _session.HistoryReadAsync(null, details, HistoryTimestamps, true, Nodes(), giveBack.Token).ConfigureAwait(false); }
                catch (Exception) { }
            }
        }
        var truncated = cut || values.Count > max || (values.Count >= max && point != null);
        return new UaHistory(values.Count > max ? values.GetRange(0, max) : values, truncated, "Good") { Untimed = untimed };
    }

    /// <summary>
    /// The values of a page of history into <paramref name="values"/>, at their source's time, else the
    /// server's; one with neither has no place in a history (it was drawn in the year 1, review 2026-11-27)
    /// and is left out. How many were left out.
    /// </summary>
    internal static int Collect(HistoryData data, NamespaceTable namespaces, List<UaHistoryValue> values)
    {
        var untimed = 0;
        foreach (var dv in data.DataValues)
        {
            var time = dv.SourceTimestamp != DateTime.MinValue ? dv.SourceTimestamp : dv.ServerTimestamp;
            if (time == DateTime.MinValue) { untimed++; continue; }
            values.Add(new UaHistoryValue(time, Portable(dv.Value, namespaces), StatusCode.IsGood(dv.StatusCode), Symbol(dv.StatusCode)));
        }
        return untimed;
    }
}
