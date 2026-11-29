// The tutorial: short lessons on the real plugin, in a panel at its right
// edge. Each step says what to do and frames the control it is about; it is
// done when the plugin's state shows it (a namespace imported, a server
// served), not when the user clicks Next. Steps that need a file or a place
// offer a button that takes the user there. The lessons work in the open
// document, which should be a new, empty one; the first step says so and can
// save one to open.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Guide;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using Microsoft.Win32;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;
using OpcUaAml.Server;
using OpcUaAml.Types;

namespace Aml.Editor.Plugin.OpcUa
{
    /// <summary>A step: what to do, the control it is about (x:Name) and its tab, when it is done, and an optional helping hand.</summary>
    internal sealed record TourStep(string Text, string? Target, string? Tab, Func<bool>? Done, string? ActionLabel = null, Action? Action = null);

    internal sealed record TourLesson(string Id, string Title, string Summary, IReadOnlyList<TourStep> Steps);

    public partial class OpcUaPlugin
    {
        private const string DiUri = "http://opcfoundation.org/UA/DI/";

        private TourLesson? _lesson;
        private int _step;
        private DispatcherTimer? _tourTimer;
        private (UIElement Element, HighlightAdorner Adorner)? _highlight;

        // What the lessons watch that the plugin does not keep otherwise.
        private int _checkRuns;
        private readonly HashSet<string> _helpSeen = new(StringComparer.Ordinal);
        private string? _modelerNewUri;

