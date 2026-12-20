using System.IO;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Settings › Takt der Live-Werte: 100, 250 or 500 ms; anything else in the file is 500.</summary>
public class LiveIntervalSettingTests
{
    [Fact]
    public void The_interval_is_500_ms_for_a_new_installation_and_a_file_without_it()
    {
        Assert.Equal(500, new PluginSettings().LiveIntervalMs);
        File.WriteAllText(PluginSettings.FilePath, """{ "SaveAfterImport": true }""");
        try { Assert.Equal(500, PluginSettings.Load(out _).LiveIntervalMs); }
        finally { File.Delete(PluginSettings.FilePath); }
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(250, 250)]
    [InlineData(500, 500)]
    [InlineData(0, 500)]
    [InlineData(-5, 500)]
    [InlineData(50, 500)]
    [InlineData(300, 500)]
    [InlineData(1000, 500)]
    public void Only_100_250_and_500_are_taken_from_the_file(int written, int read)
    {
        File.WriteAllText(PluginSettings.FilePath, "{ \"LiveIntervalMs\": " + written + " }");
        try { Assert.Equal(read, PluginSettings.Load(out _).LiveIntervalMs); }
        finally { File.Delete(PluginSettings.FilePath); }
    }

    [Fact]
    public void The_interval_survives_a_save_and_the_menu_shows_and_changes_it()
    {
        new PluginSettings { LiveIntervalMs = 250 }.Save();
        try
        {
            Assert.Equal(250, PluginSettings.Load(out _).LiveIntervalMs);
            bool[] shown = null!;
            OnUiThread(() =>
            {
                var plugin = new OpcUaPlugin();
                shown = new[] { plugin.LiveInterval100.IsChecked == true, plugin.LiveInterval250.IsChecked == true, plugin.LiveInterval500.IsChecked == true };
                plugin.LiveInterval100.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                return Task.CompletedTask;
            });
            Assert.Equal(new[] { false, true, false }, shown);
            Assert.Equal(100, PluginSettings.Load(out _).LiveIntervalMs);
        }
        finally { File.Delete(PluginSettings.FilePath); }
    }
}
