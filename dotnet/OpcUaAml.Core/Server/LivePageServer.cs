// The bound values of a document as a small web page (idea 26, 2026-11-29), for a tablet beside
// the plant: a browser opens the address, the page asks for the values every two seconds and
// shows them. Only reading: GET of the page and of the values, nothing else. A random key in the
// address (?t=…) keeps chance visitors out; it is no password. On this computer only unless
// network is asked for.
//
// A small HTTP server of its own over TcpListener: HttpListener needs a URL reservation with
// administrator rights for anything but localhost. One request per connection, then it closes.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace OpcUaAml.Server;

public sealed class LivePageServer : IAsyncDisposable
{
    private const int MaxRequest = 8 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener;
    private readonly Func<CancellationToken, Task<string>> _values;
    private readonly string _page;
    private readonly CancellationTokenSource _stop = new();
    private Task? _accepting;

    /// <summary>The key every request has to carry (?t=…).</summary>
    public string Token { get; }

    public int Port { get; }

    /// <summary>Whether other computers reach it, not only this one.</summary>
    public bool Network { get; }

    /// <summary>The addresses to open, with the key: this computer's, and with network its names and addresses too.</summary>
    public IReadOnlyList<string> Urls { get; }

    private LivePageServer(TcpListener listener, bool network, string title, Func<CancellationToken, Task<string>> values)
    {
        _listener = listener;
        _values = values;
        Network = network;
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _page = LivePage.Html(title, Token);
        var urls = new List<string> { $"http://127.0.0.1:{Port}/?t={Token}" };
        if (network)
        {
            urls.Add($"http://{Dns.GetHostName()}:{Port}/?t={Token}");
            urls.AddRange(OwnAddresses().Select(a => $"http://{a}:{Port}/?t={Token}"));
        }
        Urls = urls;
    }

    /// <summary>
    /// Starts serving at <paramref name="port"/> (0: any free one). <paramref name="values"/> gives the
    /// values as JSON, once per request for them; it runs where the caller can read its document.
    /// </summary>
    public static Task<LivePageServer> StartAsync(int port, bool network, string title, Func<CancellationToken, Task<string>> values)
    {
        TcpListener listener;
        if (network)
        {
            listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
        }
        else listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var server = new LivePageServer(listener, network, title, values);
        server._accepting = server.AcceptAsync();
        return Task.FromResult(server);
    }

    private static IEnumerable<string> OwnAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) when (_stop.IsCancellationRequested) { return; }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            timeout.CancelAfter(RequestTimeout);
            try
            {
                var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, timeout.Token);
                var (status, type, body) = request == null ? (400, "text/plain", "Bad request.") : await AnswerAsync(request.Value, timeout.Token);
                await WriteAsync(stream, status, type, body, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The client went, took too long or sent too much: nothing to answer.
            }
        }
    }

    private static async Task<(string Method, string Path, string? Token)?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequest];
        var length = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length, buffer.Length - length), ct);
            if (read == 0) return null;
            length += read;
            var text = Encoding.ASCII.GetString(buffer, 0, length);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal) || text.Contains("\n\n", StringComparison.Ordinal))
            {
                var line = text.Split('\n')[0].TrimEnd('\r').Split(' ');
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

    private async Task<(int, string, string)> AnswerAsync((string Method, string Path, string? Token) request, CancellationToken ct)
    {
        if (request.Path is not ("/" or "/index.html" or "/values")) return (404, "text/plain", "Not found.");
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(request.Token ?? ""), Encoding.ASCII.GetBytes(Token)))
            return (403, "text/plain", "The address lacks its key; open the one the plugin shows.");
        if (request.Method != "GET") return (405, "text/plain", "Only reading.");
        if (request.Path != "/values") return (200, "text/html; charset=utf-8", _page);
        try { return (200, "application/json; charset=utf-8", await _values(ct)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return (500, "text/plain; charset=utf-8", ex.Message); }
    }

    private static async Task WriteAsync(NetworkStream stream, int status, string type, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = status switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Internal Server Error" };
        var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\n"
                   + "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n"
                   + (status == 405 ? "Allow: GET\r\n" : "") + "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        if (_accepting != null) { try { await _accepting; } catch (Exception) { /* stopped */ } }
        _stop.Dispose();
    }
}

/// <summary>The page itself: one file, no outside script, asks for values?t=… every two seconds.</summary>
internal static class LivePage
{
    public static string Html(string title, string token) => Template
        .Replace("{{TITLE}}", WebUtility.HtmlEncode(title), StringComparison.Ordinal)
        .Replace("{{TOKEN}}", token, StringComparison.Ordinal);

    private const string Template = """
        <!doctype html>
        <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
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
        <h1>{{TITLE}}</h1><p id="state">Connecting …</p><table><tbody id="rows"></tbody></table>
        <script>
        const rows = document.getElementById('rows'), state = document.getElementById('state');
        function cell(text, cls) { const td = document.createElement('td'); td.textContent = text; if (cls) td.className = cls; return td; }
        async function tick() {
          try {
            const r = await fetch('values?t={{TOKEN}}', { cache: 'no-store' });
            if (!r.ok) throw new Error(await r.text());
            const a = await r.json();
            if (a.refused) { state.textContent = 'No values: ' + a.refused + (a.problems && a.problems.length ? ' (' + a.problems.join('; ') + ')' : ''); rows.replaceChildren(); return; }
            state.textContent = (a.values || []).length + ' value(s), read ' + new Date(a.readAt || Date.now()).toLocaleTimeString()
              + ((a.servers || []).length ? ' from ' + a.servers.map(s => s.name).join(', ') : '');
            rows.replaceChildren(...(a.values || []).map(v => {
              const tr = document.createElement('tr');
              const name = (v.path || '').split('/').pop();
              const td = document.createElement('td'), n = document.createElement('div'), p = document.createElement('div');
              n.textContent = name; p.textContent = v.path || ''; p.className = 'p'; td.append(n, p);
              tr.appendChild(td);
              tr.appendChild(cell((v.value ?? '–') + (v.unit ? ' ' + v.unit : ''), 'v' + (v.status && v.status !== 'Good' ? ' bad' : '')));
              return tr;
            }));
          } catch (e) { state.textContent = 'No answer: ' + e.message; state.className = 'bad'; return; }
          state.className = '';
        }
        tick(); setInterval(tick, 2000);
        </script></body></html>
        """;
}
