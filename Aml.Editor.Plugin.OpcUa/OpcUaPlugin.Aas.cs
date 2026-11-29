// Server › More › Asset Administration Shell… (idea 29, stage A, 2026-11-29): the bindings below the
// element selected as Asset Administration Shells, a shell per station, each with an Asset
// Interfaces Description, the values (read now when a server is connected) and an Asset Interfaces
// Mapping Configuration between the two (OpcUaAml.Server.AasExport); saved as AASX or as JSON.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>For tests: answers the window without showing it.</summary>
    internal Func<AasWindow, Task>? ShowAas { get; set; }

    private async void AasButton_Click(object sender, RoutedEventArgs e) => await ShowAasWindowAsync();

    internal async Task ShowAasWindowAsync()
    {
        var window = new AasWindow(this) { Owner = Window.GetWindow(this) };
        await (ShowAas ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }

    /// <summary>The servers connected, as an AAS export names them.</summary>
    internal IReadOnlyList<AasServer> AasServers =>
        _connections.Select(c => new AasServer(c.Name, c.Client.EndpointUrl, c.Client.Secured, c.Client.ServerUri)).ToList();
}

/// <summary>Choose the element and the shells, save them as AASX or JSON.</summary>
public sealed class AasWindow : Window
{
    private readonly OpcUaPlugin _plugin;
    private readonly InternalElementType? _element;
    private readonly CheckBox _perChild = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox _values = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _elementText = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = DialogKit.Message();
    private readonly Button _save = DialogKit.Action(L.T("Save…"), primary: true);
    private bool _saving, _closed;
    private CancellationTokenSource? _reading;

    internal Func<string?>? ChooseFile { get; set; }

    internal string ElementText => _elementText.Text;
    internal bool PerChild { get => _perChild.IsChecked == true; set => _perChild.IsChecked = value; }
    internal bool WithValues { get => _values.IsChecked == true; set => _values.IsChecked = value; }
    internal string MessageText => string.Concat(_message.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));

    public AasWindow(OpcUaPlugin plugin)
    {
        _plugin = plugin;
        _element = plugin.ProfileElement();
        Width = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Closed += (_, __) => { _closed = true; _reading?.Cancel(); };

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = L.T("Element"), Foreground = DialogKit.Muted });
        _elementText.Text = _element == null ? L.T("The document has no element in an instance hierarchy.") : StationProfile.PathOf(_element);
        body.Children.Add(_elementText);
        var stations = _element == null ? 0 : StationProfile.StationsOf(_element);
        _perChild.Content = L.T("A shell for each element below that holds bindings ({0})", stations);
        _perChild.IsChecked = stations >= 2;
        _perChild.IsEnabled = stations >= 1;
        body.Children.Add(_perChild);
        _values.Content = plugin.AnyConnected ? L.T("With the values read now") : L.T("With the values read now (connect to a server first)");
        _values.IsEnabled = plugin.AnyConnected;
        _values.IsChecked = plugin.AnyConnected;
        body.Children.Add(_values);

        _save.IsEnabled = _element != null;
        _save.Click += async (_, __) => await SaveAsync();
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Asset Administration Shell"),
            L.T("The bindings as Asset Administration Shells, one for each station: an Asset Interfaces Description of the OPC UA variables, the values, and a Mapping Configuration between them, so that an AAS runtime keeps the values live. As AASX or JSON."),
            body, _message, _save, DialogKit.Action(L.T("Close"), cancel: true));
    }

    internal async Task SaveAsync()
    {
        if (_saving || _element == null || _plugin.Document is not { } document) return;
        _saving = true;
        _save.IsEnabled = false;
        try
        {
            BoundValueAnswer? values = null;
            if (WithValues)
            {
                DialogKit.ShowInfo(_message, L.T("Reading the values …"));
                using var reading = _reading = new CancellationTokenSource();
                (BoundValueAnswer? State, string? Why) answer;
                try { answer = await _plugin.ReadStateAsync(reading.Token, _element); }
                catch (OperationCanceledException) { return; }
                finally { _reading = null; }
                if (_closed) return;
                if (answer.State == null) { DialogKit.ShowError(_message, answer.Why!); return; }
                values = answer.State;
            }
            var result = AasExport.Build(document, _element, PerChild, values, _plugin.AasServers);
            if (result.Bindings == 0)
            {
                DialogKit.ShowError(_message, L.T("No value below {0} is bound: there is no shell to save.", _element.Name)
                    + (result.Notes.Count > 0 ? " " + string.Join(" ", result.Notes.Select(n => L.T(n.Format, n.Args.Cast<object?>().ToArray()))) : ""));
                return;
            }
            var path = (ChooseFile ?? AskFile)();
            if (path == null || _closed) { DialogKit.ShowInfo(_message, ""); return; }
            // Written beside it first: a save that fails leaves the file there as it was.
            var temporary = path + ".saving";
            try
            {
                if (string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(temporary, AasExport.Json(result.Environment), new System.Text.UTF8Encoding(false));
                else
                    using (var file = File.Create(temporary)) AasExport.WriteAasx(result.Environment, file);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (Exception ex) { PluginLog.Info($"AAS: {temporary} stays: {ex.Message}"); }
            }
            PluginLog.Info($"AAS: {result.Shells} shell(s), {result.Bindings} binding(s) saved to {path}.");
            foreach (var note in result.Notes) PluginLog.Info("  " + note.Text);
            var text = L.T("Saved {0} shell(s) with {1} binding(s) to {2}.", result.Shells, result.Bindings, Path.GetFileName(path));
            if (result.Notes.Count > 0) text += " " + string.Join(" ", result.Notes.Select(n => L.T(n.Format, n.Args.Cast<object?>().ToArray())));
            DialogKit.ShowInfo(_message, text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.Error("AAS export", ex);
            DialogKit.ShowError(_message, L.T("Saving failed: {0}", ex.Message));
        }
        finally
        {
            _saving = false;
            _save.IsEnabled = true;
        }
    }

    private string? AskFile()
    {
        var name = string.Concat($"{_element!.Name} {DateTime.Now:yyyy-MM-dd}.aasx".Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var dialog = new SaveFileDialog { Title = L.T("Save the Asset Administration Shell"), Filter = L.T("AASX package (*.aasx)|*.aasx|AAS JSON (*.json)|*.json"), FileName = name };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
