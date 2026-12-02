// A small HTTP server that only answers reading (moved out of the live page, idea 26, for the AAS
// served live, idea 29 stage B, 2026-11-29). Over TcpListener: HttpListener needs a URL reservation
// with administrator rights for anything but localhost. One request per connection, then it closes.
// Off the caller's thread throughout (it is the editor's UI thread): accepting, reading and stopping
// never wait for it. At most MaxConnections at once, each given two seconds for its request.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace OpcUaAml.Server;

/// <summary>What the server says itself, in the language of the page: a failed answer, and too many connections.</summary>
public sealed record HttpTexts(string Failed, string Busy)
{
    public static HttpTexts English { get; } = new("The answer failed. The log of the program serving this says why.",
        "Too many connections from this computer; try again in a few seconds.");
}

/// <summary>An answer: status, content type, body, and headers of its own (each ending in CRLF).</summary>
public sealed record HttpAnswer(int Status, string ContentType, string Body, string ExtraHeaders = "");

public abstract class ReadOnlyHttpServer : IAsyncDisposable
{
    /// <summary>Connections served at once; one more is closed at once (a slow or silent client cannot gather them).</summary>
    public const int MaxConnections = 64;

    /// <summary>Connections one address may hold at once, so one computer cannot take them all (review 2026-12-02).</summary>
    public const int MaxConnectionsPerAddress = 16;

    /// <summary>Connections this computer may hold: the browser beside the editor opens several, and the editor's pages too.</summary>
    public const int MaxConnectionsFromThisComputer = 48;

    /// <summary>The texts of the server's own answers; English unless the plugin gives its language.</summary>
    public HttpTexts Texts { get; set; } = HttpTexts.English;

    /// <summary>Told why an answer failed; the client is told only that it did (review 2026-12-02).</summary>
    public Action<string>? Log { get; set; }

    private const int MaxRequest = 8 * 1024;
    private static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WriteTime = TimeSpan.FromSeconds(3);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private int _open;

    /// <summary>Connections held now by each address.</summary>
    private readonly Dictionary<IPAddress, int> _byAddress = new();

    public int Port { get; }

    /// <summary>Whether other computers reach it, not only this one.</summary>
    public bool Network { get; }

    /// <summary>Connections being served now.</summary>
    public int Open => Volatile.Read(ref _open);

    /// <summary>Cancelled when the server stops.</summary>
    protected CancellationToken Stopping => _stop.Token;

