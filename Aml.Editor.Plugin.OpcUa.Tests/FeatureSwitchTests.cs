using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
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