        /// <summary>The lessons, built on demand: their steps look at the plugin's current state.</summary>
        internal IReadOnlyList<TourLesson> TourLessons() => new[]
        {
            new TourLesson("models", Lessons.Titles["models"],
                L.T("Import a companion specification, see what it brings, draw one of its types."),
                new[]
                {
                    new TourStep(L.T("The lessons change the open document. Open a new, empty CAEX 3.0 document in the editor first (File, New, then save it), or save a practice document here and open it."),
                        null, "NamespacesTab", () => IsUsable(_document), L.T("Save a practice document…"), SavePracticeDocument),
                    new TourStep(L.T("Import the Device Integration model (DI), which many companion specifications build on. Click Import NodeSet… and choose Opc.Ua.Di.NodeSet2.xml; the button below opens the dialog in the folder that holds it. The first conversion takes a little while."),
                        "ImportButton", "NamespacesTab", () => HasNamespace(DiUri), L.T("Open the dialog in that folder"),
                        () => _ = ImportFromFolderAsync(NodeSetCatalog.BundledFolder)),
                    new TourStep(L.T("Select the DI namespace in the list. On the right you see what it brings (ObjectTypes, VariableTypes, DataTypes, ReferenceTypes), what it builds on and which elements use its types."),
                        "NamespaceList", "NamespacesTab", () => (NamespaceList.SelectedItem as NamespaceRow)?.NamespaceUri == DiUri),
                    new TourStep(L.T("Draw a type: in the list of types on the right, double click DeviceType. The Diagram tab opens with it."),
                        "NamespaceDetailsPanel", "NamespacesTab", () => _diagram != null),
                    new TourStep(L.T("Click the ? in the Diagram tab: it explains the shapes, lines and letters of the picture."),
                        "DiagramHelp", "DiagramTab", () => _helpSeen.Contains("diagram")),
                }),
            new TourLesson("instances", Lessons.Titles["instances"],
                L.T("Create an instance of a UA type and check it against the type."),
                new[]
                {
                    new TourStep(L.T("Click New instance…, search for SoftwareType (from DI), give the instance a name and create it. Every Mandatory child is created; Optional ones only if you tick them."),
                        "InstanceButton", "NamespacesTab", HasUaInstance),
                    new TourStep(L.T("Look at the new instance in the editor's tree (it is selected there): its children, each with the attributes of its declaration, linked to their parent the way the type says. Click Next when done."),
                        null, "NamespacesTab", null),
                    new TourStep(L.T("Click Check. It compares every instance with its type: Mandatory children, placeholders, abstract types, reference links."),
                        "CheckButton", "NamespacesTab", () => _checkRuns > 0),
                    new TourStep(L.T("Try what Check finds: delete one of the Mandatory children of your instance in the editor's tree and click Check again. Add missing Mandatory children then puts it back. Click Next when done."),
                        "UpgradeButton", "CheckTab", null),
                }),
            new TourLesson("plant", Lessons.Titles["plant"],
                L.T("Start the plant the plugin brings, connect to it, take its stations into the document and follow their values live."),
                new[]
                {
                    new TourStep(L.T("The lessons change the open document. Open a new, empty CAEX 3.0 document in the editor first (File, New, then save it), or save a practice document here and open it."),
                        null, "ServerTab", () => IsUsable(_document), L.T("Save a practice document…"), SavePracticeDocument),
                    new TourStep(L.T("Click Practice plant. The MPS 500 learning factory starts as an OPC UA server on this computer, with simulated values, and its address goes into the endpoint box."),
                        "PracticePlantButton", "ServerTab", () => _plant != null),
                    new TourStep(L.T("Click Connect. With Secure ticked the plugin shows the plant's certificate first; trust it, the plant runs on this computer."),
                        "ConnectButton", "ServerTab", ConnectedToPlant),
                    new TourStep(L.T("Bring the plant's types into the document: click Types of the server…, choose http://hsu-hh.de/UA/MPS500/ and click Import types. They become AML libraries, with the DI model they build on."),
                        "ServerTypesButton", "ServerTab", () => HasNamespace(Mps500Uri)),
                    new TourStep(L.T("In the address space, tick MPS500. A tick takes the node with everything below it, as deep as 'depth' says; right click it for less."),
                        "AddressTree", "ServerTab", () => _items.Count > 0),
                    new TourStep(L.T("Click Take into document. The plant's stations become elements in the hierarchy named in the box 'nodes into', each with the NodeId of its node, its UA type and its current value."),
                        "MirrorButton", "ServerTab", () => TakenIndex().Count > 0),
                    new TourStep(L.T("Click Keep document values live. In the editor's tree, select a value that moves, such as the CycleTime in a station's ParameterSet, then click its attribute Value: the attribute details follow the plant."),
                        "LiveButton", "ServerTab", () => _live != null),
                    new TourStep(L.T("To look without writing into the document: select a variable in the address space and click Watch (view only). Its value appears in the list below the tree, with its status and when it arrived."),
                        "WatchButton", "ServerTab", () => _watchRows.Count > 0),
                    new TourStep(L.T("That is the plant: connect, take, follow. The document keeps what you took and the last values; Ctrl+S saves them. Click Stop practice plant to end the lesson."),
                        "PracticePlantButton", "ServerTab", () => _plant == null),
                }),
            new TourLesson("bind", Lessons.Titles["bind"],
                L.T("Bind an element of your own plant model to a variable of the practice plant and read its value."),
                new[]
                {
                    new TourStep(L.T("The lessons change the open document. Open a new, empty CAEX 3.0 document in the editor first (File, New, then save it), or save a practice document here and open it."),
                        null, "ServerTab", () => IsUsable(_document), L.T("Save a practice document…"), SavePracticeDocument),
                    new TourStep(L.T("Click Practice plant. The MPS 500 learning factory starts as an OPC UA server on this computer, with simulated values, and its address goes into the endpoint box."),
                        "PracticePlantButton", "ServerTab", () => _plant != null),
                    new TourStep(L.T("Click Connect. With Secure ticked the plugin shows the plant's certificate first; trust it, the plant runs on this computer."),
                        "ConnectButton", "ServerTab", ConnectedToPlant),
                    new TourStep(L.T("Model a value the way the plugin reads it: in the editor's tree, add an InternalElement to an instance hierarchy and name it PartsProduced. A value of a server belongs to an element of its own, not to an attribute; binding gives the element its NodeId and Value attributes."),
                        null, "ServerTab", () => OwnElements().Any(e => e.Attribute["NodeId"] == null)),
                    new TourStep(L.T("In the address space, expand MPS500, then ST30_Processing and its ParameterSet, and select the variable PartsProduced."),
                        "AddressTree", "ServerTab", () => SelectedNode?.NodeClass == "Variable"),
                    new TourStep(L.T("Click Bind to element… and choose your element PartsProduced. It gets the node's address as its NodeId attribute (Annex A) and a Value attribute; nothing else in the document changes."),
                        "BindButton", "ServerTab", () => OwnElements().Any(e => e.Attribute["NodeId"] != null)),
                    new TourStep(L.T("Click More ▾, then Read values into document. The value of every bound element is read once; select PartsProduced in the editor's tree and look at its Value. Keep document values live would follow every change."),
                        "SnapshotButton", "ServerTab", () => OwnElements().Any(e => e.Attribute["NodeId"] != null && !string.IsNullOrEmpty(e.Attribute["Value"]?.Value))),
                    new TourStep(L.T("That is how a model of your own meets a running plant: bind each element once, then read or follow its values. Ctrl+S keeps the bindings. Click Stop practice plant to end the lesson."),
                        "PracticePlantButton", "ServerTab", () => _plant == null),
                }),
            new TourLesson("server", Lessons.Titles["server"],
                L.T("Serve this document as an OPC UA server, connect to it, take a part of it back, keep its values live."),
                new[]
                {
                    new TourStep(L.T("Give your instance a value to watch: select one of its variables in the editor's tree, Manufacturer for example, and enter a Value in its attributes. Only elements with a value are kept live later. No instance yet? Lesson 2 makes one."),
                        null, "ServerTab", HasValuedUaChild),
                    new TourStep(L.T("Serve this document: its instance hierarchies become an OPC UA server that only this computer reaches. It stands in for a real plant here."),
                        "ServeButton", "ServerTab", () => _host != null),
                    new TourStep(L.T("Connect to it: the endpoint is filled in. Keep Secure ticked and click Connect. The plugin shows the server's certificate before it trusts it; trust it, it is your own document server."),
                        "ConnectButton", "ServerTab", () => _client != null),
                    new TourStep(L.T("Expand the address space down to your instance and tick its box. Right click it to choose how much below it to take."),
                        "AddressTree", "ServerTab", () => _items.Count > 0),
                    new TourStep(L.T("Click Take into document. The checked part becomes elements in the hierarchy named under 'nodes into', each with the NodeId of its node."),
                        "MirrorButton", "ServerTab", () => TakenIndex().Count > 0),
                    new TourStep(L.T("Click Keep document values live: every change the server reports is written into the elements taken. Change the value you gave in the editor, and the copy under 'nodes into' follows within a second."),
                        "LiveButton", "ServerTab", () => _live != null),
                    new TourStep(L.T("That is the round: model, serve, connect, take, follow. Click Stop serving to end the lesson."),
                        "ServeButton", "ServerTab", () => _host == null),
                }),
            new TourLesson("modeler", Lessons.Titles["modeler"],
                L.T("Model a small information model of your own and apply it to the document."),
                new[]
                {
                    new TourStep(L.T("Open the Modeler tab. It edits NodeSets; the document gets the result through an import."),
                        null, "ModelerTab", () => Tabs.SelectedItem == ModelerTab),
                    new TourStep(L.T("Enter a namespace URI of your own, such as http://example.org/MyPlant/, and click New model."),
                        "ModelerNewButton", "ModelerTab", () => _modelerNewUri != null),
                    new TourStep(L.T("In the modeler, click + next to ObjectTypes and name a type. Select it: small icons appear beside the shape; click Add a variable."),
                        "ModelerView", "ModelerTab", () => _modeler?.IsDirty == true),
                    new TourStep(L.T("Click Apply to document in the modeler's toolbar. The model is imported like any NodeSet and appears among the namespaces."),
                        "ModelerView", "ModelerTab", () => _modelerNewUri != null && HasNamespace(_modelerNewUri)),
                }),
        };

