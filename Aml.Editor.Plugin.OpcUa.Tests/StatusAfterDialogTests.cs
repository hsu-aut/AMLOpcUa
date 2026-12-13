using System.IO;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Call method… and Write value… first read the node ("Reading 'Open' …"),
/// then open their dialog. When the dialog closed, the status line still said
/// "Reading …", though nothing was read any more (editor round of 2026-12-11,
/// release check of 0.6.0). After the dialog the status line says what
/// happened.
/// </summary>
public class StatusAfterDialogTests
{
    private static async Task<(OpcUaPlugin Plugin, TreeViewItem File)> Connected(string pki)
    {
        var plugin = new OpcUaPlugin();
        plugin.DocumentLoaded(CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0));
        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
        var url = plugin.PracticePlant!.EndpointUrl;
        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
        await plugin.AttachClientAsync(client, url);
        plugin.ShowServerBox.IsChecked = true;
        await plugin.LoadRootAsync();
        var server = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "Server" });
        var file = await Child(await Child(await Child(server, "Namespaces"), "http://hsu-hh.de/UA/MPS500/"), "NamespaceFile");
        return (plugin, file);
    }

    private static void Run(Func<OpcUaPlugin, TreeViewItem, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-status-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var (plugin, file) = await Connected(pki);
                try { await body(plugin, file); }
                finally { await plugin.StopPracticePlantAsync(); }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void After_a_call_the_status_line_tells_the_answer_not_reading()
    {
        string status = "";
        Run(async (plugin, file) =>
        {
            var open = await Child(file, "Open");
            open.IsSelected = true;
            await Until(() => plugin.CallButton.IsEnabled, 10);
            var shown = false;
            plugin.ShowCallMethod = async w =>
            {
                w.Inputs[0].Text = "1";
                await w.CallAsync();
                shown = true;
            };
            Click(plugin.CallButton);
            await Until(() => shown && !plugin.StatusText.Text.StartsWith("Reading", StringComparison.Ordinal), 20);
            status = plugin.StatusText.Text;
        });
        Assert.DoesNotContain("Reading", status);
        Assert.Contains("Open", status);
        Assert.Contains("Good", status);
    }

    [Fact]
    public void A_call_dialog_closed_without_a_call_says_so()
    {
        string status = "";
        Run(async (plugin, file) =>
        {
            var open = await Child(file, "Open");
            open.IsSelected = true;
            await Until(() => plugin.CallButton.IsEnabled, 10);
            var shown = false;
            plugin.ShowCallMethod = w => { shown = true; return Task.CompletedTask; };
            Click(plugin.CallButton);
            await Until(() => shown && !plugin.StatusText.Text.StartsWith("Reading", StringComparison.Ordinal), 20);
            status = plugin.StatusText.Text;
        });
        Assert.DoesNotContain("Reading", status);
        Assert.Contains("not called", status);
    }

    [Fact]
    public void A_write_dialog_cancelled_says_nothing_was_written()
    {
        string status = "";
        Run(async (plugin, file) =>
        {
            // A variable the practice plant lets write: the drill's spindle speed.
            var mps = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
            var speed = await Child(await Child(await Child(await Child(mps, "ST30_Processing"), "MD_Drilling_unit"), "DV_Drill_spindle"), "Speed");
            speed.IsSelected = true;
            await Until(() => plugin.WriteButton.IsEnabled, 10);
            var shown = false;
            plugin.ShowWriteValue = w => { shown = true; return false; };
            Click(plugin.WriteButton);
            await Until(() => shown && !plugin.StatusText.Text.StartsWith("Reading", StringComparison.Ordinal), 20);
            status = plugin.StatusText.Text;
        });
        Assert.DoesNotContain("Reading", status);
        Assert.Contains("Nothing written", status);
    }
}
