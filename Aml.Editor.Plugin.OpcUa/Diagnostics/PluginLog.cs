// Plugin-wide diagnostics. Logs go to:
//   1. The Status-Log TextBox in the plugin UI (always, INFO + WARN + ERROR).
//   2. A file under %LOCALAPPDATA%\AMLOpcUa\logs\ (always; also captures DEBUG when enabled),
//      beside the plugin's other files; until 2026-12 it lay in %TEMP%\opcua-plugin\, which is
//      left as it is. Archives older than 30 days go, and at most ten are kept.
//
// The file can be read directly to investigate a crash without copying text
// out of the editor UI.
//
// Writer architecture: one StreamWriter is opened on first Init() and kept open
// for the lifetime of the process. AutoFlush is on so a crash still leaves the
// tail of the log on disk. Rollover closes the writer, archives the file, and
// reopens fresh, at most every 500 writes.

using System.IO;
using System.Text;

namespace Aml.Editor.Plugin.OpcUa.Diagnostics;

public static class PluginLog
{
    private static readonly object _gate = new();
    private static string? _filePath;
    private static StreamWriter? _writer;
    private static bool _debugEnabled;
    private static int _writesSinceRolloverCheck;

    private const long MaxBytes = 5 * 1024 * 1024;
    private const int RolloverCheckInterval = 500;
    /// <summary>Archives kept at most, and for how many days.</summary>
    private const int KeepArchives = 10, KeepDays = 30;

    /// <summary>Fired for every emitted line; wire the Status-Log TextBox here.</summary>
    public static event Action<string>? OnLine;

    /// <summary>Absolute path of the active log file (empty until <see cref="Init"/>).</summary>
    public static string FilePath => _filePath ?? string.Empty;

