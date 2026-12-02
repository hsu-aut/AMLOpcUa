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
    string? Object);

/// <summary>The write log could not be written; the write was not sent.</summary>
public sealed class WriteAuditException(string message, Exception? inner = null) : IOException(message, inner);

public sealed class WriteAudit(string folder)
{
    /// <summary>The user's write log: %LOCALAPPDATA%\AMLOpcUa\audit.</summary>
    public static string UserFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "audit");

    /// <summary>Where a client logs when its options name no folder. Tests point it elsewhere.</summary>
    public static string DefaultFolder { get; set; } = UserFolder;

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
        Append(entry, "before", "");
        return entry;
    }

    /// <summary>
    /// The row with the server's answer. The write was sent, so this never throws: a row that cannot be
    /// written is told through <see cref="Trouble"/>, and the row before stays as the trace.
    /// </summary>
    public void After(AuditEntry entry, string status)
    {
        try { Append(entry, "after", status); }
        catch (WriteAuditException ex) { Trouble?.Invoke(ex.Message); }
    }

    /// <summary>The status of a write whose answer did not come: the server's code where the stack gives one.</summary>
    public static string Unanswered(Exception ex) => ex switch
    {
        Opc.Ua.ServiceResultException s => Opc.Ua.StatusCode.LookupSymbolicId(s.StatusCode) ?? s.StatusCode.ToString(),
        OperationCanceledException => "Unknown: cancelled while waiting for the answer",
        _ => "Unknown: " + ex.Message,
    };

    private void Append(AuditEntry e, string phase, string status)
    {
        var line = new StringBuilder();
        Csv.Line(line, ",",
            (DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture), true),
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
        var month = DateTime.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        Exception? last = null;
        lock (Gate)
        {
            try { Directory.CreateDirectory(Folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new WriteAuditException($"The write log in {Folder} cannot be written: {ex.Message}", ex);
            }
            for (var n = 1; n <= MaxFiles; n++)
            {
                var path = Path.Combine(Folder, n == 1 ? $"writes-{month}.csv" : $"writes-{month}.{n}.csv");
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
                    return;
                }
                // Held by another program (a spreadsheet showing it): the next file of the month.
                catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException) { last = ex; }
                catch (UnauthorizedAccessException ex) { last = ex; }
            }
        }
        throw new WriteAuditException($"The write log in {Folder} cannot be written: {last?.Message}", last);
    }
}
