using System.IO;
using System.IO.Pipes;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Idea 18 (2026-11-28): an assistant asks for the document's bound values through the AML MCP
/// server, which reaches the plugin through a pipe of the user's own named after the document.
/// </summary>
public class AssistantValuesTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");

    private sealed record Plant(OpcUaPlugin Plugin, CAEXDocument Document, string Path);

    private static void Run(Func<Plant, Task> body, bool connect = true, bool pathFromViewModel = false)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-assistant-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                // Off for a new installation (industry round P4): these tests switch it on, as a user does.
                plugin.AssistantToggle.IsChecked = true;
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    var station = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("ST10");
                    var speed = station.InternalElement.Append("Speed");
                    AnnexANodeId.Write(speed, SwivelSpeed with { ServerUri = OwnApplicationUris.NodeSetServer });
                    speed.Attribute.Append("Value").AttributeDataType = "xs:double";
                    var path = Path.Combine(pki, "Plant.aml");
                    // Activated after the file was opened, the plugin hears of no path; the editor's view model has it.
                    if (pathFromViewModel) plugin.EditorFilePath = () => path;
                    plugin.DocumentLoaded(document);
                    if (!pathFromViewModel) plugin.ChangeAMLFilePath(path);
                    if (connect)
                    {
                        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                        var url = plugin.PracticePlant!.EndpointUrl;
                        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                        await plugin.AttachClientAsync(client, url);
                    }
                    await body(new Plant(plugin, document, path));
                }
                finally
                {
                    plugin.AssistantToggle.IsChecked = true;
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

    /// <summary>What an assistant gets asking through the pipe of <paramref name="path"/>; null when no one answers.</summary>
    private static async Task<BoundValueAnswer?> AskAsync(string path, string request = """{"version":1}""")
    {
        // A pipe closing while it is reached (the document saved elsewhere, the setting off) is no one answering.
        try
        {
            using var pipe = new NamedPipeClientStream(".", BoundValuePipe.NameFor(path), PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(1000);
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            await writer.WriteLineAsync(request);
            var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            return line == null ? null : BoundValueAnswer.Parse(line);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException) { return null; }
    }

    [Fact]
    public void An_assistant_reads_the_bound_values_through_the_pipe_and_the_status_says_so()
    {
        (BoundValueAnswer? Answer, string Status) seen = default;
        Run(async p =>
        {
            var answer = await AskAsync(p.Path);
            seen = (answer, p.Plugin.StatusText.Text);
        });

        Assert.NotNull(seen.Answer);
        Assert.Null(seen.Answer.Refused);
        var row = Assert.Single(seen.Answer.Values);
        Assert.Equal(("Plant/ST10/Speed", "Good"), (row.Path, row.Status));
        Assert.NotNull(row.Value);
        Assert.Equal("An assistant read 1 bound value(s).", seen.Status);
    }

    [Fact]
    public void Two_questions_one_after_the_other_are_both_answered()
    {
        (BoundValueAnswer? First, BoundValueAnswer? Second) seen = default;
        Run(async p => seen = (await AskAsync(p.Path), await AskAsync(p.Path)));

        Assert.Single(seen.First!.Values);
        Assert.Single(seen.Second!.Values);
    }

    [Fact]
    public void Without_a_server_connected_the_plugin_says_so()
    {
        BoundValueAnswer? seen = null;
        Run(async p => seen = await AskAsync(p.Path), connect: false);

        Assert.Equal("not connected", seen?.Refused);
    }

    [Fact]
    public void With_the_setting_off_nobody_answers()
    {
        (BoundValueAnswer? Off, BoundValueAnswer? OnAgain) seen = default;
        Run(async p =>
        {
            p.Plugin.AssistantToggle.IsChecked = false;
            var off = await AskAsync(p.Path);
            p.Plugin.AssistantToggle.IsChecked = true;
            seen = (off, await AskAsync(p.Path));
        });

        Assert.Null(seen.Off);
        Assert.NotNull(seen.OnAgain);
    }

    [Fact]
    public void The_pipe_follows_the_document_when_it_is_saved_elsewhere()
    {
        (BoundValueAnswer? Before, BoundValueAnswer? After) seen = default;
        Run(async p =>
        {
            var elsewhere = Path.Combine(Path.GetDirectoryName(p.Path)!, "Elsewhere.aml");
            p.Plugin.ChangeAMLFilePath(elsewhere);
            seen = (await AskAsync(p.Path), await AskAsync(elsewhere));
        });

        Assert.Null(seen.Before);
        Assert.NotNull(seen.After);
    }

    [Fact]
    public void A_closed_document_is_not_answered_for()
    {
        BoundValueAnswer? seen = new();
        Run(async p =>
        {
            p.Plugin.DocumentUnLoaded();
            seen = await AskAsync(p.Path);
        });

        Assert.Null(seen);
    }

    [Fact]
    public void A_request_that_is_no_json_is_answered_with_an_error()
    {
        BoundValueAnswer? seen = null;
        Run(async p => seen = await AskAsync(p.Path, "hello"));

        Assert.Equal("error", seen?.Refused);
    }
    // Review 2026-11-28 (4): opened before the plugin, the file's path comes from the editor's view model.
    [Fact]
    public void The_pipe_opens_for_a_file_the_editor_opened_before_the_plugin()
    {
        BoundValueAnswer? seen = null;
        Run(async p => seen = await AskAsync(p.Path), pathFromViewModel: true);

        Assert.NotNull(seen);
        Assert.Single(seen.Values);
    }

    // Review 2026-11-28 (1): a client that never asks does not end the pipe.
    [Fact]
    public void A_question_that_never_comes_does_not_close_the_pipe()
    {
        BoundValueAnswer? seen = null;
        Run(async p =>
        {
            p.Plugin.AssistantQuestionTimeout = TimeSpan.FromSeconds(1);
            using (var silent = new NamedPipeClientStream(".", BoundValuePipe.NameFor(p.Path), PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await silent.ConnectAsync(1000);
                await Task.Delay(2000);
            }
            seen = await AskAsync(p.Path);
        });

        Assert.NotNull(seen);
        Assert.Single(seen.Values);
    }

    // Review 2026-11-28 (2): a question too long is answered with an error, and the next one is answered.
    [Fact]
    public void A_question_too_long_is_refused_and_the_pipe_stays()
    {
        (BoundValueAnswer? Long, BoundValueAnswer? Next) seen = default;
        Run(async p => seen = (await AskAsync(p.Path, new string('x', 70 * 1024)), await AskAsync(p.Path)));

        Assert.Equal("error", seen.Long?.Refused);
        Assert.NotNull(seen.Next);
    }

    // Review 2026-11-28 (3): a second question while the first is answered is not taken for "no editor".
    [Fact]
    public void Two_questions_at_the_same_time_are_both_answered()
    {
        (BoundValueAnswer? First, BoundValueAnswer? Second) seen = default;
        Run(async p =>
        {
            var slow = true;
            p.Plugin.DuringAssistantAnswer = async () =>
            {
                if (!slow) return;
                slow = false;
                await Task.Delay(2500);
            };
            var first = AskAsync(p.Path);
            await Task.Delay(300);
            var second = AskAsync(p.Path);
            seen = (await first, await second);
        });

        Assert.NotNull(seen.First);
        Assert.NotNull(seen.Second);
    }
}
