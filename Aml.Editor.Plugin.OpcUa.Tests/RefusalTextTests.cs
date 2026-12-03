using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace PluginTests;

/// <summary>
/// Industry round P2b: a node the server refused to watch was always "not on this server", also when the
/// server allowed no more monitored items (a PLC at its limit) or the user had no right to read it.
/// </summary>
public class RefusalTextTests
{
    private const string Url = "opc.tcp://127.0.0.1:4840/AMLOpcUa";
    private static readonly UaNodeAddress Node = new("urn:plant", UaIdType.Numeric, "7");

    private static T English<T>(Func<T> text)
    {
        var german = L.German;
        L.German = false;
        try { return text(); }
        finally { L.German = german; }
    }

    private static T German<T>(Func<T> text)
    {
        var german = L.German;
        L.German = true;
        try { return text(); }
        finally { L.German = german; }
    }

    [Theory]
    [InlineData("BadTooManyMonitoredItems", "the server allows no more monitored items")]
    [InlineData("BadNodeIdUnknown", "not on this server")]
    [InlineData("BadUserAccessDenied", "no right to read")]
    [InlineData("BadNotReadable", "no right to read")]
    public void A_refusal_is_said_in_words(string status, string words)
    {
        Assert.Equal(words, English(() => OpcUaPlugin.RefusalText(status)));
        Assert.Null(OpcUaPlugin.RefusalText("BadSensorFailure"));
    }

    [Fact]
    public void A_refused_row_of_the_check_says_why()
    {
        var row = new BindingCheckRow(null, "Line/Speed", Node, "ns=1;i=7");
        row.Take(new UaReadResult(Node, null, null, false, "BadTooManyMonitoredItems"), DateTime.Now);

        Assert.Equal("not watched: the server allows no more monitored items (BadTooManyMonitoredItems)",
            English(() => OpcUaPlugin.CheckValueText(row)));
        Assert.Equal("nicht beobachtet: der Server erlaubt keine weiteren überwachten Werte (BadTooManyMonitoredItems)",
            German(() => OpcUaPlugin.CheckValueText(row)));
    }

    [Fact]
    public void A_refused_limit_says_why_and_a_bad_value_stays_no_valid_value()
    {
        var owner = Aml.Engine.CAEX.CAEXDocument.New_CAEXDocument().CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Speed");
        var limit = new Limit(owner, "Line/Speed", Node, LimitKind.Range) { Max = 100 };
        var refused = new LimitRow(limit);
        refused.Take(new UaReadResult(Node, null, null, false, "BadUserAccessDenied"), DateTime.Now);
        var bad = new LimitRow(limit);
        bad.Take(new UaReadResult(Node, null, null, false, "BadSensorFailure"), DateTime.Now);

        Assert.Equal("not watched: no right to read (BadUserAccessDenied)", English(() => new LimitListItem(refused).State));
        Assert.Equal("no valid value (BadSensorFailure)", English(() => new LimitListItem(bad).State));
    }

    [Fact]
    public void Live_values_name_each_reason_of_refusal()
    {
        var refusals = new Dictionary<string, int> { ["BadTooManyMonitoredItems"] = 400, ["BadNodeIdUnknown"] = 2 };

        Assert.Equal($"Following 600 bound value(s) of {Url}; 2 not on this server (see log); 400 not followed: the server allows no more monitored items (see log).",
            English(() => OpcUaPlugin.LiveStartText(600, 0, 402, Url, refusals)));
        // Without the reasons (a caller that has none) as before.
        Assert.Equal($"Following 5 bound value(s) of {Url}; 2 not on this server (see log).", English(() => OpcUaPlugin.LiveStartText(5, 0, 2, Url)));
    }
}
