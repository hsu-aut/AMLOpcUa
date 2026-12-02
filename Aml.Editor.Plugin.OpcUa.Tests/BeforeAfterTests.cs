using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 27 (2026-11-29): Server › More › Before and after…: keep the state, change the plant, compare.</summary>
public class BeforeAfterTests
{
    private static readonly UaNodeAddress Speed = new("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1167");

    private static void Run(Func<OpcUaPlugin, UaClient?, string, Task> body, bool plant = true)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-beforeafter-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 1000, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                UaClient? client = null;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    var speed = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drill").InternalElement.Append("SpindleSpeed");
                    speed.Attribute.Append("Value");
                    AnnexANodeId.Write(speed, Speed);
                    plugin.DocumentLoaded(document);
                    if (plant)
                    {
                        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                        var url = plugin.PracticePlant!.EndpointUrl;
                        client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, url);
                    }
                    await body(plugin, client, pki);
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
    public void A_value_changed_at_the_plant_shows_as_changed_against_the_state_kept_before()
    {
        (string Summary, ValueChangeKind Kind, string? Before, string? After, bool Csv) seen = default;
        Run(async (plugin, client, pki) =>
        {
            var state = Path.Combine(pki, "before.json");
            var csv = Path.Combine(pki, "comparison.csv");
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToSave = () => state;
                w.ChooseStateToCompare = () => state;
                w.ChooseComparisonFile = () => csv;
                await client!.WriteValueAsync(Speed, "1300");
                await w.SaveStateAsync();
                await client.WriteValueAsync(Speed, "1500");
                await w.CompareAsync();
                var row = w.Changes.Single();
                w.SaveComparison();
                seen = (w.SummaryText, row.Kind, row.Before, row.After, File.Exists(csv));
            };
            await plugin.ShowBeforeAfterWindowAsync();
        });

        Assert.Equal((ValueChangeKind.Changed, "1300", "1500", true), (seen.Kind, seen.Before, seen.After, seen.Csv));
        Assert.Contains("1 changed", seen.Summary);
    }

    [Fact]
    public void Within_the_tolerance_a_value_is_the_same_and_only_changes_can_be_shown()
    {
        (ValueChangeKind Kind, int Shown) seen = default;
        Run(async (plugin, client, pki) =>
        {
            var state = Path.Combine(pki, "before.json");
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToSave = () => state;
                w.ChooseStateToCompare = () => state;
                await client!.WriteValueAsync(Speed, "1300");
                await w.SaveStateAsync();
                await client.WriteValueAsync(Speed, "1300.4");
                w.ToleranceText = "0.5";
                w.OnlyChanges = true;
                await w.CompareAsync();
                seen = (w.Changes.Single().Kind, w.ShownRows);
            };
            await plugin.ShowBeforeAfterWindowAsync();
        });

        Assert.Equal((ValueChangeKind.Same, 0), seen);
    }

    [Fact]
    public void Without_a_server_nothing_is_kept_and_it_says_why()
    {
        (bool Saved, string Message) seen = default;
        Run(async (plugin, _, pki) =>
        {
            var state = Path.Combine(pki, "before.json");
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToSave = () => state;
                await w.SaveStateAsync();
                seen = (File.Exists(state), w.MessageText);
            };
            await plugin.ShowBeforeAfterWindowAsync();
        }, plant: false);

        Assert.False(seen.Saved);
        Assert.Contains("Connect", seen.Message);
    }

    [Fact]
    public void A_file_that_is_no_state_is_refused()
    {
        string message = "";
        Run(async (plugin, _, pki) =>
        {
            var junk = Path.Combine(pki, "junk.json");
            File.WriteAllText(junk, "not json");
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToCompare = () => junk;
                await w.CompareAsync();
                message = w.MessageText;
            };
            await plugin.ShowBeforeAfterWindowAsync();
        });

        Assert.Contains("junk.json", message);
    }

    // Review 2026-11-29 (I3): a state kept of another document is compared, and the window says so.
    [Fact]
    public void A_state_of_another_document_is_said_beside_the_comparison()
    {
        string doubts = "";
        Run(async (plugin, client, pki) =>
        {
            var state = Path.Combine(pki, "before.json");
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToSave = () => state;
                w.ChooseStateToCompare = () => state;
                await w.SaveStateAsync();
                File.WriteAllText(state, File.ReadAllText(state).Replace("\"document\": \"", "\"document\": \"Line 2 of "));
                await w.CompareAsync();
                doubts = w.DoubtsText;
            };
            await plugin.ShowBeforeAfterWindowAsync();
        });

        Assert.Contains("Line 2 of", doubts);
    }

    // Review 2026-11-29 (C1): a binding no server connected reads is said when the state is kept.
    [Fact]
    public void Keeping_a_state_says_what_no_server_read()
    {
        string message = "";
        Run(async (plugin, client, pki) =>
        {
            var document = plugin.Document!;
            var other = document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append("Elsewhere");
            other.Attribute.Append("Value");
            AnnexANodeId.Write(other, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "1142", "urn:elsewhere:Plant"));
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToSave = () => Path.Combine(pki, "before.json");
                await w.SaveStateAsync();
                message = w.MessageText;
            };
            await plugin.ShowBeforeAfterWindowAsync();
        });

        Assert.Contains("read by no server", message);
    }

    // Review 2026-11-29 (I6): a second click while values are read starts nothing.
    [Fact]
    public void A_second_click_while_reading_starts_nothing()
    {
        int asked = 0;
        Run(async (plugin, client, pki) =>
        {
            var state = Path.Combine(pki, "before.json");
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToSave = () => state;
                await w.SaveStateAsync();
                w.ChooseStateToCompare = () => { asked++; return state; };
                var first = w.CompareAsync();
                var second = w.CompareAsync();
                await Task.WhenAll(first, second);
            };
            await plugin.ShowBeforeAfterWindowAsync();
        });

        Assert.Equal(1, asked);
    }

    // Review 2026-11-29 (I7, editor run): a line names its node, and reads as words, not as a class name.
    [Fact]
    public void A_line_names_its_node_and_reads_as_words()
    {
        string line = "";
        Run(async (plugin, client, pki) =>
        {
            var state = Path.Combine(pki, "before.json");
            plugin.ShowBeforeAfter = async w =>
            {
                w.ChooseStateToSave = () => state;
                w.ChooseStateToCompare = () => state;
                // The simulation moves the measured speed until a client writes it; written, it stays,
                // so the value compared is the value kept (it moved in between under load, 2026-12-02).
                await client!.WriteValueAsync(Speed, "1300");
                await w.SaveStateAsync();
                await w.CompareAsync();
                line = w.Lines.Single();
            };
            await plugin.ShowBeforeAfterWindowAsync();
        });

        Assert.StartsWith("same: Plant/Drill/SpindleSpeed", line);
        Assert.Contains("i=1167", line);
    }
}
