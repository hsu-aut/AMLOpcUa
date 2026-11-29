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
        Assert.Equal("BadNodeIdUnknown", change.Status);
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
    public void The_comparison_is_written_as_csv_with_semicolons()
    {
        var changes = ValueComparison.Compare(State("t1", Row("Plant/Speed", "1200", unit: "1/min")), State("t2", Row("Plant/Speed", "1450;5", unit: "1/min")));

        var csv = ValueComparison.Csv(changes, "t1", "t2");

        var lines = csv.TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        Assert.Equal("Change;Element;Attribute;Before (t1);After (t2);Unit;Node;Status", lines[0]);
        Assert.Equal("changed;Plant/Speed;Value;1200;\"1450;5\";1/min;nsu=urn:p;i=1;Good", lines[1].Replace("\"nsu=urn:p;i=1\"", "nsu=urn:p;i=1"));
    }
}
