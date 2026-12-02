// What support asks for, in one file: Settings › Save diagnostics… writes a zip with
// the plugin's logs, its settings without user names (no password is ever stored),
// the versions of plugin, core, editor, Windows, .NET and the OPC UA stack, and the
// servers connected (addresses and security, no user, no password). Nothing is sent
// anywhere; the user decides whom to give the file.

using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aml.Editor.Plugin.OpcUa.Diagnostics;

internal static class DiagnosticsPackage
{
    /// <summary>The versions and the servers connected; <see cref="Endpoints"/> one line each.</summary>
    internal sealed record Facts(string PluginVersion, string CoreVersion, string Editor, string Os, string Runtime, string StackVersion,
        IReadOnlyList<string> Endpoints)
    {
        /// <summary>One line for the log's head.</summary>
        public override string ToString() =>
            $"AMLOpcUa {PluginVersion} (core {CoreVersion}), editor {Editor}, {Os}, {Runtime}, OPC UA stack {StackVersion}";
    }

    public static Facts Gather(IEnumerable<string> endpoints)
    {
        static string Version(Assembly assembly) =>
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString(3) ?? "?";
        string editor;
        try
        {
            var path = Environment.ProcessPath;
            var info = path != null ? FileVersionInfo.GetVersionInfo(path) : null;
            editor = info == null ? "?" : $"{Path.GetFileName(path)} {info.ProductVersion ?? info.FileVersion ?? "?"}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { editor = "?"; }
        return new Facts(
            Version(typeof(DiagnosticsPackage).Assembly),
            Version(typeof(OpcUaAml.SafeXml).Assembly),
            editor,
            $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            $"{RuntimeInformation.FrameworkDescription} ({Environment.Version})",
            typeof(Opc.Ua.Client.Session).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version
                ?? typeof(Opc.Ua.Client.Session).Assembly.GetName().Version?.ToString() ?? "?",
            endpoints.ToList());
    }

    /// <summary>The settings as JSON with each user name replaced by "(set)": who connects is not support's business.</summary>
    public static string Sanitized(string settingsJson)
    {
        var node = JsonNode.Parse(settingsJson);
        if (node is not JsonObject root) return "{}";
        static void Hide(JsonObject o, string name)
        {
            if (o[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0) o[name] = "(set)";
        }
        Hide(root, nameof(PluginSettings.CloudLibraryUser));
        if (root[nameof(PluginSettings.KnownServers)] is JsonArray known)
            foreach (var server in known.OfType<JsonObject>()) Hide(server, nameof(KnownServer.User));
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Writes the zip: logs/ (every log file in <paramref name="logFolder"/>), settings.json, versions.txt, servers.txt.</summary>
    public static void Write(string zipPath, Facts facts, string logFolder, string? settingsFile)
    {
        // Written beside it and put in place when whole: a zip that failed halfway does not stay (second review 2026-12-02).
        var part = zipPath + ".part";
        try
        {
            using (var zip = ZipFile.Open(part, ZipArchiveMode.Create)) Fill(zip, facts, logFolder, settingsFile);
            File.Move(part, zipPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nothing more to do */ }
            throw;
        }
    }

    private static void Fill(ZipArchive zip, Facts facts, string logFolder, string? settingsFile)
    {
        if (Directory.Exists(logFolder))
            foreach (var log in Directory.EnumerateFiles(logFolder, "*.log"))
            {
                // The active log is held open for writing: read it shared.
                try
                {
                    using var source = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var target = zip.CreateEntry("logs/" + Path.GetFileName(log)).Open();
                    source.CopyTo(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a log taken away meanwhile */ }
            }
        string settings;
        try { settings = settingsFile != null && File.Exists(settingsFile) ? Sanitized(File.ReadAllText(settingsFile)) : "{}"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { settings = $"{{ \"unreadable\": {JsonSerializer.Serialize(ex.Message)} }}"; }
        Text(zip, "settings.json", settings);
        Text(zip, "versions.txt", string.Join(Environment.NewLine,
            $"AMLOpcUa {facts.PluginVersion}", $"Core {facts.CoreVersion}", $"Editor {facts.Editor}", $"Windows {facts.Os}",
            $".NET {facts.Runtime}", $"OPC UA stack {facts.StackVersion}", $"Written {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}") + Environment.NewLine);
        Text(zip, "servers.txt", facts.Endpoints.Count == 0 ? "No server connected." + Environment.NewLine
            : string.Join(Environment.NewLine, facts.Endpoints) + Environment.NewLine);
    }

    private static void Text(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
