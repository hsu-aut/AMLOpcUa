// What the user chose, kept across editor sessions in
// %APPDATA%\AMLOpcUa\settings.json. A missing or unreadable file means
// defaults; the plugin must work on a fresh machine without any setup.

using System.IO;
using System.Text.Json;

namespace Aml.Editor.Plugin.OpcUa.Diagnostics;

public sealed class PluginSettings
{
    /// <summary>Folders searched for NodeSets that an import requires.</summary>
    public List<string> NodeSetFolders { get; set; } = new();

    /// <summary>Folder of the last NodeSet opened, for the file dialog.</summary>
    public string? LastNodeSetFolder { get; set; }

    /// <summary>Trigger the editor's save after an import.</summary>
    public bool SaveAfterImport { get; set; }

    /// <summary>Replace OPC UA libraries the document already has.</summary>
    public bool ReplaceExistingLibraries { get; set; } = true;

    public bool DebugLogging { get; set; }

    /// <summary>The last OPC UA endpoint connected to.</summary>
    public string? LastEndpointUrl { get; set; }

    /// <summary>Endpoints connected to recently, newest first.</summary>
    public List<string> RecentEndpoints { get; set; } = new();

    /// <summary>
    /// The servers connected before, by ApplicationUri: where each was reached, whether secured,
    /// and as which user, for connecting the servers a document names. The password is never stored.
    /// </summary>
    public List<KnownServer> KnownServers { get; set; } = new();

    /// <summary>The Cloud Library account last used; the password is never stored.</summary>
    public string? CloudLibraryUser { get; set; }

    /// <summary>The OPC UA ModelCompiler, when it is not where its installer puts it.</summary>
    public string? ModelCompilerPath { get; set; }

    /// <summary>The plugin's language: "en", "de", or null to follow Windows. Taken when the editor starts.</summary>
    public string? Language { get; set; }

    /// <summary>Receive the server's events and alarms as soon as the plugin connects.</summary>
    public bool ReceiveEvents { get; set; } = true;

    /// <summary>
    /// Let an assistant read the document's bound values through the AML MCP server. Off for a new
    /// installation (industry round P4); a file of an earlier version keeps the value it holds, which
    /// every save wrote, so nobody's choice flips on an update.
    /// </summary>
    public bool AssistantsReadValues { get; set; }

    /// <summary>
    /// Convert with the five additions to Annex A and read them back on export (docs/roundtrip.md,
    /// "Additions to Annex A"). Off for a new installation, and for one updated from 0.5.3, whose
    /// file has no such key; off, conversions and exports are those of before.
    /// </summary>
    public bool AnnexAAdditions { get; set; }

    /// <summary>
    /// How often Live asks the servers for changed values, in ms: 100, 250 or 500. Any other value is 500.
    /// Takes effect at the next start of Live.
    /// </summary>
    public int LiveIntervalMs { get; set; } = 500;

    /// <summary>Upper bound on nodes taken in one mirror.</summary>
    public int MirrorMaxNodes { get; set; } = OpcUaAml.Server.MirrorOptions.DefaultMaxNodes;

    /// <summary>What mirroring again does with elements whose node the server no longer has.</summary>
    public OpcUaAml.Server.VanishedNodes MirrorVanished { get; set; } = OpcUaAml.Server.VanishedNodes.Report;

    /// <summary>The tutorial's lessons done, by id.</summary>
    public List<string> CompletedLessons { get; set; } = new();

    /// <summary>The features hidden, by name (PluginFeatures); a feature not named is shown.</summary>
    public List<string> HiddenFeatures { get; set; } = new();

    /// <summary>The columns of the last signal list bound from: their heading, or "#" and their place.</summary>
    public string? SignalListElement { get; set; }
    public string? SignalListVariable { get; set; }

    /// <summary>
    /// Where the file lies: %APPDATA%\AMLOpcUa. Tests point it elsewhere, or
    /// every plugin they create overwrites the user's settings.
    /// </summary>
    internal static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AMLOpcUa");

    internal static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>
    /// The saved settings, or the defaults with <paramref name="problem"/> saying
    /// why. An unreadable file is kept as settings.json.unreadable, since the
    /// next save overwrites it.
    /// </summary>
    public static PluginSettings Load(out string? problem)
    {
        problem = null;
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<PluginSettings>(File.ReadAllText(FilePath)) ?? new PluginSettings()).Normalized();
        }
        catch (Exception ex)
        {
            problem = $"Settings could not be read, using defaults: {ex.Message}";
            try
            {
                File.Copy(FilePath, FilePath + ".unreadable", overwrite: true);
                problem += $" The file was kept as {FilePath}.unreadable.";
            }
            catch (Exception) { /* the defaults work without it */ }
        }
        return new PluginSettings();
    }

    /// <summary>Lists a hand-edited file set to null are empty lists again.</summary>
    private PluginSettings Normalized()
    {
        NodeSetFolders ??= new();
        RecentEndpoints ??= new();
        KnownServers ??= new();
        KnownServers.RemoveAll(k => k == null || string.IsNullOrEmpty(k.ServerUri) || string.IsNullOrEmpty(k.Url));
        CompletedLessons ??= new();
        HiddenFeatures ??= new();
        if (LiveIntervalMs is not (100 or 250 or 500)) LiveIntervalMs = 500;
        if (MirrorMaxNodes <= 0) MirrorMaxNodes = OpcUaAml.Server.MirrorOptions.DefaultMaxNodes;
        return this;
    }

    public void Save()
    {
        try
        {
            // Written beside and moved over, so a crash or a second editor never leaves half a file.
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            PluginLog.Warn($"Settings could not be saved: {ex.Message}");
        }
    }
}

/// <summary>A server connected before: its ApplicationUri, the address, whether secured, the user (null for anonymous).</summary>
public sealed class KnownServer
{
    public string ServerUri { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Secure { get; set; }
    public string? User { get; set; }
}
