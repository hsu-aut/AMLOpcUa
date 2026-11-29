using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>Idea 27 (2026-11-29): the bound values before and after, compared.</summary>
public class ValueComparisonTests
{
    private static BoundValueRow Row(string path, string? value, string node = "nsu=urn:p;i=1", string? unit = null, string status = "Good") =>
        new("id-" + path, path, "Value", "Plant", node, value, unit, status);

    private static BoundValueAnswer State(string readAt, params BoundValueRow[] rows) => new() { ReadAt = readAt, Values = rows };

    [Fact]
    public void Changed_added_missing_and_same_values_are_told_apart_changed_first()
    {
        var before = State("2026-11-29T08:00:00+01:00", Row("Plant/Speed", "1200"), Row("Plant/Count", "10"), Row("Plant/Old", "1"));
        var after = State("2026-11-29T09:00:00+01:00", Row("Plant/Speed", "1450"), Row("Plant/Count", "10"), Row("Plant/New", "7"));

        var changes = ValueComparison.Compare(before, after);

        Assert.Equal(new[] { (ValueChangeKind.Changed, "Plant/Speed"), (ValueChangeKind.Added, "Plant/New"), (ValueChangeKind.Missing, "Plant/Old"), (ValueChangeKind.Same, "Plant/Count") },
            changes.Select(c => (c.Kind, c.Path)));
        Assert.Equal(("1200", "1450"), (changes[0].Before, changes[0].After));
    }

    [Fact]
    public void Numbers_are_compared_as_numbers_within_the_tolerance()
    {
        var before = State("t1", Row("A", "1.0"), Row("B", "100"), Row("C", "true"));
        var after = State("t2", Row("A", "1"), Row("B", "100.4"), Row("C", "True"));

        Assert.All(ValueComparison.Compare(before, after, tolerance: 0.5), c => Assert.Equal(ValueChangeKind.Same, c.Kind));
        Assert.Equal(ValueChangeKind.Changed, ValueComparison.Compare(before, after).Single(c => c.Path == "B").Kind);
    }

    // The same element bound to another variable is no "same value": its node is part of what is compared.
    [Fact]
    public void A_value_bound_to_another_node_is_missing_there_and_added_here()
    {
        var before = State("t1", Row("A", "5", node: "nsu=urn:p;i=1"));
        var after = State("t2", Row("A", "5", node: "nsu=urn:p;i=2"));

        Assert.Equal(new[] { ValueChangeKind.Added, ValueChangeKind.Missing }, ValueComparison.Compare(before, after).Select(c => c.Kind));
    }

    [Fact]
    public void A_value_not_read_is_no_change_but_said()
    {
        var before = State("t1", Row("A", "5"));
        var after = State("t2", Row("A", null, status: "BadNodeIdUnknown"));

        var change = Assert.Single(ValueComparison.Compare(before, after));
        Assert.Equal(ValueChangeKind.NotRead, change.Kind);
        Assert.Equal(("Good", "BadNodeIdUnknown"), (change.StatusBefore, change.StatusAfter));
    }

