using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Idea 24 (2026-11-28): Tutorial › Exercises: open one, work, Check, save the result.</summary>
public class ExerciseTests
{
    private static string BodyText(OpcUaPlugin plugin) =>
        string.Join("\n", Texts(plugin.TourBody));

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is TextBlock t) yield return t.Text;
            if (child is Button { Content: string s }) yield return s;
            foreach (var x in Texts(child)) yield return x;
        }
    }

    private static void Run(Func<OpcUaPlugin, CAEXDocument, string, Task> body, bool plant)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-exercise-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 1200, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant");
                    plugin.DocumentLoaded(document);
                    if (plant)
                    {
                        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                        var url = plugin.PracticePlant!.EndpointUrl;
                        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, url);
                    }
                    await body(plugin, document, pki);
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
    public void The_tutorial_lists_the_exercises_it_brings()
    {
        string text = "";
        Run((plugin, _, _) =>
        {
            plugin.ShowTutorial();
            text = BodyText(plugin);
            return Task.CompletedTask;
        }, plant: false);

        Assert.Contains("Exercises", text);
        Assert.Contains("Take a station into the document", text);
        Assert.Contains("Set the drill spindle", text);
        Assert.Contains("Open exercise…", text);
    }

    // On the practice plant: before taking the station a point is not met and its hint shows;
    // taken, every point is met.
    [Fact]
    public void An_exercise_is_checked_against_the_document_and_the_plant()
    {
        (string Before, string After, int Met) seen = default;
        Run(async (plugin, document, _) =>
        {
            plugin.OpenExercise(plugin.BuiltInExercises().Single(e => e.Title == "Take a station into the document"));
            await plugin.CheckExerciseAsync();
            var before = BodyText(plugin);

            var client = plugin.Connections[0].Client;
            var st30 = (await client.BrowseAsync(await client.ResolveAsync("/MPS500"))).Single(i => i.BrowseName == "ST30_Processing");
            await AddressSpaceMirror.MirrorAsync(client, st30, document.CAEXFile.InstanceHierarchy["Plant"]!);
            await plugin.CheckExerciseAsync();
            seen = (before, BodyText(plugin), plugin.ExerciseOutcomes!.Count(o => o.Passed));
        }, plant: true);

        Assert.Contains("✗", seen.Before);
        Assert.Contains("In the Server tab, check ST30_Processing", seen.Before);
        Assert.Equal(3, seen.Met);
        Assert.Contains("3 of 3", seen.After);
    }

    [Fact]
    public void An_exercise_file_that_cannot_be_used_says_why()
    {
        string status = "";
        Run(async (plugin, _, pki) =>
        {
            var file = Path.Combine(pki, "broken.json");
            File.WriteAllText(file, "{ \"title\": \"t\", \"text\": \"t\", \"checks\": [ { \"kind\": \"magic\", \"text\": \"x\" } ] }");
            plugin.ChooseExerciseFile = () => file;
            await plugin.OpenExerciseFileAsync();
            status = plugin.StatusText.Text;
        }, plant: false);

        Assert.Contains("broken.json", status);
        Assert.Contains("'magic' is no kind", status);
    }

    [Fact]
    public void The_result_is_saved_to_hand_in()
    {
        string? report = null;
        Run(async (plugin, _, pki) =>
        {
            plugin.OpenExercise(plugin.BuiltInExercises().Single(e => e.Title == "Set the drill spindle"));
            await plugin.CheckExerciseAsync();
            var path = Path.Combine(pki, "result.md");
            plugin.ChooseExerciseReport = () => path;
            plugin.SaveExerciseResult();
            report = File.Exists(path) ? File.ReadAllText(path) : null;
        }, plant: false);

        Assert.NotNull(report);
        Assert.StartsWith("# Set the drill spindle", report);
        Assert.Contains("0 of 3", report);
    }
}
