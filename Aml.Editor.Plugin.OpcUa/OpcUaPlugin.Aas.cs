// Server › More › Asset Administration Shell… (idea 29, 2026-11-29): the bindings below the element
// selected as Asset Administration Shells, a shell per station, each with an Asset Interfaces
// Description, the values (read now when a server is connected) and an Asset Interfaces Mapping
// Configuration between the two (OpcUaAml.Server.AasExport); saved as AASX or as JSON (stage A), or
// served live as an AAS repository for reading, the values read when asked (AasHttpServer, stage B).
// The mapping as AIMC 1.0 by default, the version FA³ST, the AASX Package Explorer and nodered-dmp read,
// or as 2.0 (2026-11-30).

using System.IO;
using System.Text.Json.Nodes;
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
        _connections.Select(c => new AasServer(c.Name, c.Client.EndpointUrl, c.Client.Secured, c.Client.ServerUri)
        {
            SecurityMode = c.Client.ChannelMode, SecurityPolicy = c.Client.SecurityPolicy, UserName = c.Client.UserName, Namespaces = c.Client.NamespaceTable,
        }).ToList();

    /// <summary>Port of the shells served unless changed (the live page has 48480).</summary>
    internal const int AasPort = 48481;

    private AasHttpServer? _aasServer;
    private (InternalElementType Element, bool PerChild, AimcVersion Aimc)? _aasServed;

    /// <summary>The shells served, or null.</summary>
    internal AasHttpServer? AasServer => _aasServer;

    /// <summary>For tests: runs after the values were read for the shells served, before they are built.</summary>
    internal Action? AasValuesRead { get; set; }

    /// <summary>The element whose shells are served, or null.</summary>
    internal InternalElementType? AasServedElement => _aasServer == null ? null : _aasServed?.Element;

    /// <summary>The AIMC version of the shells served, or null.</summary>
    internal AimcVersion? AasServedAimc => _aasServer == null ? null : _aasServed?.Aimc;

    /// <summary>
    /// Serves the shells of <paramref name="element"/> live; <paramref name="port"/> 0 takes any free one. Shells served
    /// before stop once the new ones run (at the same port, first).
    /// </summary>
    internal async Task<AasHttpServer> StartAasServerAsync(InternalElementType element, bool perChild, int port, bool network, AimcVersion aimc = AimcVersion.V1_0)
    {
        var old = _aasServer;
        if (old != null && old.Port == port) await StopAasServerAsync();
        var server = await AasHttpServer.StartAsync(port, network, EnvironmentForServerAsync, Policy);
        server.Log = message => PluginLog.Warn("AAS server: " + message);
        server.Texts = ServerTexts();
        if (_aasServer is { } running && !ReferenceEquals(running, server)) await running.DisposeAsync();
        _aasServer = server;
        _aasServed = (element, perChild, aimc);
        PluginLog.Info($"Asset Administration Shells of {StationProfile.PathOf(element)} served at {string.Join(", ", server.Urls.Select(u => u[..u.LastIndexOf('/')]))}{(network ? ", to the network" : "")}.");
        return server;
    }

    internal async Task StopAasServerAsync()
    {
        if (_aasServer is not { } server) return;
        _aasServer = null;
        _aasServed = null;
        await server.DisposeAsync();
        PluginLog.Info("Asset Administration Shells no longer served.");
    }

    /// <summary>
    /// The shells as they are now, with the values read now: built on the UI thread, where the document may be read,
    /// at background priority so the editor's input comes first; what keeps them from being given says why.
    /// </summary>
    private async Task<JsonObject> EnvironmentForServerAsync(CancellationToken ct)
    {
        // Where the document may be read: what to read and what the shells take from it, kept until it changes (industry round P3).
        var (document, element, values, shells, servers, aimc) = await Dispatcher.InvokeAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            if (_released || _aasServed is not var (element, perChild, aimc)) throw new AasUnavailableException("The shells are no longer served.");
            var document = _document;
            if (document == null) throw new AasUnavailableException("No document is open.");
            Still(document, element);
            if (_connections.Count == 0) throw new AasUnavailableException("No server is connected: the values cannot be read.");
            var values = await _aasPlans.GetAsync(document, _connections.Select(c => (c.Client, c.Name)).ToList(),
                new BoundValueElement(element.ID, StationProfile.PathOf(element)), _documentChanges, ct);
            var shells = _aasShells.Get(document, element, perChild, _documentChanges);
            return (document, element, values, shells, AasServers, aimc);
        }, System.Windows.Threading.DispatcherPriority.Background, ct).Task.Unwrap();
        // Only the servers are asked, and the shells built, off the UI thread.
        var answer = await values.ReadAsync(int.MaxValue, () => DateTimeOffset.Now, ct);
        await Dispatcher.InvokeAsync(() =>
        {
            AasValuesRead?.Invoke();
            // While the servers were asked the editor went on: a command may run now, the element may be gone.
            Still(document, element);
        }, System.Windows.Threading.DispatcherPriority.Background, ct);
        if (answer.Refused != null) throw new AasUnavailableException(string.Join(" ", answer.Problems));
        return AasExport.Build(shells, answer, servers, aimc).Environment;
    }

    /// <summary>Throws when the shells cannot be built now: another document, the element gone, a command running.</summary>
    private void Still(CAEXDocument document, InternalElementType element)
    {
        if (_released) throw new AasUnavailableException("The shells are no longer served.");
        if (!ReferenceEquals(document, _document)) throw new AasUnavailableException("Another document was opened meanwhile.");
        if (!ReferenceEquals(element.CAEXDocument, document) || element.Node.Parent == null || element.Node.Document == null)
            throw new AasUnavailableException("The element of the shells is no longer in the document open.");
        // A command changing the document between two of its steps would be read half done.
        if (_busy) throw new AasUnavailableException("A command is running; ask again in a moment.");
    }
}

