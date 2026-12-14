// The namespaces of the document in detail: what a namespace brings (its
// types by kind), what it builds on and what builds on it, how many elements
// use its types, its types to draw, and removing it when nothing needs it.
// Also NodeSet files dropped on the plugin, and the dialog for models an
// import cannot find.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Aml.Editor.Plugin.OpcUa.Bridge;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using OpcUaAml.Export;
using OpcUaAml.Import;
using OpcUaAml.ModelDesign;
using OpcUaAml.NodeSets;
using OpcUaAml.Types;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    // ── namespace details ───────────────────────────────────────────────────

    private void NamespaceList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowNamespaceDetails();

    /// <summary>"DI" for http://opcfoundation.org/UA/DI/, "Robotics" for …/Robotics/, the last part of a URN.</summary>
    private static string ShortName(string uri)
    {
        var parts = uri.Split(new[] { '/', ':' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? uri : parts[^1];
    }

    private void ShowNamespaceDetails()
    {
        var panel = NamespaceDetailsPanel;
        panel.Children.Clear();
        var document = _document;
        if (document == null || NamespaceList.SelectedItem is not NamespaceRow row)
        {
            NamespaceDetailsBorder.Visibility = Visibility.Collapsed;
            return;
        }
        NamespaceDetails details;
        try { details = NamespaceInspector.Of(document, row.NamespaceUri); }
        catch (Exception ex)
        {
            PluginLog.Error($"Reading {row.NamespaceUri} failed", ex);
            NamespaceDetailsBorder.Visibility = Visibility.Collapsed;
            return;
        }
        NamespaceDetailsBorder.Visibility = Visibility.Visible;
        var palette = ThemePalette.Current(this);

        // Title, URI, version
        panel.Children.Add(new TextBlock { Text = ShortName(details.NamespaceUri), FontSize = 18, FontWeight = FontWeights.SemiBold });
        var uriRow = new DockPanel { Margin = new Thickness(0, 2, 0, 8) };
        var copy = IconButton("", L.T("Copy the namespace URI"), () => CopyText(details.NamespaceUri));
        DockPanel.SetDock(copy, Dock.Right);
        uriRow.Children.Add(copy);
        uriRow.Children.Add(new TextBlock { Text = details.NamespaceUri, Foreground = palette.Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(uriRow);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (row.ModelVersion.Length > 0) chips.Children.Add(Chip(L.T("Version {0}", row.ModelVersion), palette));
        if (row.Published.Length > 0) chips.Children.Add(Chip(L.T("published {0}", row.Published), palette));
        chips.Children.Add(Chip(L.T("{0} libraries", details.Libraries.Count), palette));
        panel.Children.Add(chips);

        // What it brings
        var tiles = new UniformGrid2(2);
        tiles.Add(Tile(details.ObjectTypes, L.T("ObjectTypes"), ClassShape("Object"), palette));
        tiles.Add(Tile(details.VariableTypes, L.T("VariableTypes"), ClassShape("Variable"), palette));
        tiles.Add(Tile(details.DataTypes, L.T("DataTypes"), Glyph("", DialogKit.Verify), palette));
        tiles.Add(Tile(details.ReferenceTypes, L.T("ReferenceTypes"), Glyph("", DialogKit.Relate), palette));
        panel.Children.Add(tiles.Panel);

        // Dependencies and use
        panel.Children.Add(Section(L.T("Builds on")));
        panel.Children.Add(details.BuildsOn.Count == 0 ? Note(L.T("No other namespace."), palette) : Links(details.BuildsOn));
        panel.Children.Add(Section(L.T("Used by")));
        panel.Children.Add(details.UsedBy.Count == 0 ? Note(L.T("No other namespace of the document builds on it."), palette) : Links(details.UsedBy));
        panel.Children.Add(Section(L.T("In this document")));
        panel.Children.Add(Note(details.Instances == 0 ? L.T("No element of the instance hierarchies uses its types.")
            : L.T("{0} element(s) of the instance hierarchies use its types.", details.Instances), palette));

        // Its types, to draw
        var types = UaTypes.AllTypes(document)
            .Where(t => details.Libraries.Any(l => t.Path.StartsWith($"[{l}]", StringComparison.Ordinal)))
            .OrderBy(t => t.Type.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (types.Count > 0)
        {
            panel.Children.Add(Section(L.T("Types ({0})", types.Count)));
            var search = new TextBox();
            var list = new ListBox { Height = 170 };
            void Fill() => list.ItemsSource = types
                .Where(t => search.Text.Length == 0 || t.Type.Name.Contains(search.Text, StringComparison.OrdinalIgnoreCase))
                .Select(t => DialogKit.Entry(t.Type.Name, UaTypes.IsAbstract(t.Type) ? L.T("abstract") : "", t.Type)).ToList();
            search.TextChanged += (_, __) => Fill();
            void Draw()
            {
                if (DialogKit.Selected<SystemUnitFamilyType>(list) is not { } type) return;
                if (!GoTo(DiagramTab, PluginFeature.Diagram)) return;
                DrawDiagramOf(type);
            }
            list.MouseDoubleClick += (_, __) => Draw();
            list.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Draw(); } };
            Fill();
            var box = DialogKit.WithPlaceholder(search, L.T("Search; double click or Enter draws a type"));
            ((FrameworkElement)box).Margin = new Thickness(0, 0, 0, 4);
            panel.Children.Add(box);
            panel.Children.Add(list);
        }

        // Actions
        var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        var edit = DialogKit.Action(L.T("Edit in the modeler"));
        edit.Click += (s, e) => NamespaceEdit_Click(s, e);
        actions.Children.Add(edit);
        var doc = DialogKit.Action(L.T("Documentation…"));
        doc.Margin = new Thickness(6, 0, 0, 0);
        doc.ToolTip = L.T("One HTML page of the model: its types with their declarations and diagrams, its DataTypes and ReferenceTypes.");
        doc.Click += (_, __) => DocumentNamespace(details.NamespaceUri);
        actions.Children.Add(doc);
        var design = DialogKit.Action(L.T("ModelDesign…"));
        design.Margin = new Thickness(6, 0, 0, 0);
        design.ToolTip = L.T("Write the model as a ModelDesign file with its identifier file, the form the OPC Foundation's ModelCompiler reads.");
        design.Click += (_, __) => WriteModelDesign(details.NamespaceUri);
        actions.Children.Add(design);
        var publish = DialogKit.Action(L.T("Publish…"));
        publish.Margin = new Thickness(6, 0, 0, 0);
        publish.ToolTip = L.T("Publish the model's NodeSet to the UA Cloud Library, for others to find and download.");
        publish.Click += async (_, __) => await PublishNamespaceAsync(details.NamespaceUri);
        actions.Children.Add(publish);
        var blockers = NamespaceInspector.RemovalBlockers(document, details.NamespaceUri);
        var remove = DialogKit.Action(L.T("Remove…"));
        remove.Margin = new Thickness(6, 0, 0, 0);
        remove.IsEnabled = blockers.Count == 0 && !_busy;
        remove.ToolTip = blockers.Count == 0 ? L.T("Remove the namespace's libraries from the document.") : L.T("Still needed: {0}", string.Join(" ", blockers));
        ToolTipService.SetShowOnDisabled(remove, true);
        remove.Click += (_, __) => RemoveNamespace(details.NamespaceUri);
        actions.Children.Add(remove);
        panel.Children.Add(actions);
    }

    private static readonly System.Net.Http.HttpClient CloudUploadHttp = CloudLibraryClient.CreateHttp();

    /// <summary>Publishes the NodeSet a namespace came from to the UA Cloud Library, after asking what the library needs.</summary>
    private async Task PublishNamespaceAsync(string uri)
    {
        if (_busy) return;
        var info = ModelerCatalog().Find(uri);
        if (info == null)
        {
            SetStatus(L.T("No NodeSet file of {0} in the modeler's models or the NodeSet folders; publishing sends that file.", uri));
            return;
        }
        var model = info.Models.FirstOrDefault(m => m.Model.ModelUri == uri)?.Model;
        var window = new CloudUploadWindow(uri, model?.Version, _settings.CloudLibraryUser) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true || window.Metadata is not { } metadata) return;
        _settings.CloudLibraryUser = window.UserName;
        _settings.Save();
        SetBusy(true, L.T("Publishing {0} to the UA Cloud Library …", uri));
        var token = BeginCancellable();
        try
        {
            var answer = await window.CreateClient(CloudUploadHttp).UploadAsync(await File.ReadAllTextAsync(info.FilePath, token), metadata, window.Overwrite, token);
            PluginLog.Info($"Published {uri} ({info.FilePath}) to the UA Cloud Library: {answer}");
            SetStatus(L.T("Published {0}; the OPC Foundation reviews it before it is listed.", uri));
        }
        // An upload under way may have arrived; the library says so on the next try (Overwrite).
        catch (Exception) when (token.IsCancellationRequested)
        {
            PluginLog.Info($"Publishing {uri} cancelled.");
            SetStatus(L.T("Publishing {0} cancelled; the UA Cloud Library may have received it.", uri));
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Publishing {uri} failed", ex);
            SetStatus(L.T("Publishing {0} failed: {1}", uri, Why(ex)));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    /// <summary>Writes the model's documentation as HTML and opens it.</summary>
    private void DocumentNamespace(string uri)
    {
        if (_document is not { } document) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = L.T("Documentation of {0}", uri), Filter = L.T("HTML (*.html)|*.html"), FileName = ShortName(uri) + ".html",
        };
        if (dialog.ShowDialog() != true) return;
        Guard(L.T("Writing the documentation"), () =>
        {
            File.WriteAllText(dialog.FileName, OpcUaAml.Documentation.ModelDocumentation.Html(document, uri));
            PluginLog.Info($"Documentation of {uri} written to {dialog.FileName}.");
            SetStatus(L.T("Documentation written to {0}.", Path.GetFileName(dialog.FileName)));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        });
    }

    /// <summary>
    /// Writes the model as a ModelDesign, with the identifier file beside it.
    /// The model comes out of the document itself (the inverse of Annex A), so
    /// the design holds what the document holds now.
    /// </summary>
    private void WriteModelDesign(string uri)
    {
        if (_document is not { } document) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = L.T("ModelDesign of {0}", uri), Filter = L.T("ModelDesign (*.xml)|*.xml"), FileName = ShortName(uri) + ".xml",
        };
        if (dialog.ShowDialog() != true) return;
        Guard(L.T("Writing the ModelDesign"), () =>
        {
            var nodeSet = ModelOfDocument(document, uri);
            var notes = NodeSetExporter.NotesOf(nodeSet).Count;
            // Nodes of the models it builds on (DI, Machinery …) are named from their NodeSets.
            var catalog = NodeSetCatalog.Create(KnownNodeSetFolders(_settings.NodeSetFolders, ModelsFolder, CloudCache, OpcfFolder, ServerNodeSetsFolder, ImportedFolder));
            var identifiers = ModelDesignWriter.From(nodeSet, new ModelDesignOptions { Catalog = catalog }).Save(dialog.FileName);
            PluginLog.Info($"ModelDesign of {uri} written to {dialog.FileName}, identifiers to {identifiers ?? "(none)"}.");
            SetStatus((identifiers != null
                ? L.T("ModelDesign written to {0}, with {1} beside it. The ModelCompiler turns it into a NodeSet and code.", Path.GetFileName(dialog.FileName), Path.GetFileName(identifiers))
                : L.T("ModelDesign written to {0}. The ModelCompiler turns it into a NodeSet and code.", Path.GetFileName(dialog.FileName)))
                + (notes > 0 ? L.T(" {0} note(s) in the log.", notes) : ""));
        });
    }

    /// <summary>
    /// The model <paramref name="uri"/> as the document holds it now, by the inverse of Annex A,
    /// reading the additions to Annex A when they are switched on; its notes go into the log.
    /// </summary>
    internal System.Xml.Linq.XDocument ModelOfDocument(CAEXDocument document, string uri)
    {
        var nodeSet = NodeSetExporter.Export(document, new NodeSetExportOptions
        {
            Mode = ExportMode.AnnexAInverse,
            NamespaceUri = uri,
            AnnexAExtensions = AnnexAAdditions,
        });
        foreach (var note in NodeSetExporter.NotesOf(nodeSet)) PluginLog.Warn("Export: " + note);
        return nodeSet;
    }

    /// <summary>Whether the file is a ModelDesign rather than a NodeSet.</summary>
    private static bool IsModelDesign(string file)
    {
        if (!Path.GetExtension(file).Equals(".xml", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var reader = System.Xml.XmlReader.Create(file, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
            while (reader.Read())
            {
                if (reader.NodeType != System.Xml.XmlNodeType.Element) continue;
                return reader.NamespaceURI == ModelDesignWriter.DesignNamespace;
            }
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException or UnauthorizedAccessException
                                   or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // Not readable, not XML, or a path the reader will not take: the
            // import says so in its own words.
        }
        return false;
    }

    /// <summary>
    /// Runs the ModelCompiler over a design and returns the NodeSet it wrote,
    /// or null with a message when the compiler is missing or the design does
    /// not compile. The folder is the caller's to delete.
    /// </summary>
    /// <summary>The folder of the last compiled design, so the caller can delete it.</summary>
    private string? _designFolder;

    private async Task<string?> CompileDesignAsync(string design)
    {
        if (ModelCompilerTool.Locate(_settings.ModelCompilerPath) is null)
        {
            SetStatus(L.T("{0} is a ModelDesign, not a NodeSet. {1}", Path.GetFileName(design),
                ModelCompilerTool.InstallHint.Replace(Environment.NewLine, " ").Replace("\n", " ")));
            PluginLog.Warn($"{design} is a ModelDesign and the ModelCompiler is not installed.");
            return null;
        }
        var folder = Directory.CreateTempSubdirectory("amlopcua-design-").FullName;
        _designFolder = folder;
        SetBusy(true, L.T("Compiling {0} with the ModelCompiler …", Path.GetFileName(design)));
        var token = BeginCancellable();
        try
        {
            // The models the design requires come from the folders an import searches.
            var catalog = NodeSetCatalog.Create(KnownNodeSetFolders(_settings.NodeSetFolders, ModelsFolder, CloudCache, OpcfFolder, ServerNodeSetsFolder, ImportedFolder));
            var result = await ModelCompilerTool.CompileAsync(design, folder,
                new CompileOptions { Executable = _settings.ModelCompilerPath, Catalog = catalog }, token);
            PluginLog.Info($"ModelCompiler turned {design} into {result.NodeSetPath}.");
            return result.NodeSetPath;
        }
        // Cancelling ends the compiler's process.
        catch (Exception) when (token.IsCancellationRequested)
        {
            PluginLog.Info($"Compiling {design} cancelled.");
            SetStatus(L.T("Compiling {0} cancelled.", Path.GetFileName(design)));
            DeleteFolder(folder);
            return null;
        }
        catch (ModelCompilerException ex)
        {
            PluginLog.Error($"Compiling {design} failed", ex);
            SetStatus(L.T("The ModelCompiler could not compile {0}: {1}", Path.GetFileName(design), FirstLine(Why(ex))));
            DeleteFolder(folder);
            return null;
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    /// <summary>The first line of a message, which carries what went wrong.</summary>
    private static string FirstLine(string message) =>
        new StringReader(message).ReadLine() ?? message;

    private static void DeleteFolder(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The files are in the document now; a folder left in the temp directory is no error.
        }
    }

    private void RemoveNamespace(string uri)
    {
        if (_document == null) return;
        if (!DialogKit.Confirm(Window.GetWindow(this), "\uE74D", DialogKit.Danger, L.T("Remove the namespace?"),
                L.T("The libraries of {0} leave the document. No other namespace builds on it and no element uses its types. Ctrl+Z in the editor does not bring them back; importing the NodeSet again does.", uri),
                L.T("Remove"), risky: true))
            return;
        Guard(L.T("Removing {0}", uri), () =>
        {
            var removed = NamespaceInspector.Remove(_document, uri);
            foreach (var lib in removed) PluginLog.Info("Removed library " + lib);
            UpdateState();
            SetStatus(L.T("Removed {0} ({1} libraries). Press Ctrl+S to save.", uri, removed.Count));
        });
    }

    private FrameworkElement Links(IEnumerable<string> uris)
    {
        var panel = new StackPanel();
        foreach (var uri in uris)
        {
            var link = new Hyperlink(new Run(uri)) { ToolTip = L.T("Show this namespace") };
            link.Click += (_, __) =>
            {
                var target = (NamespaceList.ItemsSource as IEnumerable<NamespaceRow>)?.FirstOrDefault(r => r.NamespaceUri == uri);
                if (target != null) NamespaceList.SelectedItem = target;
            };
            panel.Children.Add(new TextBlock(link) { Margin = new Thickness(0, 1, 0, 1), TextTrimming = TextTrimming.CharacterEllipsis });
        }
        return panel;
    }

    private static TextBlock Section(string text) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 3) };

    private static TextBlock Note(string text, ThemePalette palette) =>
        new() { Text = text, Foreground = palette.Muted, TextWrapping = TextWrapping.Wrap };

    private static Border Chip(string text, ThemePalette palette) => new()
    {
        Child = new TextBlock { Text = text, FontSize = 11 },
        BorderBrush = palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
        Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 6, 4), Background = palette.Surface,
    };

    private static Border Tile(int count, string label, FrameworkElement icon, ThemePalette palette)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(icon);
        head.Children.Add(new TextBlock { Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(new TextBlock { Text = label, Foreground = palette.Muted });
        return new Border
        {
            Child = body, Background = palette.Surface, BorderBrush = palette.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 6),
        };
    }

    private static TextBlock Glyph(string glyph, Brush brush) => new()
    {
        FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = glyph, Foreground = brush, FontSize = 12,
        Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button IconButton(string glyph, string tip, Action action)
    {
        var b = new Button
        {
            Content = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = glyph, FontSize = 11 },
            ToolTip = tip, Padding = new Thickness(3, 1, 3, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, __) => action();
        return b;
    }

    /// <summary>A grid that fills row by row with a fixed number of columns.</summary>
    private sealed class UniformGrid2
    {
        private readonly int _columns;
        public Grid Panel { get; } = new();

        public UniformGrid2(int columns)
        {
            _columns = columns;
            for (var i = 0; i < columns; i++) Panel.ColumnDefinitions.Add(new ColumnDefinition());
        }

        public void Add(UIElement element)
        {
            var index = Panel.Children.Count;
            if (index % _columns == 0) Panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(element, index / _columns);
            Grid.SetColumn(element, index % _columns);
            Panel.Children.Add(element);
        }
    }

    // ── NodeSet files dropped on the plugin ─────────────────────────────────

    private static string[] DroppedNodeSets(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && File.Exists(f)).ToArray()
            : Array.Empty<string>();

    internal bool CanImport => StillLoaded(_document) is { } doc && !_busy && doc.CAEXFile.SchemaVersion == LibraryMerger.RequiredSchemaVersion
                                 && Shown(PluginFeature.Namespaces);

    private void Plugin_PreviewDragOver(object sender, DragEventArgs e)
    {
        // An element from the editor's tree: bound when dropped on a node of the address space.
        if (EditorDrag.IsEditorNode(e.Data)) { EditorDragOver(e); return; }
        if (DroppedNodeSets(e).Length == 0) return;
        e.Effects = CanImport ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.Visibility = CanImport ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void Plugin_PreviewDragLeave(object sender, DragEventArgs e)
    {
        MarkDropTarget(null);
        // Leaving a child raises this too; only leaving the plugin hides the hint.
        var p = e.GetPosition(this);
        if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Plugin_PreviewDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (EditorDrag.IsEditorNode(e.Data)) { EditorDrop(e); return; }
        var files = DroppedNodeSets(e);
        if (files.Length > 0 && !Shown(PluginFeature.Namespaces))
        {
            SetStatus(L.T("Turn on '{0}' under Features first.", FeatureTexts.Name(PluginFeature.Namespaces)));
            return;
        }
        if (files.Length == 0 || !CanImport || _document is not { } document) return;
        e.Handled = true;
        Tabs.SelectedIndex = 0;
        foreach (var file in files)
        {
            if (!IsModelDesign(file) && NodeSetInfo.TryRead(file) == null)
            {
                SetStatus(L.T("{0} is not an OPC UA NodeSet.", Path.GetFileName(file)));
                continue;
            }
            await ImportFileAsync(document, file, Array.Empty<string>());
        }
    }

    // ── models an import cannot find ────────────────────────────────────────

    private static string CloudCache =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "cloudlibrary");

    /// <summary>The index and the files of the OPC Foundation's NodeSets from GitHub; the same folder uaaml uses.</summary>
    private static string OpcfFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "opcfoundation");

    /// <summary>The folders holding downloaded files: they keep the repository's folders, and the catalog reads one level.</summary>
    private static IEnumerable<string> OpcfFolders() => OpcfFolders(OpcfFolder);

    private static IEnumerable<string> OpcfFolders(string opcf)
    {
        var files = Path.Combine(opcf, "files");
        return Directory.Exists(files) ? Directory.GetDirectories(files, "*", SearchOption.AllDirectories).Prepend(files) : Array.Empty<string>();
    }

    /// <summary>
    /// The NodeSets the plugin keeps itself: models applied from the modeler
    /// first, then what it fetched from the Cloud Library, the OPC Foundation
    /// and servers (one folder per server). Folders not made yet are left out.
    /// </summary>
    internal static IEnumerable<string> OwnNodeSetFolders(string models, string cloud, string opcf, string servers, string? imported = null) =>
        new[] { models, imported ?? "", cloud }.Where(f => f.Length > 0 && Directory.Exists(f))
            .Concat(OpcfFolders(opcf))
            .Concat(Directory.Exists(servers) ? Directory.GetDirectories(servers) : Array.Empty<string>());

    /// <summary>
    /// Where a model the plugin already has is looked for: the models folder,
    /// the NodeSet folders, and everything it fetched before.
    /// </summary>
    internal static IEnumerable<string> KnownNodeSetFolders(IEnumerable<string> nodeSetFolders, string models, string cloud, string opcf, string servers, string? imported = null) =>
        new[] { models }.Concat(nodeSetFolders).Concat(OwnNodeSetFolders(models, cloud, opcf, servers, imported)).Distinct();

    /// <summary>The <see cref="OwnNodeSetFolders(string, string, string, string, string?)"/> of this user.</summary>
    private static IEnumerable<string> OwnNodeSetFolders() =>
        OwnNodeSetFolders(ModelsFolder, CloudCache, OpcfFolder, ServerNodeSetsFolder, ImportedFolder);

    private static readonly System.Net.Http.HttpClient OpcfHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    private static OpcFoundationNodeSets OpcfSource() => new(OpcfHttp, OpcfFolder);

    private async void OpcfButton_Click(object sender, RoutedEventArgs e)
    {
        var document = _document;
        if (document == null || _busy) return;
        if (document.CAEXFile.SchemaVersion != LibraryMerger.RequiredSchemaVersion)
        {
            SetStatus(L.T("This document uses CAEX {0}; OPC UA libraries need CAEX 3.0. Save a CAEX 3.0 copy… on the Namespaces tab writes one to open.", document.CAEXFile.SchemaVersion));
            return;
        }
        var files = await DownloadFromOpcFoundationAsync("");
        if (files == null || files.Count == 0) return;
        await ImportFileAsync(document, files[0], Array.Empty<string>());
    }

    /// <summary>
    /// Lets the user pick one of the OPC Foundation's NodeSets and downloads it
    /// with the models it requires; the files, the chosen model's first, or
    /// null. The dialog leads to the Cloud Library when the user asks for it.
    /// </summary>
    private async Task<IReadOnlyList<string>?> DownloadFromOpcFoundationAsync(string search)
    {
        var window = new OpcFoundationWindow(OpcfSource(), search) { Owner = Window.GetWindow(this) };
        var chosen = window.ShowDialog() == true ? window.Selected : null;
        if (window.CloudLibraryWanted) return (await DownloadFromCloudAsync(search)).Files;
        if (chosen == null) return null;
        SetBusy(true, L.T("Downloading {0} …", chosen.ModelUri));
        var token = BeginCancellable();
        try
        {
            var catalog = NodeSetCatalog.Create(OpcfFolders().Concat(_settings.NodeSetFolders));
            var missing = new List<string>();
            var source = OpcfSource();
            var files = await source.DownloadWithDependenciesAsync(chosen, catalog, missing, token);
            foreach (var f in files) PluginLog.Info("Downloaded " + f);
            foreach (var note in source.Notes) PluginLog.Warn("OPC Foundation: " + note);
            foreach (var m in missing) PluginLog.Warn($"The OPC Foundation's repository has no model {m}; the import will ask for it.");
            return files;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Downloading {0} cancelled.", chosen.ModelUri));
            return null;
        }
        catch (Exception ex)
        {
            PluginLog.Error("Downloading from the OPC Foundation failed", ex);
            SetStatus(L.T("Downloading from the OPC Foundation failed: {0}", Why(ex)));
            return null;
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    /// <summary>The missing models the OPC Foundation's repository has, downloaded; null when any arrived, else why none did.</summary>
    private async Task<string?> FetchMissingFromOpcFoundationAsync(IReadOnlyList<ModelRef> missing)
    {
        SetBusy(true, L.T("Fetching the missing models from the OPC Foundation …"));
        var token = BeginCancellable();
        try
        {
            var catalog = NodeSetCatalog.Create(OpcfFolders().Concat(_settings.NodeSetFolders));
            var notThere = new List<string>();
            var source = OpcfSource();
            var files = await source.DownloadModelsAsync(missing.Select(m => m.ModelUri), catalog, notThere, token);
            foreach (var f in files) PluginLog.Info("Downloaded " + f);
            foreach (var note in source.Notes) PluginLog.Warn("OPC Foundation: " + note);
            if (notThere.Count > 0)
                PluginLog.Warn("Not published by the OPC Foundation: " + string.Join(", ", notThere) + ". A NodeSet folder or the UA Cloud Library may have them.");
            if (files.Count > 0) return null;
            return notThere.Count > 0
                ? L.T("The OPC Foundation does not publish {0}. A NodeSet folder or the UA Cloud Library may have it.", string.Join(", ", notThere))
                : L.T("Nothing could be fetched from the OPC Foundation.");
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            return L.T("Fetching from the OPC Foundation was cancelled.");
        }
        catch (Exception ex)
        {
            PluginLog.Error("Fetching from the OPC Foundation failed", ex);
            return L.T("Fetching from the OPC Foundation failed: {0}", Why(ex));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    /// <summary>
    /// Asks how to get the missing models and gets them. Retry: check again (after
    /// a way that failed too, so the dialog comes back with <c>Problem</c>); else
    /// the user cancelled.
    /// </summary>
    private async Task<(bool Retry, string? Problem)> ResolveMissingAsync(string file, IReadOnlyList<ModelRef> missing, string? problem)
    {
        var window = new MissingModelsWindow(Path.GetFileName(file), missing, problem) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true) return (false, null);
        switch (window.Choice)
        {
            case MissingModelsWindow.Action.OpcFoundation:
                return (true, await FetchMissingFromOpcFoundationAsync(missing));
            case MissingModelsWindow.Action.AddFolder:
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Folder with the NodeSets {0} requires", Path.GetFileName(file)) };
                if (dialog.ShowDialog() != true) return (false, null);
                if (!_settings.NodeSetFolders.Contains(dialog.FolderName)) _settings.NodeSetFolders.Add(dialog.FolderName);
                _settings.Save();
                PluginLog.Info("NodeSet folder added: " + dialog.FolderName);
                return (true, null);
            case MissingModelsWindow.Action.Cloud:
                // One search per missing model; a download brings what it requires,
                // so a later one may be there already. Cancelling stops the round.
                var any = false;
                foreach (var model in missing)
                {
                    var have = NodeSetCatalog.Create(new[] { CloudCache }.Where(Directory.Exists).Concat(_settings.NodeSetFolders));
                    if (have.Find(model.ModelUri) != null) continue;
                    var download = await DownloadFromCloudAsync(ShortName(model.ModelUri));
                    // A download that failed brings the dialog back with why, as the OPC Foundation's does.
                    if (download.Problem != null) return (true, download.Problem);
                    if (download.Files == null) break;
                    any = true;
                }
                return (any, null);
            default:
                return (false, null);
        }
    }

    /// <summary>What a download from the Cloud Library brought: the files, the chosen model's first; or why none came. Neither: the user did not choose one, or cancelled.</summary>
    private sealed record CloudDownload(IReadOnlyList<string>? Files, string? Problem = null);

    /// <summary>
    /// Lets the user pick a model of the Cloud Library and downloads it with the
    /// models it requires.
    /// </summary>
    private async Task<CloudDownload> DownloadFromCloudAsync(string search)
    {
        var window = new CloudLibraryWindow(_settings.CloudLibraryUser, search) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true || window.Selected == null) return new CloudDownload(null);
        _settings.CloudLibraryUser = window.UserName;
        _settings.Save();
        var uri = window.Selected.NamespaceUri;
        SetBusy(true, L.T("Downloading {0} …", uri));
        var token = BeginCancellable();
        try
        {
            var catalog = NodeSetCatalog.Create(new[] { CloudCache }.Concat(_settings.NodeSetFolders));
            var files = await window.CreateClient().DownloadWithDependenciesAsync(window.Selected.Identifier, CloudCache, catalog, token);
            foreach (var f in files) PluginLog.Info("Downloaded " + f);
            return new CloudDownload(files);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            PluginLog.Info($"Downloading {uri} cancelled.");
            SetStatus(L.T("Downloading {0} cancelled.", uri));
            return new CloudDownload(null);
        }
        catch (CloudLibraryException ex)
        {
            PluginLog.Error(ex.Message);
            SetStatus(Why(ex));
            return new CloudDownload(null, ex.Message);
        }
        catch (Exception ex)
        {
            PluginLog.Error("Downloading from the Cloud Library failed", ex);
            var problem = L.T("Downloading from the Cloud Library failed: {0}", Why(ex));
            SetStatus(problem);
            return new CloudDownload(null, problem);
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }
}

/// <summary>The models a NodeSet requires that no folder holds, and what to do about them.</summary>
public sealed class MissingModelsWindow : Window
{
    public enum Action { OpcFoundation, AddFolder, Cloud }

    public Action Choice { get; private set; }

    /// <summary>Why the last way chosen did not bring the models, in red; null when there is none.</summary>
    private static TextBlock? Problem(string? problem)
    {
        if (problem == null) return null;
        var message = DialogKit.Message();
        DialogKit.ShowError(message, problem);
        return message;
    }

    /// <param name="problem">Why the last way chosen did not bring the models; shown in red.</param>
    public MissingModelsWindow(string file, IReadOnlyList<ModelRef> missing, string? problem = null)
    {
        Width = 760;
        Height = 400;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        var list = new ListBox
        {
            ItemsSource = missing.Select(m => DialogKit.Entry(m.ModelUri,
                string.Join("  ", new[] { m.Version, m.PublicationDate?.ToString("yyyy-MM-dd") }.Where(s => !string.IsNullOrEmpty(s))), m)).ToList(),
        };
        Button Choose(string text, Action action, bool primary)
        {
            var b = DialogKit.Action(text, primary);
            b.Click += (_, __) => { Choice = action; DialogResult = true; };
            return b;
        }
        DialogKit.Frame(this, "", DialogKit.Verify, L.T("Models missing"),
            L.T("{0} requires models that neither its folder nor the NodeSet folders hold. Fetch them from the OPC Foundation's published NodeSets (no account needed), add a folder that holds them, or search the UA Cloud Library; the import then tries again.", file),
            list, Problem(problem),
            Choose(L.T("From the OPC Foundation"), Action.OpcFoundation, true),
            Choose(L.T("Add NodeSet folder…"), Action.AddFolder, false),
            Choose(L.T("Search the Cloud Library…"), Action.Cloud, false),
            DialogKit.Action(L.T("Cancel"), cancel: true));
    }
}
