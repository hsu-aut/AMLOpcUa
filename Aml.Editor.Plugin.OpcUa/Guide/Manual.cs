// Where the user manual is: on GitHub, beside the code, in English, at the tag of
// the version installed, so it describes what this version does. Who installs the
// plugin from the PlugIn Manager never sees the repository, so the "?" popups and
// the status bar lead there. German readers start with the short guide in German,
// which leads into the manual. Without a network the copy the package carries
// (docs beside the plugin: the manual, the Kurzanleitung, the security and servers
// pages, the manual's stills) is shown in Explorer, the file selected: Markdown is
// plain text that any editor opens, and no renderer has to ship with the plugin.

using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using Aml.Editor.Plugin.OpcUa.Diagnostics;

namespace Aml.Editor.Plugin.OpcUa.Guide;

internal static class Manual
{
    private static string Version => typeof(Manual).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static string Docs => $"https://github.com/hsu-aut/AMLOpcUa/blob/v{Version}/docs/";

    public static string Url => Docs + "manual.md";

    /// <summary>The copy of the docs the package carries, beside the plugin.</summary>
    public static string LocalFolder => Path.Combine(Path.GetDirectoryName(typeof(Manual).Assembly.Location) ?? AppContext.BaseDirectory, "docs");

    /// <summary>A section of the manual, by the anchor GitHub gives its heading.</summary>
    public static string At(string section) => $"{Url}#{section}";

    /// <summary>Where a reader starts: the manual, or for German readers the short guide.</summary>
    public static string Start(bool german) => german ? Docs + "kurzanleitung.md" : Url;

    /// <summary>What to open for <paramref name="url"/>: the page online, else the file of the local copy (sections are not kept).</summary>
    internal static string Target(string url, bool online)
    {
        if (online || !url.StartsWith(Docs, StringComparison.Ordinal)) return url;
        var file = url[Docs.Length..].Split('#')[0];
        return Path.Combine(LocalFolder, file);
    }

    /// <summary>Opens <paramref name="url"/> in the browser, or offline the local copy; a failure goes to the log, never to the editor.</summary>
    public static void Open(string url) => OpenTarget(Target(url, NetworkInterface.GetIsNetworkAvailable()));

    /// <summary>The copy on this computer, whatever the network: Settings › Manual on this computer.</summary>
    public static void OpenLocal(bool german) => OpenTarget(Target(Start(german), online: false));

    private static void OpenTarget(string target)
    {
        try
        {
            if (target.StartsWith("http", StringComparison.Ordinal))
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            else if (File.Exists(target))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
            else
                PluginLog.Warn($"The manual is not beside the plugin ({target}); it is at {Url}.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            PluginLog.Warn($"The manual could not be opened ({target}): {ex.Message}");
        }
    }
}
