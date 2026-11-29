// Settings ▾ › Present (booth mode)… (idea 25, 2026-11-29): the plugin presents itself in a loop,
// for a booth. Each scene says in the tutorial panel what is shown, frames the control it is
// about, and does it with the plugin's own commands on the practice plant: start it, connect,
// take a station into an instance hierarchy of the presentation's own, keep values live, watch
// one, show the alarms; then it tidies up (live off, disconnected, its hierarchy removed) and
// starts again. A click, a key, the wheel or a touch anywhere in the editor stops it at once and
// leaves the plugin as it is, for the visitor to go on with. Never against a server but the
// practice plant, never in a document of another edition.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Aml.Editor.Plugin.Contracts;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>The instance hierarchy the presentation takes into, and removes again at the end of each round.</summary>
    internal const string BoothHierarchy = "AMLOpcUa presentation";

    private sealed record BoothScene(string Caption, string? Target, string? Tab, Func<CancellationToken, Task> Act, double Seconds);

    private CancellationTokenSource? _booth;

    /// <summary>How long scenes are held, as a share of their time (tests run quickly).</summary>
    internal double BoothPace { get; set; } = 1.0;

    /// <summary>For tests: answers the question before the presentation starts; null asks.</summary>
    internal Func<bool>? AskBooth { get; set; }

    /// <summary>For tests: where the practice plant keeps its certificates; null its own folder.</summary>
    internal string? PracticePlantPki { get; set; }

    /// <summary>A scene is shown: its number (from 0) and its caption.</summary>
    internal event Action<int, string>? BoothSceneShown;

    internal bool BoothRunning => _booth != null;

    internal bool LiveRunning => _live != null;

    internal int WatchedCount => _watchRows.Count;

    private async void BoothButton_Click(object sender, RoutedEventArgs e) => await StartBoothAsync();

    /// <summary>Whether an input means a person takes over: a click, a key, the wheel, a touch, a pen. Moving the mouse does not.</summary>
    internal static bool TakesOver(RoutedEvent input) =>
        input == Mouse.MouseDownEvent || input == Mouse.PreviewMouseDownEvent || input == Mouse.MouseWheelEvent || input == Mouse.PreviewMouseWheelEvent
        || input == Keyboard.KeyDownEvent || input == Keyboard.PreviewKeyDownEvent
        || input == UIElement.TouchDownEvent || input == UIElement.PreviewTouchDownEvent
        || input == Stylus.StylusDownEvent || input == Stylus.PreviewStylusDownEvent;

    private void OnBoothInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input.RoutedEvent is { } input && TakesOver(input)) BoothTakenOver();
    }

    /// <summary>A person took over: the presentation stops where it is.</summary>
    internal void BoothTakenOver()
    {
        if (_booth == null) return;
        StopBooth();
        SetStatus(L.T("Presentation stopped: the plugin is yours. Settings ▾ › Present starts it again."));
    }

    internal void StopBooth()
    {
        if (_booth is not { } booth) return;
        _booth = null;
        InputManager.Current.PreProcessInput -= OnBoothInput;
        booth.Cancel();
        PluginLog.Info("Presentation stopped.");
    }

    /// <summary>Presents the plugin, round after round (<paramref name="rounds"/> for tests), until stopped.</summary>
    internal async Task StartBoothAsync(int rounds = int.MaxValue)
    {
        if (_booth != null) return;
        var document = _document;
        if (document == null || document.CAEXFile.SchemaVersion != OpcUaAml.Import.LibraryMerger.RequiredSchemaVersion)
        {
            SetStatus(L.T("The presentation needs an open CAEX 3.0 document (AutomationML Edition 2.1); a new, empty one is best."));
            return;
        }
        if (_busy)
        {
            SetStatus(L.T("A command is running; start the presentation when it is done."));
            return;
        }
        var ask = AskBooth ?? (() => DialogKit.Confirm(Window.GetWindow(this), "", DialogKit.Exchange, L.T("Present the plugin?"),
            L.T("The plugin presents itself in a loop, for a booth: it starts the practice plant, connects, takes a station into an instance hierarchy of its own ('{0}'), keeps values live, watches one and shows the alarms; at the end of each round it removes that hierarchy and starts again. A click or a key anywhere in the editor stops it and hands the plugin over.", BoothHierarchy),
            L.T("Present")));
        if (!ask()) return;

        var booth = _booth = new CancellationTokenSource();
        InputManager.Current.PreProcessInput += OnBoothInput;
        PluginLog.Info("Presentation started.");
        var scenes = BoothScenes(document);
        try
        {
            for (var round = 0; round < rounds && !booth.IsCancellationRequested; round++)
                for (var i = 0; i < scenes.Count && !booth.IsCancellationRequested; i++)
                {
                    // Another document open: what follows would act in it.
                    if (!ReferenceEquals(_document, document)) { StopBooth(); break; }
                    var scene = scenes[i];
                    ShowBoothScene(scene, i, scenes.Count);
                    BoothSceneShown?.Invoke(i, scene.Caption);
                    if (booth.IsCancellationRequested) break;
                    try { await scene.Act(booth.Token); }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        // A scene that fails is logged; the round goes on, the tidying up at its end puts things straight.
                        PluginLog.Error($"Presentation scene '{scene.Caption}' failed", ex);
                    }
                    try { await Task.Delay(TimeSpan.FromSeconds(scene.Seconds * BoothPace), booth.Token); }
                    catch (OperationCanceledException) { break; }
                }
        }
        finally
        {
            if (ReferenceEquals(_booth, booth)) StopBooth();
            booth.Dispose();
            if (_lesson == null && _exercise == null && TourPanel.Visibility == Visibility.Visible) ShowTour();
        }
    }

    private List<BoothScene> BoothScenes(CAEXDocument document) =>
    [
        new(L.T("The practice plant: the MPS 500 learning factory of the Helmut Schmidt University, served by the plugin as an OPC UA server, with values that move."),
            "PracticePlantButton", "ServerTab", async _ => { if (_plant == null) await StartPracticePlantAsync(pkiRoot: PracticePlantPki); }, 6),
        new(L.T("Connect: the plugin reads the plant's address space, every station, every drive and sensor."),
            "AddressTree", "ServerTab", async ct =>
            {
                if (_plant is not { } plant || _connections.Count > 0) return;
                var client = await UaClient.ConnectAsync(ClientPkiRoot == null
                    ? new UaConnectOptions { EndpointUrl = plant.EndpointUrl, UseSecurity = false }
                    : new UaConnectOptions { EndpointUrl = plant.EndpointUrl, UseSecurity = false, PkiRoot = ClientPkiRoot }, ct);
                await AttachClientAsync(client, plant.EndpointUrl);
            }, 6),
        new(L.T("Take into document: the station ST30 becomes AutomationML elements, each with the NodeId of its variable (OPC 10000-83, Annex A)."),
            "MirrorButton", "ServerTab", async ct =>
            {
                if (_client is not { } client) return;
                var station = (await client.BrowseAsync(await client.ResolveAsync("/MPS500", ct), ct)).FirstOrDefault(n => n.BrowseName == "ST30_Processing");
                if (station == null) return;
                InstanceHierarchyType? ih = null;
                OpcUaAml.Import.EditorServices.Quietly(document, () =>
                    ih = document.CAEXFile.InstanceHierarchy[BoothHierarchy] ?? document.CAEXFile.InstanceHierarchy.Append(BoothHierarchy));
                var result = await AddressSpaceMirror.MirrorSelectionAsync(client,
                    new MirrorSelection { Items = { new MirrorItem(station.Address, MirrorScope.Subtree) } }, ih!, new MirrorOptions(), ct);
                RefreshInDocument();
                Selected?.Invoke(this, new SelectionEventArgs(result.Server));
            }, 8),
        new(L.T("Live: the document holds the plant's values now, and they change as the plant runs."),
            "LiveButton", "ServerTab", async _ => { if (_live == null) await StartLiveAsync(quiet: true); }, 8),
        new(L.T("Watch a value: the speed of the drill spindle, as the plant reports it."),
            "WatchTab", "ServerTab", async ct =>
            {
                if (_client is not { } client || _watchRows.Count > 0) return;
                var speed = await client.ResolveAsync("/MPS500/ST30_Processing/MD_Drilling_unit/DV_Drill_spindle/Speed", ct);
                _watchRows.Add(new WatchRow { Address = speed, Node = "Speed", Client = client, Server = NameOfServer(client) });
                LiveTabs.SelectedItem = WatchTab;
                await RestartWatchAsync();
                UpdateServerState();
            }, 8),
        new(L.T("Alarms: the plant reports its faults as OPC UA alarms (Part 9); the list shows them, and you can acknowledge them."),
            "EventsTab", "ServerTab", _ => { if (EventsTab.Visibility == Visibility.Visible) LiveTabs.SelectedItem = EventsTab; return Task.CompletedTask; }, 8),
        new(L.T("And again from the start: the presentation tidies up and begins anew. Click anywhere to take over."),
            null, "ServerTab", async _ => await TidyBoothAsync(document), 4),
    ];

    /// <summary>Live off, the watch emptied, disconnected, the presentation's hierarchy removed. The practice plant runs on.</summary>
    private async Task TidyBoothAsync(CAEXDocument document)
    {
        if (_live != null) await StopLiveAsync();
        if (_watchRows.Count > 0)
        {
            _watchRows.Clear();
            _recording.Clear();
            await RestartWatchAsync();
        }
        await DisconnectAsync();
        if (document.CAEXFile.InstanceHierarchy[BoothHierarchy] is { } ih)
        {
            OpcUaAml.Import.EditorServices.Quietly(document, () => ih.Remove());
            RefreshInDocument();
        }
        UpdateServerState();
    }

    private void ShowBoothScene(BoothScene scene, int index, int count)
    {
        var palette = ThemePalette.Current(this);
        TourPanel.Visibility = Visibility.Visible;
        TourTitle.Text = L.T("Presentation");
        var body = TourBody;
        body.Children.Clear();
        ClearHighlight();
        body.Children.Add(new TextBlock { Text = L.T("Scene {0} of {1}", index + 1, count), Foreground = palette.Muted, Margin = new Thickness(0, 0, 0, 6) });
        body.Children.Add(new ProgressBar { Height = 4, Maximum = count, Value = index + 1, Margin = new Thickness(0, 0, 0, 12) });
        body.Children.Add(new TextBlock { Text = scene.Caption, TextWrapping = TextWrapping.Wrap, FontSize = 18, Foreground = palette.Foreground });
        body.Children.Add(Paragraph(L.T("Click or press a key anywhere to take over."), palette.Muted));
        body.Children[^1].SetValue(MarginProperty, new Thickness(0, 16, 0, 0));
        var stop = new Hyperlink(new Run(L.T("Stop the presentation"))) { Foreground = palette.Exchange };
        stop.Click += (_, __) => BoothTakenOver();
        body.Children.Add(new TextBlock(stop) { Margin = new Thickness(0, 12, 0, 0) });
        if (scene.Target != null || scene.Tab != null) ShowMe(scene.Target, scene.Tab);
    }
}
