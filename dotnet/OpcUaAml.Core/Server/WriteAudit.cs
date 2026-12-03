// The write log: what this computer sent to a plant, kept for as long as the user
// keeps it. A CSV per month under %LOCALAPPDATA%\AMLOpcUa\audit, rows only added,
// never rolled away or deleted by the plugin or uaaml. Each write, method call and
// acknowledgement leaves two rows: one before it is sent (with the value before,
// where the client read it) and one with the server's answer. The row before is
// what a crash or a lost connection in between still leaves; without it, a write
// that reached the plant could be missing from the log. A write whose row before
// cannot be written is not sent.
//
// Comma separated (RFC 4180), UTF-8 with a byte order mark, times in UTC (ISO 8601),
// values as AML writes them: the same file for every language and computer. A text
// that starts like a formula gets an apostrophe, as in the plugin's other CSV files.

using System.Text;

namespace OpcUaAml.Server;

/// <summary>Where a write went and as whom: the connection's endpoint, server, security and OPC UA user (null: anonymous).</summary>
public sealed record AuditTarget(string Endpoint, string? ServerUri, string SecurityMode, string SecurityPolicy, string? User);

/// <summary>A row written before a write was sent, for the row with its answer.</summary>
public sealed record AuditEntry(string Id, AuditTarget Target, string Action, string NodeId, string DisplayName, string? OldValue, string? NewValue,
    string? Object)
{
    /// <summary>The file the row before went into: the row after goes there too, so a pair stays together.</summary>
    public string? File { get; init; }
}

/// <summary>
/// No answer came for a write, call or acknowledgement that was sent (the connection broke, the request
/// timed out): it may have reached the plant. <see cref="Status"/> names why ("BadRequestTimeout").
/// </summary>
public sealed class WriteOutcomeUnknownException(string status, Exception inner)
    : Exception($"No answer from the server ({status}): it may have reached the plant. Read the value back.", inner)
{
    public string Status { get; } = status;
}

/// <summary>The write log could not be written; the write was not sent.</summary>
public sealed class WriteAuditException(string message, Exception? inner = null) : IOException(message, inner);

