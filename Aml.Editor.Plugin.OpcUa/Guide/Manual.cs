// Where the user manual is: on GitHub, beside the code, in English, at the tag of
// the version installed, so it describes what this version does; a prerelease has
// no tag yet and links the main branch. Who installs the plugin from the PlugIn
// Manager never sees the repository, so the "?" popups and the status bar lead
// there. German readers start with the short guide in German, which leads into the
// manual. Where GitHub does not answer (no network, or a plant network without the
// internet, where Windows still reports a network) the copy the package carries
// (docs beside the plugin: the manual, the Kurzanleitung, the security and servers
// pages, the manual's stills) is shown in Explorer, the file selected: Markdown is
// plain text that any editor opens, and no renderer has to ship with the plugin.
// GitHub is asked once per session, off the UI thread, for at most 1.5 seconds.

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Reflection;
using Aml.Editor.Plugin.OpcUa.Diagnostics;

namespace Aml.Editor.Plugin.OpcUa.Guide;

internal static class Manual
{
    /// <summary>The version as built, with a prerelease suffix ("0.6.0-beta.1"); the build's commit after "+" left off.</summary>
    private static string Version =>
        typeof(Manual).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(Manual).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>The tag of a release ("v0.5.3"); a prerelease has none yet, so the main branch.</summary>
    internal static string ReferenceFor(string version)
    {
        var plain = version.Split('+')[0];
        return plain.Contains('-') ? "main" : "v" + plain;
    }

    private static string Docs => $"https://github.com/hsu-aut/AMLOpcUa/blob/{ReferenceFor(Version)}/docs/";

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

    /// <summary>Whether GitHub answers; replaced by tests.</summary>
    internal static Func<Task<bool>> Probe { get; set; } = () => ProbeAsync(new Uri("https://github.com/"), TimeSpan.FromMilliseconds(1500));

    private static Task<bool>? _reachable;
    private static readonly object Gate = new();

    /// <summary>For tests: asks again on the next opening.</summary>
    internal static void ForgetReachability() { lock (Gate) _reachable = null; }

    /// <summary>Whether <paramref name="address"/> answers a HEAD within <paramref name="time"/>; any answer counts.</summary>
    internal static async Task<bool> ProbeAsync(Uri address, TimeSpan time)
    {
        if (!NetworkInterface.GetIsNetworkAvailable()) return false;
        try
        {
            using var http = new HttpClient { Timeout = time };
            using var request = new HttpRequestMessage(HttpMethod.Head, address);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            return false;
        }
    }

    /// <summary>What to open for <paramref name="url"/>: the page where GitHub answers, else the local copy. Off the UI thread.</summary>
    internal static async Task<string> ResolveAsync(string url)
    {
        Task<bool> reachable;
        lock (Gate) reachable = _reachable ??= Task.Run(() => Probe());
        var online = await reachable.ConfigureAwait(false);
        if (!online) PluginLog.Info("GitHub does not answer; the manual is opened from the copy beside the plugin.");
        return Target(url, online);
    }

    /// <summary>Opens <paramref name="url"/> in the browser, or the local copy where GitHub does not answer; a failure goes to the log, never to the editor.</summary>
    public static void Open(string url) => _ = OpenAsync(url);

    private static async Task OpenAsync(string url)
    {
        try { OpenTarget(await ResolveAsync(url).ConfigureAwait(false)); }
        catch (Exception ex) { PluginLog.Warn($"The manual could not be opened: {ex.Message}"); }
    }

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
