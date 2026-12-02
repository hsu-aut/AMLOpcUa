using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PluginTests;

/// <summary>
/// What the package ships and what it says about itself. The notices once
/// missed WebView2, the modeler and Octokit and called Aml.Engine "not
/// redistributed" while the converter carried it; the version stood in two
/// files kept by hand.
/// </summary>
public class PackageTests
{
    private static string Repository()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AMLOpcUa.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException("AMLOpcUa.sln was not found above the test folder.");
    }

    private static string ProjectVersion() =>
        XDocument.Load(Path.Combine(Repository(), "Aml.Editor.Plugin.OpcUa", "Aml.Editor.Plugin.OpcUa.csproj"))
            .Descendants("Version").Single().Value.Trim();

    /// <summary>The package the build of this version made (the plugin project packs on build).</summary>
    private static string Package()
    {
        var name = $"Aml.Editor.Plugin.OpcUa.{ProjectVersion()}.nupkg";
        var folder = Path.Combine(Repository(), "build", "Plugins", "Aml.Editor.Plugin.OpcUa");
        var found = Directory.Exists(folder)
            ? Directory.GetFiles(folder, name, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        return found ?? throw new FileNotFoundException($"{name} was not built under {folder}.");
    }

    /// <summary>File names and patterns the notices name in backticks, such as `Opc.Ua.*.dll`.</summary>
    internal static IReadOnlyList<Regex> NoticePatterns(string notices) =>
        Regex.Matches(notices, @"`([^`\s]+\.(?:dll|exe))`")
            .Select(m => new Regex("^" + Regex.Escape(m.Groups[1].Value).Replace(@"\*", "[^/]*") + "$", RegexOptions.IgnoreCase))
            .ToList();

    [Fact]
    public void Every_assembly_in_the_package_is_named_in_the_third_party_notices()
    {
        var notices = File.ReadAllText(Path.Combine(Repository(), "THIRD-PARTY-NOTICES.md"));
        var patterns = NoticePatterns(notices);

        using var zip = ZipFile.OpenRead(Package());
        var assemblies = zip.Entries
            .Where(e => e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.NotEmpty(assemblies);

        var missing = assemblies.Where(a => !patterns.Any(p => p.IsMatch(a))).ToList();
        Assert.True(missing.Count == 0, "Not named in THIRD-PARTY-NOTICES.md: " + string.Join(", ", missing));
    }

    [Fact]
    public void The_notices_name_the_modeler_and_its_bundled_libraries()
    {
        var notices = File.ReadAllText(Path.Combine(Repository(), "THIRD-PARTY-NOTICES.md"));

        using var zip = ZipFile.OpenRead(Package());
        if (zip.Entries.Any(e => e.FullName.Contains("/modeler-assets/")))
        {
            Assert.Contains("NodeSet.js", notices);
            Assert.Contains("modeler-assets", notices);
            Assert.Contains("React", notices);
            Assert.Contains("diagram-js", notices);
        }
    }

    [Fact]
    public void The_notices_do_not_call_a_shipped_assembly_not_redistributed()
    {
        var notices = File.ReadAllText(Path.Combine(Repository(), "THIRD-PARTY-NOTICES.md"));
        var section = notices.Split("## ").FirstOrDefault(s => s.Contains("not redistributed", StringComparison.OrdinalIgnoreCase)) ?? "";

        using var zip = ZipFile.OpenRead(Package());
        foreach (var name in zip.Entries.Select(e => e.Name).Where(n => n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Distinct())
        {
            var bare = Path.GetFileNameWithoutExtension(name);
            Assert.False(Regex.IsMatch(section, @"(?<![\w.])" + Regex.Escape(bare) + @"(?![\w.])"),
                $"{name} is in the package but listed as not redistributed.");
        }
    }

    [Fact]
    public void The_editor_metadata_carries_the_version_of_the_project()
    {
        var metadata = XDocument.Load(Path.Combine(Repository(), "Aml.Editor.Plugin.OpcUa", "Metadata.xml"));

        Assert.Equal(ProjectVersion(), metadata.Root!.Element("Version")!.Value.Trim());
    }

    [Fact]
    public void The_plugin_assembly_carries_the_version_of_the_project()
    {
        var version = typeof(Aml.Editor.Plugin.OpcUa.OpcUaPlugin).Assembly.GetName().Version!;

        // A prerelease ("0.6.0-beta.1") carries its numbers in the assembly version (second review 2026-12-02).
        Assert.Equal(Version.Parse(ProjectVersion().Split('-', '+')[0]), new Version(version.Major, version.Minor, version.Build));
    }
}