    /// <summary>The user's log folder: %LOCALAPPDATA%\AMLOpcUa\logs.</summary>
    public static string UserDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "logs");

    /// <summary>
    /// Directory hosting the log file. Useful for an "Open log folder" UI. Only tests point it elsewhere, before the
    /// first <see cref="Init"/>, so they never write into the log of the user's editor (editor campaign 06).
    /// </summary>
    public static string LogDirectory { get; internal set; } = UserDirectory;

    /// <summary>
    /// Deletes the archives in <paramref name="folder"/> older than 30 days and all but the ten newest;
    /// the active files (opcua-plugin-debug.log and those of other editors) and other files stay.
    /// </summary>
    internal static void Cleanup(string folder, DateTime now, Func<int, bool>? running = null)
    {
        running ??= Running;
        try
        {
            // The log of an editor beside another, once that editor has ended, becomes an archive (second review 2026-12-02).
            foreach (var file in new DirectoryInfo(folder).GetFiles("opcua-plugin-debug.*.log"))
            {
                if (!int.TryParse(file.Name["opcua-plugin-debug.".Length..^".log".Length], out var process) || running(process)) continue;
                var archive = Path.Combine(folder, $"opcua-plugin-debug.{file.LastWriteTime:yyyyMMdd-HHmmss-fff}-{process}.log");
                try { file.MoveTo(archive); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still held: next start */ }
            }
            var archives = new DirectoryInfo(folder).GetFiles("opcua-plugin-debug.*.log")
                // An editor beside this one writes opcua-plugin-debug.<process id>.log: active, not an archive.
                .Where(f => !int.TryParse(f.Name["opcua-plugin-debug.".Length..^".log".Length], out _))
                .OrderByDescending(f => f.LastWriteTime)
                .ToList();
            foreach (var (file, index) in archives.Select((f, i) => (f, i)))
            {
                if (index < KeepArchives && now - file.LastWriteTime <= TimeSpan.FromDays(KeepDays)) continue;
                try { file.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next start tries again */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* no folder, nothing to clean */ }
    }

    /// <summary>Whether a process of that id runs (an editor writing its own log beside another).</summary>
    private static bool Running(int process)
    {
        try
        {
            using var found = System.Diagnostics.Process.GetProcessById(process);
            return !found.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    public static bool DebugEnabled
    {
        get => _debugEnabled;
        set
        {
            if (_debugEnabled == value) return;
            _debugEnabled = value;
            Info($"Debug logging {(value ? "ENABLED" : "DISABLED")}.");
        }
    }

    /// <summary>
    /// Initialise the log file. Safe to call repeatedly: second and later calls
    /// just re-check the rollover threshold on the existing writer. Failure to
    /// open the writer is silently swallowed (UI logging still works).
    /// </summary>
    public static void Init()
    {
        lock (_gate)
        {
            if (_writer != null)
            {
                MaybeRollover_NoLock();
                return;
            }

            try
            {
                Directory.CreateDirectory(LogDirectory);
                var candidate = Path.Combine(LogDirectory, "opcua-plugin-debug.log");
                ArchiveIfTooLarge_NoLock(candidate);
                Cleanup(LogDirectory, DateTime.Now);
                try
                {
                    OpenWriter_NoLock(candidate);
                }
                catch (IOException)
                {
                    // A second editor holds the file: this one writes its own.
                    OpenWriter_NoLock(Path.Combine(LogDirectory, $"opcua-plugin-debug.{Environment.ProcessId}.log"));
                }
                WriteLineLocked($"================== PLUGIN START {DateTime.Now:yyyy-MM-dd HH:mm:ss} ==================");
            }
            catch
            {
                // Couldn't open the file: keep going, UI logging continues.
                CloseWriter_NoLock();
                _filePath = null;
            }
        }
    }

    /// <summary>
    /// Best-effort shutdown so the last few buffered lines hit disk on a planned
    /// plugin close. Safe to call multiple times; the writer is re-opened on the
    /// next <see cref="Init"/>.
    /// </summary>
    public static void Shutdown()
    {
        lock (_gate)
        {
            try { _writer?.Flush(); } catch { /* nothing to do */ }
            CloseWriter_NoLock();
        }
    }

    public static void Info(string msg)  => Emit("INFO ", msg);
    public static void Warn(string msg)  => Emit("WARN ", msg);

    public static void Error(string msg, Exception? ex = null)
    {
        if (ex == null)
        {
            Emit("ERROR", msg);
        }
        else
        {
            Emit("ERROR", msg);
            Emit("ERROR", "  " + ex.GetType().Name + ": " + ex.Message);
            if (!string.IsNullOrEmpty(ex.StackTrace))
            {
                foreach (var line in ex.StackTrace.Split('\n'))
                    Emit("ERROR", "  " + line.TrimEnd('\r'));
            }
        }
    }

    /// <summary>Verbose breadcrumb, only written if <see cref="DebugEnabled"/> is true.</summary>
    public static void Debug(string msg)
    {
        if (!_debugEnabled) return;
        Emit("DEBUG", msg);
    }

    /// <summary>Bridge for log lines coming from the JS side (preserve original level).</summary>
    public static void FromJs(string level, string msg)
    {
        var tag = level?.ToUpperInvariant() switch
        {
            "ERROR" => "JS-ERR",
            "WARN"  => "JS-WRN",
            "DEBUG" => "JS-DBG",
            _        => "JS-LOG",
        };
        if ((tag == "JS-DBG" || tag == "JS-LOG") && !_debugEnabled) return;
        Emit(tag, SanitiseLine(msg));
    }

    /// <summary>
    /// Strip embedded CR/LF from arbitrary message text so a forwarded JS line cannot
    /// forge log-record framing (cosmetic, also helps grep stay sane).
    /// </summary>
    private static string SanitiseLine(string s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace("\r", "").Replace("\n", " ⏎ ");

    private static void Emit(string level, string msg)
    {
        var ts = DateTime.Now.ToString("HH:mm:ss.fff");
        var line = $"[{ts}] [{level}] {msg}";
        lock (_gate)
        {
            WriteLineLocked(line);
        }
        try { OnLine?.Invoke(line); } catch { /* UI handler might throw, swallow */ }
    }

    // ────────────────────────────────────────────────────────────────────────
    // Writer plumbing: every helper here must be called with _gate held.
    // ────────────────────────────────────────────────────────────────────────

    private static void OpenWriter_NoLock(string path)
    {
        // FileShare.Read so the user can open the file in Notepad/VSCode while
        // we keep writing. UTF8 *without* BOM keeps tail lines clean.
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(stream, new UTF8Encoding(false))
        {
            AutoFlush = true,   // so a crash still leaves the tail on disk
        };
        _filePath = path;
        _writesSinceRolloverCheck = 0;
    }

    private static void CloseWriter_NoLock()
    {
        try { _writer?.Dispose(); } catch { /* swallow */ }
        _writer = null;
    }

    /// <summary>The file a failed write dropped, opened again by the next line.</summary>
    private static string? _reopenPath;

    /// <summary>After opening it again failed, the next try waits until then.</summary>
    private static DateTime _nextReopen;

    private static void WriteLineLocked(string line)
    {
        if (_writer == null && _reopenPath != null && DateTime.UtcNow >= _nextReopen)
        {
            try
            {
                OpenWriter_NoLock(_reopenPath);
                _reopenPath = null;
            }
            catch
            {
                CloseWriter_NoLock();
                _nextReopen = DateTime.UtcNow.AddSeconds(30);
            }
        }
        if (_writer == null) return;
        try { _writer.WriteLine(line); }
        catch
        {
            // Disk full / file deleted under us / handle invalid: drop the writer;
            // the next line opens the same file again.
            _reopenPath = _filePath;
            _nextReopen = DateTime.UtcNow;
            CloseWriter_NoLock();
            _filePath = null;
            return;
        }

        if (++_writesSinceRolloverCheck >= RolloverCheckInterval)
        {
            _writesSinceRolloverCheck = 0;
            MaybeRollover_NoLock();
        }
    }

    private static void MaybeRollover_NoLock()
    {
        if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath)) return;
        try
        {
            if (new FileInfo(_filePath).Length <= MaxBytes) return;

            var current = _filePath;
            CloseWriter_NoLock();
            ArchiveIfTooLarge_NoLock(current);
            OpenWriter_NoLock(current);
        }
        catch
        {
            // Rollover failure leaves the existing writer closed; next write will
            // re-open via the catch above.
            CloseWriter_NoLock();
        }
    }

    private static void ArchiveIfTooLarge_NoLock(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            if (new FileInfo(path).Length <= MaxBytes) return;
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var archive = Path.Combine(LogDirectory, $"opcua-plugin-debug.{stamp}.log");
            File.Move(path, archive);
        }
        catch
        {
            // Couldn't archive (file locked, no permission, …). Leave the existing
            // file in place; better one big log than no logs.
        }
    }
}
