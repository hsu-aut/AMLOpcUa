using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Features switched on and off (2026-11-26): groups of commands by task, the
/// presets Simple and All, what is hidden kept in the settings, so that the
/// features of a later version are shown.
/// </summary>
public class FeatureSwitchTests
{
    // ── which features there are ─────────────────────────────────────────

    [Fact]
    public void Simple_reads_and_watches_values()
    {
        Assert.Equal([PluginFeature.LiveValues, PluginFeature.Watch], PluginFeatures.Simple.Order());
        Assert.Equal(PluginFeatures.All.Count, Enum.GetValues<PluginFeature>().Length);
    }

    [Fact]
    public void The_hidden_names_give_what_is_shown_and_unknown_names_are_left_out()
    {
        var shown = PluginFeatures.Shown(["Diagram", "SomethingOfLongAgo"]);

        Assert.DoesNotContain(PluginFeature.Diagram, shown);
        Assert.Equal(PluginFeatures.All.Count - 1, shown.Count);
        Assert.Equal(["Diagram"], PluginFeatures.Hidden(shown));
    }

    [Fact]
    public void The_preset_is_named_by_what_is_shown()
    {
        Assert.Equal(FeaturePreset.All, PluginFeatures.Preset(PluginFeatures.All.ToHashSet()));
        Assert.Equal(FeaturePreset.Simple, PluginFeatures.Preset(PluginFeatures.Simple.ToHashSet()));
        Assert.Equal(FeaturePreset.Custom, PluginFeatures.Preset(new HashSet<PluginFeature> { PluginFeature.LiveValues }));
    }

    [Fact]
    public void Settings_of_an_older_version_show_every_feature()
    {
        var folder = PluginSettings.Folder;
        PluginSettings.Folder = Directory.CreateTempSubdirectory("opcuaaml-features-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(PluginSettings.Folder, "settings.json"), "{ \"DebugLogging\": true, \"HiddenFeatures\": null }");
            var settings = PluginSettings.Load(out _);
            Assert.Empty(settings.HiddenFeatures);

            settings.HiddenFeatures = ["Modeler"];
            settings.Save();
            Assert.Equal(["Modeler"], PluginSettings.Load(out _).HiddenFeatures);
        }
        finally { PluginSettings.Folder = folder; }
    }

    // ── the plugin hides what is off ─────────────────────────────────────

    /// <summary>Runs <paramref name="body"/> with a plugin; every feature is shown again afterwards, as the tests share their settings.</summary>
    private static void WithPlugin(Func<OpcUaPlugin, Task> body) => OnUiThread(async () =>
    {
        var plugin = new OpcUaPlugin();
        try { await body(plugin); }
        finally { plugin.SetFeatures(PluginFeatures.All.ToHashSet()); }
    });

    private static readonly string[] HiddenInSimple =
    [
        "CheckTab", "DiagramTab", "ModelerTab", "ImportButton", "ExportButton", "InstanceButton", "AlarmButton", "CheckButton",
        "NamespacesMoreButton", "NamespaceArea", "ServerTypesButton", "MirrorButton", "TakeBand", "ServeBand", "SelectionPane",
        "BindModelButton", "WriteModelButton", "WriteButton", "CallButton", "PreviewButton", "CheckServerButton", "EventsTab",
    ];

    private static readonly string[] ShownInSimple =
    [
        "ConnectButton", "PracticePlantButton", "BindButton", "LiveButton", "WatchButton", "UnwatchButton", "ServerMoreButton",
        "SnapshotButton", "SaveWatchButton", "WatchTab", "SettingsMenuButton", "LogPane", "AddressTree", "NodePane",
    ];

    private static Visibility VisibilityOf(OpcUaPlugin plugin, string name) => ((FrameworkElement)plugin.FindName(name)).Visibility;

