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

    // Values the plugin cannot give are said on the page, not a broken connection.
    [Fact]
    public async Task A_failing_value_source_gives_a_server_error_with_its_reason()
    {
        await using var failing = await LivePageServer.StartAsync(0, network: false, "x", _ => throw new InvalidOperationException("no document"));
        var response = await _http.GetAsync($"http://127.0.0.1:{failing.Port}/values?t={failing.Token}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("no document", await response.Content.ReadAsStringAsync());
    }
}
