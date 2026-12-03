using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Whole-branch review, I1: a connection lost while the model's values were written became "refused:
/// UaConnectionException", counted as refused, and the window said it stopped at the first refusal. Writing stops
/// with "connection lost" now; values not sent and values without an answer are counted on their own.
/// </summary>
public class ModelValuesLostTests
{
    private static List<ModelValueRow> Rows(int count) => Enumerable.Range(1, count).Select(i => new ModelValueRow(null, $"Speed{i}",
        new UaNodeAddress("urn:plant", UaIdType.Numeric, (1000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        "Machine/Speed", i.ToString(System.Globalization.CultureInfo.InvariantCulture), "0", ModelValueState.Differs, null, null)).ToList();

    [Fact]
    public async Task A_connection_lost_before_sending_stops_with_connection_lost_and_refuses_nothing()
    {
        var rows = Rows(5);
        Task<IReadOnlyList<UaWriteResult?>> Lost(IReadOnlyList<(UaNodeAddress Variable, string Text)> values, bool stop, CancellationToken ct) =>
            throw new UaConnectionException("The connection to opc.tcp://plc:4840 was lost; it is being restored.") { Reconnecting = true };

        var report = await ModelValues.WriteThroughAsync(Lost, rows, stopAtFirstRefusal: false);

        Assert.Equal(ModelValueStop.ConnectionLost, report.Stopped);
        Assert.Empty(report.Results);
        Assert.Equal(5, report.NotAttempted.Count);
        Assert.Equal(0, report.Refused);
        Assert.Contains("being restored", report.Problem);
    }

    [Fact]
    public async Task Values_without_an_answer_stop_writing_and_are_counted_apart_from_refusals()
    {
        var rows = Rows(30);
        var calls = 0;
        Task<IReadOnlyList<UaWriteResult?>> Server(IReadOnlyList<(UaNodeAddress Variable, string Text)> values, bool stop, CancellationToken ct)
        {
            calls++;
            // The first request is answered; the second gets no answer, as when the line drops while it waits.
            IReadOnlyList<UaWriteResult?> answers = calls == 1
                ? values.Select(_ => (UaWriteResult?)new UaWriteResult(true, "Good")).ToList()
                : values.Select(_ => (UaWriteResult?)new UaWriteResult(false, "Unknown (BadRequestTimeout): may have reached the plant") { Unknown = true }).ToList();
            return Task.FromResult(answers);
        }

        var report = await ModelValues.WriteThroughAsync(Server, rows, stopAtFirstRefusal: false);

        Assert.Equal(ModelValueStop.ConnectionLost, report.Stopped);
        Assert.Equal(2, calls);
        Assert.Equal((1, 0, 10, 0), (report.Written, report.Refused, report.Unanswered, report.NotSent));
        // No answer is said as such, not as a connection lost (final review, M5).
        Assert.Equal(ModelValues.NoAnswer, report.Problem);
        Assert.Equal(19, report.NotAttempted.Count);
    }

    [Fact]
    public async Task Values_not_sent_after_a_lost_request_are_counted_as_not_sent()
    {
        var rows = Rows(3);
        Task<IReadOnlyList<UaWriteResult?>> Server(IReadOnlyList<(UaNodeAddress Variable, string Text)> values, bool stop, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<UaWriteResult?>>(values.Select((_, k) => (UaWriteResult?)(k == 0
                ? new UaWriteResult(false, "Unknown (BadConnectionClosed): may have reached the plant") { Unknown = true }
                : new UaWriteResult(false, "Not sent (an earlier request got no answer)") { NotSent = true })).ToList());

        var report = await ModelValues.WriteThroughAsync(Server, rows, stopAtFirstRefusal: false);

        Assert.Equal(ModelValueStop.ConnectionLost, report.Stopped);
        Assert.Equal((0, 0, 1), (report.Written, report.Refused, report.Unanswered));
    }
}
