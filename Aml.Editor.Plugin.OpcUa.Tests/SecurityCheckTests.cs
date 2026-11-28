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
}
