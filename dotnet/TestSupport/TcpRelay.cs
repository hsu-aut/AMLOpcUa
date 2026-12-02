// A line between a client and a server that a test can cut. Compiled into
// both test projects (linked, not a library of its own), so it never ships.
//
// Cut stalls the line as a dead Wi-Fi does: nothing is forwarded, nothing is
// closed, the client hears nothing until its own timeouts say so; what was
// sent comes through when the line is restored, as TCP retransmits it. Drop
// closes every connection hard (reset) as a pulled cable or a restarted
// switch does, and refuses new ones until Restore.

using System.Net;
using System.Net.Sockets;

namespace OpcUaAml.Testing;

public sealed class TcpRelay : IAsyncDisposable, IDisposable
{
    private readonly TcpListener _listener;
    private readonly IPEndPoint _target;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(TcpClient Client, TcpClient Server)> _pairs = new();
    private readonly object _lock = new();
    private TaskCompletionSource _open = NewOpen(true);
    private bool _dropped;
    private CancellationTokenSource? _cutTimer;

    private TcpRelay(int targetPort, string targetHost)
    {
        _target = new IPEndPoint(IPAddress.Parse(targetHost), targetPort);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoopAsync();
    }

    /// <summary>A relay on a free port of the loopback address to the port given.</summary>
    public static TcpRelay Start(int targetPort, string targetHost = "127.0.0.1") => new(targetPort, targetHost);

    /// <summary>The port clients connect to.</summary>
    public int Port { get; }

    /// <summary>Connections open now.</summary>
    public int Connections { get { lock (_lock) return _pairs.Count; } }

    /// <summary>How many connections Drop closed so far.</summary>
    public int Dropped { get; private set; }

    /// <summary>The endpoint URL with the relay's port in place of the server's.</summary>
    public string Through(string endpointUrl) => new UriBuilder(endpointUrl) { Host = "127.0.0.1", Port = Port }.Uri.ToString().TrimEnd('/');

    /// <summary>
    /// Stops forwarding, silently: sockets stay open, nothing is closed, the
    /// bytes wait. With a duration, the line comes back by itself after it.
    /// </summary>
    public void Cut(TimeSpan? duration = null)
    {
        lock (_lock)
        {
            _cutTimer?.Cancel();
            _cutTimer = null;
            if (_open.Task.IsCompleted) _open = NewOpen(false);
            if (duration is not { } d) return;
            var timer = _cutTimer = new CancellationTokenSource();
            _ = Task.Delay(d, timer.Token).ContinueWith(t => { if (!t.IsCanceled) Restore(); }, TaskScheduler.Default);
        }
    }

    /// <summary>Closes every connection at once (reset), and refuses new ones until <see cref="Restore"/>.</summary>
    public void Drop()
    {
        List<(TcpClient, TcpClient)> pairs;
        lock (_lock)
        {
            _dropped = true;
            pairs = _pairs.ToList();
            _pairs.Clear();
            Dropped += pairs.Count;
        }
        foreach (var (client, server) in pairs) { Reset(client); Reset(server); }
    }

    /// <summary>Forwards again, and accepts connections again after a drop.</summary>
    public void Restore()
    {
        lock (_lock)
        {
            _cutTimer?.Cancel();
            _cutTimer = null;
            _dropped = false;
            _open.TrySetResult();
        }
    }

    private static TaskCompletionSource NewOpen(bool open)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (open) tcs.SetResult();
        return tcs;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception) { return; }
            bool dropped;
            lock (_lock) dropped = _dropped;
            if (dropped) { Reset(client); continue; }
            var server = new TcpClient();
            try { await server.ConnectAsync(_target, _stop.Token).ConfigureAwait(false); }
            catch (Exception)
            {
                Reset(client);
                server.Dispose();
                continue;
            }
            client.NoDelay = server.NoDelay = true;
            lock (_lock) _pairs.Add((client, server));
            _ = PumpAsync(client, server);
            _ = PumpAsync(server, client);
        }
    }

    /// <summary>Copies one direction; waits for the line to be open before each write.</summary>
    private async Task PumpAsync(TcpClient from, TcpClient to)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            var input = from.GetStream();
            var output = to.GetStream();
            while (true)
            {
                var n = await input.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                if (n == 0) break;
                Task open;
                lock (_lock) open = _open.Task;
                await open.WaitAsync(_stop.Token).ConfigureAwait(false);
                await output.WriteAsync(buffer.AsMemory(0, n), _stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Closed by the other side, by Drop or by Dispose.
        }
        lock (_lock)
        {
            var i = _pairs.FindIndex(p => (p.Client == from && p.Server == to) || (p.Client == to && p.Server == from));
            if (i >= 0) _pairs.RemoveAt(i);
        }
        Close(to);
        Close(from);
    }

    private static void Close(TcpClient client)
    {
        try { client.Client.Shutdown(SocketShutdown.Both); } catch (Exception) { }
        client.Dispose();
    }

    private static void Reset(TcpClient client)
    {
        try { client.Client.LingerState = new LingerOption(true, 0); } catch (Exception) { }
        client.Dispose();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        Restore();
        Drop();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
