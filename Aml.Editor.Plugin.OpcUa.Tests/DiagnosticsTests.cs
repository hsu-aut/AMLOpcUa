using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Aml.Editor.Plugin.OpcUa.Diagnostics;

namespace PluginTests;

/// <summary>
/// What support needs from a computer (P6, 2026-12-02): the plugin's log where Windows keeps an
/// application's files, old logs cleaned up, and one zip with logs, settings without names,
/// versions and the servers connected.
/// </summary>
public class DiagnosticsTests
{
    [Fact]
    public void The_log_lies_with_the_plugin_s_other_files_not_in_TEMP()
    {
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "logs");

        Assert.Equal(expected, PluginLog.UserDirectory);
    }

    [Fact]
    public void Old_logs_are_deleted_and_at_most_ten_kept()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-logs-").FullName;
        try
        {
            var now = new DateTime(2026, 12, 2, 12, 0, 0);
            string Archive(int daysAgo, int n)
            {
                var path = Path.Combine(folder, $"opcua-plugin-debug.202611{n:D2}-000000-000.log");
                File.WriteAllText(path, "x");
                File.SetLastWriteTime(path, now.AddDays(-daysAgo));
                return path;
            }
            var old = Archive(40, 0);
            var recent = Enumerable.Range(1, 12).Select(n => Archive(n, n)).ToList();
            var active = Path.Combine(folder, "opcua-plugin-debug.log");
            File.WriteAllText(active, "x");
            File.SetLastWriteTime(active, now.AddDays(-60));
            var other = Path.Combine(folder, "notes.txt");
            File.WriteAllText(other, "x");
            File.SetLastWriteTime(other, now.AddDays(-60));

            PluginLog.Cleanup(folder, now);

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(active));
            Assert.True(File.Exists(other));
            // The ten newest archives stay, the two oldest go.
            Assert.All(recent.Take(10), p => Assert.True(File.Exists(p), p));
            Assert.All(recent.Skip(10), p => Assert.False(File.Exists(p), p));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // Second review 2026-12-02: the log of an editor beside another (opcua-plugin-debug.<process>.log)
    // stayed for ever once that editor had ended.
    [Fact]
    public void The_log_of_an_editor_that_ended_is_archived_and_one_still_running_kept()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-logs-").FullName;
        try
        {
            var now = new DateTime(2026, 12, 2, 12, 0, 0);
            string Own(int process, int daysAgo)
            {
                var path = Path.Combine(folder, $"opcua-plugin-debug.{process}.log");
                File.WriteAllText(path, "x");
                File.SetLastWriteTime(path, now.AddDays(-daysAgo));
                return path;
            }
            var running = Own(111, 1);
            var ended = Own(222, 1);
            var endedLongAgo = Own(333, 40);

            PluginLog.Cleanup(folder, now, process => process == 111);

            Assert.True(File.Exists(running));
            Assert.False(File.Exists(ended));
            Assert.False(File.Exists(endedLongAgo));
            // The ended editor's log is kept as an archive, under the archives' rules.
            Assert.Single(Directory.GetFiles(folder, "opcua-plugin-debug.20261201-*.log"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void The_settings_go_into_the_package_without_user_names()
    {
        var json = """
            {"LastEndpointUrl":"opc.tcp://plc:4840","CloudLibraryUser":"jane.doe@example.org",
             "KnownServers":[{"ServerUri":"urn:plc","Url":"opc.tcp://plc:4840","Secure":true,"User":"operator7"},{"ServerUri":"urn:b","Url":"opc.tcp://b:4840","Secure":false,"User":null}]}
            """;

        var cleaned = DiagnosticsPackage.Sanitized(json);

        Assert.DoesNotContain("jane.doe", cleaned);
        Assert.DoesNotContain("operator7", cleaned);
        var node = JsonNode.Parse(cleaned)!;
        Assert.Equal("(set)", (string?)node["CloudLibraryUser"]);
        Assert.Equal("(set)", (string?)node["KnownServers"]![0]!["User"]);
        Assert.Null((string?)node["KnownServers"]![1]!["User"]);
        Assert.Equal("opc.tcp://plc:4840", (string?)node["LastEndpointUrl"]);
    }

    [Fact]
    public void The_package_holds_logs_settings_versions_and_servers()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-diag-").FullName;
        try
        {
            var logs = Directory.CreateDirectory(Path.Combine(folder, "logs")).FullName;
            File.WriteAllText(Path.Combine(logs, "opcua-plugin-debug.log"), "the log");
            File.WriteAllText(Path.Combine(logs, "opcua-plugin-debug.20261201-101010-000.log"), "an older log");
            var settings = Path.Combine(folder, "settings.json");
            File.WriteAllText(settings, """{"CloudLibraryUser":"jane"}""");
            var zipPath = Path.Combine(folder, "diagnostics.zip");
            var facts = DiagnosticsPackage.Gather(["opc.tcp://plc:4840 (secured, SignAndEncrypt Basic256Sha256)"]);

            DiagnosticsPackage.Write(zipPath, facts, logs, settings);

            using var zip = ZipFile.OpenRead(zipPath);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("logs/opcua-plugin-debug.log", names);
            Assert.Contains("logs/opcua-plugin-debug.20261201-101010-000.log", names);
            Assert.Contains("settings.json", names);
            string Read(string name)
            {
                using var reader = new StreamReader(zip.GetEntry(name)!.Open());
                return reader.ReadToEnd();
            }
            Assert.DoesNotContain("jane", Read("settings.json"));
            var versions = Read("versions.txt");
            Assert.Contains("AMLOpcUa " + facts.PluginVersion, versions);
            Assert.Contains("OPC UA stack", versions);
            Assert.Contains(".NET", versions);
            Assert.Contains("Windows", versions);
            Assert.Contains("opc.tcp://plc:4840", Read("servers.txt"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>A list that fails when read, as a disk that fills up while writing does.</summary>
    private sealed class Failing : IReadOnlyList<string>
    {
        public string this[int index] => throw new IOException("disk full");
        public int Count => 1;
        public IEnumerator<string> GetEnumerator() => throw new IOException("disk full");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Second review 2026-12-02: a zip that failed halfway stayed behind as if it were whole.
    [Fact]
    public void A_package_that_fails_halfway_leaves_no_file()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-diag-").FullName;
        try
        {
            var zipPath = Path.Combine(folder, "diagnostics.zip");
            var facts = DiagnosticsPackage.Gather([]) with { Endpoints = new Failing() };

            Assert.Throws<IOException>(() => DiagnosticsPackage.Write(zipPath, facts, folder, null));

            Assert.Empty(Directory.GetFiles(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void The_facts_name_the_versions_of_plugin_core_stack_and_runtime()
    {
        var facts = DiagnosticsPackage.Gather([]);

        Assert.Matches(@"^\d+\.\d+\.\d+", facts.PluginVersion);
        Assert.Matches(@"^\d+\.\d+\.\d+", facts.CoreVersion);
        Assert.Matches(@"^1\.5\.", facts.StackVersion);
        Assert.Contains(Environment.Version.ToString(), facts.Runtime);
        Assert.NotEmpty(facts.Os);
        Assert.NotEmpty(facts.Editor);
    }

    [Fact]
    public void A_task_of_the_plugin_that_failed_unobserved_is_logged()
    {
        Exception? failure = null;
        try { OpcUaAml.SafeZip.Check([1, 2, 3], 1, 1); }
        catch (Exception ex) { failure = ex; }
        var lines = new List<string>();
        void Keep(string line) => lines.Add(line);
        PluginLog.OnLine += Keep;
        try
        {
            var e = new UnobservedTaskExceptionEventArgs(new AggregateException(failure!));

            PluginErrors.OnUnobserved(null, e);

            Assert.True(e.Observed);
        }
        finally { PluginLog.OnLine -= Keep; }
        Assert.Contains(lines, l => l.Contains("[ERROR]") && l.Contains("task", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Save diagnostics… and the version in the plugin.</summary>
public class DiagnosticsPluginTests
{
    // Second review 2026-12-02: a path Windows does not take threw out of the command.
    [Fact]
    public void A_path_Windows_does_not_take_is_said_in_the_status_line()
    {
        string status = "";
        LessonHarness.OnUiThread(() =>
        {
            var plugin = new Aml.Editor.Plugin.OpcUa.OpcUaPlugin { AskDiagnosticsPath = () => "C:\\diag\0nostics.zip" };
            plugin.SaveDiagnostics();
            status = plugin.StatusText.Text;
            return Task.CompletedTask;
        });

        Assert.StartsWith("Saving the diagnostics failed:", status);
    }

    [Fact]
    public void Save_diagnostics_writes_the_zip_and_the_settings_menu_names_the_version()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-diag-plugin-").FullName;
        var settingsFolder = PluginSettings.Folder;
        PluginSettings.Folder = folder;
        string status = "", version = "";
        var zipPath = Path.Combine(folder, "diagnostics.zip");
        try
        {
            LessonHarness.OnUiThread(() =>
            {
                var plugin = new Aml.Editor.Plugin.OpcUa.OpcUaPlugin { AskDiagnosticsPath = () => zipPath };
                version = (string)plugin.VersionItem.Header;
                plugin.SaveDiagnostics();
                status = plugin.StatusText.Text;
                return Task.CompletedTask;
            });
        }
        finally { PluginSettings.Folder = settingsFolder; }
        try
        {
            using (var zip = ZipFile.OpenRead(zipPath))
                Assert.Contains("versions.txt", zip.Entries.Select(e => e.FullName));
            Assert.StartsWith("Saved the diagnostics to", status);
            Assert.Matches(@"^AMLOpcUa version \d+\.\d+\.\d+$", version);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}

/// <summary>Files saved from a German user interface are German (P6, 2026-12-02).</summary>
public class GermanFilesTests
{
    [Fact]
    public void The_csv_of_the_binding_check_and_the_security_report_are_German()
    {
        var german = Aml.Editor.Plugin.OpcUa.Localization.L.German;
        Aml.Editor.Plugin.OpcUa.Localization.L.German = true;
        string csv, report;
        try
        {
            Func<string, object?[], string> t = (format, args) => Aml.Editor.Plugin.OpcUa.Localization.L.T(format, args);
            var row = new OpcUaAml.Server.BindingCheckRow(null, "Station/Swivel", new OpcUaAml.Addressing.UaNodeAddress("urn:x", OpcUaAml.Addressing.UaIdType.Numeric, "1"), "ST10/Speed");
            csv = OpcUaAml.Server.BindingCheck.ToCsv([row], ["opc.tcp://plant:4840"], DateTime.Now, System.Globalization.CultureInfo.GetCultureInfo("de-DE"), t);
            report = OpcUaAml.Checks.SecurityChecker.Report(new OpcUaAml.Checks.SecurityCheckResult("opc.tcp://plant:4840", null, [], [], [], DateTime.UtcNow), t);
        }
        finally { Aml.Editor.Plugin.OpcUa.Localization.L.German = german; }

        Assert.Contains("Geprüft;Element;Variable;NodeId;Wert;Letzte Änderung;Wechsel;Status;Server", csv);
        Assert.StartsWith("nein;", csv.Split(Environment.NewLine)[4]);
        Assert.StartsWith("# Sicherheitsprüfung von opc.tcp://plant:4840", report);
        Assert.Contains("## Befunde", report);
    }
}
