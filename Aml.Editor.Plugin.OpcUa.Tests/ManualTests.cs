using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Aml.Editor.Plugin.OpcUa.Guide;

namespace PluginTests;

/// <summary>
/// The manual matches the version installed and is there without a network (P6, 2026-12-02): the
/// button opened the manual of the main branch, which may describe what this version does not have,
/// and offline nothing.
/// </summary>
public class ManualTests
{
    private static string Version => typeof(Aml.Editor.Plugin.OpcUa.OpcUaPlugin).Assembly.GetName().Version!.ToString(3);

    [Fact]
    public void The_manual_online_is_that_of_the_version_installed()
    {
        Assert.Equal($"https://github.com/hsu-aut/AMLOpcUa/blob/v{Version}/docs/manual.md", Manual.Url);
        Assert.Equal($"https://github.com/hsu-aut/AMLOpcUa/blob/v{Version}/docs/kurzanleitung.md", Manual.Start(german: true));
    }

    [Fact]
    public void Offline_the_copy_beside_the_plugin_is_opened()
    {
        Assert.Equal(Path.Combine(Manual.LocalFolder, "manual.md"), Manual.Target(Manual.At("connect"), online: false));
        Assert.Equal(Path.Combine(Manual.LocalFolder, "kurzanleitung.md"), Manual.Target(Manual.Start(german: true), online: false));
        Assert.Equal(Manual.At("connect"), Manual.Target(Manual.At("connect"), online: true));
    }

    [Fact]
    public void The_copy_beside_the_plugin_is_built_with_it()
    {
        foreach (var name in new[] { "manual.md", "kurzanleitung.md", "security.md", "servers.md" })
            Assert.True(File.Exists(Path.Combine(Manual.LocalFolder, name)), name);
    }

    [Fact]
    public void The_package_carries_the_manual_and_its_pictures()
    {
        string? repository = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AMLOpcUa.sln"))) { repository = dir.FullName; break; }
        var package = Directory.GetFiles(Path.Combine(repository!, "build", "Plugins", "Aml.Editor.Plugin.OpcUa"), $"Aml.Editor.Plugin.OpcUa.{Version}.nupkg", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        using var zip = ZipFile.OpenRead(package);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        const string root = "lib/net8.0-windows7.0/docs/";
        foreach (var name in new[] { "manual.md", "kurzanleitung.md", "security.md", "servers.md" })
            Assert.Contains(root + name, names);
        // The stills the manual shows travel with it; the animations stay online (they would double the package).
        var pictures = Regex.Matches(File.ReadAllText(Path.Combine(repository!, "docs", "manual.md")), @"\]\((manual/[^)\s]+\.png)\)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(pictures);
        foreach (var picture in pictures) Assert.Contains(root + picture, names);
    }
}
