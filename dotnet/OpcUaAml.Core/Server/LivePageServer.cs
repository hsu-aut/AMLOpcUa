// The bound values of a document as a small web page (idea 26, 2026-11-29), for a tablet beside
// the plant: a browser opens the address, the page asks for the values every two seconds and
// shows them. Only reading: GET of the page and of the values, nothing else. A random key in the
// address (?t=…) keeps chance visitors out; it is no password. On this computer only unless
// network is asked for.
//
// Served by ReadOnlyHttpServer (TcpListener, one request per connection, at most MaxConnections,
// two seconds for a request; moved there for the AAS served live, 2026-11-29); tablets asking
// within a second share one read of the values (SharedCall).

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

public sealed class LivePageServer : ReadOnlyHttpServer
{
    /// <summary>Connections served at once; one more is closed at once (a slow or silent client cannot gather them).</summary>
    public new const int MaxConnections = ReadOnlyHttpServer.MaxConnections;

    private static readonly TimeSpan ValuesTime = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan Shared = TimeSpan.FromSeconds(1);

    private readonly string _page;
    private readonly SharedCall<string> _read;

    /// <summary>The key every request has to carry (?t=…).</summary>
    public string Token { get; }

    /// <summary>The addresses to open, with the key: this computer's, and with network its addresses and name too.</summary>
    public IReadOnlyList<string> Urls { get; }

    private LivePageServer(TcpListener listener, bool network, string title, Func<CancellationToken, Task<string>> values, LivePageTexts texts)
        : base(listener, network)
    {
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        _page = LivePage.Html(title, Token, texts);
        _read = new SharedCall<string>(values, Shared, ValuesTime, Stopping);
        var urls = new List<string> { $"http://127.0.0.1:{Port}/?t={Token}" };
        if (network) urls.AddRange(OwnHosts().Select(h => $"http://{h}:{Port}/?t={Token}"));
        Urls = urls;
    }

    /// <summary>
    /// Starts serving at <paramref name="port"/> (0: any free one). <paramref name="values"/> gives the
    /// values as JSON; requests within a second share one call. It has four seconds.
    /// </summary>
    public static Task<LivePageServer> StartAsync(int port, bool network, string title, Func<CancellationToken, Task<string>> values,
        LivePageTexts? texts = null, AdminPolicy? policy = null)
    {
        var listener = Listen(port, network, policy);
        LivePageServer server;
        try { server = new LivePageServer(listener, network, title, values, texts ?? LivePageTexts.English); }
        catch
        {
            listener.Stop();
            throw;
        }
        server.Begin();
        return Task.FromResult(server);
    }

    private const string PageHeaders =
        "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'\r\n";

    protected override async Task<HttpAnswer> AnswerAsync(string method, string target)
    {
        var q = target.IndexOf('?');
        var path = q < 0 ? target : target[..q];
        string? token = null;
        if (q >= 0)
            foreach (var pair in target[(q + 1)..].Split('&'))
                if (pair.StartsWith("t=", StringComparison.Ordinal)) token = Uri.UnescapeDataString(pair[2..]);
        if (path is not ("/" or "/index.html" or "/values")) return new HttpAnswer(404, "text/plain", "Not found.", PageHeaders);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token ?? ""), Encoding.ASCII.GetBytes(Token)))
            return new HttpAnswer(403, "text/plain", "The address lacks its key; open the one the plugin shows.", PageHeaders);
        if (method != "GET") return new HttpAnswer(405, "text/plain", "Only reading.", PageHeaders);
        if (path != "/values") return new HttpAnswer(200, "text/html; charset=utf-8", _page, PageHeaders);
        try
        {
            var json = await _read.Get().WaitAsync(ValuesTime, Stopping).ConfigureAwait(false);
            return new HttpAnswer(200, "application/json; charset=utf-8", json, PageHeaders);
        }
        catch (TimeoutException) { return new HttpAnswer(504, "text/plain; charset=utf-8", "The plugin did not answer in time.", PageHeaders); }
        catch (OperationCanceledException) when (!Stopping.IsCancellationRequested) { return new HttpAnswer(504, "text/plain; charset=utf-8", "The plugin did not answer in time.", PageHeaders); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new HttpAnswer(500, "text/plain; charset=utf-8", Failure(ex, "the values"), PageHeaders); }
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
