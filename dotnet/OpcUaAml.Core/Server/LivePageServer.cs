// The bound values of a document as a small web page (idea 26, 2026-11-29), for a tablet beside
// the plant: a browser opens the address, the page asks for the values every two seconds and
// shows them. Only reading: GET of the page and of the values, nothing else. A random key in the
// address (?t=…) keeps chance visitors out; it is no password. On this computer only unless
// network is asked for.
//
// A small HTTP server of its own over TcpListener: HttpListener needs a URL reservation with
// administrator rights for anything but localhost. One request per connection, then it closes.
// Off the caller's thread throughout (it is the editor's UI thread): accepting, reading and
// stopping never wait for it (review 2026-11-29). At most MaxConnections at once, each given two
// seconds for its request; tablets asking within a second share one read of the values.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpcUaAml.Server;

/// <summary>What the page says, in the plugin's language.</summary>
public sealed record LivePageTexts(string Language, string Connecting, string NoValues, string ValuesRead, string From, string NoAnswer)
{
    public static LivePageTexts English { get; } = new("en", "Connecting …", "No values", "value(s), read", "from", "No answer");
}

public sealed class LivePageServer : IAsyncDisposable
{
    /// <summary>Connections served at once; one more is closed at once (a slow or silent client cannot gather them).</summary>
    public const int MaxConnections = 64;

    private const int MaxRequest = 8 * 1024;
    private static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ValuesTime = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan WriteTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Shared = TimeSpan.FromSeconds(1);

    private readonly TcpListener _listener;
    private readonly Func<CancellationToken, Task<string>> _values;
    private readonly string _page;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Task<string>? _read;
    private DateTime _readStarted;
    private int _open;
    private Task? _accepting;

    /// <summary>The key every request has to carry (?t=…).</summary>
    public string Token { get; }

    public int Port { get; }

    /// <summary>Whether other computers reach it, not only this one.</summary>
    public bool Network { get; }

    /// <summary>The addresses to open, with the key: this computer's, and with network its addresses and name too.</summary>
    public IReadOnlyList<string> Urls { get; }

    /// <summary>Connections being served now.</summary>
    public int Open => Volatile.Read(ref _open);

    private LivePageServer(TcpListener listener, bool network, string title, Func<CancellationToken, Task<string>> values, LivePageTexts texts)
    {
        _listener = listener;
        _values = values;
        Network = network;
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _page = LivePage.Html(title, Token, texts);
        var urls = new List<string> { $"http://127.0.0.1:{Port}/?t={Token}" };
        if (network)
        {
            urls.AddRange(OwnAddresses().Select(a => $"http://{a}:{Port}/?t={Token}"));
            try { urls.Add($"http://{Dns.GetHostName()}:{Port}/?t={Token}"); }
            catch (SocketException) { /* the addresses do */ }
        }
        Urls = urls;
    }

    /// <summary>
    /// Starts serving at <paramref name="port"/> (0: any free one). <paramref name="values"/> gives the
    /// values as JSON; requests within a second share one call. It has four seconds.
    /// </summary>
    public static Task<LivePageServer> StartAsync(int port, bool network, string title, Func<CancellationToken, Task<string>> values,
        LivePageTexts? texts = null)
    {
        TcpListener listener;
        if (network)
        {
            listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
        }
        else listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        LivePageServer server;
        try { server = new LivePageServer(listener, network, title, values, texts ?? LivePageTexts.English); }
        catch
        {
            listener.Stop();
            throw;
        }
        server._accepting = Task.Run(server.AcceptAsync);
        return Task.FromResult(server);
    }

