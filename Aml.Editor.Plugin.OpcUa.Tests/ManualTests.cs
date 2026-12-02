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
    private static string? Repository()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AMLOpcUa.sln"))) return dir.FullName;
        return null;
    }

    /// <summary>The version of the project as the package names it, a prerelease suffix too.</summary>
    private static string Version => System.Xml.Linq.XDocument.Load(Path.Combine(Repository()!, "Aml.Editor.Plugin.OpcUa", "Aml.Editor.Plugin.OpcUa.csproj"))
        .Descendants("Version").Single().Value.Trim();

    [Fact]
    public void The_manual_online_is_that_of_the_version_installed()
    {
        var reference = Manual.ReferenceFor(Version);
        Assert.Equal($"https://github.com/hsu-aut/AMLOpcUa/blob/{reference}/docs/manual.md", Manual.Url);
        Assert.Equal($"https://github.com/hsu-aut/AMLOpcUa/blob/{reference}/docs/kurzanleitung.md", Manual.Start(german: true));
    }

    // Second review 2026-12-02: a build before a release linked to a tag that does not exist.
    [Theory]
    [InlineData("0.5.3", "v0.5.3")]
    [InlineData("0.5.3+4619a8a", "v0.5.3")]
    [InlineData("0.6.0-beta.1", "main")]
    [InlineData("0.6.0-beta.1+4619a8a", "main")]
    public void A_release_links_its_tag_and_a_prerelease_the_main_branch(string version, string reference)
    {
        Assert.Equal(reference, Manual.ReferenceFor(version));
    }

    // Second review 2026-12-02: on a plant network without the internet Windows says a network is there,
    // and the manual opened as a page that never loads. GitHub is asked first, briefly.
    [Fact]
    public async Task Where_GitHub_does_not_answer_the_copy_beside_the_plugin_is_opened()
    {
        var probe = Manual.Probe;
        try
        {
            Manual.Probe = () => Task.FromResult(false);
            Manual.ForgetReachability();
            Assert.Equal(Path.Combine(Manual.LocalFolder, "manual.md"), await Manual.ResolveAsync(Manual.At("connect")));

            Manual.Probe = () => Task.FromResult(true);
            Manual.ForgetReachability();
            Assert.Equal(Manual.At("connect"), await Manual.ResolveAsync(Manual.At("connect")));
        }
        finally
        {
            Manual.Probe = probe;
            Manual.ForgetReachability();
        }
    }

    [Fact]
    public async Task A_server_that_takes_too_long_counts_as_not_reachable()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            // Takes the connection and never answers.
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var watch = System.Diagnostics.Stopwatch.StartNew();

            var reachable = await Manual.ProbeAsync(new Uri($"http://127.0.0.1:{port}/"), TimeSpan.FromMilliseconds(500));

            Assert.False(reachable);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task A_server_that_answers_counts_as_reachable()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            await stream.ReadAsync(buffer);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
        });
        try
        {
            Assert.True(await Manual.ProbeAsync(new Uri($"http://127.0.0.1:{port}/"), TimeSpan.FromSeconds(5)));
            await serving;
        }
        finally { listener.Stop(); }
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
        var repository = Repository();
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
