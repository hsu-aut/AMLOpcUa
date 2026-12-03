// What of the server goes into the document: nodes checked in the address
// tree (right click for how much below them), instances of a type, Views,
// filters over all of it, a count before and the question whether to update
// or copy when the part was mirrored before. The selection is kept in the
// document by the core (MirrorSelection) and can be loaded again.

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aml.Editor.Plugin.Contracts;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    private const string Pending = "…";
    private static readonly UaNodeAddress ObjectsFolder = new("http://opcfoundation.org/UA/", UaIdType.Numeric, "85");

    private readonly List<MirrorItem> _items = new();
    private readonly HashSet<UaNodeAddress> _excluded = new();
    private List<string> _namespaces = new();
    private readonly ObservableCollection<SelectionRow> _selectionRows = new();
    private readonly Dictionary<UaNodeAddress, string> _names = new();
    private readonly List<Action> _showChecks = new();

    private sealed record SelectionRow(string Text, MirrorItem? Item, UaNodeAddress? Excluded)
    {
        public override string ToString() => Text;
    }

    private void InitSelection()
    {
        SelectionList.ItemsSource = _selectionRows;
        SelectionList.SelectionChanged += (_, __) => UpdateServerState();
        _names[ObjectsFolder] = "Objects";
        RefreshSelection();
    }

    private static UaNodeAddress Key(UaNodeAddress a) => a with { ServerUri = null };

    private MirrorFilter CurrentFilter() => new()
    {
        SkipProperties = SkipPropertiesBox.IsChecked == true,
        ObjectsOnly = ObjectsOnlyBox.IsChecked == true,
        HideServer = ShowServerBox.IsChecked != true,
        Namespaces = _namespaces.ToList(),
    };

    // Commands check the fields first (NumbersValid); the defaults only stand in for a field being typed.
    private int CurrentDepth() => ValueOf(MirrorDepthBox) ?? 3;

    private int CurrentMaxNodes() => ValueOf(MirrorMaxNodesBox) ?? MirrorOptions.DefaultMaxNodes;

    private void MirrorMaxNodesBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (ValueOf(MirrorMaxNodesBox) is not { } max) return;
        _settings.MirrorMaxNodes = max;
        _settings.Save();
    }

    /// <summary>"Reading … 250 of at most 2000 node(s)" while a selection is read; <paramref name="text"/> gets the count and the limit.</summary>
    private IProgress<int> NodesFound(Func<int, int, string> text)
    {
        var max = CurrentMaxNodes();
        return new Progress<int>(n => SetStatus(text(n, max)));
    }

    /// <summary>The checked parts, or with nothing checked the selected node with what is below it.</summary>
    private MirrorSelection? CurrentSelection()
    {
        var items = _items.ToList();
        if (items.Count == 0)
        {
            if (SelectedNode is not { NodeClass: not "Method" } node) return null;
            items.Add(new MirrorItem(node.Address, MirrorScope.Subtree));
        }
        return new MirrorSelection { Items = items, Excluded = _excluded.ToHashSet(), Filter = CurrentFilter(), Depth = CurrentDepth() };
    }

    private string Label(UaNodeAddress a) => _names.TryGetValue(Key(a), out var n) ? n : a.ToString();

    private string Describe(MirrorItem i)
    {
        var what = i.Scope switch
        {
            MirrorScope.Node => L.T("{0}  (node)", Label(i.Node)),
            MirrorScope.Children => L.T("{0}  (with children)", Label(i.Node)),
            MirrorScope.Subtree => L.T("{0}  (with everything below)", Label(i.Node)),
            _ => L.T("every {0} below {1}", Label(i.Type!), Label(i.Node)),
        };
        return i.View != null && Key(i.View) != Key(i.Node) ? L.T("{0}  in view {1}", what, Label(i.View)) : what;
    }

    private void RefreshSelection()
    {
        _selectionRows.Clear();
        foreach (var i in _items) _selectionRows.Add(new SelectionRow(Describe(i), i, null));
        foreach (var x in _excluded) _selectionRows.Add(new SelectionRow(L.T("leave out {0}", Label(x)), null, x));
        SelectionSummary.Text = _items.Count == 0
            ? L.T("Nothing checked: 'Take into document' takes the selected node with what is below it.")
            : L.T("{0} part(s) checked.", _items.Count);
        foreach (var show in _showChecks) show();
        UpdateServerState();
    }

    private MirrorItem? ItemFor(UaNodeAddress node) =>
        _items.FirstOrDefault(i => i.Scope != MirrorScope.InstancesOf && Key(i.Node) == Key(node));

    private void SetScope(UaNodeAddress node, MirrorScope? scope, UaNodeAddress? view, ServerConnection? connection = null)
    {
        CheckOn(connection ?? CurrentConnection);
        _items.RemoveAll(i => i.Scope != MirrorScope.InstancesOf && Key(i.Node) == Key(node));
        if (scope is { } s)
        {
            _excluded.Remove(Key(node));
            _items.Add(new MirrorItem(node, s, View: view));
        }
        RefreshSelection();
    }

    // ── address space tree ──────────────────────────────────────────────────

    // What was taken from the connected server into the hierarchy named under 'into', by node:
    // built once, and again only after the document changed (DocumentChanged), not on every
    // selection in the tree or keystroke in the name.
    private Dictionary<UaNodeAddress, string>? _typeIndex;

    /// <summary>Forgets the indexes of the document; called whenever its XML changes.</summary>
    private void DocumentChanged(object? sender, System.Xml.Linq.XObjectChangeEventArgs e)
    {
        _takenIndexes.Clear();
        _typeIndex = null;
        // Live values write a Value about once a second; counting the bindings anew for each
        // would walk the whole document on every click in the tree.
        // Without a sender: another document is watched (Watch).
        if (sender is not System.Xml.Linq.XObject changed || TouchesBindings(changed)) _boundIndexes.Clear();
        if (sender is not System.Xml.Linq.XObject touched || TouchesLimits(touched)) _limitDirty = true;
        NoteBindingChange(sender as System.Xml.Linq.XObject);
    }

    /// <summary>
    /// Whether a change of the document's XML can change what is bound: anything but a
    /// change inside an attribute other than NodeId (a value written, a unit, a data type).
    /// </summary>
    internal static bool TouchesBindings(System.Xml.Linq.XObject changed)
    {
        // Renaming an attribute may make one a NodeId or take that away.
        if (changed is System.Xml.Linq.XAttribute { Name.LocalName: "Name" }) return true;
        // Text replaced comes as the old text removed, without its parent by then, and the new
        // text added under it: the second says where.
        if (changed is System.Xml.Linq.XText { Parent: null }) return false;
        var inAttribute = false;
        for (var e = changed as System.Xml.Linq.XElement ?? changed.Parent; e != null; e = e.Parent)
        {
            if (e.Name.LocalName != "Attribute") continue;
            if ((string?)e.Attribute("Name") == "NodeId") return true;
            inAttribute = true;
        }
        return !inAttribute;
    }

    /// <summary>The taken nodes of each server, by hierarchy and server; forgotten when the document changes.</summary>
    private readonly Dictionary<string, Dictionary<UaNodeAddress, InternalElementType>> _takenIndexes = new();

    private Dictionary<UaNodeAddress, InternalElementType> TakenIndex(UaClient? client = null)
    {
        client ??= _client;
        var key = HierarchyName() + "|" + client?.ServerUri + "|" + client?.EndpointUrl;
        if (_takenIndexes.TryGetValue(key, out var kept)) return kept;
        var index = new Dictionary<UaNodeAddress, InternalElementType>();
        if (_document != null && client != null && _document.CAEXFile.InstanceHierarchy[HierarchyName()] is { } ih
            && AddressSpaceMirror.MirroredServer(ih, client) is { } server)
        {
            foreach (var e in server.Descendants<InternalElementType>())
            {
                try { if (AnnexANodeId.Of(e) is { } a) index.TryAdd(Key(a), e); }
                catch (AddressingException) { /* not a node of the server */ }
            }
        }
        return _takenIndexes[key] = index;
    }

    // Elements of the user's own models bound to a node of the connected server, by node: an
    // Annex A NodeId of this server (or of none), outside the hierarchy that mirrors the server
    // (those are marked as taken). Bindings by browse path, alias, the legacy OPC UA variable
    // attributes and BPR data variables are not here: their node is known only once the server
    // resolves them. Kept like the taken index, until the document changes.
    private readonly Dictionary<string, Dictionary<UaNodeAddress, List<InternalElementType>>> _boundIndexes = new();
    internal const string ChainGlyph = "";

    /// <summary>How often the bindings were counted over the document; for tests.</summary>
    internal int BoundIndexBuilds { get; private set; }

    /// <summary>The elements bound to the node at <paramref name="address"/> of <paramref name="client"/>'s server (the selected one's without), in document order.</summary>
    internal IReadOnlyList<InternalElementType> BoundTo(UaNodeAddress address, UaClient? client = null) =>
        BoundIndex(client ?? _client).TryGetValue(Key(address), out var elements) ? elements : [];

    private Dictionary<UaNodeAddress, List<InternalElementType>> BoundIndex(UaClient? client)
    {
        var key = client?.ServerUri + "|" + client?.EndpointUrl + "|" + client?.TakesUnnamedBindings;
        if (_boundIndexes.TryGetValue(key, out var kept)) return kept;
        BoundIndexBuilds++;
        var index = new Dictionary<UaNodeAddress, List<InternalElementType>>();
        if (StillLoaded(_document) is { } document && client != null)
        {
            foreach (var ih in document.CAEXFile.InstanceHierarchy)
            {
                // The mirror of the server is left out as a whole, not element by element.
                var mirror = AddressSpaceMirror.MirroredServer(ih, client)?.Node;
                var elements = ih.InternalElement.Where(top => top.Node != mirror)
                    .SelectMany(top => top.Descendants<InternalElementType>().Prepend(top))
                    .DistinctBy(e => e.Node);
                foreach (var e in elements)
                {
                    UaNodeAddress? address;
                    try { address = AnnexANodeId.Of(e); }
                    catch (AddressingException) { continue; }
                    if (address == null) continue;
                    if (!client.Serves(address.ServerUri)) continue;
                    if (!index.TryGetValue(Key(address), out var list)) index[Key(address)] = list = [];
                    list.Add(e);
                }
            }
        }
        return _boundIndexes[key] = index;
    }

    private const string BindMenuTag = "bind";

    /// <summary>
    /// The entries for unbinding at the end of a node's menu, for what is bound to it now:
    /// none, one entry for a single element, or a submenu with each element and "Unbind all".
    /// </summary>
    /// <summary>What a node's box and its menu's entries for taking it are tagged with.</summary>
    private const string TakeTag = "take";

    /// <summary>A node's menu as it opens: the bind entries of now, the entries to take it while taking nodes is shown.</summary>
    internal void PrepareNodeMenu(ContextMenu menu, UaNodeAddress address, UaClient? client = null)
    {
        FillBindMenu(menu, address, client);
        var take = Shown(PluginFeature.TakeNodes) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in menu.Items.OfType<FrameworkElement>().Where(e => e.Tag as string == TakeTag)) entry.Visibility = take;
        var history = Shown(PluginFeature.Watch) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in menu.Items.OfType<FrameworkElement>().Where(e => e.Tag as string == HistoryTag)) entry.Visibility = history;
        Tidy(menu.Items.Cast<object>());
        // Nothing to offer: no empty menu.
        if (!menu.Items.OfType<MenuItem>().Any(m => m.Visibility == Visibility.Visible)) menu.IsOpen = false;
    }

    /// <summary>The boxes of the nodes shown, after taking nodes was shown or hidden.</summary>
    private void ShowTakeBoxes()
    {
        var take = Shown(PluginFeature.TakeNodes) ? Visibility.Visible : Visibility.Collapsed;
        var open = new Stack<TreeViewItem>(AddressTree.Items.OfType<TreeViewItem>());
        while (open.Count > 0)
        {
            var item = open.Pop();
            if (item.Header is StackPanel header)
                foreach (var box in header.Children.OfType<CheckBox>().Where(b => b.Tag as string == TakeTag)) box.Visibility = take;
            foreach (var child in item.Items.OfType<TreeViewItem>()) open.Push(child);
        }
    }

    internal void FillBindMenu(ContextMenu menu, UaNodeAddress address, UaClient? client = null)
    {
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(i => BindMenuTag.Equals(i.Tag)).ToList()) menu.Items.Remove(old);
        var bound = BoundTo(address, client).ToList();
        if (bound.Count == 0) return;
        // A TextBlock, not the text: a MenuItem takes "_" in a text for an access key, and
        // AutomationML names have them (ST30_Processing).
        MenuItem Entry(string text, InternalElementType? only)
        {
            // Grey while a command runs: unbinding changes the document under it (cleanup 2026-12-01).
            var m = new MenuItem { Header = new TextBlock { Text = text }, Tag = BindMenuTag, IsEnabled = !_busy };
            m.Click += (_, __) => Unbind(address, only, client);
            return m;
        }
        menu.Items.Add(new Separator { Tag = BindMenuTag });
        if (bound.Count == 1)
        {
            menu.Items.Add(Entry(L.T("Unbind from '{0}'", ElementPath(bound[0])), bound[0]));
            return;
        }
        var unbind = new MenuItem { Header = L.T("Unbind"), Tag = BindMenuTag, IsEnabled = !_busy };
        foreach (var e in bound) unbind.Items.Add(Entry(ElementPath(e), e));
        unbind.Items.Add(new Separator());
        unbind.Items.Add(Entry(L.T("Unbind all"), null));
        menu.Items.Add(unbind);
    }

    /// <summary>Counts the bindings anew and shows them in the tree; after binding or unbinding here.</summary>
    internal void RefreshBound()
    {
        _boundIndexes.Clear();
        foreach (var show in _showChecks) show();
        // The details of the node selected name what is bound to it.
        if (SelectedNode != null) ShowNodeDetails();
        _ = FollowCheckBindingsAsync();
    }

    /// <summary>UA type NodeId to class path of the document's types, kept until the document changes.</summary>
    private Dictionary<UaNodeAddress, string> TypeIndex() =>
        _typeIndex ??= _document == null ? new() : AddressSpaceMirror.TypeIndex(_document);

    /// <summary>The nodes the hierarchy named under 'into' already holds, for the marks in the tree.</summary>
    private void RefreshInDocument()
    {
        _takenIndexes.Clear();
        foreach (var show in _showChecks) show();
    }

    private void MirrorHierarchyBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshInDocument();

    /// <summary>The shape of a NodeClass as OPC 10000-3 draws it, small: rectangle, rounded, ellipse.</summary>
    private static FrameworkElement ClassShape(string nodeClass)
    {
        Color stroke, fill;
        switch (nodeClass)
        {
            case "Object": stroke = Color.FromRgb(0x20, 0x70, 0xC0); fill = Color.FromRgb(0xE4, 0xEE, 0xF9); break;
            case "Variable": stroke = Color.FromRgb(0x20, 0xA0, 0x40); fill = Color.FromRgb(0xE3, 0xF4, 0xE8); break;
            case "Method": stroke = Color.FromRgb(0xE0, 0x80, 0x20); fill = Color.FromRgb(0xFC, 0xEF, 0xE0); break;
            case "View": stroke = Color.FromRgb(0x80, 0x40, 0xA0); fill = Color.FromRgb(0xF0, 0xE7, 0xF6); break;
            default: return new FrameworkElement { Width = 14 };
        }
        FrameworkElement shape = nodeClass == "Method"
            ? new System.Windows.Shapes.Ellipse { Stroke = new SolidColorBrush(stroke), Fill = new SolidColorBrush(fill), StrokeThickness = 1.2 }
            : new Border
            {
                BorderBrush = new SolidColorBrush(stroke),
                Background = new SolidColorBrush(fill),
                BorderThickness = new Thickness(nodeClass == "View" ? 1.6 : 1.2),
                CornerRadius = new CornerRadius(nodeClass == "Variable" ? 4 : nodeClass == "View" ? 1 : 0),
            };
        shape.Width = 14;
        shape.Height = 10;
        shape.Margin = new Thickness(0, 0, 5, 0);
        shape.VerticalAlignment = VerticalAlignment.Center;
        shape.ToolTip = nodeClass;
        return shape;
    }

    /// <summary>Counts the loads of the tree; a load overtaken by a newer one drops what it read.</summary>
    private int _rootLoads;

    /// <summary>
    /// Fills the tree from the Objects folder; from the second connection on, a node for each
    /// server holds its own. False, with the reason in the status, when a server did not answer.
    /// </summary>
    internal async Task<bool> LoadRootAsync()
    {
        var load = ++_rootLoads;
        AddressTree.Items.Clear();
        _showChecks.Clear();
        if (_connections.Count == 0) return false;
        RefreshInDocument();
        var filter = CurrentFilter();
        var all = true;
        foreach (var connection in _connections.ToList())
        {
            var client = connection.Client;
            ItemsControl into = AddressTree;
            if (_connections.Count > 1)
            {
                var server = ServerItem(connection);
                AddressTree.Items.Add(server);
                into = server;
            }
            IReadOnlyList<UaBrowseItem> roots;
            try
            {
                roots = await client.BrowseAsync();
            }
            catch (Exception ex)
            {
                if (load != _rootLoads) return false;
                PluginLog.Error($"Browsing the Objects folder of {connection.Url} failed", ex);
                SetStatus(L.T("The server did not answer: {0} Disconnect and connect again if it restarted.", ex.Message));
                all = false;
                continue;
            }
            // Two filter boxes clicked quickly, or F5 twice: only the last load fills the tree.
            if (load != _rootLoads) return false;
            foreach (var item in roots)
                if (filter.Shows(item)) into.Items.Add(NodeItem(item, null, connection));
            await LoadViewsAsync(load, connection, into);
            if (load != _rootLoads) return false;
        }
        return all;
    }

    private async Task LoadViewsAsync(int load, ServerConnection connection, ItemsControl into)
    {
        try
        {
            var views = await connection.Client.ViewsAsync();
            if (views.Count == 0 || load != _rootLoads) return;
            var folderHeader = new StackPanel { Orientation = Orientation.Horizontal };
            folderHeader.Children.Add(new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = "\uE890", Margin = new Thickness(18, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = DialogKit.Relate });
            folderHeader.Children.Add(new TextBlock { Text = L.T("Views ({0})", views.Count), VerticalAlignment = VerticalAlignment.Center });
            var folder = new TreeViewItem { Header = folderHeader, ToolTip = L.T("The Views the server defines: parts of its address space for a purpose.") };
            System.Windows.Automation.AutomationProperties.SetName(folder, L.T("Views ({0})", views.Count));
            foreach (var v in views) folder.Items.Add(NodeItem(v, v.Address, connection));
            into.Items.Add(folder);
        }
        catch (Exception ex)
        {
            PluginLog.Debug($"The server's Views could not be read: {ex.Message}");
        }
    }

    internal TreeViewItem NodeItem(UaBrowseItem node, UaNodeAddress? view, ServerConnection? connection = null)
    {
        _names[Key(node.Address)] = node.DisplayName;
        var check = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), IsEnabled = node.NodeClass != "Method", Tag = TakeTag };
        // Without taking nodes there is nothing to check them for.
        check.Visibility = Shown(PluginFeature.TakeNodes) ? Visibility.Visible : Visibility.Collapsed;
        // Lighter by opacity, not by a grey of its own, so it stays readable on the selection.
        var scope = new TextBlock { Opacity = 0.62, VerticalAlignment = VerticalAlignment.Center, FontStyle = FontStyles.Italic };
        var inDocument = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = "\uE73E", FontSize = 10, Margin = new Thickness(6, 1, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x4F)), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = L.T("Already in the document"),
        };
        var chain = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = ChainGlyph, FontSize = 10, Margin = new Thickness(6, 1, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x20, 0x70, 0xC0)), VerticalAlignment = VerticalAlignment.Center,
        };
        // How many are bound, beside the chain in the text font: the symbol font has no digits.
        var chainCount = new TextBlock
        {
            FontSize = 10, Margin = new Thickness(1, 0, 0, 0), Foreground = chain.Foreground, VerticalAlignment = VerticalAlignment.Center,
        };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
        header.Children.Add(check);
        header.Children.Add(ClassShape(node.NodeClass));
        header.Children.Add(new TextBlock { Text = node.DisplayName, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(chain);
        header.Children.Add(chainCount);
        header.Children.Add(inDocument);
        header.Children.Add(scope);
        var item = new TreeViewItem { Header = header, Tag = node, ToolTip = $"{node.NodeClass}  {node.Address}" };
        // Without them a screen reader says "TreeViewItem" and "check box".
        System.Windows.Automation.AutomationProperties.SetName(item, node.DisplayName);
        System.Windows.Automation.AutomationProperties.SetName(check, L.T("Take {0}", node.DisplayName));

        // The node's own server: its marks, menu and checks are those of that server, whichever is selected.
        ServerConnection? Mine() => connection ?? ConnectionOf(item);
        var showing = false;
        void Show()
        {
            var mine = Mine();
            inDocument.Visibility = TakenIndex(mine?.Client).ContainsKey(Key(node.Address)) ? Visibility.Visible : Visibility.Collapsed;
            var bound = BoundTo(node.Address, mine?.Client);
            chain.Visibility = bound.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            chainCount.Text = bound.Count > 1 ? bound.Count.ToString() : "";
            chainCount.Visibility = bound.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            chain.ToolTip = chainCount.ToolTip =bound.Count == 0 ? null : L.T("Bound to") + Environment.NewLine + string.Join(Environment.NewLine, bound.Select(ElementPath));
            var here = CheckedHere(mine);
            var selected = here ? ItemFor(node.Address) : null;
            showing = true;
            try { check.IsChecked = selected != null; }
            finally { showing = false; }
            scope.Text = selected?.Scope switch
            {
                MirrorScope.Node => L.T("   node only"),
                MirrorScope.Children => L.T("   with children"),
                MirrorScope.Subtree => L.T("   with everything below"),
                _ => here && _excluded.Contains(Key(node.Address)) ? L.T("   left out") : "",
            };
        }
        _showChecks.Add(Show);
        Show();
        // Checked and Unchecked, not Click: UI Automation (a screen reader, voice control)
        // toggles the box without a click. Showing the selection sets the box too; that
        // is no choice of the user's and must not turn "node only" into "everything below".
        check.Checked += (_, __) => { if (!showing) SetScope(node.Address, MirrorScope.Subtree, view, Mine()); };
        check.Unchecked += (_, __) => { if (!showing) SetScope(node.Address, null, view, Mine()); };

        if (node.NodeClass != "Method")
        {
            var menu = new ContextMenu();
            void Add(string text, Action action)
            {
                var m = new MenuItem { Header = text, Tag = TakeTag };
                m.Click += (_, __) => action();
                menu.Items.Add(m);
            }
            Add(L.T("Take the node only"), () => SetScope(node.Address, MirrorScope.Node, view, Mine()));
            Add(L.T("Take it with its children"), () => SetScope(node.Address, MirrorScope.Children, view, Mine()));
            Add(L.T("Take it with everything below"), () => SetScope(node.Address, MirrorScope.Subtree, view, Mine()));
            Add(L.T("Do not take it"), () => SetScope(node.Address, null, view, Mine()));
            menu.Items.Add(new Separator { Tag = TakeTag });
            Add(L.T("Leave it out of checked parts"), () =>
            {
                CheckOn(Mine());
                _items.RemoveAll(i => i.Scope != MirrorScope.InstancesOf && Key(i.Node) == Key(node.Address));
                _excluded.Add(Key(node.Address));
                RefreshSelection();
            });
            Add(L.T("Instances of a type below it…"), () => _ = PickInstancesAsync(node.Address, Mine()));
            if (node.NodeClass == "Variable")
            {
                var history = new MenuItem { Header = L.T("History…"), Tag = HistoryTag };
                history.Click += async (_, __) => await OpenHistoryAsync(node, Mine()?.Client);
                menu.Items.Add(new Separator { Tag = HistoryTag });
                menu.Items.Add(history);
            }
            // What is bound changes while the tree stays: the entries are made on opening.
            menu.Opened += (_, __) => PrepareNodeMenu(menu, node.Address, Mine()?.Client);
            item.ContextMenu = menu;
            item.Items.Add(Pending);
        }

        item.Expanded += async (s, e) =>
        {
            // The server of this node, not the one selected: expanding does not select.
            if (e.OriginalSource != item || ConnectionOf(item)?.Client is not { } client) return;
            if (item.Items.Count != 1 || item.Items[0] as string != Pending) return;
            item.Items.Clear();
            try
            {
                // A View organizes its nodes by its own references; below them, browsing keeps to the View.
                var isView = node.NodeClass == "View";
                var filter = CurrentFilter();
                var children = (await client.BrowseAsync(node.Address, isView ? null : view)).Where(filter.Shows).ToList();
                ShowChildren(item, children, 0, view, connection ?? ConnectionOf(item));
            }
            catch (Exception ex)
            {
                PluginLog.Error($"Browsing {node.Address} failed", ex);
                // Folded again with its placeholder, so expanding it once more tries again.
                item.Items.Clear();
                item.Items.Add(Pending);
                item.IsExpanded = false;
                SetStatus(L.T("The server did not answer: {0} Disconnect and connect again if it restarted.", ex.Message));
            }
        };
        return item;
    }

    /// <summary>How many children of a node the tree shows at once; more come on asking (industry round P3).</summary>
    internal const int TreePage = 500;

    /// <summary>The tag of the entry that shows the next children of a node.</summary>
    internal const string MoreTag = "more";

    /// <summary>
    /// Shows <paramref name="children"/> from <paramref name="from"/> on, a page at a time: a folder of
    /// 10 000 variables took the editor half a minute and a lot of memory with an entry, a menu and a box
    /// each. The last entry shows the next page when it is selected (a click, or the arrow keys reaching it).
    /// </summary>
    private void ShowChildren(TreeViewItem parent, IReadOnlyList<UaBrowseItem> children, int from, UaNodeAddress? view, ServerConnection? connection)
    {
        foreach (var child in children.Skip(from).Take(TreePage)) parent.Items.Add(NodeItem(child, view, connection));
        var next = from + TreePage;
        if (next >= children.Count) return;
        var text = L.T("Show {0} more of {1} …", Math.Min(TreePage, children.Count - next), children.Count);
        var more = new TreeViewItem { Header = new TextBlock { Text = text, FontStyle = FontStyles.Italic }, Tag = MoreTag };
        System.Windows.Automation.AutomationProperties.SetName(more, text);
        more.Selected += (_, e) =>
        {
            if (e.OriginalSource != more) return;
            e.Handled = true;
            // Reached with the arrow keys, the entry has the focus: the first of the next page takes it over (review 2026-12-03, M5).
            var focused = more.IsFocused || more.IsKeyboardFocusWithin;
            // After the selection settled: the entry leaves the tree, and the first of the next page is selected in its place.
            Dispatcher.BeginInvoke(() =>
            {
                var at = parent.Items.IndexOf(more);
                if (at < 0) return;
                parent.Items.Remove(more);
                ShowChildren(parent, children, next, view, connection);
                if (parent.Items.Count > at && parent.Items[at] is TreeViewItem first)
                {
                    first.IsSelected = true;
                    // Once it is laid out: an entry not yet in the tree takes no focus.
                    // Once laid out where the entry was: an entry not yet in the tree takes no focus.
                    if (focused) Dispatcher.BeginInvoke(() => first.Focus(), System.Windows.Threading.DispatcherPriority.Loaded);
                }
            });
        };
        parent.Items.Add(more);
    }

    private async void Filter_Changed(object sender, RoutedEventArgs e) => await LoadRootAsync();

    // ── selection helpers ───────────────────────────────────────────────────

    private void NamespacesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_client == null) return;
        var rows = _client.NamespaceTable.Select(uri => new ChecklistWindow.Row(uri, uri, _namespaces.Contains(uri))).ToList();
        var window = new ChecklistWindow(L.T("Namespaces to take"),
            L.T("Only nodes of the checked namespaces are taken, with what they hold. Nothing checked takes all."), rows, "\uE71C")
        { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true) return;
        _namespaces = window.Checked.Cast<string>().ToList();
        NamespacesButton.Content = _namespaces.Count == 0 ? L.T("Namespaces: all") : L.T("Namespaces: {0}", _namespaces.Count);
        _ = LoadRootAsync();
    }

    private async void InstancesOfButton_Click(object sender, RoutedEventArgs e) => await InstancesOfAsync();

    /// <summary>Instances of a type…: below the node selected, else in the Objects folder of the server chosen.</summary>
    internal async Task InstancesOfAsync()
    {
        if (_busy) return;
        if (SelectedNode is { NodeClass: not "Method" } node)
        {
            await PickInstancesAsync(node.Address);
            return;
        }
        var client = ClientFor(L.T("Instances of a type…"));
        if (_connections.FirstOrDefault(c => ReferenceEquals(c.Client, client)) is { } connection)
            await PickInstancesAsync(ObjectsFolder, connection);
    }

    private async Task PickInstancesAsync(UaNodeAddress start, ServerConnection? connection = null)
    {
        connection ??= CurrentConnection;
        var client = connection?.Client;
        if (client == null || _busy) return;
        IReadOnlyList<UaBrowseItem> types;
        SetBusy(true, L.T("Reading the server's types …"));
        var reading = BeginCancellable();
        try { types = await client.TypesAsync(ct: reading); }
        catch (Exception) when (reading.IsCancellationRequested) { SetStatus(L.T("Reading the server's types cancelled.")); return; }
        catch (Exception ex) { PluginLog.Error("Reading the types failed", ex); SetStatus(L.T("Reading the types failed: {0}", ex.Message)); return; }
        finally { EndCancellable(); SetBusy(false, null); }

        var picker = new TypePickerWindow(types, L.T("Instances of which type below {0}?", Label(start))) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() != true || picker.Selected is not { } type) return;
        _names[Key(type.Address)] = type.DisplayName;

        IReadOnlyList<UaBrowseItem> found;
        SetBusy(true, L.T("Searching instances of {0} …", type.DisplayName));
        var searching = BeginCancellable();
        try { found = await client.InstancesOfAsync(start, await client.SubtypesAsync(type.Address, searching), ct: searching); }
        catch (Exception) when (searching.IsCancellationRequested) { SetStatus(L.T("Searching instances of {0} cancelled.", type.DisplayName)); return; }
        catch (Exception ex) { PluginLog.Error("Searching instances failed", ex); SetStatus(L.T("The search failed: {0}", ex.Message)); return; }
        finally { EndCancellable(); SetBusy(false, null); }
        if (found.Count == 0)
        {
            SetStatus(L.T("No instance of {0} below {1}.", type.DisplayName, Label(start)));
            return;
        }

        foreach (var f in found) _names[Key(f.Address)] = f.DisplayName;
        var rows = found.Select(f => new ChecklistWindow.Row(f.DisplayName, Key(f.Address), !_excluded.Contains(Key(f.Address)), f.Address.ToString())).ToList();
        var check = new ChecklistWindow(L.T("Instances of {0}", type.DisplayName),
            L.T("{0} found below {1}. Each checked instance is taken with everything below it; unchecked ones are left out.", found.Count, Label(start)), rows, "\uE721")
        { Owner = Window.GetWindow(this) };
        if (check.ShowDialog() != true) return;
        var taken = check.Checked.Cast<UaNodeAddress>().ToHashSet();
        foreach (var f in found)
        {
            if (taken.Contains(Key(f.Address))) _excluded.Remove(Key(f.Address));
            else _excluded.Add(Key(f.Address));
        }
        CheckOn(connection);
        _items.RemoveAll(i => i.Scope == MirrorScope.InstancesOf && Key(i.Node) == Key(start) && i.Type != null && Key(i.Type) == Key(type.Address));
        _items.Add(new MirrorItem(start, MirrorScope.InstancesOf, type.Address));
        RefreshSelection();
        SetStatus(L.T("{0} of {1} instance(s) of {2} below {3} checked.", taken.Count, found.Count, type.DisplayName, Label(start)));
    }

    private void RemoveSelection_Click(object sender, RoutedEventArgs e)
    {
        if (SelectionList.SelectedItem is not SelectionRow row) return;
        if (row.Item != null) _items.Remove(row.Item);
        if (row.Excluded != null) _excluded.Remove(row.Excluded);
        RefreshSelection();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _items.Clear();
        _excluded.Clear();
        RefreshSelection();
    }

    private void LoadSelectionButton_Click(object sender, RoutedEventArgs e) => Guard(L.T("Loading the kept selection"), LoadSelection);

    internal void LoadSelection()
    {
        if (_document == null || _connections.Count == 0) return;
        var client = ClientFor(L.T("Load kept selection"));
        if (client == null) return;
        var ihName = HierarchyName();
        var ih = _document.CAEXFile.InstanceHierarchy[ihName];
        var server = ih == null ? null : AddressSpaceMirror.MirroredServer(ih, client);
        if (server == null || MirrorSelection.ReadFrom(server) is not { } kept)
        {
            SetStatus(_connections.Count > 1 ? L.T("'{0}' keeps no selection for {1}.", ihName, NameOfServer(client))
                : L.T("'{0}' keeps no selection for this server.", ihName));
            return;
        }
        _checkedOn = _connections.First(c => ReferenceEquals(c.Client, client));
        _items.Clear();
        _items.AddRange(kept.Items);
        _excluded.Clear();
        _excluded.UnionWith(kept.Excluded);
        _namespaces = kept.Filter.Namespaces.ToList();
        NamespacesButton.Content = _namespaces.Count == 0 ? L.T("Namespaces: all") : L.T("Namespaces: {0}", _namespaces.Count);
        SkipPropertiesBox.IsChecked = kept.Filter.SkipProperties;
        ObjectsOnlyBox.IsChecked = kept.Filter.ObjectsOnly;
        ShowServerBox.IsChecked = !kept.Filter.HideServer;
        MirrorDepthBox.Text = kept.Depth.ToString(System.Globalization.CultureInfo.InvariantCulture);
        RefreshSelection();
        _ = LoadRootAsync();
        SetStatus(L.T("Loaded the selection kept in '{0}': {1} part(s). 'Take into document' mirrors it again.", ihName, kept.Items.Count));
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (CheckedClient is not { } client || !NumbersValid(MirrorDepthBox, MirrorMaxNodesBox) || CurrentSelection() is not { } selection) return;
        SetBusy(true, L.T("Counting …"));
        var token = BeginCancellable();
        try
        {
            var (nodes, truncated) = await AddressSpaceMirror.PreviewAsync(client, selection, CurrentMaxNodes(), token,
                progress: NodesFound((n, max) => L.T("Counting … {0} of at most {1} node(s) found.", n, max)));
            SetStatus("");
            SelectionSummary.Text = truncated ? L.T("{0} element(s); the node limit was reached. Raise 'at most' or check less.", nodes) : L.T("{0} element(s).", nodes);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Counting cancelled."));
        }
        catch (Exception ex)
        {
            PluginLog.Error("Counting failed", ex);
            SetStatus(L.T("Counting failed: {0}", ex.Message));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    /// <summary>
    /// Asks whether to remove the elements a mirror found gone from the server
    /// (marked with NotOnServer), naming them; removes them on yes.
    /// </summary>
    /// <remarks>
    /// Exactly the elements this run found gone: it removed every element marked
    /// NotOnServer below the server, also those an earlier run of another part
    /// had marked and the dialog never named.
    /// </remarks>
    private bool RemoveVanished(IReadOnlyList<InternalElementType> elements, IReadOnlyList<string> vanished)
    {
        var shown = string.Join(Environment.NewLine, vanished.Take(12)) + (vanished.Count > 12 ? Environment.NewLine + L.T("… and {0} more (see log)", vanished.Count - 12) : "");
        if (!DialogKit.Confirm(Window.GetWindow(this), "\uE74D", DialogKit.Danger, L.T("Remove {0} element(s)?", vanished.Count),
                L.T("The server no longer has their nodes. Removed, they leave the document with everything below them; Ctrl+Z in the editor does not bring them back. Not removed, they stay, marked with NotOnServer."),
                L.T("Remove"), DialogKit.Facts((L.T("Elements"), shown, false)), risky: true))
            return false;
        foreach (var e in elements)
            if (e.CAEXParent is InternalElementType parent) parent.InternalElement.RemoveElement(e);
        return true;
    }

    private string HierarchyName() => string.IsNullOrWhiteSpace(MirrorHierarchyBox.Text) ? "OpcUaServer" : MirrorHierarchyBox.Text.Trim();

    // ── into the document ───────────────────────────────────────────────────

    private async void MirrorButton_Click(object sender, RoutedEventArgs e) => await MirrorAsync();

    /// <summary>Into the document: the nodes selected in the address tree, below the hierarchy named. Tests await it.</summary>
    internal async Task MirrorAsync()
    {
        var document = _document;
        var client = CheckedClient;
        if (document == null || client == null || !NumbersValid(MirrorDepthBox, MirrorMaxNodesBox) || CurrentSelection() is not { } selection) return;

        var ihName = HierarchyName();
        var ih = document.CAEXFile.InstanceHierarchy[ihName];
        var vanished = VanishedNodes.Report;
        if (ih != null && AddressSpaceMirror.MirroredServer(ih, client) != null)
        {
            var again = new MirrorAgainWindow(ihName, _settings.MirrorVanished) { Owner = Window.GetWindow(this) };
            if (again.ShowDialog() != true) return;
            vanished = again.Vanished;
            _settings.MirrorVanished = vanished;
            _settings.Save();
            if (!again.Update)
            {
                var n = 2;
                while (document.CAEXFile.InstanceHierarchy[$"{ihName}_{n}"] != null) n++;
                ihName = $"{ihName}_{n}";
                ih = null;
            }
        }
        var made = ih == null;
        ih ??= document.CAEXFile.InstanceHierarchy.Append(ihName);
        MirrorHierarchyBox.Text = ih.Name;

        SetBusy(true, L.T("Reading the selection from the server …"));
        // Cancel stops the reading; the elements are written after it, all at once.
        // Waited for, not left running: what it read would still go into the document.
        var token = BeginCancellable();
        try
        {
            // Removing asks first, with the count: the elements are marked, and removed once the user agrees.
            var result = await AddressSpaceMirror.MirrorSelectionAsync(client, selection, ih,
                new MirrorOptions
                {
                    MaxNodes = CurrentMaxNodes(), Vanished = vanished == VanishedNodes.Remove ? VanishedNodes.Mark : vanished,
                    Progress = NodesFound((n, max) => L.T("Reading the selection from the server … {0} of at most {1} node(s) found.", n, max)),
                }, token);
            EndCancellable();
            bool? removed = null;
            if (vanished == VanishedNodes.Remove && result.Vanished.Count > 0)
            {
                SetBusy(false, null);
                removed = RemoveVanished(result.VanishedElements, result.Vanished);
            }
            var counts = L.T("{0} node(s), {1} added, {2} updated, {3} typed by an imported UA type", result.Nodes, result.Created, result.Updated, result.Typed);
            if (result.Linked > 0) counts += ", " + L.T("{0} linked to their planned element", result.Linked);
            if (result.Vanished.Count > 0)
                counts += ", " + removed switch
                {
                    true => L.T("{0} no longer on the server (removed, see log)", result.Vanished.Count),
                    false => L.T("{0} no longer on the server (marked with NotOnServer, not removed, see log)", result.Vanished.Count),
                    null when vanished == VanishedNodes.Mark => L.T("{0} no longer on the server (marked, see log)", result.Vanished.Count),
                    _ => L.T("{0} no longer on the server (kept, see log)", result.Vanished.Count),
                };
            var message = result.Truncated
                ? L.T("'{0}': {1}. The node limit was reached; raise 'at most' to take more.", ih.Name, counts)
                : L.T("'{0}': {1}.", ih.Name, counts);
            PluginLog.Info(message);
            foreach (var gone in result.Vanished) PluginLog.Warn("Not on the server any more: " + gone);
            foreach (var note in result.Notes) PluginLog.Info("Mirror: " + note);
            SetStatus(message + L.T(" Press Ctrl+S to save."));
            RefreshInDocument();
            Selected?.Invoke(this, new SelectionEventArgs(result.Server));
        }
        catch (Exception ex)
        {
            var cancelled = token.IsCancellationRequested;
            if (cancelled) PluginLog.Info("Taking into the document cancelled.");
            else PluginLog.Error("Taking into the document failed", ex);
            // A hierarchy made for this and left empty goes again.
            if (made && !ih.InternalElement.Any()) document.CAEXFile.InstanceHierarchy.RemoveElement(ih);
            SetStatus(cancelled ? L.T("Taking into the document cancelled.") : L.T("Taking into the document failed: {0}", ex.Message));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
            UpdateServerState();
        }
    }
}

/// <summary>A list of check boxes; returns the tags of the checked rows.</summary>
public sealed class ChecklistWindow : Window
{
    public sealed record Row(string Label, object Tag, bool IsChecked, string Detail = "");

    private readonly List<CheckBox> _boxes;

    public IReadOnlyList<object> Checked => _boxes.Where(b => b.IsChecked == true).Select(b => b.Tag).ToList();

    public ChecklistWindow(string title, string hint, IReadOnlyList<Row> rows, string glyph = "\uE762")
    {
        Width = 640;
        Height = 480;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        _boxes = rows.Select(r =>
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = r.Label });
            if (r.Detail.Length > 0) content.Children.Add(new TextBlock { Text = r.Detail, Foreground = DialogKit.Muted, Margin = new Thickness(10, 0, 0, 0) });
            return new CheckBox { Content = content, Tag = r.Tag, IsChecked = r.IsChecked, Margin = new Thickness(2, 2, 0, 2) };
        }).ToList();

        var list = new StackPanel();
        foreach (var b in _boxes) list.Children.Add(b);
        var all = DialogKit.Action(L.T("All"));
        all.Click += (_, __) => _boxes.ForEach(b => b.IsChecked = true);
        var none = DialogKit.Action(L.T("None"));
        none.Margin = new Thickness(6, 0, 0, 0);
        none.Click += (_, __) => _boxes.ForEach(b => b.IsChecked = false);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(all);
        left.Children.Add(none);
        var ok = DialogKit.Action(L.T("OK"), primary: true);
        ok.Click += (_, __) => DialogResult = true;

        var frame = new Border
        {
            BorderBrush = ThemePalette.Current().Line, BorderThickness = new Thickness(1), Padding = new Thickness(6, 4, 6, 4),
            Child = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        DialogKit.Frame(this, glyph, DialogKit.Exchange, title, hint, frame, left, ok, DialogKit.Action(L.T("Cancel"), cancel: true));
    }
}

