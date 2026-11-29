using System.IO;
using System.Windows;
using System.Windows.Input;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Idea 25 (2026-11-29): the booth mode. The plugin presents itself in a loop on the practice
/// plant, in an instance hierarchy of its own, and hands over as soon as someone touches it.
/// </summary>
public class BoothTests
{
    private static void Run(Func<OpcUaPlugin, CAEXDocument, Task> body, CAEXDocument.CAEXSchema schema = CAEXDocument.CAEXSchema.CAEX3_0)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-booth-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 1200, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client"), PracticePlantPki = Path.Combine(pki, "server"), BoothPace = 0.02, AskBooth = () => true };
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(schema);
                    document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Mine");
                    plugin.DocumentLoaded(document);
                    await body(plugin, document);
                }
                finally
                {
                    plugin.StopBooth();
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
    public void A_round_presents_the_plant_and_leaves_the_document_as_it_was()
    {
        var captions = new List<string>();
        (bool Taken, bool Live, int Watched) during = default;
        (bool Hierarchy, int Connections, bool Plant, string Mine) after = default;
        Run(async (plugin, document) =>
        {
            plugin.BoothSceneShown += (index, caption) =>
            {
                captions.Add(caption);
                if (caption.StartsWith("Alarms", StringComparison.Ordinal))
                    during = (document.CAEXFile.InstanceHierarchy[OpcUaPlugin.BoothHierarchy]?.Descendants<InternalElementType>().Any(e => e.Name == "ST30_Processing") == true,
                        plugin.LiveRunning, plugin.WatchedCount);
            };
            await plugin.StartBoothAsync(rounds: 1);
            after = (document.CAEXFile.InstanceHierarchy[OpcUaPlugin.BoothHierarchy] != null, plugin.Connections.Count, plugin.PracticePlant != null,
                string.Join(",", document.CAEXFile.InstanceHierarchy.Select(ih => ih.Name)));
        });

        Assert.True(captions.Count >= 6, string.Join(" | ", captions));
        Assert.Equal((true, true, 1), during);
        Assert.Equal((false, 0, true, "Plant"), after);
    }

    [Fact]
    public void A_document_of_another_edition_is_not_presented_in()
    {
        string status = "";
        bool asked = false;
        Run(async (plugin, _) =>
        {
            plugin.AskBooth = () => asked = true;
            await plugin.StartBoothAsync(rounds: 1);
            status = plugin.StatusText.Text;
        }, CAEXDocument.CAEXSchema.CAEX2_15);

        Assert.False(asked);
        Assert.Contains("CAEX 3.0", status);
    }

    [Fact]
    public void Nothing_starts_when_the_question_is_answered_no()
    {
        int scenes = 0;
        Run(async (plugin, _) =>
        {
            plugin.AskBooth = () => false;
            plugin.BoothSceneShown += (_, _) => scenes++;
            await plugin.StartBoothAsync(rounds: 1);
        });

        Assert.Equal(0, scenes);
    }

    // Someone touches mouse or keyboard: the presentation stops at once and leaves the plugin as
    // it is, connected, for them to go on with.
    [Fact]
    public void A_visitor_taking_over_stops_the_presentation_where_it_is()
    {
        var captions = new List<string>();
        (bool Running, int Connections) after = default;
        Run(async (plugin, _) =>
        {
            plugin.BoothSceneShown += (index, caption) =>
            {
                captions.Add(caption);
                if (index == 2) plugin.BoothTakenOver();
            };
            await plugin.StartBoothAsync(rounds: 3);
            after = (plugin.BoothRunning, plugin.Connections.Count);
        });

        Assert.Equal(3, captions.Count);
        Assert.Equal((false, 1), after);
    }

    [Fact]
    public void Clicks_keys_and_the_wheel_take_over_a_moving_mouse_does_not()
    {
        Assert.True(OpcUaPlugin.TakesOver(Mouse.MouseDownEvent));
        Assert.True(OpcUaPlugin.TakesOver(Keyboard.KeyDownEvent));
        Assert.True(OpcUaPlugin.TakesOver(Mouse.MouseWheelEvent));
        Assert.True(OpcUaPlugin.TakesOver(UIElement.TouchDownEvent));
        Assert.False(OpcUaPlugin.TakesOver(Mouse.MouseMoveEvent));
        Assert.False(OpcUaPlugin.TakesOver(Keyboard.KeyUpEvent));
    }
}