public sealed class WriteAudit(string folder)
{
    /// <summary>The user's write log: %LOCALAPPDATA%\AMLOpcUa\audit.</summary>
    public static string UserFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "audit");

    /// <summary>
    /// Where a client logs when its options name no folder (UaConnectOptions.AuditFolder). Only tests point it elsewhere:
    /// no plugin or program may move the write log of all its clients away (whole-branch review, M7).
    /// </summary>
    public static string DefaultFolder { get; internal set; } = UserFolder;

    /// <summary>Told when a row after a write could not be written (the write was sent): for the plugin's log.</summary>
    public static event Action<string>? Trouble;

    public const string Header = "TimeUtc,Id,Phase,Action,WindowsUser,OpcUaUser,Endpoint,ServerUri,SecurityMode,SecurityPolicy,NodeId,Object,DisplayName,OldValue,NewValue,Status";

    /// <summary>More files per month than any lock leaves: beyond, the log counts as not writable.</summary>
    private const int MaxFiles = 9;

    /// <summary>One writer at a time in this process; other processes share the file and append.</summary>
    private static readonly object Gate = new();

    public string Folder { get; } = folder;

    /// <summary>
    /// The row before a write is sent. Throws <see cref="WriteAuditException"/> when no row can be
    /// written: the caller then sends nothing.
    /// </summary>
    public AuditEntry Before(AuditTarget target, string action, string nodeId, string displayName, string? oldValue, string? newValue,
        string? onObject = null)
    {
        var entry = new AuditEntry(Guid.NewGuid().ToString("N")[..12], target, action, nodeId, displayName, oldValue, newValue, onObject);
        // Whatever fails (a path the system cannot take, too), the write must not go out unlogged.
        try { return entry with { File = Append(entry, "before", "", null) }; }
        catch (WriteAuditException) { throw; }
        catch (Exception ex) { throw new WriteAuditException($"The write log in {Folder} cannot be written: {ex.Message}", ex); }
    }

    /// <summary>
    /// The rows before writes sent in one request, written and made durable together (industry round P3:
    /// a row each, each flushed to the disk, made 2000 values take 20 seconds). Throws as <see cref="Before"/>
    /// does; then no row was written and nothing is to be sent.
    /// </summary>
    public IReadOnlyList<AuditEntry> BeforeMany(AuditTarget target, string action,
        IReadOnlyList<(string NodeId, string DisplayName, string? OldValue, string? NewValue)> writes)
    {
        var entries = writes.Select(w => new AuditEntry(Guid.NewGuid().ToString("N")[..12], target, action, w.NodeId, w.DisplayName, w.OldValue, w.NewValue, null)).ToList();
        if (entries.Count == 0) return entries;
        try
        {
            var file = Append(entries.Select(e => (e, "before", "")).ToList(), null);
            return entries.Select(e => e with { File = file }).ToList();
        }
        catch (WriteAuditException) { throw; }
        catch (Exception ex) { throw new WriteAuditException($"The write log in {Folder} cannot be written: {ex.Message}", ex); }
    }

    /// <summary>The rows with the server's answers to writes sent together, as <see cref="After"/> writes one: never throws.</summary>
    public void AfterMany(IReadOnlyList<AuditEntry> entries, IReadOnlyList<string> statuses)
    {
        if (entries.Count == 0) return;
        try { Append(entries.Select((e, i) => (e, "after", statuses[i])).ToList(), entries[0].File); }
        catch (Exception ex)
        {
            try { Trouble?.Invoke($"The answers to {entries.Count} write(s) from {entries[0].Id} on are not in the write log: {ex.Message}"); }
            catch (Exception) { /* whoever listens must not undo a write that was sent */ }
        }
    }

    /// <summary>
    /// The row with the server's answer, into the file of the row before where it can. The write was sent,
    /// so this never throws: a row that cannot be written is told through <see cref="Trouble"/>, and the row
    /// before stays as the trace.
    /// </summary>
    public void After(AuditEntry entry, string status)
    {
        try { Append(entry, "after", status, entry.File); }
        catch (Exception ex)
        {
            try { Trouble?.Invoke($"The answer to write {entry.Id} ({entry.Action} {entry.NodeId}: {status}) is not in the write log: {ex.Message}"); }
            catch (Exception) { /* whoever listens must not undo a write that was sent */ }
        }
    }

    /// <summary>
    /// The mutex every process of this Windows session takes while it appends to <paramref name="folder"/>:
    /// Local, since the log lies in one user's profile (two sessions of the same user at once still append
    /// whole rows through the file system, only not in a guaranteed order).
    /// </summary>
    public static string MutexName(string folder)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(folder).TrimEnd('\\', '/').ToUpperInvariant())))[..16];
        return @"Local\AMLOpcUa.WriteAudit." + key;
    }

    /// <summary>How long a row waits for another process's: then it is appended without, the file system keeps it whole.</summary>
    private static readonly TimeSpan MutexWait = TimeSpan.FromSeconds(5);

    /// <summary>Appends a row; returns the file it went into. <paramref name="prefer"/> is tried first.</summary>
    private string Append(AuditEntry e, string phase, string status, string? prefer) => Append([(e, phase, status)], prefer);

    /// <summary>Appends rows in one write, made durable once; returns the file they went into. <paramref name="prefer"/> is tried first.</summary>
    private string Append(IReadOnlyList<(AuditEntry Entry, string Phase, string Status)> rows, string? prefer)
    {
        // One moment for the rows' time and their month's file.
        var now = DateTime.UtcNow;
        var line = new StringBuilder();
        foreach (var (e, phase, status) in rows)
        Csv.Line(line, ",",
            (now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture), true),
            (e.Id, false), (phase, false), (e.Action, false),
            ($@"{Environment.UserDomainName}\{Environment.UserName}", false),
            (e.Target.User ?? "anonymous", false), (e.Target.Endpoint, false), (e.Target.ServerUri ?? "", false),
            (e.Target.SecurityMode, false), (e.Target.SecurityPolicy, false),
            (e.NodeId, false), (e.Object ?? "", false), (e.DisplayName, false),
            // A negative number stays a number, not a guarded text.
            Csv.Value(e.OldValue ?? "", System.Globalization.CultureInfo.InvariantCulture),
            Csv.Value(e.NewValue ?? "", System.Globalization.CultureInfo.InvariantCulture),
            (status, false));
        var bytes = Encoding.UTF8.GetBytes(line.ToString());
        var month = now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var files = Enumerable.Range(1, MaxFiles).Select(n => Path.Combine(Folder, n == 1 ? $"writes-{month}.csv" : $"writes-{month}.{n}.csv")).ToList();
        // The row after beside its row before, also into last month's file when the month turned between them.
        if (prefer != null) files.Insert(0, prefer);
        Exception? last = null;
        lock (Gate)
        {
            try { Directory.CreateDirectory(Folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new WriteAuditException($"The write log in {Folder} cannot be written: {ex.Message}", ex);
            }
            using var mutex = new Mutex(false, MutexName(Folder));
            var held = false;
            try { held = mutex.WaitOne(MutexWait); }
            catch (AbandonedMutexException) { held = true; }
            try
            {
                foreach (var path in files.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        if (stream.Length == 0)
                        {
                            var head = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Header + Environment.NewLine)).ToArray();
                            stream.Write(head);
                        }
                        stream.Write(bytes);
                        stream.Flush(flushToDisk: true);
                        return path;
                    }
                    // Held by another program (a spreadsheet showing it): the next file of the month.
                    catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException) { last = ex; }
                    catch (UnauthorizedAccessException ex) { last = ex; }
                }
            }
            finally
            {
                if (held) mutex.ReleaseMutex();
            }
        }
        throw new WriteAuditException($"The write log in {Folder} cannot be written: {last?.Message}", last);
    }
}
