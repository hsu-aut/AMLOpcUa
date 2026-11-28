// Features shown and hidden (2026-11-26): the controls of a hidden feature
// collapse, separators and More menus left without a neighbour go with them,
// and a hidden tab that was selected gives way to the Server tab. Hidden is
// not stopped: values kept live or a document served go on.

using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>What the features are called, in the user's language, and how they are grouped.</summary>
public static class FeatureTexts
{
    public static string Name(PluginFeature feature) => feature switch
    {
        PluginFeature.LiveValues => L.T("Keep document values live, read values into document"),
        PluginFeature.Watch => L.T("Watch (tab Watched, save values)"),
        PluginFeature.Events => L.T("Receive events and alarms (tab Events)"),
        PluginFeature.BindModel => L.T("Bind model (every value at once)"),
        PluginFeature.WriteModel => L.T("Write model values to the plant"),
        PluginFeature.WriteCall => L.T("Write value, call method"),
        PluginFeature.Namespaces => L.T("Namespaces (import NodeSets, instances, Cloud Library, companion specs)"),
        PluginFeature.TakeNodes => L.T("Take nodes into the document, types of the server"),
        PluginFeature.Alarms => L.T("Create alarms"),
        PluginFeature.Vdi3682 => L.T("Link VDI 3682"),
        PluginFeature.Check => L.T("Check (tab Check), check server and its security"),
        PluginFeature.Descriptor => L.T("UAFX Descriptor"),
        PluginFeature.Diagram => L.T("Diagram"),
        PluginFeature.Modeler => L.T("Modeler"),
        _ => L.T("Serve the document, copy without server addresses"),
    };

    /// <summary>The groups of the Features window, by task.</summary>
    public static IReadOnlyList<(string Title, PluginFeature[] Features)> Groups() =>
    [
        (L.T("Reading and watching"), [PluginFeature.LiveValues, PluginFeature.Watch, PluginFeature.Events]),
        (L.T("Binding"), [PluginFeature.BindModel]),
        (L.T("Writing to the plant"), [PluginFeature.WriteModel, PluginFeature.WriteCall]),
        (L.T("Modelling with OPC UA in the document"), [PluginFeature.Namespaces, PluginFeature.TakeNodes, PluginFeature.Alarms, PluginFeature.Vdi3682]),
        (L.T("Checking"), [PluginFeature.Check, PluginFeature.Descriptor]),
        (L.T("Showing"), [PluginFeature.Diagram, PluginFeature.Modeler]),
        (L.T("Services"), [PluginFeature.Serve]),
    ];
}

public partial class OpcUaPlugin
{
    private HashSet<PluginFeature> _shown = PluginFeatures.All.ToHashSet();

    internal bool Shown(PluginFeature feature) => _shown.Contains(feature);

    internal IReadOnlySet<PluginFeature> ShownFeatures => _shown;

    /// <summary>Shows <paramref name="shown"/>, hides the rest, and keeps the choice in the settings.</summary>
    internal void SetFeatures(IReadOnlySet<PluginFeature> shown)
    {
        _shown = shown.ToHashSet();
        _settings.HiddenFeatures = PluginFeatures.Hidden(_shown);
        _settings.Save();
        ApplyFeatures();
    }

    /// <summary>Shows the Features window; tests answer it without a window.</summary>
    internal Func<FeaturesWindow, Task>? ShowFeatures { get; set; }

    private async void FeaturesLink_Click(object sender, RoutedEventArgs e) => await ShowFeaturesAsync();

    internal async Task ShowFeaturesAsync()
    {
        var window = new FeaturesWindow(_shown, SetFeatures) { Owner = Window.GetWindow(this) };
        await (ShowFeatures ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }

    /// <summary>Opens a tab of a feature, or says how to show it.</summary>
    internal bool GoTo(TabItem tab, PluginFeature feature)
    {
        if (!Shown(feature))
        {
            SetStatus(L.T("Turn on '{0}' under Features first.", FeatureTexts.Name(feature)));
            return false;
        }
        Tabs.SelectedItem = tab;
        return true;
    }

    private void ApplyFeatures()
    {
        foreach (var (feature, names) in PluginFeatures.Controls)
            foreach (var name in names)
                if (FindName(name) is UIElement element) element.Visibility = Shown(feature) ? Visibility.Visible : Visibility.Collapsed;
        // The Descriptor's findings go to the Check tab.
        CheckTab.Visibility = Shown(PluginFeature.Check) || Shown(PluginFeature.Descriptor) ? Visibility.Visible : Visibility.Collapsed;

        // The first tab holds the settings and the log too; without namespaces it is the log's.
        var namespaces = Shown(PluginFeature.Namespaces);
        NamespacesTab.Header = namespaces ? L.T("Namespaces") : L.T("Log");
        Grid.SetRow(LogPane, namespaces ? 2 : 0);
        Grid.SetRowSpan(LogPane, namespaces ? 1 : 3);
        // Without taking nodes the node's details take the room of the selection.
        Grid.SetRowSpan(NodePane, Shown(PluginFeature.TakeNodes) ? 1 : 3);

        AddressHint.Text = Shown(PluginFeature.TakeNodes)
            ? L.T("Address space: check the parts to take; right click for how much below them. ✓ marks nodes already in the document. Drag an element from the editor onto a node to bind it. F5 reloads.")
            : L.T("Address space: ✓ marks nodes already in the document. Drag an element from the editor onto a node to bind it; right click a bound node to unbind it. F5 reloads.");
        ShowTakeBoxes();

        UpdateEventCommands(_client != null);
        UpdateLiveTabs();
        // Watching turned on again while connected: the limits are watched again.
        if (Shown(PluginFeature.Watch) && _client != null && _document != null && _limitDocument == null) _ = StartLimitWatchAsync();
        Tidy(((Panel)ImportButton.Parent).Children.Cast<object>());
        Tidy(((Panel)BindButton.Parent).Children.Cast<object>());

        if (Tabs.SelectedItem is TabItem { Visibility: not Visibility.Visible }) Tabs.SelectedItem = ServerTab;
        if (LiveTabs.SelectedItem is TabItem { Visibility: not Visibility.Visible })
            LiveTabs.SelectedItem = LiveTabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Visibility == Visibility.Visible);
    }

    /// <summary>The More menus: separators between shown entries, the button only with an entry to show.</summary>
    private void TidyMenus()
    {
        foreach (var (button, menu) in new[] { (ServerMoreButton, ServerMoreMenu), (NamespacesMoreButton, NamespacesMoreMenu) })
        {
            Tidy(menu.Items.Cast<object>());
            button.Visibility = menu.Items.OfType<MenuItem>().Any(i => i.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>A separator shows only between two shown items.</summary>
    private static void Tidy(IEnumerable<object> items)
    {
        Separator? pending = null;
        var seen = false;
        foreach (var item in items.OfType<FrameworkElement>())
        {
            if (item is Separator separator)
            {
                separator.Visibility = Visibility.Collapsed;
                if (seen) pending ??= separator;
                continue;
            }
            if (item.Visibility != Visibility.Visible) continue;
            if (pending != null) pending.Visibility = Visibility.Visible;
            pending = null;
            seen = true;
        }
    }
}