        private static bool IsUsable(CAEXDocument? doc) => StillLoaded(doc)?.CAEXFile.SchemaVersion == LibraryMerger.RequiredSchemaVersion;

        private const string Mps500Uri = "http://hsu-hh.de/UA/MPS500/";

        /// <summary>Connected to the practice plant, not to some other server the user had open.</summary>
        private bool ConnectedToPlant() =>
            _plant != null
            && _connections.Any(c => string.Equals(c.Client.EndpointUrl.TrimEnd('/'), _plant.EndpointUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

        private bool HasNamespace(string uri) =>
            (NamespaceList.ItemsSource as IEnumerable<NamespaceRow>)?.Any(r => string.Equals(r.NamespaceUri, uri, StringComparison.Ordinal)) == true;

        private bool HasUaInstance() =>
            _document?.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>())
                .Any(ie => UaTypes.IsUaLibraryPath(ie.RefBaseSystemUnitPath)) == true;

        /// <summary>
        /// The elements of the user's own model: neither part of an instance of a
        /// UA type nor below a server element that Take into document made.
        /// </summary>
        private IEnumerable<InternalElementType> OwnElements()
        {
            static bool Own(InternalElementType element)
            {
                for (var e = element; e != null; e = e.CAEXParent as InternalElementType)
                    if (UaTypes.IsUaLibraryPath(e.RefBaseSystemUnitPath) || e.Attribute[AddressSpaceMirror.EndpointAttribute] != null) return false;
                return true;
            }
            return _document?.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()).Where(Own)
                   ?? Enumerable.Empty<InternalElementType>();
        }