    [Fact]
    public void Simple_hides_what_it_does_not_need_and_keeps_the_rest()
    {
        string[] notHidden = [], notShown = [];
        string header = "";
        WithPlugin(plugin =>
        {
            plugin.SetFeatures(PluginFeatures.Simple);
            notHidden = HiddenInSimple.Where(n => VisibilityOf(plugin, n) == Visibility.Visible).ToArray();
            notShown = ShownInSimple.Where(n => VisibilityOf(plugin, n) != Visibility.Visible).ToArray();
            header = (string)plugin.NamespacesTab.Header;
            return Task.CompletedTask;
        });

        Assert.Empty(notHidden);
        Assert.Empty(notShown);
        Assert.Equal("Log", header);
    }

    [Fact]
    public void All_shows_everything_again()
    {
        string[] notShown = [];
        string header = "";
        WithPlugin(plugin =>
        {
            plugin.SetFeatures(PluginFeatures.Simple);
            plugin.SetFeatures(PluginFeatures.All.ToHashSet());
            notShown = HiddenInSimple.Concat(ShownInSimple).Where(n => VisibilityOf(plugin, n) != Visibility.Visible).ToArray();
            header = (string)plugin.NamespacesTab.Header;
            return Task.CompletedTask;
        });

        Assert.Empty(notShown);
        Assert.Equal("Namespaces", header);
    }

    /// <summary>A separator first, last or beside another among what is shown.</summary>
    private static bool Dangling(IEnumerable<object> items)
    {
        var shown = items.OfType<FrameworkElement>().Where(e => e.Visibility == Visibility.Visible).ToList();
        if (shown.Count == 0) return false;
        if (shown[0] is Separator || shown[^1] is Separator) return true;
        return shown.Zip(shown.Skip(1)).Any(p => p.First is Separator && p.Second is Separator);
    }

    [Fact]
    public void No_separator_stands_alone()
    {
        var dangling = new List<string>();
        WithPlugin(plugin =>
        {
            foreach (var preset in new[] { PluginFeatures.Simple, new HashSet<PluginFeature> { PluginFeature.Check }, PluginFeatures.All.ToHashSet() })
            {
                plugin.SetFeatures(preset);
                if (Dangling(((Panel)plugin.ImportButton.Parent).Children.Cast<object>())) dangling.Add("Namespaces row " + string.Join(",", preset));
                if (Dangling(((Panel)plugin.BindButton.Parent).Children.Cast<object>())) dangling.Add("Server row " + string.Join(",", preset));
                if (Dangling(plugin.ServerMoreMenu.Items.Cast<object>())) dangling.Add("Server More " + string.Join(",", preset));
                if (Dangling(plugin.NamespacesMoreMenu.Items.Cast<object>())) dangling.Add("Namespaces More " + string.Join(",", preset));
            }
            return Task.CompletedTask;
        });

        Assert.Empty(dangling);
    }

    [Fact]
    public void The_choice_is_kept_for_the_next_time()
    {
        bool diagram = true, live = false;
        WithPlugin(plugin =>
        {
            plugin.SetFeatures(PluginFeatures.Simple);
            var next = new OpcUaPlugin();
            diagram = next.Shown(PluginFeature.Diagram);
            live = next.Shown(PluginFeature.LiveValues);
            return Task.CompletedTask;
        });

        Assert.False(diagram);
        Assert.True(live);
    }

    [Fact]
    public void A_hidden_tab_that_was_selected_gives_way_to_the_server_tab()
    {
        bool server = false;
        WithPlugin(plugin =>
        {
            plugin.DiagramTab.IsSelected = true;
            plugin.SetFeatures(PluginFeatures.Simple);
            server = plugin.ServerTab.IsSelected;
            return Task.CompletedTask;
        });

        Assert.True(server);
    }

