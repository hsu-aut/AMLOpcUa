// Settings ▾ › Present (booth mode)… (idea 25, 2026-11-29): the plugin presents itself in a loop,
// for a booth. Each scene says in the tutorial panel what is shown, frames the control it is
// about, and does it with the plugin's own commands on the practice plant: start it, connect,
// take a station into an instance hierarchy of the presentation's own, keep values live, watch
// one, show the alarms; then it tidies up what it made (its live values, its watched value, its
// connection, its hierarchy) and starts again. A click, a key, the wheel or a touch anywhere in
// the editor stops it at once; that input is held back, so it does not also press what lies under
// it, and the plugin is handed over as it is. It starts only with no server connected and in a
// document without bindings of its own (Live follows every binding of a document, and would
// write the plant's values into them; review 2026-11-29), never in a document of another edition.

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

    // What this presentation made, so its tidying up touches nothing else.
    private UaClient? _boothClient;
    private InstanceHierarchyType? _boothHierarchy;
    private WatchRow? _boothWatch;
    private bool _boothLive;

    /// <summary>How long scenes are held, as a share of their time (tests run quickly).</summary>
    internal double BoothPace { get; set; } = 1.0;

    /// <summary>For tests: answers the question before the presentation starts; null asks.</summary>
    internal Func<bool>? AskBooth { get; set; }

    /// <summary>For tests: where the practice plant keeps its certificates; null its own folder.</summary>
    internal string? PracticePlantPki { get; set; }

    /// <summary>A scene is shown: its number (from 0) and its caption.</summary>
    internal event Action<int, string>? BoothSceneShown;

    internal bool BoothRunning => _booth != null;

    /// <summary>
    /// Throws when the presentation was stopped. Its token is cancelled a moment later, off the
    /// input pipeline (StopBooth); what a scene does after an await is checked against both.
    /// </summary>
    private void StillPresenting(CancellationToken ct)
    {
        if (ct.IsCancellationRequested || _booth == null || _released) throw new OperationCanceledException(ct);
    }

    internal bool LiveRunning => _live != null;

    internal int WatchedCount => _watchRows.Count;

    private async void BoothButton_Click(object sender, RoutedEventArgs e)
    {
        try { await StartBoothAsync(); }
        catch (Exception ex)
        {
            PluginLog.Error("The presentation failed", ex);
            SetStatus(L.T("The presentation stopped: {0}", ex.Message));
        }
    }

    /// <summary>Whether an input means a person takes over: a click, a key, the wheel, a touch, a pen. Moving the mouse does not.</summary>
    internal static bool TakesOver(RoutedEvent input) =>
        input == Mouse.MouseDownEvent || input == Mouse.PreviewMouseDownEvent || input == Mouse.MouseWheelEvent || input == Mouse.PreviewMouseWheelEvent
        || input == Keyboard.KeyDownEvent || input == Keyboard.PreviewKeyDownEvent
        || input == UIElement.TouchDownEvent || input == UIElement.PreviewTouchDownEvent
        || input == Stylus.StylusDownEvent || input == Stylus.PreviewStylusDownEvent;

    private void OnBoothInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input.RoutedEvent is not { } input || !TakesOver(input)) return;
        // The first touch only takes over: it would otherwise also press the framed button under it.
        e.Cancel();
        BoothTakenOver();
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
        // Not inside the input pipeline: what the stack registered on the token runs later.
        Dispatcher.BeginInvoke(() => { try { booth.Cancel(); } catch (AggregateException ex) { PluginLog.Error("Stopping the presentation", ex); } });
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
        if (_connections.Count > 0)
        {
            SetStatus(L.T("Disconnect first: the presentation connects to the practice plant only, and disconnects at the end of each round."));
            return;
        }
        if (BindingSet.Of(document).CountOutside(document.CAEXFile.InstanceHierarchy[BoothHierarchy]) > 0)
        {
            SetStatus(L.T("This document has bindings of its own: keeping values live, the presentation would write the plant's values into them. Open a new, empty document for it."));
            return;
        }
        var ask = AskBooth ?? (() => DialogKit.Confirm(Window.GetWindow(this), "", DialogKit.Exchange, L.T("Present the plugin?"),
            L.T("The plugin presents itself in a loop, for a booth: it starts the practice plant, connects, takes a station into an instance hierarchy of its own ('{0}'), keeps values live, watches one and shows the alarms; at the end of each round it removes that hierarchy and starts again. A click or a key anywhere in the editor stops it and hands the plugin over.", BoothHierarchy),
            L.T("Present")));
        if (!ask()) return;

        // A lesson or an exercise in the panel is set aside, and comes back afterwards.
        var (lesson, step, exercise) = (_lesson, _step, _exercise);
        _lesson = null;
        _exercise = null;
        _tourTimer?.Stop();

        var booth = _booth = new CancellationTokenSource();
        var scenes = BoothScenes(document);
        try
        {
            InputManager.Current.PreProcessInput += OnBoothInput;
            PluginLog.Info("Presentation started.");
            for (var round = 0; round < rounds && !booth.IsCancellationRequested; round++)
                for (var i = 0; i < scenes.Count && !booth.IsCancellationRequested; i++)
                {
                    // Another document open: what follows would act in it.
                    if (!ReferenceEquals(_document, document)) { StopBooth(); break; }
                    var scene = scenes[i];
                    ShowBoothScene(scene, i, scenes.Count);
                    BoothSceneShown?.Invoke(i, scene.Caption);
                    if (booth.IsCancellationRequested) break;
                    // The plugin's commands wait while a scene acts: a visitor's click lands on the presentation, not beside it.
                    SetBusy(true, null);
                    try { await scene.Act(booth.Token); }
                    catch (Exception) when (booth.IsCancellationRequested || !ReferenceEquals(_booth, booth)) { break; }
                    catch (Exception ex)
                    {
                        // A scene that fails is logged; the round goes on, the tidying up at its end puts things straight.
                        PluginLog.Error($"Presentation scene '{scene.Caption}' failed", ex);
                    }
                    finally { SetBusy(false, null); }
                    if (!ReferenceEquals(_booth, booth)) break;
                    // The plant could not start: there is nothing to present.
                    if (i == 0 && _plant == null) { StopBooth(); break; }
                    try { await Task.Delay(TimeSpan.FromSeconds(scene.Seconds * BoothPace), booth.Token); }
                    catch (OperationCanceledException) { break; }
                }
        }
        finally
        {
            if (ReferenceEquals(_booth, booth)) StopBooth();
            // A presentation started since owns the panel now.
            if (_booth == null)
            {
                (_lesson, _step, _exercise) = (lesson, step, exercise);
                if (_lesson != null) _tourTimer?.Start();
                if (TourPanel.Visibility == Visibility.Visible) ShowTour();
            }
        }
    }

    private List<BoothScene> BoothScenes(CAEXDocument document) =>
    [
        new(L.T("The practice plant: the MPS 500 learning factory of the Helmut Schmidt University, served by the plugin as an OPC UA server, with values that move."),
            "PracticePlantButton", "ServerTab", async _ => { if (_plant == null) await StartPracticePlantAsync(pkiRoot: PracticePlantPki); }, 6),
        new(L.T("Connect: the plugin reads the plant's address space, every station, every drive and sensor."),
            "AddressTree", "ServerTab", async ct =>
            {
                if (_plant is not { } plant || _boothClient != null) return;
                var client = await UaClient.ConnectAsync(ClientPkiRoot == null
                    ? new UaConnectOptions { EndpointUrl = plant.EndpointUrl, UseSecurity = false }
                    : new UaConnectOptions { EndpointUrl = plant.EndpointUrl, UseSecurity = false, PkiRoot = ClientPkiRoot }, ct);
                // Taken over, or the plugin closed, while connecting: the connection goes again.
                try { StillPresenting(ct); }
                catch (OperationCanceledException) { await client.DisposeAsync(); throw; }
                _boothClient = client;
                await AttachClientAsync(client, plant.EndpointUrl);
            }, 6),
        new(L.T("Take into document: the station ST30 becomes AutomationML elements, each with the NodeId of its variable (OPC 10000-83, Annex A)."),
            "MirrorButton", "ServerTab", async ct =>
            {
                if (_boothClient is not { } client) return;
                var station = (await client.BrowseAsync(await client.ResolveAsync("/MPS500", ct), ct)).FirstOrDefault(n => n.BrowseName == "ST30_Processing");
                StillPresenting(ct);
                if (station == null) return;
                OpcUaAml.Import.EditorServices.Quietly(document, () =>
                    _boothHierarchy = document.CAEXFile.InstanceHierarchy[BoothHierarchy] ?? document.CAEXFile.InstanceHierarchy.Append(BoothHierarchy));
                var result = await AddressSpaceMirror.MirrorSelectionAsync(client,
                    new MirrorSelection { Items = { new MirrorItem(station.Address, MirrorScope.Subtree) } }, _boothHierarchy!, new MirrorOptions(), ct);
                RefreshInDocument();
                StillPresenting(ct);
                Selected?.Invoke(this, new SelectionEventArgs(result.Server));
            }, 8),
        new(L.T("Live: the document holds the plant's values now, and they change as the plant runs."),
            "LiveButton", "ServerTab", async ct =>
            {
                if (_live != null || _boothClient == null) return;
                await StartLiveAsync(quiet: true);
                _boothLive = _live != null;
                StillPresenting(ct);
            }, 8),
        new(L.T("Watch a value: the speed of the drill spindle, as the plant reports it."),
            "WatchTab", "ServerTab", async ct =>
            {
                if (_boothClient is not { } client || _boothWatch != null) return;
                var speed = await client.ResolveAsync("/MPS500/ST30_Processing/MD_Drilling_unit/DV_Drill_spindle/Speed", ct);
                StillPresenting(ct);
                _boothWatch = new WatchRow { Address = speed, Node = "Speed", Client = client, Server = NameOfServer(client) };
                _watchRows.Add(_boothWatch);
                LiveTabs.SelectedItem = WatchTab;
                await RestartWatchAsync();
                UpdateServerState();
            }, 8),
        new(L.T("Alarms: the plant reports its faults as OPC UA alarms (Part 9); the list shows them, and you can acknowledge them."),
            "EventsTab", "ServerTab", _ => { if (EventsTab.Visibility == Visibility.Visible) LiveTabs.SelectedItem = EventsTab; return Task.CompletedTask; }, 8),
        new(L.T("And again from the start: the presentation tidies up and begins anew. Click anywhere to take over."),
            null, "ServerTab", async _ => await TidyBoothAsync(document), 4),
    ];

    /// <summary>What this presentation made goes: its live values, its watched value, its connection, its hierarchy. The practice plant runs on.</summary>
    private async Task TidyBoothAsync(CAEXDocument document)
    {
        // The plugin's own commands tidy up, and they wait while it is busy: the scene's hold is lifted.
        SetBusy(false, null);
        if (_boothLive && _live != null) await StopLiveAsync();
        _boothLive = false;
        if (_boothWatch is { } row)
        {
            _watchRows.Remove(row);
            _boothWatch = null;
            await RestartWatchAsync();
        }
        if (_boothClient is { } client)
        {
            _boothClient = null;
            await DisconnectAsync(client);
        }
        if (_boothHierarchy is { } ih)
        {
            _boothHierarchy = null;
            if (ReferenceEquals(ih.CAEXDocument, document) && ih.Node.Parent != null)
            {
                OpcUaAml.Import.EditorServices.Quietly(document, () => ih.Remove());
                RefreshInDocument();
            }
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