        /// <summary>A variable of a UA instance with a value, which the document server can serve and live values follow.</summary>
        private bool HasValuedUaChild() =>
            _document?.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>())
                .Where(ie => UaTypes.IsUaLibraryPath(ie.RefBaseSystemUnitPath))
                .SelectMany(ie => ie.Descendants<InternalElementType>())
                .Any(c => !string.IsNullOrEmpty(c.Attribute["Value"]?.Value)) == true;

        private void InitTutorial()
        {
            HelpButton.Opened += OnHelpOpened;
            HelpButton.LessonRequested += OnLessonRequested;
            ShowTour();
        }

        private void OnHelpOpened(HelpButton button, string topic)
        {
            if (IsAncestorOf(button)) _helpSeen.Add(topic);
        }

        private void OnLessonRequested(HelpButton button, string lesson)
        {
            if (IsAncestorOf(button)) StartLesson(lesson);
        }

        private void TutorialButton_Click(object sender, RoutedEventArgs e)
        {
            if (TourPanel.Visibility == Visibility.Visible && _lesson == null) CloseTour();
            else { _lesson = null; _exercise = null; TourPanel.Visibility = Visibility.Visible; ShowTour(); }
        }

        /// <summary>Asks whether to show the features a lesson needs; tests answer without a window.</summary>
        internal Func<string, bool>? AskShowFeatures { get; set; }

        /// <summary>The lesson running, for tests.</summary>
        internal string? LessonId => _lesson?.Id;

        /// <summary>The hidden features whose controls the lesson's steps point at, or that hold them.</summary>
        private List<PluginFeature> HiddenFor(TourLesson lesson)
        {
            var needed = new HashSet<PluginFeature>();
            foreach (var step in lesson.Steps)
                foreach (var name in new[] { step.Target, step.Tab })
                    for (var o = name != null ? FindName(name) as DependencyObject : null; o != null; o = LogicalTreeHelper.GetParent(o))
                        // The Check tab shows for the Descriptor too.
                        if (o is FrameworkElement { Name.Length: > 0 } e && PluginFeatures.Of(e.Name) is { } f && !(e == CheckTab && CheckTab.Visibility == Visibility.Visible))
                            needed.Add(f);
            return needed.Where(f => !Shown(f)).Order().ToList();
        }

