// The shells served live (idea 29, stage B, 2026-11-29): an AAS and Submodel repository for reading
// (AasApi) at http://<host>:<port>/<key>/, the environment built anew for the requests of each
// second (SharedCall) with the values read then. The key is the first segment of the base address:
// AAS clients append their paths to it and would drop a query. It keeps chance visitors out; it is
// no password. On this computer only unless network is asked for.

using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace OpcUaAml.Server;

/// <summary>The shells cannot be given now (no document, no server connected …): the message says why.</summary>
public sealed class AasUnavailableException(string message) : Exception(message);

public sealed class AasHttpServer : ReadOnlyHttpServer
{
    private static readonly TimeSpan ReadTime = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Shared = TimeSpan.FromSeconds(1);
    private const string JsonType = "application/json; charset=utf-8";
    // Web viewers of AAS read from other origins; only reading is served.
    private const string Headers = "Access-Control-Allow-Origin: *\r\n";

    private readonly SharedCall<JsonObject> _environment;

    /// <summary>The key, the first segment of every path.</summary>
    public string Token { get; }

    /// <summary>The base addresses to give an AAS client: this computer's, and with network its addresses and name too.</summary>
    public IReadOnlyList<string> Urls { get; }

    private AasHttpServer(TcpListener listener, bool network, Func<CancellationToken, Task<JsonObject>> environment) : base(listener, network)
    {
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        _environment = new SharedCall<JsonObject>(environment, Shared, ReadTime, Stopping);
        var urls = new List<string> { $"http://127.0.0.1:{Port}/{Token}" };
        if (network) urls.AddRange(OwnHosts().Select(h => $"http://{h}:{Port}/{Token}"));
        Urls = urls;
    }

    /// <summary>
    /// Starts serving at <paramref name="port"/> (0: any free one). <paramref name="environment"/> gives the shells with
    /// the values read now, or throws AasUnavailableException; requests within a second share one call, which has six seconds.
    /// </summary>
    public static Task<AasHttpServer> StartAsync(int port, bool network, Func<CancellationToken, Task<JsonObject>> environment,
        AdminPolicy? policy = null)
    {
        var listener = Listen(port, network, policy);
        AasHttpServer server;
        try { server = new AasHttpServer(listener, network, environment); }
        catch
        {
            listener.Stop();
            throw;
        }
        server.Begin();
        return Task.FromResult(server);
    }

    protected override async Task<HttpAnswer> AnswerAsync(string method, string target)
    {
        var q = target.IndexOf('?');
        var path = q < 0 ? target : target[..q];
        var query = q < 0 ? null : target[(q + 1)..];
        // A target that is no path ("?x", "*") has no key either.
        var slash = path.Length < 2 ? -1 : path.IndexOf('/', 1);
        var key = slash < 0 ? path.TrimStart('/') : path[1..slash];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(Token)))
            return Error(403, "The address lacks its key; use the base address the plugin shows.");
        var rest = slash < 0 ? "/" : path[slash..];
        // A web viewer asks first whether it may read with its headers: it may, only reading.
        if (method == "OPTIONS")
            return new HttpAnswer(204, "text/plain", "", Headers + "Access-Control-Allow-Methods: GET, OPTIONS\r\nAccess-Control-Allow-Headers: *\r\nAccess-Control-Max-Age: 600\r\n");
        if (method != "GET") return Answer(AasApi.Answer(new JsonObject(), method, rest, query));
        JsonObject environment;
        try { environment = await _environment.Get().WaitAsync(ReadTime, Stopping).ConfigureAwait(false); }
        catch (AasUnavailableException ex) { return Error(503, ex.Message); }
        catch (TimeoutException) { return Error(504, "The plugin did not answer in time."); }
        catch (OperationCanceledException) when (!Stopping.IsCancellationRequested) { return Error(504, "The plugin did not answer in time."); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Error(500, Failure(ex, "the shells")); }
        return Answer(AasApi.Answer(environment, method, rest, query));
    }

    private static HttpAnswer Answer((int Status, string Json) answer) => new(answer.Status, JsonType, answer.Json, Headers);

    private static HttpAnswer Error(int status, string text) =>
        new(status, JsonType, new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject
            {
                ["code"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["messageType"] = "Error",
                ["text"] = text,
                ["timestamp"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            }),
        }.ToJsonString(), Headers);
}
