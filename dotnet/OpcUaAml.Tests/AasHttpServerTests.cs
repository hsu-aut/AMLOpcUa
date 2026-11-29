using System.Net;
using System.Text.Json.Nodes;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>Idea 29, stage B (2026-11-29): the shells served over HTTP, read when asked.</summary>
public class AasHttpServerTests
{
    private static JsonObject Shells(string idShort) => new()
    {
        ["assetAdministrationShells"] = new JsonArray(new JsonObject
        {
            ["modelType"] = "AssetAdministrationShell",
            ["id"] = "urn:aml:1/aas",
            ["idShort"] = idShort,
            ["assetInformation"] = new JsonObject { ["assetKind"] = "Instance", ["globalAssetId"] = "urn:aml:1" },
        }),
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    [Fact]
    public async Task The_shells_are_read_at_the_base_address_with_its_key()
    {
        await using var server = await AasHttpServer.StartAsync(0, false, _ => Task.FromResult(Shells("Drilling")));

        var answer = await Http.GetAsync(server.Urls[0] + "/shells");
        var json = JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("Drilling", (string?)json["result"]![0]!["idShort"]);
        Assert.Equal("application/json", answer.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Without_the_key_nothing_is_read()
    {
        var calls = 0;
        await using var server = await AasHttpServer.StartAsync(0, false, _ => { calls++; return Task.FromResult(Shells("Drilling")); });

        var answer = await Http.GetAsync($"http://127.0.0.1:{server.Port}/shells");

        Assert.Equal((HttpStatusCode.Forbidden, 0), (answer.StatusCode, calls));
    }

    [Fact]
    public async Task Shells_that_cannot_be_given_now_say_why()
    {
        await using var server = await AasHttpServer.StartAsync(0, false, _ => throw new AasUnavailableException("Connect to the plant first."));

        var answer = await Http.GetAsync(server.Urls[0] + "/shells");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        Assert.Contains("Connect to the plant first.", await answer.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Requests_within_a_second_share_one_reading_and_later_ones_read_anew()
    {
        var calls = 0;
        await using var server = await AasHttpServer.StartAsync(0, false, async _ =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(100);
            return Shells("Drilling " + Volatile.Read(ref calls));
        });

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Http.GetStringAsync(server.Urls[0] + "/shells")));
        var together = Volatile.Read(ref calls);
        await Task.Delay(1300);
        var later = JsonNode.Parse(await Http.GetStringAsync(server.Urls[0] + "/shells"))!;

        Assert.Equal(1, together);
        Assert.Equal("Drilling 2", (string?)later["result"]![0]!["idShort"]);
    }

    [Fact]
    public async Task Writing_is_refused()
    {
        await using var server = await AasHttpServer.StartAsync(0, false, _ => Task.FromResult(Shells("Drilling")));

        var answer = await Http.PostAsync(server.Urls[0] + "/shells", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.MethodNotAllowed, answer.StatusCode);
    }

    [Fact]
    public async Task Stopped_it_answers_no_more()
    {
        var server = await AasHttpServer.StartAsync(0, false, _ => Task.FromResult(Shells("Drilling")));
        var url = server.Urls[0] + "/shells";
        await server.DisposeAsync();

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Http.GetAsync(url));
    }

    // Review 2026-11-29 (I2): a request whose target is no path is answered, not dropped.
    [Fact]
    public async Task A_request_without_a_path_is_answered()
    {
        await using var server = await AasHttpServer.StartAsync(0, false, _ => Task.FromResult(Shells("Drilling")));
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, server.Port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("GET ?x HTTP/1.1\r\nHost: x\r\n\r\n"));
        using var reader = new StreamReader(stream);

        var first = await reader.ReadLineAsync();

        Assert.StartsWith("HTTP/1.1 403", first);
    }

    // Review 2026-11-29 (I4): a failure is kept for its second as a success is: no new reading at every request.
    [Fact]
    public void A_failed_call_is_shared_as_a_success_is()
    {
        var calls = 0;
        var shared = new SharedCall<int>(_ => { Interlocked.Increment(ref calls); throw new AasUnavailableException("no"); }, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), CancellationToken.None);

        for (var i = 0; i < 3; i++) Assert.ThrowsAny<Exception>(() => shared.Get().GetAwaiter().GetResult());

        Assert.Equal(1, calls);
    }

    // Review 2026-11-29 (I4): a call is fresh for its second from when it ended, not from when it began.
    [Fact]
    public async Task A_call_is_fresh_from_when_it_ended()
    {
        var calls = 0;
        var shared = new SharedCall<int>(async _ => { Interlocked.Increment(ref calls); await Task.Delay(400); return calls; },
            TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(5), CancellationToken.None);

        await shared.Get();
        await shared.Get();

        Assert.Equal(1, calls);
    }

    // Review 2026-11-29 (minor): a web viewer's preflight is answered, for reading.
    [Fact]
    public async Task A_preflight_is_answered_for_reading()
    {
        await using var server = await AasHttpServer.StartAsync(0, false, _ => Task.FromResult(Shells("Drilling")));

        var answer = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Options, server.Urls[0] + "/shells"));

        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.Contains("GET", answer.Headers.GetValues("Access-Control-Allow-Methods").Single());
    }
}
