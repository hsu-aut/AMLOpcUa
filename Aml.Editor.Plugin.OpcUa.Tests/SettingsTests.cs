using System.IO;
using System.Runtime.CompilerServices;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;

// Tests switch process wide state (the language, the settings folder) and
// create plugin views on threads of their own; one after another they cannot
// see each other's switches.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PluginTests;

/// <summary>Every plugin a test creates keeps its settings in a folder of the tests, not in the user's.</summary>
internal static class TestSettingsFolder
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        PluginSettings.Folder = Directory.CreateTempSubdirectory("opcuaaml-plugin-settings-").FullName;
        // What the tests write into practice plants is not the user's to keep.
        OpcUaAml.Server.WriteAudit.DefaultFolder = Directory.CreateTempSubdirectory("opcuaaml-plugin-audit-").FullName;
        // Nor is the log: the user's editor writes %LOCALAPPDATA%\AMLOpcUa\logs.
        PluginLog.LogDirectory = Directory.CreateTempSubdirectory("opcuaaml-plugin-logs-").FullName;
        // Connections without security to the tests' plants connect without a window; SafeWritingPluginTests asks.
        OpcUaPlugin.UnsecuredAnswer = _ => true;
    }
}

public class SettingsTests
{
    private static void OnUiThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    [Fact]
    public void The_tests_do_not_touch_the_users_settings()
    {
        var users = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMLOpcUa");
        Assert.NotEqual(users, PluginSettings.Folder);
    }

    [Fact]
    public void The_tests_do_not_touch_the_users_write_log()
    {
        Assert.NotEqual(OpcUaAml.Server.WriteAudit.UserFolder, OpcUaAml.Server.WriteAudit.DefaultFolder);
    }

    // Editor campaign 06 (2026-12-04): the plugin tests wrote into the log the user's editor writes,
    // %LOCALAPPDATA%\AMLOpcUa\logs\opcua-plugin-debug.log.
    [Fact]
    public void The_tests_do_not_touch_the_users_log()
    {
        var users = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "logs");

        PluginLog.Init();
        PluginLog.Info("a line of the tests");

        Assert.NotEqual(users, PluginLog.LogDirectory, StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(PluginLog.FilePath);
        Assert.False(PluginLog.FilePath.StartsWith(users, StringComparison.OrdinalIgnoreCase), PluginLog.FilePath);
        Assert.StartsWith(Path.GetTempPath(), PluginLog.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Opening_the_plugin_keeps_save_after_import()
    {
        new PluginSettings { SaveAfterImport = true, ReplaceExistingLibraries = true }.Save();

        OnUiThread(() => _ = new OpcUaPlugin());

        var after = PluginSettings.Load(out var problem);
        Assert.Null(problem);
        Assert.True(after.SaveAfterImport);
        Assert.True(after.ReplaceExistingLibraries);
    }
}
