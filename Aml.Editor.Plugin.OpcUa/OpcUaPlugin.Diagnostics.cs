// Settings › Save diagnostics…: one zip for support (DiagnosticsPackage); Manual on
// this computer, the copy the package carries; the plugin's version at the end of
// the Settings menu.

using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Microsoft.Win32;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>For tests: answers where to save the diagnostics; null cancels.</summary>
    internal Func<string?>? AskDiagnosticsPath { get; set; }

    /// <summary>The servers connected as support sees them: address and security, no user.</summary>
    internal IReadOnlyList<string> DiagnosticEndpoints() =>
        _connections.Select(c => c.Client.Secured
            ? $"{c.Url} (secured, {c.Client.ChannelMode} {c.Client.SecurityPolicy}, server {c.Client.ServerUri})"
            : $"{c.Url} (not secured, server {c.Client.ServerUri})").ToList();

    private void DiagnosticsButton_Click(object sender, RoutedEventArgs e) => SaveDiagnostics();

    private void LocalManual_Click(object sender, RoutedEventArgs e) => Guide.Manual.OpenLocal(L.German);

    internal void SaveDiagnostics()
    {
        var path = AskDiagnosticsPath != null ? AskDiagnosticsPath() : AskForDiagnosticsPath();
        if (path == null) return;
        try
        {
            var facts = DiagnosticsPackage.Gather(DiagnosticEndpoints());
            PluginLog.Info($"Saving diagnostics to {path}: {facts}.");
            DiagnosticsPackage.Write(path, facts, PluginLog.LogDirectory, PluginSettings.FilePath);
            SetStatus(L.T("Saved the diagnostics to {0}: the logs, the settings without user names, the versions and the servers connected. Nothing was sent.", path));
        }
        // A path Windows does not take (a character it refuses, a device name) is said too (second review 2026-12-02).
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            PluginLog.Error("Saving the diagnostics failed", ex);
            SetStatus(L.T("Saving the diagnostics failed: {0}", ex.Message));
        }
    }

    private string? AskForDiagnosticsPath()
    {
        var dialog = new SaveFileDialog
        {
            Title = L.T("Save diagnostics"),
            Filter = L.T("Zip archive (*.zip)|*.zip"),
            FileName = $"AMLOpcUa-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
        };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }
}