/// <summary>Choose the element and the shells, save them as AASX or JSON.</summary>
public sealed class AasWindow : Window
{
    private readonly OpcUaPlugin _plugin;
    private readonly InternalElementType? _element;
    private readonly CheckBox _perChild = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox _values = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly RadioButton _aimc10 = new() { Content = "1.0", GroupName = "Aimc", Margin = new Thickness(8, 0, 0, 0), ToolTip = L.T("Read by FA³ST, the AASX Package Explorer and nodered-dmp (RWTH), as of November 2026.") };
    private readonly RadioButton _aimc20 = new() { Content = "2.0", GroupName = "Aimc", Margin = new Thickness(12, 0, 0, 0), ToolTip = L.T("The newest version (IDTA 02027, May 2026). Read by AAS-Camel-DMP (Aalborg University), as of November 2026.") };
    private readonly TextBlock _elementText = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _aimcNote = new() { TextWrapping = TextWrapping.Wrap, Foreground = DialogKit.Muted, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _assetId = new() { TextWrapping = TextWrapping.Wrap, Foreground = DialogKit.Muted, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _message = DialogKit.Message();
    private readonly Button _save = DialogKit.Action(L.T("Save…"), primary: true);
    private readonly Button _serve = DialogKit.Action(L.T("Serve live"));
    private readonly CheckBox _network = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _addresses = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 0) };
    private bool _saving, _closed;
    private CancellationTokenSource? _reading;

    internal Func<string?>? ChooseFile { get; set; }

