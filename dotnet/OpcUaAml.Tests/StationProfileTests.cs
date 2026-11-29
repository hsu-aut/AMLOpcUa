using System.Globalization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Alarms;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Idea 28 (2026-11-29): a profile of a station, a page each: what it is, its properties, its bound
/// values with their limits and alarms, and the values read now; as an HTML page the plugin prints.
/// </summary>
public class StationProfileTests(DiDocument di) : IClassFixture<DiDocument>
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));

    private static InternalElementType Bound(InternalElementType parent, string name, int node, string? unit = null)
    {
        var element = parent.InternalElement.Append(name);
        AnnexANodeId.Write(element, Node(node));
        var value = element.Attribute.Append("Value");
        value.AttributeDataType = "xs:double";
        if (unit != null) value.Unit = unit;
        return element;
    }

    /// <summary>Line/Drilling (Drill/Speed bound, an alarm, a range), Line/Sorting (Gate bound), Line/Store (nothing bound).</summary>
    private (InstanceHierarchyType Ih, InternalElementType Line, InternalElementType Speed) Plant(string name)
    {
        var ih = di.Hierarchy(name);
        var line = ih.InternalElement.Append("Line");
        var drilling = line.InternalElement.Append("Drilling");
        drilling.Description = "Drills the workpieces.";
        var maker = drilling.Attribute.Append("Manufacturer");
        maker.Value = "Festo";
        drilling.Attribute.Append("SerialNumber");
        var speed = Bound(drilling.InternalElement.Append("Drill"), "Speed", 1167, "1/min");
        var c = speed.Attribute["Value"]!.Constraint.Append();
        c.Name = "Allowed speed";
        var ordinal = c.New_OrdinalType();
        ordinal.RequiredMinValue = "0";
        ordinal.RequiredMaxValue = "3000";
        AlarmElements.Create(speed, AlarmKind.High, 2800, null, 800, "Spindle too fast", "SpeedHigh");
        Bound(line.InternalElement.Append("Sorting"), "Gate", 1074);
        line.InternalElement.Append("Store");
        return (ih, line, speed);
    }

    private static string En(string format, object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    [Fact]
    public void A_line_gets_a_page_for_each_station_that_holds_bindings()
    {
        var (_, line, _) = Plant("ProfilePages");

        Assert.True(StationProfile.PagePerChildFits(line));
        var profile = StationProfile.Build(di.Document, line, pagePerChild: true, values: null, document: "Plant");

        Assert.Equal(["Drilling", "Sorting"], profile.Pages.Select(p => p.Name));
        Assert.False(StationProfile.PagePerChildFits(line.InternalElement["Drilling"]!));
        Assert.Equal(["Line"], StationProfile.Build(di.Document, line, pagePerChild: false, values: null, document: "Plant").Pages.Select(p => p.Name));
    }

    [Fact]
    public void A_page_lists_its_bindings_below_it_with_unit_node_and_limits()
    {
        var (_, line, _) = Plant("ProfileBindings");

        var page = StationProfile.Build(di.Document, line, pagePerChild: true, values: null, document: "Plant").Pages[0];

        var binding = Assert.Single(page.Bindings);
        Assert.Equal(("Drill/Speed", "Value", "1/min"), (binding.Path, binding.Attribute, binding.Unit));
        Assert.Contains("i=1167", binding.Node);
        Assert.Null(binding.Value);
        Assert.Equal(["allowed 0 to 3000", "alarm SpeedHigh above 2800"], binding.Limits.Select(l => En(l.Format, l.Args)));
    }

    [Fact]
    public void A_page_says_what_the_station_is_and_its_properties_with_a_value()
    {
        var (_, line, _) = Plant("ProfileFacts");

        var page = StationProfile.Build(di.Document, line, pagePerChild: true, values: null, document: "Plant").Pages[0];

        Assert.Equal(("ProfileFacts/Line/Drilling", "Drills the workpieces."), (page.Path, page.Description));
        Assert.Equal([new ProfileProperty("Manufacturer", "Festo", null)], page.Properties);
        Assert.False(string.IsNullOrEmpty(page.Id));
    }

    [Fact]
    public void The_values_read_are_set_beside_their_bindings()
    {
        var (_, line, speed) = Plant("ProfileValues");
        var values = new BoundValueAnswer
        {
            ReadAt = "2026-11-29T10:00:00+01:00",
            Servers = [new BoundValueServer("Practice plant", "opc.tcp://127.0.0.1:4840")],
            Values = [new BoundValueRow(speed.ID, "ProfileValues/Line/Drilling/Drill/Speed", "Value", "Practice plant", Node(1167).ToString(), "1450", "1/min", "Good") { Key = speed.Node }],
        };

        var profile = StationProfile.Build(di.Document, line, pagePerChild: true, values, document: "Plant");

        var binding = profile.Pages[0].Bindings.Single();
        Assert.Equal(("1450", "Good", "Practice plant"), (binding.Value, binding.Status, binding.Server));
        Assert.Null(profile.Pages[1].Bindings.Single().Value);
        Assert.Equal(["Practice plant"], profile.Servers);
        Assert.Equal("2026-11-29T10:00:00+01:00", profile.ReadAt);
    }

    [Fact]
    public void The_page_shows_names_as_text_and_breaks_between_pages()
    {
        var (_, line, _) = Plant("ProfileHtml");
        line.InternalElement["Drilling"]!.Description = "<script>alert(1)</script> & more";

        var html = StationProfile.Html(StationProfile.Build(di.Document, line, pagePerChild: true, values: null, document: "Plant"), En, "0.6.0");

        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; more", html);
        Assert.Contains("page-break-before", html);
        Assert.Contains("Station 2 of 2", html);
        Assert.Contains("Values not read: no server connected.", html);
        Assert.Contains("allowed 0 to 3000", html);
    }

    [Fact]
    public void The_page_is_in_the_language_asked_for()
    {
        var (_, line, _) = Plant("ProfileLanguage");
        string German(string format, object?[] args) => En(format == "Bound values" ? "Gebundene Werte" : format, args);

        var html = StationProfile.Html(StationProfile.Build(di.Document, line, pagePerChild: true, values: null, document: "Plant"), German, "0.6.0");

        Assert.Contains("Gebundene Werte", html);
        Assert.Contains("Bound values", string.Join(" ", ProfileTexts.All));
    }

    [Fact]
    public void A_station_without_bindings_still_gets_its_page()
    {
        var (_, line, _) = Plant("ProfileEmpty");

        var profile = StationProfile.Build(di.Document, line.InternalElement["Store"]!, pagePerChild: false, values: null, document: "Plant");

        Assert.Empty(Assert.Single(profile.Pages).Bindings);
        Assert.Contains("No value of it is bound.", StationProfile.Html(profile, En, "0.6.0"));
    }

    // Review 2026-11-29 (I1): a line with values of its own keeps them on a page of its own, first.
    [Fact]
    public void A_line_with_values_of_its_own_gets_its_own_page_first()
    {
        var (_, line, _) = Plant("ProfileOwn");
        AnnexANodeId.Write(line, Node(1059));
        line.Attribute.Append("Value").Value = "3";

        var profile = StationProfile.Build(di.Document, line, pagePerChild: true, values: null, document: "Plant");

        Assert.Equal(["Line", "Drilling", "Sorting"], profile.Pages.Select(p => p.Name));
        Assert.Equal(["Line"], profile.Pages[0].Bindings.Select(b => b.Path));
        // Its bound Value and its NodeId are no properties.
        Assert.Empty(profile.Pages[0].Properties);
    }

    // Review 2026-11-29 (I2, M2): two attributes of one name on one element, each bound, are told apart.
    [Fact]
    public void Two_bound_attributes_of_one_name_on_one_element_are_told_apart()
    {
        var ih = di.Hierarchy("ProfileLegacy");
        var axis = ih.InternalElement.Append("Axes");
        foreach (var (outer, node) in new[] { ("Axis1", "ns=2;i=11"), ("Axis2", "ns=2;i=12") })
        {
            var position = axis.Attribute.Append(outer).Attribute.Append("Position");
            var binding = position.Attribute.Append("aml-opcua-variable");
            binding.Attribute.Append("ServerAddress").Value = "opc.tcp://plc:4840";
            binding.Attribute.Append("VariableNodeId").Value = node;
        }
        var keys = BindingSet.Of(di.Document).Bindings.Where(b => b.Owner.Node == axis.Node).Select(b => b.Key).ToList();
        var values = new BoundValueAnswer
        {
            ReadAt = "2026-11-29T10:00:00+01:00",
            Values = keys.Select((k, i) => new BoundValueRow(axis.ID, "ProfileLegacy/Axes", "Position", "PLC", "ns=2;i=1" + (i + 1), (i + 1).ToString(CultureInfo.InvariantCulture), null, "Good") { Key = k }).ToList(),
        };

        var page = StationProfile.Build(di.Document, axis, pagePerChild: false, values, document: "Plant").Pages.Single();

        Assert.Equal([("Axis1/Position", "1"), ("Axis2/Position", "2")], page.Bindings.Select(b => (b.Attribute, b.Value)));
        Assert.Empty(page.Properties);
    }
}
