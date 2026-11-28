using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 22 (2026-11-28): Server › More ▾ › Check security, with and without a connection; the report.</summary>
public class SecurityCheckTests
{
    private static void Run(Func<OpcUaPlugin, string, string, Task> body, bool connect)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-securitycheck-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant");
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    if (connect)
                    {
                        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, url);
                    }
                    else plugin.EndpointBox.Text = url;
                    await body(plugin, url, pki);
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void The_security_of_the_server_connected_goes_to_the_Check_tab()
    {
        (string Summary, int Rows, bool Shown, bool ReportOffered) seen = default;
        Run(async (plugin, url, _) =>
        {
            await plugin.CheckSecurityAsync();
            seen = (plugin.CheckSummary.Text, plugin.FindingList.Items.Count, ReferenceEquals(plugin.Tabs.SelectedItem, plugin.CheckTab),
                plugin.SaveSecurityReportButton.Visibility == Visibility.Visible);
        }, connect: true);

        Assert.Contains("endpoint", seen.Summary);
        Assert.True(seen.Shown);
        Assert.True(seen.ReportOffered);
    }

    [Fact]
    public void A_server_not_connected_is_checked_at_the_address_typed()
    {
        string summary = "";
        Run(async (plugin, url, _) =>
        {
            await plugin.CheckSecurityAsync();
            summary = plugin.CheckSummary.Text;
        }, connect: false);

        Assert.Contains("endpoint", summary);
    }

    [Fact]
    public void The_report_is_saved_as_markdown()
    {
        string? report = null;
        Run(async (plugin, url, pki) =>
        {
            await plugin.CheckSecurityAsync();
            var path = Path.Combine(pki, "security.md");
            plugin.ChooseSecurityReport = () => path;
            plugin.SaveSecurityReport();
            report = File.Exists(path) ? File.ReadAllText(path) : null;
        }, connect: true);

        Assert.NotNull(report);
        Assert.StartsWith("# Security check of opc.tcp://", report);
        Assert.Contains("not a conformity assessment", report);
    }

    // Review 2026-11-28: "localhost:4840" is taken as Find servers takes it, without opc.tcp:// typed.
    [Fact]
    public void An_address_typed_without_its_scheme_is_checked()
    {
        string summary = "";
        Run(async (plugin, url, _) =>
        {
            plugin.EndpointBox.Text = url["opc.tcp://".Length..];
            await plugin.CheckSecurityAsync();
            summary = plugin.CheckSummary.Text;
        }, connect: false);

        Assert.Contains("Security of opc.tcp://", summary);
        Assert.Contains("endpoint", summary);
    }

    // Review 2026-11-28: a finding about the server has no element; a double click says so instead of nothing.
    [Fact]
    public void A_double_click_on_a_finding_about_the_server_says_it_has_no_element()
    {
        string status = "";
        Run(async (plugin, url, _) =>
        {
            await plugin.CheckSecurityAsync();
            plugin.FindingList.SelectedIndex = 0;
            plugin.SelectFinding();
            status = plugin.StatusText.Text;
        }, connect: true);

        Assert.Contains("about the server", status);
    }

    // Editor run 2026-11-28: in a narrow pane three rows of buttons left no room for the findings;
    // after a security check, Check again (the instances) and Add missing Mandatory children do not fit.
    [Fact]
    public void After_a_security_check_the_Check_tab_offers_only_what_fits_it()
    {
        (Visibility Again, Visibility Upgrade, Visibility Report, Visibility AgainLater, Visibility ReportLater) seen = default;
        Run(async (plugin, url, _) =>
        {
            await plugin.CheckSecurityAsync();
            var (again, upgrade, report) = (plugin.CheckAgainButton.Visibility, plugin.UpgradeButton.Visibility, plugin.SaveSecurityReportButton.Visibility);
            plugin.CheckAgainButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            seen = (again, upgrade, report, plugin.CheckAgainButton.Visibility, plugin.SaveSecurityReportButton.Visibility);
        }, connect: true);

        Assert.Equal((Visibility.Collapsed, Visibility.Collapsed, Visibility.Visible), (seen.Again, seen.Upgrade, seen.Report));
        Assert.Equal((Visibility.Visible, Visibility.Collapsed), (seen.AgainLater, seen.ReportLater));
    }

    // Editor run 2026-11-28 (second): in the editor's narrow pane the summary took all the room
    // left and the findings were not to be seen; the summary keeps a few lines and scrolls.
    [Fact]
    public void In_a_narrow_pane_the_findings_keep_room_beside_a_long_summary()
    {
        double listHeight = 0, summaryHeight = 0;
        Run(async (plugin, url, _) =>
        {
            var window = Window.GetWindow(plugin);
            window.Width = 520;
            window.Height = 420;
            await plugin.CheckSecurityAsync();
            plugin.CheckSummary.Text += string.Concat(Enumerable.Repeat(" A long summary that wraps over many lines.", 30));
            window.UpdateLayout();
            (listHeight, summaryHeight) = (plugin.FindingList.ActualHeight, plugin.CheckSummary.ActualHeight);
        }, connect: true);

        Assert.True(listHeight >= 60, $"the findings got {listHeight:0} px, the summary {summaryHeight:0} px");
    }
}