    [Fact]
    public void A_state_is_kept_as_a_file_and_read_back()
    {
        var path = Path.Combine(Path.GetTempPath(), $"state-{Guid.NewGuid():N}.json");
        try
        {
            var state = State("2026-11-29T08:00:00+01:00", Row("Plant/Speed", "1200", unit: "1/min"));
            ValueComparison.Save(state, path);

            var back = ValueComparison.Load(path);

            Assert.Equal("2026-11-29T08:00:00+01:00", back.ReadAt);
            Assert.Equal("1/min", Assert.Single(back.Values).Unit);
            Assert.Throws<FormatException>(() => ValueComparison.Load(typeof(ValueComparisonTests).Assembly.Location));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_comparison_is_written_as_csv_in_the_notation_of_the_culture()
    {
        var changes = ValueComparison.Compare(State("t1", Row("Plant/Speed", "1200.5", unit: "1/min")), State("t2", Row("Plant/Speed", "1450;5", unit: "1/min")));

        var lines = ValueComparison.Csv(changes, "t1", "t2", System.Globalization.CultureInfo.GetCultureInfo("de-DE")).TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        Assert.Equal("Change;Element;Attribute;Before (t1);After (t2);Unit;Node;Status before;Status after", lines[0]);
        Assert.Equal("changed;Plant/Speed;Value;1200,5;\"1450;5\";1/min;\"nsu=urn:p;i=1\";Good;Good", lines[1]);
    }

    // Review 2026-11-29 (I2): the same key twice is paired in order; a change of the second is not lost.
    [Fact]
    public void Two_bindings_with_the_same_key_are_paired_in_order()
    {
        var before = State("t1", Row("Plant/X", "1"), Row("Plant/X", "2"));
        var after = State("t2", Row("Plant/X", "1"), Row("Plant/X", "5"));

        Assert.Equal(new[] { ValueChangeKind.Changed, ValueChangeKind.Same }, ValueComparison.Compare(before, after).Select(c => c.Kind));
    }

    // Review 2026-11-29 (M1, M2, M5): NaN equals NaN, large integers are compared exactly, a tolerance is a finite number of 0 or more.
    [Fact]
    public void Numbers_that_doubles_do_not_tell_apart_are_compared_as_they_are()
    {
        var before = State("t1", Row("A", "NaN"), Row("B", "Infinity"), Row("C", "9007199254740993"));
        var after = State("t2", Row("A", "NaN"), Row("B", "Infinity"), Row("C", "9007199254740992"));

        Assert.Equal(new[] { ("C", ValueChangeKind.Changed), ("A", ValueChangeKind.Same), ("B", ValueChangeKind.Same) },
            ValueComparison.Compare(before, after).Select(c => (c.Path, c.Kind)));
        Assert.Throws<ArgumentOutOfRangeException>(() => ValueComparison.Compare(before, after, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ValueComparison.Compare(before, after, double.NaN));
    }

    // Review 2026-11-29 (C1, I1, I3): what makes a comparison doubtful is said beside it.
    [Fact]
    public void What_makes_a_comparison_doubtful_is_said()
    {
        var before = new BoundValueAnswer { ReadAt = "t1", Servers = [new("Plant PLC", "opc.tcp://plc1:4840")], Values = [Row("A", "1")], Truncated = true };
        var after = new BoundValueAnswer
        {
            ReadAt = "t2", Servers = [new("Practice plant", "opc.tcp://127.0.0.1:4840")], Values = [],
            NotRead = 3, Problems = ["opc.tcp://plc2:4840 did not answer in time."],
        };

        var doubts = ValueComparison.Doubts(before, after, "Line 1", "Line 2").Select(d => d.Text).ToList();

        Assert.Contains(doubts, d => d.Contains("did not answer", StringComparison.Ordinal));
        Assert.Contains(doubts, d => d.Contains("3 binding(s)", StringComparison.Ordinal));
        Assert.Contains(doubts, d => d.Contains("cut", StringComparison.Ordinal));
        Assert.Contains(doubts, d => d.Contains("Plant PLC", StringComparison.Ordinal) && d.Contains("Practice plant", StringComparison.Ordinal));
        Assert.Contains(doubts, d => d.Contains("Line 1", StringComparison.Ordinal) && d.Contains("Line 2", StringComparison.Ordinal));
        Assert.Empty(ValueComparison.Doubts(State("t1", Row("A", "1")), State("t2", Row("A", "2")), "Same", "Same"));
    }

    // Review 2026-11-29 (I3): a state names the document it was kept of.
    [Fact]
    public void A_state_names_its_document()
    {
        var path = Path.Combine(Path.GetTempPath(), $"state-{Guid.NewGuid():N}.json");
        try
        {
            ValueComparison.Save(State("t1", Row("A", "1")), path, "Plant line 1");

            var (state, document) = ValueComparison.LoadWithDocument(path);

            Assert.Equal("Plant line 1", document);
            Assert.Equal("A", Assert.Single(state.Values).Path);
        }
        finally { File.Delete(path); }
    }

    // Review 2026-11-29 (I4): a file edited by hand, or of a later version, is refused, not compared.
    [Theory]
    [InlineData("{\"readAt\":\"t\",\"values\":null}")]
    [InlineData("{\"readAt\":\"t\",\"values\":[null]}")]
    [InlineData("{\"readAt\":\"t\",\"values\":[{}]}")]
    [InlineData("{\"version\":99,\"readAt\":\"t\",\"values\":[]}")]
    [InlineData("{\"readAt\":\"x\"}")]
    public void A_file_that_is_no_usable_state_is_refused(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"state-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, json);
            Assert.Throws<FormatException>(() => ValueComparison.Load(path));
        }
        finally { File.Delete(path); }
    }
}