    [Fact]
    public void A_descriptor_shows_the_check_tab_where_its_findings_go()
    {
        Visibility tab = Visibility.Collapsed, button = Visibility.Visible;
        WithPlugin(plugin =>
        {
            plugin.SetFeatures(new HashSet<PluginFeature> { PluginFeature.Descriptor });
            tab = plugin.CheckTab.Visibility;
            button = plugin.CheckButton.Visibility;
            return Task.CompletedTask;
        });

        Assert.Equal(Visibility.Visible, tab);
        Assert.Equal(Visibility.Collapsed, button);
    }

    [Fact]
    public void A_command_leading_to_a_hidden_tab_says_how_to_show_it()
    {
        bool went = true, modeler = true;
        string status = "";
        WithPlugin(plugin =>
        {
            plugin.SetFeatures(PluginFeatures.Simple);
            went = plugin.GoTo(plugin.ModelerTab, PluginFeature.Modeler);
            modeler = plugin.ModelerTab.IsSelected;
            status = plugin.StatusText.Text;
            return Task.CompletedTask;
        });

        Assert.False(went);
        Assert.False(modeler);
        Assert.Equal("Turn on 'Modeler' under Features first.", status);
    }

    [Fact]
    public void With_events_hidden_none_are_received_after_connecting()
    {
        bool receiving = true;
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-features-pki-").FullName;
        try
        {
            WithPlugin(async plugin =>
            {
                var window = new Window { Content = plugin, Width = 900, Height = 700, ShowInTaskbar = false, Left = -4000 };
                window.Show();
                try
                {
                    plugin.SetFeatures(PluginFeatures.Simple);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await OpcUaAml.Server.UaClient.ConnectAsync(new OpcUaAml.Server.UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(client, url);
                    await Task.Delay(500);
                    receiving = plugin.ReceivingEvents;
                }
                finally
                {
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }

        Assert.False(receiving);
    }

    // ── the window ───────────────────────────────────────────────────────

    [Fact]
    public void Simple_in_the_window_ticks_two_and_applies_them_at_once()
    {
        PluginFeature[] ticked = [];
        IReadOnlySet<PluginFeature>? applied = null;
        FeaturePreset preset = FeaturePreset.All;
        OnUiThread(() =>
        {
            var window = new FeaturesWindow(PluginFeatures.All.ToHashSet(), s => applied = s);
            window.Choose(FeaturePreset.Simple);
            ticked = window.Boxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key).Order().ToArray();
            preset = window.Preset;
            return Task.CompletedTask;
        });

        Assert.Equal([PluginFeature.LiveValues, PluginFeature.Watch], ticked);
        Assert.True(applied!.SetEquals(PluginFeatures.Simple));
        Assert.Equal(FeaturePreset.Simple, preset);
    }

    [Fact]
    public void Ticking_one_more_makes_it_custom()
    {
        IReadOnlySet<PluginFeature>? applied = null;
        bool custom = false;
        OnUiThread(() =>
        {
            var window = new FeaturesWindow(PluginFeatures.Simple, s => applied = s);
            window.Boxes[PluginFeature.BindModel].IsChecked = true;
            custom = window.CustomButton.IsChecked == true && window.Preset == FeaturePreset.Custom;
            return Task.CompletedTask;
        });

        Assert.True(custom);
        Assert.Contains(PluginFeature.BindModel, applied!);
        Assert.Equal(3, applied!.Count);
    }

    // Cleanup 2026-12-01 (feature-switches M8): Custom chosen while the ticks are a preset showed Custom beside them;
    // it only names what the ticks give, so the preset they give stays chosen.
    [Fact]
    public void Custom_cannot_be_chosen_while_the_ticks_are_a_preset()
    {
        (bool Custom, bool Simple) seen = (true, false);
        OnUiThread(() =>
        {
            var window = new FeaturesWindow(PluginFeatures.Simple, _ => { });
            window.CustomButton.IsChecked = true;
            seen = (window.CustomButton.IsChecked == true, window.SimpleButton.IsChecked == true);
            return Task.CompletedTask;
        });

        Assert.Equal((false, true), seen);
    }

    [Fact]
    public void All_ticks_every_box()
    {
        bool every = false;
        OnUiThread(() =>
        {
            var window = new FeaturesWindow(PluginFeatures.Simple, _ => { });
            window.Choose(FeaturePreset.All);
            every = window.Boxes.Values.All(b => b.IsChecked == true) && window.AllButton.IsChecked == true;
            return Task.CompletedTask;
        });

        Assert.True(every);
    }

    [Fact]
    public void The_link_in_the_status_bar_opens_the_window_and_the_plugin_follows()
    {
        bool opened = false, diagram = true;
        WithPlugin(async plugin =>
        {
            plugin.ShowFeatures = w =>
            {
                opened = true;
                w.Choose(FeaturePreset.Simple);
                return Task.CompletedTask;
            };
            await plugin.ShowFeaturesAsync();
            diagram = plugin.Shown(PluginFeature.Diagram);
        });

        Assert.True(opened);
        Assert.False(diagram);
    }

    [Fact]
    public void The_window_speaks_German_in_German()
    {
        string title = "", simple = "", custom = "";
        var german = L.German;
        try
        {
            OnUiThread(() =>
            {
                L.German = true;
                var window = new FeaturesWindow(PluginFeatures.All.ToHashSet(), _ => { });
                (title, simple, custom) = (window.Title, (string)window.SimpleButton.Content, (string)window.CustomButton.Content);
                return Task.CompletedTask;
            });
        }
        finally { L.German = german; }

        Assert.Equal(("Funktionen auswählen", "Einfach", "Eigene"), (title, simple, custom));
    }

    // ── review 2026-11-26 ────────────────────────────────────────────────

    /// <summary>A plugin connected to the practice plant, for <paramref name="body"/>.</summary>
    private static void WithPlant(Func<OpcUaPlugin, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-features-pki-").FullName;
        try
        {
            WithPlugin(async plugin =>
            {
                var window = new Window { Content = plugin, Width = 900, Height = 700, ShowInTaskbar = false, Left = -4000 };
                window.Show();
                try
                {
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await OpcUaAml.Server.UaClient.ConnectAsync(new OpcUaAml.Server.UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(client, url);
                    await plugin.LoadRootAsync();
                    await body(plugin);
                }
                finally
                {
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    // Review: in Simple every node kept its box and its menu to take it, with nothing to take it with.
    [Fact]
    public void Without_taking_nodes_the_tree_offers_no_box_and_no_menu_to_take()
    {
        Visibility simple = Visibility.Visible, all = Visibility.Collapsed;
        string[] entries = ["x"];
        string hint = "";
        WithPlant(plugin =>
        {
            plugin.SetFeatures(PluginFeatures.Simple);
            var mps = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is OpcUaAml.Server.UaBrowseItem { DisplayName: "MPS500" });
            var box = ((StackPanel)mps.Header).Children.OfType<CheckBox>().First();
            simple = box.Visibility;
            plugin.PrepareNodeMenu(mps.ContextMenu!, ((OpcUaAml.Server.UaBrowseItem)mps.Tag).Address);
            entries = mps.ContextMenu!.Items.OfType<MenuItem>().Where(m => m.Visibility == Visibility.Visible).Select(m => (string)m.Header).ToArray();
            hint = plugin.AddressHint.Text;
            plugin.SetFeatures(PluginFeatures.All.ToHashSet());
            all = box.Visibility;
            return Task.CompletedTask;
        });

        Assert.Equal(Visibility.Collapsed, simple);
        Assert.Empty(entries);
        Assert.DoesNotContain("check the parts to take", hint);
        Assert.Equal(Visibility.Visible, all);
    }

    // Review: a NodeSet dropped on the plugin was imported with the namespaces hidden.
    [Fact]
    public void Without_namespaces_a_dropped_NodeSet_is_not_imported()
    {
        bool simple = true, all = false;
        WithPlugin(plugin =>
        {
            plugin.DocumentLoaded(Aml.Engine.CAEX.CAEXDocument.New_CAEXDocument(Aml.Engine.CAEX.CAEXDocument.CAEXSchema.CAEX3_0));
            plugin.SetFeatures(PluginFeatures.Simple);
            simple = plugin.CanImport;
            plugin.SetFeatures(PluginFeatures.All.ToHashSet());
            all = plugin.CanImport;
            return Task.CompletedTask;
        });

        Assert.False(simple);
        Assert.True(all);
    }

    // Review: Receive events behind More came back with the setting, its More button did not.
    [Fact]
    public void Receive_events_brings_its_More_button_along()
    {
        Visibility before = Visibility.Visible, after = Visibility.Collapsed;
        WithPlugin(plugin =>
        {
            try
            {
                plugin.ReceiveEventsToggle.IsChecked = true;
                plugin.SetFeatures(new HashSet<PluginFeature> { PluginFeature.Events });
                before = plugin.ServerMoreButton.Visibility;
                plugin.ReceiveEventsToggle.IsChecked = false;
                after = plugin.ServerMoreButton.Visibility;
            }
            finally { plugin.ReceiveEventsToggle.IsChecked = true; }
            return Task.CompletedTask;
        });

        Assert.Equal(Visibility.Collapsed, before);
        Assert.Equal(Visibility.Visible, after);
    }

    // ── lessons ──────────────────────────────────────────────────────────

    [Fact]
    public void A_lesson_that_needs_a_hidden_feature_asks_and_yes_shows_it()
    {
        string? asked = null, lesson = null;
        bool namespaces = false;
        WithPlugin(plugin =>
        {
            plugin.SetFeatures(PluginFeatures.Simple);
            plugin.AskShowFeatures = text => { asked = text; return true; };
            plugin.StartLesson("models");
            lesson = plugin.LessonId;
            namespaces = plugin.Shown(PluginFeature.Namespaces);
            return Task.CompletedTask;
        });

        Assert.Equal("This lesson needs Namespaces (import NodeSets, instances, Cloud Library, companion specs), Diagram. Turn them on?", asked);
        Assert.Equal("models", lesson);
        Assert.True(namespaces);
    }

    [Fact]
    public void No_keeps_the_lesson_closed_and_says_why()
    {
        string? lesson = "x";
        string status = "";
        bool namespaces = true;
        WithPlugin(plugin =>
        {
            plugin.SetFeatures(PluginFeatures.Simple);
            plugin.AskShowFeatures = _ => false;
            plugin.StartLesson("models");
            lesson = plugin.LessonId;
            namespaces = plugin.Shown(PluginFeature.Namespaces);
            status = plugin.StatusText.Text;
            return Task.CompletedTask;
        });

        Assert.Null(lesson);
        Assert.False(namespaces);
        Assert.StartsWith("The lesson needs Namespaces", status);
        Assert.EndsWith("; it did not start.", status);
    }

    [Fact]
    public void A_lesson_with_all_it_needs_shown_does_not_ask()
    {
        var asked = false;
        string? lesson = null;
        WithPlugin(plugin =>
        {
            plugin.AskShowFeatures = _ => { asked = true; return true; };
            plugin.StartLesson("plant");
            lesson = plugin.LessonId;
            return Task.CompletedTask;
        });

        Assert.False(asked);
        Assert.Equal("plant", lesson);
    }

    [Fact]
    public void Every_control_a_feature_names_is_in_the_plugin()
    {
        var missing = new List<string>();
        OnUiThread(() =>
        {
            var plugin = new OpcUaPlugin();
            missing = PluginFeatures.Controls.SelectMany(c => c.Value).Where(name => plugin.FindName(name) is not FrameworkElement).ToList();
            return Task.CompletedTask;
        });

        Assert.Empty(missing);
    }
}
