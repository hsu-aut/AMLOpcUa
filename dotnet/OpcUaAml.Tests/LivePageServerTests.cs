using System.Net;
using System.Net.Sockets;
using System.Text;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>Idea 26 (2026-11-29): the bound values as a small web page, for a tablet beside the plant.</summary>
public sealed class LivePageServerTests : IAsyncLifetime
{
    private LivePageServer? _server;
    private int _asked;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public async Task InitializeAsync()
    {
        _server = await LivePageServer.StartAsync(0, network: false, "Plant ST30", _ =>
        {
            Interlocked.Increment(ref _asked);
            return Task.FromResult("{\"values\":[{\"path\":\"Plant/ST30/Speed\",\"value\":\"1450\"}]}");
        });
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        if (_server != null) await _server.DisposeAsync();
    }

    private string Url(string path, bool token = true) =>
        $"http://127.0.0.1:{_server!.Port}{path}" + (token ? $"{(path.Contains('?') ? '&' : '?')}t={_server.Token}" : "");

    [Fact]
    public async Task The_page_comes_with_its_title_and_asks_for_the_values()
    {
        var response = await _http.GetAsync(Url("/"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/html", response.Content.Headers.ContentType?.ToString());
        Assert.Contains("Plant ST30", html);
        Assert.Contains("values?t=", html);
        Assert.Single(_server!.Urls);
        Assert.StartsWith($"http://127.0.0.1:{_server.Port}/?t=", _server.Urls[0]);
    }

    [Fact]
    public async Task The_values_come_as_json_from_the_plugin_each_time()
    {
        var first = await _http.GetStringAsync(Url("/values"));
        // A second apart, as the page asks: read anew (within a second they are shared).
        await Task.Delay(1200);
        await _http.GetStringAsync(Url("/values"));

        Assert.Contains("Plant/ST30/Speed", first);
        Assert.Equal(2, _asked);
    }

    [Theory]
    [InlineData("/", false, HttpStatusCode.Forbidden)]
    [InlineData("/values?t=wrong", false, HttpStatusCode.Forbidden)]
    [InlineData("/admin", true, HttpStatusCode.NotFound)]
    public async Task Without_its_key_or_elsewhere_nothing_is_given(string path, bool token, HttpStatusCode expected)
    {
        var response = await _http.GetAsync(Url(path, token));

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0, _asked);
    }

    [Fact]
    public async Task It_only_reads()
    {
        var response = await _http.PostAsync(Url("/values"), new StringContent("{}"));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(0, _asked);
    }

    // A client that sends nothing, or too much, does not hold the server.
    [Fact]
    public async Task A_client_that_sends_garbage_or_nothing_does_not_hold_it()
    {
        using (var silent = new TcpClient())
        {
            await silent.ConnectAsync(IPAddress.Loopback, _server!.Port);
            using var noisy = new TcpClient();
            await noisy.ConnectAsync(IPAddress.Loopback, _server.Port);
            await noisy.GetStream().WriteAsync(Encoding.ASCII.GetBytes(new string('x', 20_000) + "\r\n\r\n"));
            var response = await _http.GetAsync(Url("/values"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Stopped_it_answers_no_more()
    {
        var port = _server!.Port;
        await _server.DisposeAsync();
        _server = null;

        await Assert.ThrowsAsync<HttpRequestException>(() => _http.GetAsync($"http://127.0.0.1:{port}/"));
    }

    // Values the plugin cannot give are said on the page, not a broken connection; why goes to the
    // log, not to whoever asks (review 2026-12-02).
    [Fact]
    public async Task A_failing_value_source_gives_a_server_error()
    {
        await using var failing = await LivePageServer.StartAsync(0, network: false, "x", _ => throw new InvalidOperationException("no document"));
        var response = await _http.GetAsync($"http://127.0.0.1:{failing.Port}/values?t={failing.Token}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("The answer failed", await response.Content.ReadAsStringAsync());
    }

    // Review 2026-11-29 (I3): a plugin that does not answer in time is said, within the
    // request's deadline, not left hanging.
    [Fact]
    public async Task Values_not_given_in_time_are_said_within_the_deadline()
    {
        await using var slow = await LivePageServer.StartAsync(0, network: false, "x", async ct => { await Task.Delay(TimeSpan.FromSeconds(20), ct); return "{}"; });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var response = await _http.GetAsync($"http://127.0.0.1:{slow.Port}/values?t={slow.Token}");

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), watch.Elapsed.ToString());
    }

    // Review 2026-11-29 (I4): tablets asking at the same time, or within a second, share one read.
    [Fact]
    public async Task Tablets_asking_together_share_one_read()
    {
        var reads = 0;
        await using var shared = await LivePageServer.StartAsync(0, network: false, "x", async _ =>
        {
            Interlocked.Increment(ref reads);
            await Task.Delay(300);
            return "{\"values\":[]}";
        });
        var url = $"http://127.0.0.1:{shared.Port}/values?t={shared.Token}";

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _http.GetStringAsync(url)));
        await _http.GetStringAsync(url);

        Assert.Equal(1, reads);
    }

    // Review 2026-11-29 (I2): connections that never send a request are let go soon, and too many
    // at once are not all kept: a page asked for afterwards is answered.
    [Fact]
    public async Task Idle_connections_are_let_go_and_do_not_pile_up()
    {
        var idle = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 100; i++)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, _server!.Port);
                idle.Add(c);
            }
            await Task.Delay(TimeSpan.FromSeconds(3));
            var response = await _http.GetAsync(Url("/values"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(_server!.Open <= LivePageServer.MaxConnections, _server.Open.ToString());
        }
        finally { idle.ForEach(c => c.Dispose()); }
    }