    /// <summary>This computer's IPv4 addresses, those of adapters with a gateway first; no link-local ones (169.254).</summary>
    private static IEnumerable<string> OwnAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .OrderByDescending(p => p.GatewayAddresses.Count > 0)
                .SelectMany(p => p.UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                .Select(a => a.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (_stop.IsCancellationRequested) { return; }
            if (Interlocked.Increment(ref _open) > MaxConnections)
            {
                Interlocked.Decrement(ref _open);
                client.Dispose();
                continue;
            }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                (string Method, string Path, string? Token)? request;
                using (var reading = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    reading.CancelAfter(RequestTime);
                    request = await ReadRequestAsync(stream, reading.Token).ConfigureAwait(false);
                }
                var (status, type, body) = request == null ? (400, "text/plain", "Bad request.") : await AnswerAsync(request.Value).ConfigureAwait(false);
                using var writing = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                writing.CancelAfter(WriteTime);
                await WriteAsync(stream, status, type, body, writing.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The client went, took too long or sent too much, or the server stopped: nothing to answer.
        }
        finally { Interlocked.Decrement(ref _open); }
    }

    private static async Task<(string Method, string Path, string? Token)?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequest];
        var length = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length, buffer.Length - length), ct).ConfigureAwait(false);
            if (read == 0) return null;
            // Only what just came can end the head: no rescanning of the whole buffer at every byte.
            var from = Math.Max(0, length - 3);
            length += read;
            var end = -1;
            for (var i = from; i < length - 1 && end < 0; i++)
                if (buffer[i] == '\n' && (buffer[i + 1] == '\n' || (buffer[i + 1] == '\r' && i + 2 < length && buffer[i + 2] == '\n'))) end = i;
            if (end >= 0)
            {
                var first = Array.IndexOf(buffer, (byte)'\n', 0, length);
                var line = Encoding.ASCII.GetString(buffer, 0, first).TrimEnd('\r').Split(' ');
                if (line.Length < 3 || !line[2].StartsWith("HTTP/", StringComparison.Ordinal)) return null;
                var target = line[1];
                var q = target.IndexOf('?');
                var path = q < 0 ? target : target[..q];
                string? token = null;
                if (q >= 0)
                    foreach (var pair in target[(q + 1)..].Split('&'))
                        if (pair.StartsWith("t=", StringComparison.Ordinal)) token = Uri.UnescapeDataString(pair[2..]);
                return (line[0], path, token);
            }
            if (length == buffer.Length) return null;
        }
    }

    private async Task<(int, string, string)> AnswerAsync((string Method, string Path, string? Token) request)
    {
        if (request.Path is not ("/" or "/index.html" or "/values")) return (404, "text/plain", "Not found.");
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(request.Token ?? ""), Encoding.ASCII.GetBytes(Token)))
            return (403, "text/plain", "The address lacks its key; open the one the plugin shows.");
        if (request.Method != "GET") return (405, "text/plain", "Only reading.");
        if (request.Path != "/values") return (200, "text/html; charset=utf-8", _page);
        var read = SharedRead();
        try
        {
            var json = await read.WaitAsync(ValuesTime, _stop.Token).ConfigureAwait(false);
            return (200, "application/json; charset=utf-8", json);
        }
        catch (TimeoutException) { return (504, "text/plain; charset=utf-8", "The plugin did not answer in time."); }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { return (504, "text/plain; charset=utf-8", "The plugin did not answer in time."); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return (500, "text/plain; charset=utf-8", ex.Message); }
    }

    /// <summary>The read under way or done less than a second ago, else a new one with four seconds.</summary>
    private Task<string> SharedRead()
    {
        lock (_gate)
        {
            if (_read != null && (!_read.IsCompleted || (DateTime.UtcNow - _readStarted < Shared && _read.IsCompletedSuccessfully))) return _read;
            _readStarted = DateTime.UtcNow;
            var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            deadline.CancelAfter(ValuesTime);
            _read = Task.Run(async () =>
            {
                try { return await _values(deadline.Token).ConfigureAwait(false); }
                finally { deadline.Dispose(); }
            });
            return _read;
        }
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string type, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 504 => "Gateway Timeout", _ => "Internal Server Error" };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\n"
                   + "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n"
                   + "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'\r\n"
                   + (status == 405 ? "Allow: GET\r\n" : "") + "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Stops at once: no new connection is taken from here on. What is under way ends by itself.</summary>
    public ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return ValueTask.CompletedTask;
        _stop.Cancel();
        _listener.Stop();
        return ValueTask.CompletedTask;
    }
}