/// <summary>Picks an ObjectType or VariableType of the server by name.</summary>
public sealed class TypePickerWindow : Window
{
    private readonly ListBox _list = new();
    private readonly TextBox _search = new();
    private readonly IReadOnlyList<UaBrowseItem> _types;

    public UaBrowseItem? Selected { get; private set; }

    public TypePickerWindow(IReadOnlyList<UaBrowseItem> types, string title)
    {
        Width = 620;
        Height = 520;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        _types = types.OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        _search.TextChanged += (_, __) => Filter();
        _list.MouseDoubleClick += (_, __) => Accept();

        var ok = DialogKit.Action(L.T("Search"), primary: true);
        ok.Click += (_, __) => Accept();
        var search = DialogKit.WithPlaceholder(_search, L.T("Type name"));
        ((FrameworkElement)search).Margin = new Thickness(0, 0, 0, 6);
        var body = new DockPanel();
        DockPanel.SetDock(search, Dock.Top);
        body.Children.Add(search);
        body.Children.Add(_list);

        DialogKit.Frame(this, "\uE721", DialogKit.Exchange, title,
            L.T("Instances of the type and of its subtypes are searched; below an instance found the search does not go on."),
            body, null, ok, DialogKit.Action(L.T("Cancel"), cancel: true));
        Filter();
        Loaded += (_, __) => _search.Focus();
    }

    private void Accept()
    {
        Selected = DialogKit.Selected<UaBrowseItem>(_list);
        if (Selected != null) DialogResult = true;
    }

    private void Filter()
    {
        var text = _search.Text.Trim();
        _list.ItemsSource = _types.Where(t => text.Length == 0 || t.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(t => DialogKit.Entry(t.DisplayName, $"{t.NodeClass}   {t.Address.NamespaceUri}", t)).ToList();
    }
}