    // Review 2026-11-29 (M3): the page speaks the plugin's language.
    [Fact]
    public async Task The_page_speaks_the_language_it_is_given()
    {
        await using var german = await LivePageServer.StartAsync(0, network: false, "Anlage", _ => Task.FromResult("{}"),
            new LivePageTexts("de", "Verbinde …", "Keine Werte", "Wert(e), gelesen", "von", "Keine Antwort"));

        var html = await _http.GetStringAsync($"http://127.0.0.1:{german.Port}/?t={german.Token}");

        Assert.Contains("lang=\"de\"", html);
        Assert.Contains("Verbinde …", html);
    }
}

/// <summary>What the read-only HTTP servers give away and how much one computer may take (review 2026-12-02).</summary>
public sealed class ReadOnlyHttpServerLimitTests
{
    [Fact]
    public async Task A_failed_answer_says_no_details_and_logs_them()
    {
        var logged = new List<string>();
        await using var server = await LivePageServer.StartAsync(0, network: false, "Plant",
            _ => throw new InvalidOperationException(@"C:\Users\someone\secret.aml is locked"));
        server.Log = logged.Add;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var response = await http.GetAsync($"http://127.0.0.1:{server.Port}/values?t={server.Token}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("secret", body);
        Assert.Contains(logged, l => l.Contains("secret.aml is locked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_computer_cannot_take_every_connection()
    {
        await using var server = await LivePageServer.StartAsync(0, network: false, "Plant", _ => Task.FromResult("{}"));
        var idle = new List<TcpClient>();
        try
        {
            // This computer may hold more than another (the browser and the editor's own page), still not all.
            for (var i = 0; i < ReadOnlyHttpServer.MaxConnectionsFromThisComputer; i++)
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, server.Port);
                idle.Add(c);
            }
            await Task.Delay(300);
            using var more = new TcpClient();
            await more.ConnectAsync(IPAddress.Loopback, server.Port);

            // Second review 2026-12-02: one more was dropped without a word; it is told to come back.
            var stream = more.GetStream();
            stream.ReadTimeout = 5000;
            var answer = await new StreamReader(stream).ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.StartsWith("HTTP/1.1 503", answer);
            Assert.Contains("Retry-After: ", answer);
            Assert.True(server.Open <= ReadOnlyHttpServer.MaxConnectionsFromThisComputer, server.Open.ToString());
            Assert.True(ReadOnlyHttpServer.MaxConnectionsPerAddress < ReadOnlyHttpServer.MaxConnectionsFromThisComputer);
            Assert.True(ReadOnlyHttpServer.MaxConnectionsFromThisComputer < ReadOnlyHttpServer.MaxConnections);
        }
        finally { idle.ForEach(c => c.Dispose()); }
    }

    // Second review 2026-12-02: the failure is said in the language of the page.
    [Fact]
    public async Task A_failed_answer_speaks_the_language_given()
    {
        await using var server = await LivePageServer.StartAsync(0, network: false, "Anlage", _ => throw new InvalidOperationException("x"));
        server.Texts = new HttpTexts("Die Antwort schlug fehl.", "Zu viele Verbindungen.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var body = await (await http.GetAsync($"http://127.0.0.1:{server.Port}/values?t={server.Token}")).Content.ReadAsStringAsync();

        Assert.Equal("Die Antwort schlug fehl.", body);
    }
}
