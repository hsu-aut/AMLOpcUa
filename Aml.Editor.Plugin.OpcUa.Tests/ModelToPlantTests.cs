using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Write model values to the plant… against the practice plant (2026-11-26): the
/// speed the model plans for the drill spindle reaches the plant, a measured value
/// is not offered, and without a bound value the status line says so.
/// </summary>
public class ModelToPlantTests
{
    private static void Run(Func<Window, string, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-modeltoplant-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                try { await body(window, pki); }
                finally
                {
                    if (window.Content is OpcUaPlugin plugin) await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task<(OpcUaPlugin Plugin, UaClient Client)> Connected(Window window, CAEXDocument document, string pki)
    {
        var plugin = new OpcUaPlugin();
        window.Content = plugin;
        window.Show();
        plugin.DocumentLoaded(document);
        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
        var url = plugin.PracticePlant!.EndpointUrl;
        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
        await plugin.AttachClientAsync(client, url);
        await plugin.LoadRootAsync();
        return (plugin, client);
    }

    private static async Task<UaNodeAddress> Node(OpcUaPlugin plugin, params string[] path)
    {
        var item = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
        foreach (var name in path) item = await Child(item, name);
        return ((UaBrowseItem)item.Tag).Address;
    }

    private static InternalElementType Bound(CAEXDocument document, string name, UaNodeAddress address, string value)
    {
        var element = document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append(name);
        AnnexANodeId.Write(element, address);
        element.Attribute.Append("Value").Value = value;
        return element;
    }

    private static CAEXDocument Plant()
    {
        var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        document.CAEXFile.InstanceHierarchy.Append("Plant");
        return document;
    }

    [Fact]
    public void The_speed_the_model_plans_reaches_the_plant()
    {
        ModelValueState[] before = [];
        string[] notes = [];
        object? plantValue = null;
        string status = "";
        Run(async (window, pki) =>
        {
            var document = Plant();
            var (plugin, client) = await Connected(window, document, pki);
            var spindle = await Node(plugin, "ST30_Processing", "MD_Drilling_unit", "DV_Drill_spindle", "Speed");
            var speed = Bound(document, "SpindleSpeed", spindle, "1500");
            plugin.ChangeSelectedObject(speed);
            plugin.ShowModelValues = async w =>
            {
                before = w.Items.Select(i => i.Row.State).ToArray();
                w.ConfirmWrite = _ => true;
                await w.WriteAsync();
                notes = w.Items.Select(i => i.Note).ToArray();
            };

            await plugin.WriteModelValuesAsync();
            plantValue = (await client.ReadAsync(spindle)).Value;
            status = plugin.StatusText.Text;
        });

        Assert.Equal([ModelValueState.Differs], before);
        Assert.Equal(["written"], notes);
        Assert.Equal(1500.0, plantValue);
        Assert.Equal("Wrote 1 value(s) into the plant, 0 refused.", status);
    }

    [Fact]
    public void A_measured_value_is_shown_but_not_ticked()
    {
        (ModelValueState State, bool Write)[] rows = [];
        Run(async (window, pki) =>
        {
            var document = Plant();
            var (plugin, _) = await Connected(window, document, pki);
            Bound(document, "Parts", await Node(plugin, "ST30_Processing", "ParameterSet", "PartsProduced"), "5");
            plugin.ShowModelValues = w =>
            {
                rows = w.Items.Select(i => (i.Row.State, i.Write)).ToArray();
                return Task.CompletedTask;
            };

            await plugin.WriteModelValuesAsync();
        });

        Assert.Equal([(ModelValueState.ReadOnly, false)], rows);
    }

    // Review 2026-11-26: "Comparing …" stayed in the status line while the window was open and after it closed.
    [Fact]
    public void The_status_line_says_what_the_comparison_found_and_that_nothing_was_written()
    {
        string open = "", closed = "";
        Run(async (window, pki) =>
        {
            var document = Plant();
            var (plugin, _) = await Connected(window, document, pki);
            Bound(document, "SpindleSpeed", await Node(plugin, "ST30_Processing", "MD_Drilling_unit", "DV_Drill_spindle", "Speed"), "1500");
            Bound(document, "Parts", await Node(plugin, "ST30_Processing", "ParameterSet", "PartsProduced"), "5");
            plugin.ShowModelValues = _ =>
            {
                open = plugin.StatusText.Text;
                return Task.CompletedTask;
            };

            await plugin.WriteModelValuesAsync();
            closed = plugin.StatusText.Text;
        });

        Assert.Equal("1 of 2 bound value(s) differ from the plant.", open);
        Assert.Equal("Nothing was written into the plant.", closed);
    }

    // Review 2026-12-02: the status line said only how many differ, not that some are in conflict.
    [Fact]
    public void The_status_line_names_the_values_in_conflict()
    {
        string open = "";
        Run(async (window, pki) =>
        {
            var document = Plant();
            var (plugin, _) = await Connected(window, document, pki);
            var spindle = await Node(plugin, "ST30_Processing", "MD_Drilling_unit", "DV_Drill_spindle", "Speed");
            Bound(document, "SpindleSpeed", spindle, "1500");
            Bound(document, "SpindleSpeedToo", spindle, "1600");
            plugin.ShowModelValues = _ =>
            {
                open = plugin.StatusText.Text;
                return Task.CompletedTask;
            };

            await plugin.WriteModelValuesAsync();
        });

        Assert.StartsWith("0 of 2 bound value(s) differ from the plant.", open);
        Assert.Contains("2 in conflict", open);
    }

    // Review 2026-12-02: another document opened while the window was open was told nothing was written.
    [Fact]
    public void Another_document_opened_meanwhile_is_not_told_nothing_was_written()
    {
        string closed = "";
        Run(async (window, pki) =>
        {
            var document = Plant();
            var (plugin, _) = await Connected(window, document, pki);
            Bound(document, "SpindleSpeed", await Node(plugin, "ST30_Processing", "MD_Drilling_unit", "DV_Drill_spindle", "Speed"), "1500");
            plugin.ShowModelValues = _ =>
            {
                plugin.DocumentLoaded(Plant());
                return Task.CompletedTask;
            };

            await plugin.WriteModelValuesAsync();
            closed = plugin.StatusText.Text;
        });

        Assert.NotEqual("Nothing was written into the plant.", closed);
    }

    [Fact]
    public void Without_a_bound_value_the_status_line_says_so()
    {
        var shown = false;
        string status = "";
        Run(async (window, pki) =>
        {
            var document = Plant();
            document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append("Unbound").Attribute.Append("Value").Value = "1";
            var (plugin, _) = await Connected(window, document, pki);
            plugin.ShowModelValues = _ => { shown = true; return Task.CompletedTask; };

            await plugin.WriteModelValuesAsync();
            status = plugin.StatusText.Text;
        });

        Assert.False(shown);
        Assert.Equal("No value of the document is bound to this server.", status);
    }
}
