// Bound values for an assistant: the AML MCP server (AMLMcp) asks for the document's bound
// values through a pipe of the user's own, named after the document's path
// (BoundValuePipe.NameFor). The pipe is open while the document has a file, the setting
// "Let assistants read bound values" is on and the plugin is not closed. Each question is
// one line of JSON, read fresh from the servers connected and answered with one line;
// the document is not changed. Every question is logged and named in the status line.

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

    /// <summary>A question longer than this is no question of the contract.</summary>
    private const int MaxAssistantRequest = 64 * 1024;

    /// <summary>Opens, moves or closes the pipe as the document, its file and the setting say.</summary>
    private void RefreshAssistantPipe()
    {
        var wanted = !_released && _settings.AssistantsReadValues && _document != null && _documentPath != null
            ? BoundValuePipe.NameFor(_documentPath) : null;
        if (wanted == AssistantPipeName) return;
        _assistantStop?.Cancel();
        _assistantStop = null;
        AssistantPipeName = wanted;
        if (wanted == null) return;
        var stop = new CancellationTokenSource();
        _assistantStop = stop;
        // Off the UI thread: waiting for the answer to be read must not hold the editor.
        _ = Task.Run(() => ServeAssistantsAsync(wanted, stop.Token));
    }

    /// <summary>One question after the other, until the pipe is closed.</summary>
    private async Task ServeAssistantsAsync(string name, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (IOException ex)
            {
                PluginLog.Warn($"Assistants cannot ask for bound values: {ex.Message}");
                return;
            }
            await using (pipe)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(stop);
                    await AnswerAssistantAsync(pipe, stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                // A client gone before the answer, or a broken pipe: the next question is waited for.
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
                {
                    PluginLog.Debug($"An assistant's question ended early: {ex.Message}");
                }
            }
        }
    }

    private async Task AnswerAssistantAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        var line = await ReadLineAsync(reader, timeout.Token);
        BoundValueAnswer answer;
        try
        {
            var request = BoundValueRequest.Parse(line ?? throw new FormatException("The question is empty."));
            // The document is read where the editor reads it.
            answer = await Dispatcher.InvokeAsync(() => AnswerAsync(request, timeout.Token)).Task.Unwrap();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or NotSupportedException)
        {
            answer = BoundValueAnswer.Refuse("error", $"The question is not understood: {ex.Message}");
        }
        var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true);
        await writer.WriteLineAsync(answer.ToJson().AsMemory(), timeout.Token);
        await writer.FlushAsync(timeout.Token);
        pipe.WaitForPipeDrain();
    }

    /// <summary>A line, refused when it grows past what a question can be.</summary>
    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken ct)
    {
        var line = new StringBuilder();
        var buffer = new char[1];
        while (await reader.ReadAsync(buffer.AsMemory(), ct) == 1)
        {
            if (buffer[0] == '\n') return line.ToString().TrimEnd('\r');
            if (line.Length >= MaxAssistantRequest) throw new FormatException("The question is too long.");
            line.Append(buffer[0]);
        }
        return line.Length > 0 ? line.ToString() : null;
    }

    /// <summary>The answer to one question, on the UI thread.</summary>
    private async Task<BoundValueAnswer> AnswerAsync(BoundValueRequest request, CancellationToken ct)
    {
        if (!_settings.AssistantsReadValues || _released) return BoundValueAnswer.Refuse("off");
        var document = _document;
        if (document == null || _connections.Count == 0) return BoundValueAnswer.Refuse("not connected");
        // A command changing the document between two of its steps would be read half done.
        if (_busy) return BoundValueAnswer.Refuse("busy");
        var answer = await BoundValueQuery.ReadAsync(document, _connections.Select(c => (c.Client, c.Name)).ToList(),
            request.Element, request.Limit, () => DateTimeOffset.Now, ct);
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