    protected ReadOnlyHttpServer(TcpListener listener, bool network)
    {
        _listener = listener;
        Network = network;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// A started listener at <paramref name="port"/> (0: any free one), on this computer only unless
    /// <paramref name="network"/>, which the administrator may lock (the machine's policy when null).
    /// </summary>
    protected static TcpListener Listen(int port, bool network, AdminPolicy? policy = null)
    {
        if (network) AdminPolicy.Effective(policy).Demand(PolicyAction.NetworkServe);
        TcpListener listener;
        if (network)
        {
            listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
        }
        else listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        return listener;
    }

    /// <summary>
    /// What a client is told when answering <paramref name="what"/> failed: that it did, not why, as the
    /// message may name a path or a server; the why goes to <see cref="Log"/> (review 2026-12-02).
    /// </summary>
    protected string Failure(Exception ex, string what)
    {
        // Named by what was asked, not by the address: that carries the key.
        try { Log?.Invoke($"Answering {what} failed: {ex.GetType().Name}: {ex.Message}"); }
        catch (Exception) { /* the client is answered all the same */ }
        return Texts.Failed;
    }

    /// <summary>Starts taking connections; called once the server is ready to answer.</summary>
    protected void Begin() => _ = Task.Run(AcceptAsync);

    /// <summary>The answer to a request; <paramref name="target"/> is the path with its query.</summary>
    protected abstract Task<HttpAnswer> AnswerAsync(string method, string target);

    /// <summary>The addresses others reach it at: this computer's IPv4 addresses (with a gateway first, none link-local) and its name.</summary>
    protected static IReadOnlyList<string> OwnHosts()
    {
        var hosts = new List<string>();
        try
        {
            hosts.AddRange(NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .OrderByDescending(p => p.GatewayAddresses.Count > 0)
                .SelectMany(p => p.UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                .Select(a => a.ToString()).Distinct());
        }
        catch (NetworkInformationException) { /* the name does */ }
        try { hosts.Add(Dns.GetHostName()); }
        catch (SocketException) { /* the addresses do */ }
        return hosts;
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
            var address = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (!Take(address))
            {
                // Told to come back, not dropped without a word (second review 2026-12-02).
                _ = Task.Run(() => RefuseAsync(client));
                continue;
            }
            if (Interlocked.Increment(ref _open) > MaxConnections)
            {
                Interlocked.Decrement(ref _open);
                Give(address);
                client.Dispose();
                continue;
            }
            _ = Task.Run(() => ServeAsync(client, address));
        }
    }

    /// <summary>Answers 503 with Retry-After at once, without waiting for the request, and closes.</summary>
    private async Task RefuseAsync(TcpClient client)
    {
        try
        {
            using (client)
            using (var writing = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                writing.CancelAfter(WriteTime);
                await WriteAsync(client.GetStream(), new HttpAnswer(503, "text/plain; charset=utf-8", Texts.Busy, "Retry-After: 2\r\n"), writing.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    private bool Take(IPAddress address)
    {
        lock (_byAddress)
        {
            _byAddress.TryGetValue(address, out var held);
            if (held >= (IPAddress.IsLoopback(address) ? MaxConnectionsFromThisComputer : MaxConnectionsPerAddress)) return false;
            _byAddress[address] = held + 1;
            return true;
        }
    }

    private void Give(IPAddress address)
    {
        lock (_byAddress)
        {
            if (!_byAddress.TryGetValue(address, out var held)) return;
            if (held <= 1) _byAddress.Remove(address);
            else _byAddress[address] = held - 1;
        }
    }

    private async Task ServeAsync(TcpClient client, IPAddress address)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                (string Method, string Target)? request;
                using (var reading = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    reading.CancelAfter(RequestTime);
                    request = await ReadRequestAsync(stream, reading.Token).ConfigureAwait(false);
                }
                HttpAnswer answer;
                if (request == null) answer = new HttpAnswer(400, "text/plain", "Bad request.");
                else
                    try { answer = await AnswerAsync(request.Value.Method, request.Value.Target).ConfigureAwait(false); }
                    // Whatever went wrong in answering, the client gets an answer, not a closed connection.
                    // What failed is logged, not sent: a message may name a path or a server (review 2026-12-02).
                    catch (Exception ex) when (ex is not OperationCanceledException || !_stop.IsCancellationRequested)
                    {
                        answer = new HttpAnswer(500, "text/plain; charset=utf-8", Failure(ex, "a request"));
                    }
                using var writing = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                writing.CancelAfter(WriteTime);
                await WriteAsync(stream, answer, writing.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The client went, took too long or sent too much, or the server stopped: nothing to answer.
        }
        finally
        {
            Interlocked.Decrement(ref _open);
            Give(address);
        }
    }

    private static async Task<(string Method, string Target)?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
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
                return (line[0], line[1]);
            }
            if (length == buffer.Length) return null;
        }
    }

    private static async Task WriteAsync(NetworkStream stream, HttpAnswer answer, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(answer.Body);
        var reason = answer.Status switch
        {
            200 => "OK", 204 => "No Content", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
            503 => "Service Unavailable", 504 => "Gateway Timeout", _ => "Internal Server Error",
        };
        var head = $"HTTP/1.1 {answer.Status} {reason}\r\nContent-Type: {answer.ContentType}\r\nContent-Length: {bytes.Length}\r\n"
                   + "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n"
                   + answer.ExtraHeaders + (answer.Status == 405 ? "Allow: GET\r\n" : "") + "Connection: close\r\n\r\n";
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

/// <summary>
/// One call shared by the requests within a time: the call under way, or one that ended less than
/// <c>fresh</c> ago, failed or not (a failure is not retried at every request), else a new one with
/// <c>deadline</c>. Fresh counts from the end: a call that takes longer than <c>fresh</c> is not
/// followed at once by the next (review 2026-11-29).
/// </summary>
public sealed class SharedCall<T>(Func<CancellationToken, Task<T>> call, TimeSpan fresh, TimeSpan deadline, CancellationToken stopping)
{
    private readonly object _gate = new();
    private Task<T>? _call;
    private long _ended;

    public Task<T> Get()
    {
        lock (_gate)
        {
            if (_call != null && (!_call.IsCompleted || Environment.TickCount64 - Volatile.Read(ref _ended) < fresh.TotalMilliseconds)) return _call;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            cts.CancelAfter(deadline);
            _call = Task.Run(async () =>
            {
                try { return await call(cts.Token).ConfigureAwait(false); }
                finally
                {
                    Volatile.Write(ref _ended, Environment.TickCount64);
                    cts.Dispose();
                }
            });
            return _call;
        }
    }
}
