// Bound values for an assistant: the AML MCP server (AMLMcp) asks for the document's bound
// values through a pipe of the user's own, named after the document's path
// (BoundValuePipe.NameFor). The pipe is open while the document has a file, the setting
// "Let assistants read bound values" is on and the plugin is not closed. Each question is
// one line of JSON, read fresh from the servers connected and answered with one line;
// the document is not changed. Every question is logged and named in the status line.
//
// Questions are answered side by side: the next one is waited for while one is answered.
// Each is held in by a deadline below the asking side's (AMLMcp waits 10 s), and nothing
// that goes wrong with one ends the pipe; only closing it does. The pipe is created by the
// plugin itself (FirstPipeInstance): a pipe of that name made by another program before,
// with an access list of its own, is not joined.

using System.IO;
using System.IO.Pipes;
using System.Text;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>The pipe assistants ask through, or null while none is open.</summary>
    internal string? AssistantPipeName { get; private set; }

    private CancellationTokenSource? _assistantStop;

    /// <summary>The pipe's loop, so the next one with the same name starts after it has ended.</summary>
    private Task _assistantLoop = Task.CompletedTask;

    /// <summary>
    /// The file the editor shows, from its own API: activated after a file was opened, the plugin
    /// hears of no path (ChangeAMLFilePath comes only when the file changes). Tests set their own.
    /// </summary>
    internal Func<string?> EditorFilePath { get; set; } = ActiveEditorFile;

    /// <summary>How long a client may take to ask.</summary>
    internal TimeSpan AssistantQuestionTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long reading may take; below the 10 s the asking side waits, so the answer still reaches it.</summary>
    internal TimeSpan AssistantAnswerDeadline { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>For tests: runs while a question is answered, before the servers are asked.</summary>
    internal Func<Task>? DuringAssistantAnswer { get; set; }

    /// <summary>A question longer than this is no question of the contract.</summary>
    private const int MaxAssistantRequest = 64 * 1024;

    private static string? ActiveEditorFile()
    {
        try
        {
            var path = ActiveEditorFileUnguarded();
            // A container's working copy is no file an assistant names.
            return !string.IsNullOrEmpty(path) && Path.IsPathRooted(path) && path.EndsWith(".aml", StringComparison.OrdinalIgnoreCase) ? path : null;
        }
        catch (Exception ex)
        {
            PluginLog.Debug($"The editor's file is not known: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Apart, and never inlined: Aml.Editor.API comes with the editor, and outside it (tests) loading it
    /// fails when this method is compiled, which the caller's try then catches.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static string? ActiveEditorFileUnguarded() => Aml.Editor.API.AMLEditor.AMLApplication?.ActiveDocument?.FilePath;

    /// <summary>Opens, moves or closes the pipe as the document, its file and the setting say.</summary>
    private void RefreshAssistantPipe()
    {
        var path = _document == null ? null : _documentPath ?? EditorFilePath();
        var wanted = !_released && _settings.AssistantsReadValues && path != null ? BoundValuePipe.NameFor(path) : null;
        if (wanted == AssistantPipeName) return;
        _assistantStop?.Cancel();
        _assistantStop = null;
        AssistantPipeName = wanted;
        if (wanted == null) return;
        var stop = new CancellationTokenSource();
        _assistantStop = stop;
        var before = _assistantLoop;
        // Off the UI thread; after the loop before, whose pipe may have had the same name.
        _assistantLoop = Task.Run(async () =>
        {
            try { await before; } catch { /* it logged what it had to say */ }
            await ServeAssistantsAsync(wanted, stop.Token);
        });
    }

    /// <summary>Waits for questions until the pipe is closed; each is answered on its own.</summary>
    private async Task ServeAssistantsAsync(string name, CancellationToken stop)
    {
        var answering = new List<Task>();
        var first = true;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : 0));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    PluginLog.Warn(first
                        ? $"Assistants cannot ask for bound values: another program holds the pipe for this file ({ex.Message})."
                        : $"Assistants cannot ask for bound values any more: {ex.Message}");
                    return;
                }
                first = false;
                try
                {
                    await pipe.WaitForConnectionAsync(stop);
                }
                catch (Exception ex)
                {
                    await pipe.DisposeAsync();
                    if (stop.IsCancellationRequested) return;
                    PluginLog.Debug($"Waiting for an assistant: {ex.Message}");
                    continue;
                }
                answering.RemoveAll(t => t.IsCompleted);
                answering.Add(AnswerAssistantAsync(pipe, stop));
            }
        }
        catch (Exception ex)
        {
            PluginLog.Error("The pipe for assistants failed", ex);
        }
        finally
        {
            // A pipe of the same name opened next is the first instance only once these are gone.
            await Task.WhenAll(answering);
        }
    }

    /// <summary>One question and its answer. Never throws: a client gone, too slow or wrong ends only its own question.</summary>
    private async Task AnswerAssistantAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        await using (pipe)
        {
            try
            {
                BoundValueAnswer answer;
                try
                {
                    using var asking = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    asking.CancelAfter(AssistantQuestionTimeout);
                    var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                    var line = await ReadLineAsync(reader, asking.Token);
                    var request = BoundValueRequest.Parse(line ?? throw new FormatException("The question is empty."));
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(AssistantAnswerDeadline);
                    // The document is read where the editor reads it.
                    answer = await Dispatcher.InvokeAsync(() => AnswerAsync(request, deadline.Token)).Task.Unwrap();
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or NotSupportedException)
                {
                    answer = BoundValueAnswer.Refuse("error", $"The question is not understood: {ex.Message}");
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    answer = BoundValueAnswer.Refuse("error", "The question did not come in time.");
                }
                using var writing = CancellationTokenSource.CreateLinkedTokenSource(stop);
                writing.CancelAfter(AssistantQuestionTimeout);
                // What the client still writes (the rest of a question too long) is read away meanwhile:
                // a client stuck writing reads no answer. It closes once it has the line; not waited for forever.
                var draining = DrainAsync(pipe, writing.Token);
                var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true);
                await writer.WriteLineAsync(answer.ToJson().AsMemory(), writing.Token);
                await writer.FlushAsync(writing.Token);
                await draining;
            }
            catch (Exception ex)
            {
                PluginLog.Debug($"An assistant's question ended early: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>Reads and drops what comes until the client closes, or <paramref name="ct"/> ends it.</summary>
    private static async Task DrainAsync(Stream pipe, CancellationToken ct)
    {
        var rest = new byte[4096];
        try { while (await pipe.ReadAsync(rest, ct) > 0) { } }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    /// <summary>A line, refused when it grows past what a question can be.</summary>
    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken ct)
    {
        var line = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            var end = Array.IndexOf(buffer, '\n', 0, read);
            if (end >= 0) return line.Append(buffer, 0, end).ToString().TrimEnd('\r');
            line.Append(buffer, 0, read);
            if (line.Length > MaxAssistantRequest) throw new FormatException("The question is too long.");
        }
        return line.Length > 0 ? line.ToString() : null;
    }

    /// <summary>The answer to one question, on the UI thread.</summary>
    private async Task<BoundValueAnswer> AnswerAsync(BoundValueRequest request, CancellationToken deadline)
    {
        if (!_settings.AssistantsReadValues || _released) return BoundValueAnswer.Refuse("off");
        var document = _document;
        if (document == null || _connections.Count == 0) return BoundValueAnswer.Refuse("not connected");
        // A command changing the document between two of its steps would be read half done.
        if (_busy) return BoundValueAnswer.Refuse("busy");
        if (DuringAssistantAnswer is { } during) await during();
        var answer = await BoundValueQuery.ReadAsync(document, _connections.Select(c => (c.Client, c.Name)).ToList(),
            request.Element, request.Limit, () => DateTimeOffset.Now, deadline);
        // Another document opened while the servers were asked: the answer is of one no longer shown.
        if (!ReferenceEquals(document, _document)) return BoundValueAnswer.Refuse("busy", "Another document was opened meanwhile.");
        if (answer.Refused == null)
        {
            PluginLog.Info($"An assistant read {answer.Values.Count} bound value(s)"
                + (request.Element != null ? $" below {request.Element.Path ?? request.Element.Id}" : "") + ".");
            foreach (var p in answer.Problems) PluginLog.Debug($"Assistant: {p}");
            SetStatus(L.T("An assistant read {0} bound value(s).", answer.Values.Count));
        }
        else PluginLog.Info($"An assistant asked for bound values: {answer.Refused}.");
        return answer;
    }
}
