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
}