    internal string ElementText => _elementText.Text;
    internal bool PerChild { get => _perChild.IsChecked == true; set => _perChild.IsChecked = value; }
    internal bool WithValues { get => _values.IsChecked == true; set => _values.IsChecked = value; }
    internal string MessageText => string.Concat(_message.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
    internal bool ServeEnabled => _serve.IsEnabled;
    internal bool Network { get => _network.IsChecked == true; set => _network.IsChecked = value; }
    internal string AddressText => _addresses.Text;
    internal string AssetIdText => _assetId.Text;
    internal AimcVersion Aimc
    {
        get => _aimc20.IsChecked == true ? AimcVersion.V2_0 : AimcVersion.V1_0;
        set { _aimc10.IsChecked = value == AimcVersion.V1_0; _aimc20.IsChecked = value == AimcVersion.V2_0; }
    }
    internal (string V10, string V20) AimcTips => ((string)_aimc10.ToolTip, (string)_aimc20.ToolTip);
    internal bool AimcEnabled => _aimc10.IsEnabled;
    internal string AimcNote => _aimcNote.Text;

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
        // The asset id its shell gets (user, 2026-12-01); each station's own with a shell for each.
        if (_element != null)
        {
            // With a shell for each station, each its own (review 2026-12-01).
            void ShowAssetId() => _assetId.Text = PerChild
                ? L.T("Asset ID: each station its own, from its GlobalAssetId, its ProductInstanceUri or its ID.")
                : L.T("Asset ID: {0}", AasExport.AssetIdOf(_element));
            ShowAssetId();
            _perChild.Checked += (_, _) => ShowAssetId();
            _perChild.Unchecked += (_, _) => ShowAssetId();
            _assetId.ToolTip = L.T("From the element's GlobalAssetId, else its ProductInstanceUri (an attribute, or a child element with a Value); else from its ID. A SerialNumber goes beside it as a specific asset ID.");
            body.Children.Add(_assetId);
        }
        var stations = _element == null ? 0 : StationProfile.StationsOf(_element);
        _perChild.Content = L.T("A shell for each element below that holds bindings ({0})", stations);
        _perChild.IsChecked = stations >= 2;
        _perChild.IsEnabled = stations >= 1;
        body.Children.Add(_perChild);
        _values.Content = plugin.AnyConnected ? L.T("With the values read now") : L.T("With the values read now (connect to a server first)");
        _values.IsEnabled = plugin.AnyConnected;
        _values.IsChecked = plugin.AnyConnected;
        body.Children.Add(_values);
        // The shells served keep their version until stopped: a window opened meanwhile shows it.
        Aimc = plugin.AasServedAimc ?? AimcVersion.V1_0;
        var aimc = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        aimc.Children.Add(new TextBlock { Text = L.T("Mapping (AIMC):"), VerticalAlignment = VerticalAlignment.Center });
        aimc.Children.Add(_aimc10);
        aimc.Children.Add(_aimc20);
        body.Children.Add(aimc);
        // A runtime of the other version leaves the mapping aside without a word (2026-12-01).
        _aimcNote.Text = L.T("A runtime that reads the other version passes the mapping over without a message, and its values stay as written.");
        body.Children.Add(_aimcNote);

        _save.IsEnabled = _element != null;
        _save.Click += async (_, __) => await SaveAsync();

        body.Children.Add(new TextBlock { Text = L.T("Serve live"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 0) });
        body.Children.Add(new TextBlock
        {
            Text = L.T("As an AAS repository for reading (AAS API, Part 2): a client given the base address below reads the shells, with the values read at each request."),
            TextWrapping = TextWrapping.Wrap, Foreground = DialogKit.Muted,
        });
        _network.Content = L.T("Also for other computers in the network");
        body.Children.Add(_network);
        body.Children.Add(_addresses);
        _serve.Click += async (_, __) => { if (_plugin.AasServer == null) await StartServingAsync(); else await StopServingAsync(); };
        ShowServing();
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Asset Administration Shell"),
            L.T("The bindings as Asset Administration Shells, one for each station: an Asset Interfaces Description of the OPC UA variables, the values, and a Mapping Configuration between them, so that an AAS runtime keeps the values live. As AASX or JSON."),
            body, _message, _save, _serve, DialogKit.Action(L.T("Close"), cancel: true));
    }

    private void ShowServing()
    {
        var server = _plugin.AasServer;
        _serve.Content = server == null ? L.T("Serve live") : L.T("Stop serving");
        _serve.IsEnabled = server != null || (_element != null && _plugin.AnyConnected);
        // Serving to the network may be locked by the administrator (industry round P4).
        var locked = !_plugin.Policy.Allows(PolicyAction.NetworkServe);
        _network.IsEnabled = server == null && !locked;
        if (locked)
        {
            _network.IsChecked = false;
            _network.ToolTip = OpcUaPlugin.LockedReason;
            ToolTipService.SetShowOnDisabled(_network, true);
        }
        _addresses.Visibility = server == null ? Visibility.Collapsed : Visibility.Visible;
        // The version served stays until stopped; the choice above is free for saving (cleanup 2026-12-01).
        _addresses.Text = server == null ? "" : L.T("Base address: {0}", string.Join("\n", server.Urls))
            + "\n" + L.T("Mapping served as AIMC {0}.", _plugin.AasServedAimc == AimcVersion.V2_0 ? "2.0" : "1.0")
            + (_plugin.AasServedElement is { } served && served.Node != _element?.Node ? "\n" + L.T("Serves the shells of {0}.", StationProfile.PathOf(served)) : "");
        if (server == null && _element != null && !_plugin.AnyConnected) _serve.ToolTip = L.T("Connect to a server first: the values are read at each request.");
    }

    internal async Task StartServingAsync(int port = OpcUaPlugin.AasPort)
    {
        if (_element == null || !_plugin.AnyConnected) return;
        try
        {
            await _plugin.StartAasServerAsync(_element, PerChild, port, Network, Aimc);
            DialogKit.ShowInfo(_message, L.T("Served live until you stop it or close the editor."));
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            DialogKit.ShowError(_message, L.T("Serving could not start at port {0}: {1}", port, OpcUaPlugin.Why(ex)));
        }
        ShowServing();
    }

    internal async Task StopServingAsync()
    {
        await _plugin.StopAasServerAsync();
        DialogKit.ShowInfo(_message, L.T("No longer served."));
        ShowServing();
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
            var result = AasExport.Build(document, _element, PerChild, values, _plugin.AasServers, Aimc);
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
            DialogKit.ShowError(_message, L.T("Saving failed: {0}", OpcUaPlugin.Why(ex)));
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