/// <summary>The page itself: one file, no outside script, asks for values?t=… two seconds after each answer.</summary>
internal static class LivePage
{
    public static string Html(string title, string token, LivePageTexts texts) => Template
        .Replace("{{LANG}}", WebUtility.HtmlEncode(texts.Language), StringComparison.Ordinal)
        .Replace("{{TITLE}}", WebUtility.HtmlEncode(title), StringComparison.Ordinal)
        .Replace("{{CONNECTING}}", WebUtility.HtmlEncode(texts.Connecting), StringComparison.Ordinal)
        .Replace("{{TEXTS}}", JsonSerializer.Serialize(new { noValues = texts.NoValues, valuesRead = texts.ValuesRead, from = texts.From, noAnswer = texts.NoAnswer }), StringComparison.Ordinal)
        .Replace("{{TOKEN}}", token, StringComparison.Ordinal);

    private const string Template = """
        <!doctype html>
        <html lang="{{LANG}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{TITLE}}</title>
        <style>
        :root { color-scheme: light dark; --bg:#fff; --fg:#1b1b1b; --muted:#6b6b6b; --line:#e3e3e3; --bad:#c42b1c; }
        @media (prefers-color-scheme: dark) { :root { --bg:#1e1e1e; --fg:#f0f0f0; --muted:#a0a0a0; --line:#3a3a3a; } }
        body { margin:0; padding:16px; background:var(--bg); color:var(--fg); font:16px/1.4 system-ui, sans-serif; }
        h1 { font-size:20px; margin:0 0 4px; } #state { color:var(--muted); margin:0 0 12px; }
        table { width:100%; border-collapse:collapse; } td { padding:8px 6px; border-bottom:1px solid var(--line); vertical-align:top; }
        td.v { text-align:right; font-variant-numeric:tabular-nums; font-size:20px; white-space:nowrap; } .p { color:var(--muted); font-size:13px; }
        .bad { color:var(--bad); }
        </style></head><body>
        <h1>{{TITLE}}</h1><p id="state">{{CONNECTING}}</p><table><tbody id="rows"></tbody></table>
        <script>
        const T = {{TEXTS}};
        const rows = document.getElementById('rows'), state = document.getElementById('state');
        function cell(text, cls) { const td = document.createElement('td'); td.textContent = text; if (cls) td.className = cls; return td; }
        function say(text, bad) { state.textContent = text; state.className = bad ? 'bad' : ''; }
        async function tick() {
          const abort = new AbortController(), timer = setTimeout(() => abort.abort(), 6000);
          try {
            const r = await fetch('values?t={{TOKEN}}', { cache: 'no-store', signal: abort.signal });
            if (!r.ok) throw new Error(await r.text());
            const a = await r.json();
            if (a.refused) { say(T.noValues + ': ' + a.refused + (a.problems && a.problems.length ? ' (' + a.problems.join('; ') + ')' : ''), false); rows.replaceChildren(); return; }
            const values = a.values || [], notes = (a.problems || []).slice();
            if (a.notRead) notes.push(a.notRead + ' not read');
            if (a.truncated) notes.push('…');
            say(values.length + ' ' + T.valuesRead + ' ' + new Date(a.readAt || Date.now()).toLocaleTimeString()
              + ((a.servers || []).length ? ' ' + T.from + ' ' + a.servers.map(s => s.name).join(', ') : '')
              + (notes.length ? ' · ' + notes.join('; ') : ''), notes.length > 0);
            rows.replaceChildren(...values.map(v => {
              const tr = document.createElement('tr');
              const td = document.createElement('td'), n = document.createElement('div'), p = document.createElement('div');
              n.textContent = (v.path || '').split('/').pop(); p.textContent = v.path || ''; p.className = 'p'; td.append(n, p);
              tr.appendChild(td);
              const good = !v.status || v.status.startsWith('Good');
              tr.appendChild(cell(v.value == null ? '–' : v.value + (v.unit ? ' ' + v.unit : ''), 'v' + (good ? '' : ' bad')));
              return tr;
            }));
          } catch (e) { say(T.noAnswer + ': ' + (e.name === 'AbortError' ? 'timeout' : e.message), true); }
          finally { clearTimeout(timer); setTimeout(tick, 2000); }
        }
        tick();
        </script></body></html>
        """;
}
