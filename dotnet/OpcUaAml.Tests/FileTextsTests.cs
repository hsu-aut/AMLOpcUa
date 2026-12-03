using System.Globalization;
using OpcUaAml.Addressing;
using OpcUaAml.Checks;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// The files saved for people speak the plugin's language (P6, 2026-12-02): every fixed text of
/// a CSV or a report goes through the lookup the plugin passes; without one it stays English, as
/// the command line writes it.
/// </summary>
public class FileTextsTests
{
    /// <summary>Marks every text it is asked for, so a text not asked for shows.</summary>
    private static string Mark(string format, object?[] args) => "«" + string.Format(CultureInfo.InvariantCulture, format, args) + "»";

    private static readonly UaNodeAddress Speed = new("urn:x", UaIdType.Numeric, "1074");

    [Fact]
    public void The_binding_check_asks_for_its_columns_and_words()
    {
        var row = new BindingCheckRow(null, "Station/Swivel", Speed, "ST10/Swivel/Speed") { Checked = true };

        var lines = BindingCheck.ToCsv([row], ["opc.tcp://plant:4840"], new DateTime(2026, 12, 2), CultureInfo.InvariantCulture, Mark).Split(Environment.NewLine);

        Assert.Equal("«Server»,opc.tcp://plant:4840", lines[0]);
        Assert.StartsWith("«Checked at»,", lines[1]);
        Assert.Equal("«Checked»,«Element»,«Variable»,«NodeId»,«Value»,«Last change»,«Changes»,«Status»,«Server»,«Quality»,«Source timestamp (UTC)»", lines[3]);
        Assert.StartsWith("«yes»,", lines[4]);
    }

    [Fact]
    public void The_limits_ask_for_their_columns_rules_and_states()
    {
        var row = new LimitRow(new Limit(null!, "Plant/Speed", Speed, LimitKind.Range) { Min = 0, Max = 3000 });
        row.Take(new UaReadResult(Speed, 4000.0, "Double", true, "Good"), new DateTime(2026, 12, 2, 10, 0, 0));

        var lines = LimitWatch.ToCsv([row], ["opc.tcp://plant:4840"], new DateTime(2026, 12, 2), CultureInfo.InvariantCulture, Mark).Split(Environment.NewLine);

        Assert.Equal("«Since»,«Element»,«Value»,«Limit»,«State»,«Back at»,«Times»,«Server»,«Quality»,«Source timestamp (UTC)»", lines[3]);
        Assert.Contains(",«allowed 0 to 3000»,«out»,", lines[4]);
    }

    [Fact]
    public void The_comparison_asks_for_its_columns_and_words()
    {
        var change = new ValueChange(ValueChangeKind.Changed, "Plant/Speed", "Value", "ns=1;i=1", "1", "2", null, null, null);

        var lines = ValueComparison.Csv([change], "monday", "tuesday", CultureInfo.InvariantCulture, Mark).Split(Environment.NewLine);

        Assert.StartsWith("«Change»,«Element»,«Attribute»,«Before (monday)»,«After (tuesday)»,«Unit»,«Node»,«Status before»,«Status after»", lines[0]);
        Assert.StartsWith("«changed»,", lines[1]);
    }

    [Fact]
    public void The_security_report_asks_for_every_text_and_the_findings()
    {
        var finding = Finding.Of(Rules.SecurityNone, Severity.Warning, "opc.tcp://plant:4840", null, FindingTexts.SecurityNone);
        var result = new SecurityCheckResult("opc.tcp://plant:4840", "urn:plant", [finding], [], [], new DateTime(2026, 12, 2));

        var report = SecurityChecker.Report(result, Mark);

        Assert.StartsWith("# «Security check of opc.tcp://plant:4840»", report);
        Assert.Contains("## «Findings»", report);
        Assert.Contains("| «Warning» |", report);
        Assert.Contains("«" + finding.Message + "»", report);
        Assert.Contains("«What this is»", report);
    }

    [Fact]
    public void Without_a_lookup_the_files_stay_English()
    {
        var row = new BindingCheckRow(null, "Station/Swivel", Speed, "ST10/Swivel/Speed");

        var lines = BindingCheck.ToCsv([row], ["opc.tcp://plant:4840"], new DateTime(2026, 12, 2), CultureInfo.InvariantCulture).Split(Environment.NewLine);

        Assert.Equal("Checked,Element,Variable,NodeId,Value,Last change,Changes,Status,Server,Quality,Source timestamp (UTC)", lines[3]);
        Assert.StartsWith("no,", lines[4]);
    }
}