        internal void StartLesson(string id)
        {
            var lesson = TourLessons().FirstOrDefault(l => l.Id == id);
            if (lesson != null && HiddenFor(lesson) is { Count: > 0 } hidden)
            {
                var names = string.Join(", ", hidden.Select(FeatureTexts.Name));
                var text = L.T("This lesson needs {0}. Turn them on?", names);
                var ask = AskShowFeatures ?? (t => DialogKit.Confirm(Window.GetWindow(this), "", DialogKit.Plain,
                    L.T("Turn on what the lesson needs?"), t, L.T("Turn on")));
                if (!ask(text))
                {
                    SetStatus(L.T("The lesson needs {0}; it did not start.", names));
                    return;
                }
                SetFeatures(_shown.Concat(hidden).ToHashSet());
            }
            _lesson = lesson;
            _exercise = null;
            _step = 0;
            TourPanel.Visibility = Visibility.Visible;
            // Normal, not Background: after Take into document the editor keeps the dispatcher busy
            // for half a minute and more, and a Background check ticked the step off that much later.
            _tourTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, (_, __) => CheckStep(), Dispatcher);
            _tourTimer.Start();
            ShowTour();
        }

        private void TourClose_Click(object sender, RoutedEventArgs e) => CloseTour();

        private void ManualLink_Click(object sender, RoutedEventArgs e) => Manual.Open(Manual.Start(L.German));

        private void CloseTour()
        {
            // Closing the panel ends a presentation too: it would go on unseen.
            StopBooth();
            _lesson = null;
            _tourTimer?.Stop();
            ClearHighlight();
            TourPanel.Visibility = Visibility.Collapsed;
        }

        /// <summary>Moves on when the current step's state is reached; lessons are rebuilt so their checks see the present.</summary>
        private void CheckStep()
        {
            if (_lesson == null) { _tourTimer?.Stop(); return; }
            var step = _lesson.Steps[_step];
            bool done;
            try { done = step.Done?.Invoke() == true; }
            catch (Exception ex) { PluginLog.Debug($"Tutorial check: {ex.Message}"); done = false; }
            if (done) Advance();
        }

        private void Advance()
        {
            if (_lesson == null) return;
            if (_step + 1 < _lesson.Steps.Count)
            {
                _step++;
                ShowTour();
                return;
            }
            if (!_settings.CompletedLessons.Contains(_lesson.Id))
            {
                _settings.CompletedLessons.Add(_lesson.Id);
                _settings.Save();
            }
            PluginLog.Info($"Tutorial: lesson '{_lesson.Title}' done.");
            SetStatus(L.T("Lesson done: {0}.", _lesson.Title));
            _lesson = null;
            _tourTimer?.Stop();
            ShowTour();
        }

        private void ShowTour()
        {
            var palette = ThemePalette.Current(this);
            var body = TourBody;
            body.Children.Clear();
            ClearHighlight();
            if (_lesson == null && _exercise != null)
            {
                ShowExercise(body, palette);
                return;
            }
            if (_lesson == null)
            {
                TourTitle.Text = L.T("Tutorial");
                body.Children.Add(Paragraph(L.T("Short lessons on the plugin, each a few minutes, in the open document. Steps tick themselves off when done; the control a step is about is framed in orange."), palette.Muted));
                foreach (var lesson in TourLessons())
                {
                    var done = _settings.CompletedLessons.Contains(lesson.Id);
                    var card = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
                    card.Children.Add(new TextBlock
                    {
                        Text = (done ? "✓ " : "") + lesson.Title, FontWeight = FontWeights.SemiBold,
                        Foreground = done ? palette.Create : palette.Foreground,
                    });
                    card.Children.Add(Paragraph(lesson.Summary, palette.Muted));
                    var start = DialogKit.Action(done ? L.T("Again") : L.T("Start"), primary: false);
                    start.HorizontalAlignment = HorizontalAlignment.Left;
                    start.Margin = new Thickness(0, 4, 0, 0);
                    var id = lesson.Id;
                    start.Click += (_, __) => StartLesson(id);
                    card.Children.Add(start);
                    body.Children.Add(card);
                }
                AddExerciseList(body, palette);
                return;
            }

            var step = _lesson.Steps[_step];
            TourTitle.Text = _lesson.Title;
            body.Children.Add(new TextBlock { Text = L.T("Step {0} of {1}", _step + 1, _lesson.Steps.Count), Foreground = palette.Muted, Margin = new Thickness(0, 0, 0, 6) });
            var progress = new ProgressBar { Height = 4, Maximum = _lesson.Steps.Count, Value = _step, Margin = new Thickness(0, 0, 0, 10) };
            body.Children.Add(progress);
            body.Children.Add(Paragraph(step.Text, palette.Foreground));
            if (step.Action != null)
            {
                var act = DialogKit.Action(step.ActionLabel ?? L.T("Do it"), primary: true);
                act.HorizontalAlignment = HorizontalAlignment.Left;
                act.Margin = new Thickness(0, 10, 0, 0);
                act.Click += (_, __) => step.Action();
                body.Children.Add(act);
            }
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            if (step.Target != null)
            {
                var show = DialogKit.Action(L.T("Show me"));
                show.Click += (_, __) => Highlight(step, openMenu: true);
                row.Children.Add(show);
            }
            var next = DialogKit.Action(step.Done == null ? L.T("Next") : L.T("Skip step"));
            next.Margin = new Thickness(6, 0, 0, 0);
            next.Click += (_, __) => Advance();
            row.Children.Add(next);
            body.Children.Add(row);
            var back = new Hyperlink(new Run(L.T("All lessons"))) { Foreground = palette.Exchange };
            back.Click += (_, __) => { _lesson = null; _tourTimer?.Stop(); ShowTour(); };
            body.Children.Add(new TextBlock(back) { Margin = new Thickness(0, 16, 0, 0) });
            Highlight(step);
        }

        private static TextBlock Paragraph(string text, Brush brush) =>
            new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = brush, Margin = new Thickness(0, 2, 0, 0) };

        /// <summary>Opens the step's tab and frames its control, once the tab has laid it out; a menu opens only when the user asks.</summary>
        private void Highlight(TourStep step, bool openMenu = false) => ShowMe(step.Target, step.Tab, openMenu);

        /// <summary>The control Show me frames now.</summary>
        internal FrameworkElement? Highlighted => _highlight?.Element as FrameworkElement;

        /// <summary>
        /// Opens <paramref name="tabName"/> and frames the control named <paramref name="targetName"/>.
        /// A command in a menu (More ▾) is framed by its menu button; with
        /// <paramref name="openMenu"/> the menu opens too, the command in focus.
        /// </summary>
        internal void ShowMe(string? targetName, string? tabName, bool openMenu = false)
        {
            ClearHighlight();
            if (tabName != null && FindName(tabName) is TabItem tab) Tabs.SelectedItem = tab;
            if (targetName == null || FindName(targetName) is not FrameworkElement target) return;
            if (target is MenuItem item && MenuButtonOf(item) is { } button)
            {
                target = button;
                if (openMenu)
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!button.IsVisible || button.ContextMenu is not { } menu) return;
                        OpenMenu(menu, button);
                        item.Focus();
                    }, DispatcherPriority.Loaded);
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (!target.IsVisible || System.Windows.Documents.AdornerLayer.GetAdornerLayer(target) is not { } layer) return;
                target.BringIntoView();
                var adorner = new HighlightAdorner(target);
                layer.Add(adorner);
                _highlight = (target, adorner);
            }, DispatcherPriority.Loaded);
        }

        private void ClearHighlight()
        {
            if (_highlight is { } h && System.Windows.Documents.AdornerLayer.GetAdornerLayer(h.Element) is { } layer) layer.Remove(h.Adorner);
            _highlight = null;
        }

        /// <summary>An empty CAEX 3.0 document to open in the editor for the lessons.</summary>
        private void SavePracticeDocument()
        {
            var dialog = new SaveFileDialog { Title = L.T("Save a practice document"), Filter = "AutomationML (*.aml)|*.aml", FileName = "OpcUaTutorial.aml" };
            if (dialog.ShowDialog() != true) return;
            Guard(L.T("Saving the practice document"), () =>
            {
                var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                doc.CAEXFile.InstanceHierarchy.Append("Plant");
                doc.SaveToFile(dialog.FileName, true);
                SetStatus(L.T("Saved {0}. Open it in the editor (File, Open); the lesson goes on by itself.", Path.GetFileName(dialog.FileName)));
            });
        }
    }
}

namespace Aml.Editor.Plugin.OpcUa.Guide
{
    internal static class Lessons
    {
        public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>
        {
            ["models"] = L.T("1  Models into the document"),
            ["instances"] = L.T("2  Instances and checks"),
            ["plant"] = L.T("3  The practice plant"),
            ["bind"] = L.T("4  Binding your own elements"),
            ["server"] = L.T("5  Your document as a server"),
            ["modeler"] = L.T("6  A model of your own"),
        };
    }
}
