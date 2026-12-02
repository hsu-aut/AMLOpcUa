// The control file of a running practice plant (uaaml serve --control <file>):
// a test or a person appends a line, the plant does it. One command per line:
//
//   status <node> <status>        make a value Bad or Uncertain, or good again
//   namespace <uri> [<variable>]  add a namespace with a variable, as an online change
//   quit                          stop serving
//
// Lines starting with # and empty lines are skipped. Lines already in the file
// when the plant starts are not done again: a quit left from the last run
// would stop the plant at once.

namespace OpcUaAml.Server;

public static class PlantControl
{
    /// <summary>
    /// Follows the file, doing each line appended, until a line says quit (the task
    /// ends) or <paramref name="ct"/> is cancelled. What each line did, or why not,
    /// goes to <paramref name="log"/>. The file need not exist yet; emptied or
    /// replaced, it is read from its start.
    /// </summary>
    public static async Task FollowAsync(string path, NodeSetServerHost host, Action<string> log, TimeSpan? poll = null, CancellationToken ct = default)
    {
        var every = poll ?? TimeSpan.FromMilliseconds(250);
        // Before the first await: what is there now was there before.
        long position = File.Exists(path) ? new FileInfo(path).Length : 0;
        var rest = "";
        while (true)
        {
            await Task.Delay(every, ct).ConfigureAwait(false);
            string text;
            try
            {
                if (!File.Exists(path)) { position = 0; rest = ""; continue; }
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length < position) { position = 0; rest = ""; }
                if (stream.Length == position) continue;
                stream.Position = position;
                using var reader = new StreamReader(stream);
                text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                position = stream.Length;
            }
            catch (IOException)
            {
                // Being written just now: the next round reads it.
                continue;
            }
            var lines = (rest + text).Split('\n');
            rest = lines[^1];
            foreach (var raw in lines[..^1])
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (string.Equals(line, "quit", StringComparison.OrdinalIgnoreCase))
                {
                    log("quit: stopping.");
                    return;
                }
                try
                {
                    log(host.Control(line));
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
                {
                    log($"'{line}': {ex.Message}");
                }
            }
        }
    }
}
