using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Write model values to the plant… (2026-11-26): the table ticks what differs and
/// the plant takes, says why a row cannot be written, counts what will be written,
/// and after writing shows each row's result.
/// </summary>
public class ModelValuesWindowTests
{
    private static UaNodeAddress Node(int id) => new("urn:x", UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static ModelValueRow Row(string what, int id, ModelValueState state, string? model = "1", string? plant = "2",
        ValueEntryException? problem = null, string? status = null) =>
        new(null, what, Node(id), "Machine/" + what, model, plant, state, problem, status);

    private static Task<ModelValuesWritten> Never(IReadOnlyList<ModelValueRow> rows) => throw new InvalidOperationException("not to be written");

    private static ModelValuesWindow Window(params ModelValueRow[] rows) => new(rows, "opc.tcp://localhost:4840", "all bound values", Never);

    [Fact]
    public void Only_values_that_differ_are_ticked()
    {
        bool[] ticked = [], writable = [];
        OnUiThread(() =>
        {
            var window = Window(Row("Speed", 1, ModelValueState.Differs), Row("Count", 2, ModelValueState.Same), Row("Serial", 3, ModelValueState.ReadOnly));
            ticked = window.Items.Select(i => i.Write).ToArray();
            writable = window.Items.Select(i => i.CanWrite).ToArray();
            return Task.CompletedTask;
        });

        Assert.Equal([true, false, false], ticked);
        Assert.Equal([true, true, false], writable);
    }

    [Fact]
    public void A_row_that_cannot_be_written_says_why()
    {
        string[] notes = [];
        OnUiThread(() =>
        {
            var window = Window(
                Row("Serial", 1, ModelValueState.ReadOnly),
                Row("Label", 2, ModelValueState.NoModelValue, model: null),
                Row("Count", 3, ModelValueState.NotAValue, model: "many", problem: new ValueEntryException(ValueProblem.NotWholeNumber, "many", "Int32")),
                Row("SpeedA", 4, ModelValueState.Conflict),
                Row("Missing", 5, ModelValueState.Unreadable, plant: null, status: "BadNodeIdUnknown"),
                Row("Same", 6, ModelValueState.Same));
            notes = window.Items.Select(i => i.Note).ToArray();
            return Task.CompletedTask;
        });

        Assert.Equal("read only", notes[0]);
        Assert.Equal("no value in the model", notes[1]);
        Assert.Equal("'many' is not a whole number.", notes[2]);
        Assert.Contains("another value", notes[3]);
        Assert.Contains("BadNodeIdUnknown", notes[4]);
        Assert.Equal("same", notes[5]);
    }

    [Fact]
    public void The_footer_and_the_button_count_the_ticked_rows()
    {
        string footer = "", button = "", footerNone = "";
        bool enabled = false, enabledNone = true;
        OnUiThread(() =>
        {
            var window = Window(Row("Speed", 1, ModelValueState.Differs), Row("Count", 2, ModelValueState.Same), Row("Serial", 3, ModelValueState.ReadOnly));
            footer = window.Summary.Text;
            button = (string)window.WriteButton.Content;
            enabled = window.WriteButton.IsEnabled;
            window.Items[0].Write = false;
            footerNone = window.Summary.Text;
            enabledNone = window.WriteButton.IsEnabled;
            return Task.CompletedTask;
        });

        Assert.Equal("1 of 3 will be written. A PLC may act on it at once.", footer);
        Assert.Equal("Write 1 value(s)", button);
        Assert.True(enabled);
        Assert.StartsWith("0 of 3", footerNone);
        Assert.False(enabledNone);
    }

    // Review 2026-11-26: a plant value that could not be read gave a ticked row with an empty column and no word why.
    [Fact]
    public void A_value_the_plant_could_not_read_is_not_ticked_and_says_why()
    {
        (bool Write, bool CanWrite, string Note) item = default;
        OnUiThread(() =>
        {
            var window = Window(Row("Speed", 1, ModelValueState.Differs, plant: null, status: "BadNotReadable"));
            item = (window.Items[0].Write, window.Items[0].CanWrite, window.Items[0].Note);
            return Task.CompletedTask;
        });

        Assert.False(item.Write);
        Assert.True(item.CanWrite);
        Assert.Contains("BadNotReadable", item.Note);
    }

    // Review 2026-11-26: one element bound twice to a variable (NodeId and a BPR DataVariable) gave two equal keys.
    [Fact]
    public void Two_rows_of_one_element_for_one_variable_show_their_results()
    {
        string[] notes = [];
        OnUiThread(async () =>
        {
            var a = Row("Speed", 1, ModelValueState.Differs);
            var b = a with { What = "Speed" };
            var window = new ModelValuesWindow([a, b], "opc.tcp://localhost:4840", "all bound values", _ =>
                Task.FromResult(new ModelValuesWritten([a, b], [(a, new UaWriteResult(true, "Good")), (b, new UaWriteResult(true, "Good"))])));
            window.ConfirmWrite = _ => true;
            await window.WriteAsync();
            notes = window.Items.Select(i => i.Note).ToArray();
        });

        Assert.Equal(["written", "written"], notes);
    }

    [Fact]
    public void A_row_the_plant_lets_only_be_read_cannot_be_ticked()
    {
        bool ticked = true;
        OnUiThread(() =>
        {
            var window = Window(Row("Serial", 3, ModelValueState.ReadOnly));
            window.Items[0].Write = true;
            ticked = window.Items[0].Write;
            return Task.CompletedTask;
        });

        Assert.False(ticked);
    }

    [Fact]
    public void The_footer_is_German_in_German()
    {
        string footer = "", button = "";
        var german = L.German;
        try
        {
            OnUiThread(() =>
            {
                L.German = true;
                var window = Window(Row("Speed", 1, ModelValueState.Differs), Row("Count", 2, ModelValueState.Same));
                footer = window.Summary.Text;
                button = (string)window.WriteButton.Content;
                return Task.CompletedTask;
            });
        }
        finally { L.German = german; }

        Assert.Equal("1 von 2 werden geschrieben. Eine SPS kann sofort darauf reagieren.", footer);
        Assert.Equal("1 Wert(e) schreiben", button);
    }

    [Fact]
    public void After_writing_each_row_shows_its_result_and_the_window_stays_open()
    {
        string[] notes = [];
        string close = "", footer = "";
        IReadOnlyList<ModelValueRow>? asked = null;
        OnUiThread(async () =>
        {
            var speed = Row("Speed", 1, ModelValueState.Differs, "7.5", "1.5");
            var limit = Row("Limit", 2, ModelValueState.Differs, "900", "10");
            var count = Row("Count", 3, ModelValueState.Same, "4", "4");
            var window = new ModelValuesWindow([speed, limit, count], "opc.tcp://localhost:4840", "all bound values", rows =>
            {
                asked = rows;
                return Task.FromResult(new ModelValuesWritten(
                    [speed with { State = ModelValueState.Same, PlantText = "7.5" }, limit, count],
                    [(speed, new UaWriteResult(true, "Good")), (limit, new UaWriteResult(false, "BadOutOfRange"))]));
            });
            window.ConfirmWrite = _ => true;
            await window.WriteAsync();
            notes = window.Items.Select(i => i.Note).ToArray();
            close = (string)window.CloseButton.Content;
            footer = window.Summary.Text;
        });

        Assert.Equal(["Speed", "Limit"], asked!.Select(r => r.What));
        Assert.Equal("written", notes[0]);
        Assert.Contains("out of the range", notes[1]);
        Assert.Equal("same", notes[2]);
        Assert.Equal("Close", close);
        Assert.Equal("Wrote 1 value(s) into the plant, 1 refused.", footer);
    }

    // Whole-branch review, I1 and I2: a connection lost while writing was "refused: UaConnectionException", counted as
    // refused, and the footer said "the table shows what it holds now" though the plant could not be read again.
    [Fact]
    public void A_connection_lost_while_writing_counts_no_answer_and_not_sent_apart_and_says_the_plant_was_not_read_again()
    {
        string footer = "";
        string[] notes = [];
        (int Written, int Refused, int Unanswered, int NotSent) counts = default;
        var german = L.German;
        L.German = false;
        try
        {
            OnUiThread(async () =>
            {
                var speed = Row("Speed", 1, ModelValueState.Differs, "7.5", "1.5");
                var limit = Row("Limit", 2, ModelValueState.Differs, "900", "10");
                var count = Row("Count", 3, ModelValueState.Differs, "4", "3");
                var window = new ModelValuesWindow([speed, limit, count], "opc.tcp://localhost:4840", "all bound values", _ =>
                    Task.FromResult(new ModelValuesWritten([speed, limit, count],
                        [(speed, new UaWriteResult(true, "Good")),
                         (limit, new UaWriteResult(false, "Unknown (BadConnectionClosed): may have reached the plant") { Unknown = true })],
                        [count], ModelValueStop.ConnectionLost, "the connection to the server was lost") { ReadAgain = false }));
                window.ConfirmWrite = _ => true;
                await window.WriteAsync();
                footer = window.Summary.Text;
                notes = window.Items.Select(i => i.Note).ToArray();
                counts = (window.Written, window.Refused, window.Unanswered, window.NotSent + window.NotAttempted);
            });
        }
        finally { L.German = german; }

        Assert.Equal((1, 0, 1, 1), counts);
        Assert.StartsWith("Stopped: the connection to the server was lost. Wrote 1 value(s) into the plant, 0 refused, 1 without an answer, 1 not sent.", footer);
        Assert.Contains("the plant could not be read again", footer);
        Assert.DoesNotContain("refused:", notes[1]);
        Assert.Contains("may have reached the plant", notes[1]);
    }

    // Final review, M5: a write that only got no answer was told as a connection lost.
    [Fact]
    public void A_write_without_an_answer_says_the_server_gave_none()
    {
        var german = L.German;
        L.German = false;
        try
        {
            Assert.StartsWith("Stopped: the server gave no answer.",
                ModelValuesWindow.Done(ModelValueStop.ConnectionLost, 0, 0, 0, ModelValues.NoAnswer, 1));
            Assert.StartsWith("Stopped: the connection to the server was lost.",
                ModelValuesWindow.Done(ModelValueStop.ConnectionLost, 0, 0, 1, "the connection to the server was lost", 0));
        }
        finally { L.German = german; }
    }

    // Cleanup 2026-12-01 (model-to-plant M4): closed while writing, the result was lost; the window waits for it.
    [Fact]
    public void The_window_stays_open_while_writing()
    {
        (bool During, bool After) open = default;
        OnUiThread(async () =>
        {
            var speed = Row("Speed", 1, ModelValueState.Differs, "7.5", "1.5");
            var answer = new TaskCompletionSource<ModelValuesWritten>();
            var window = new ModelValuesWindow([speed], "opc.tcp://localhost:4840", "all bound values", _ => answer.Task) { Left = -4000, ShowInTaskbar = false };
            window.Show();
            window.ConfirmWrite = _ => true;
            var writing = window.WriteAsync();
            window.Close();
            open.During = window.IsVisible;
            answer.SetResult(new ModelValuesWritten([speed with { State = ModelValueState.Same }], [(speed, new UaWriteResult(true, "Good"))]));
            await writing;
            window.Close();
            open.After = window.IsVisible;
        });

        Assert.True(open.During);
        Assert.False(open.After);
    }

    // Cleanup 2026-12-01 (model-to-plant M4): ticked again after writing, the footer counts anew, not the old result.
    [Fact]
    public void Ticked_again_after_writing_the_footer_counts_anew()
    {
        string footer = "";
        OnUiThread(async () =>
        {
            var speed = Row("Speed", 1, ModelValueState.Differs, "7.5", "1.5");
            var limit = Row("Limit", 2, ModelValueState.Differs, "900", "10");
            var window = new ModelValuesWindow([speed, limit], "opc.tcp://localhost:4840", "all bound values", _ =>
                Task.FromResult(new ModelValuesWritten([speed with { State = ModelValueState.Same }, limit],
                    [(speed, new UaWriteResult(true, "Good")), (limit, new UaWriteResult(false, "BadOutOfRange"))])));
            window.ConfirmWrite = _ => true;
            await window.WriteAsync();
            window.Items[1].Write = true;
            footer = window.Summary.Text;
        });

        Assert.StartsWith("1 of 2 will be written", footer);
    }
    // Review 2026-12-02: a row in conflict whose text is no value showed only the conflict, not why its text is none.
    [Fact]
    public void A_conflict_whose_text_is_no_value_says_both()
    {
        var problem = new ValueEntryException(ValueProblem.NotNumber, "fast", "Double");
        var row = Row("Speed", 1, ModelValueState.Conflict, model: "fast", problem: problem);

        var german = L.German;
        L.German = false;
        string note, why;
        try { (note, why) = (ModelValueTexts.Note(row), ValueTexts.Describe(problem)); }
        finally { L.German = german; }

        Assert.Contains("another element bound to it holds another value", note);
        Assert.Contains(why, note);
    }
}
