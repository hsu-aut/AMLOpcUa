using System.Diagnostics;
using Opc.Ua;
using OpcUaAml.Server;
using OpcUaAml.Testing;

namespace OpcUaAml.Tests;

/// <summary>
/// The line between a client and the plant, cut as a dead Wi-Fi cuts it
/// (silently, the sockets stay open) or dropped as a pulled cable and a
/// restarted switch drop it (closed at once).
/// </summary>
[Trait("Speed", "Slow")]
public class TcpRelayTests
{
    private static async Task<(NodeSetServerHost Host, TcpRelay Relay, string Pki)> StartAsync()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-relay-").FullName;
        var host = await NodeSetServerHost.StartAsync(new[] { DiTestServer.DiPath },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        return (host, TcpRelay.Start(new Uri(host.EndpointUrl).Port), pki);
    }

    private static Task<UaClient> ConnectAsync(TcpRelay relay, string endpoint, string pki, int timeoutMs = 1500) =>
        UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = relay.Through(endpoint), UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(pki, "client"), OperationTimeoutMs = timeoutMs,
        });

    private static readonly OpcUaAml.Addressing.UaNodeAddress State =
        new("http://opcfoundation.org/UA/", OpcUaAml.Addressing.UaIdType.Numeric, "2259");

    [Fact]
    public async Task A_read_times_out_while_the_line_is_cut_and_works_after_restore()
    {
        var (host, relay, pki) = await StartAsync();
        await using (host)
        await using (relay)
        {
            await using var client = await ConnectAsync(relay, host.EndpointUrl, pki);
            Assert.True((await client.ReadAsync(State)).Good);
            Assert.Equal(1, relay.Connections);

            relay.Cut();
            var watch = Stopwatch.StartNew();
            var ex = await Assert.ThrowsAsync<ServiceResultException>(() => client.ReadAsync(State));
            watch.Stop();
            relay.Restore();

            // Silent: no answer until the client gives up, not a closed connection at once.
            Assert.Equal(StatusCodes.BadRequestTimeout, ex.StatusCode);
            Assert.True(watch.ElapsedMilliseconds >= 1000, $"{watch.ElapsedMilliseconds} ms");
            Assert.Equal(1, relay.Connections);
            Assert.True((await client.ReadAsync(State)).Good);
        }
    }

    [Fact]
    public async Task A_cut_for_a_while_restores_itself()
    {
        var (host, relay, pki) = await StartAsync();
        await using (host)
        await using (relay)
        {
            await using var client = await ConnectAsync(relay, host.EndpointUrl, pki, timeoutMs: 5000);

            relay.Cut(TimeSpan.FromMilliseconds(1200));
            var watch = Stopwatch.StartNew();
            var read = await client.ReadAsync(State);

            Assert.True(read.Good);
            Assert.InRange(watch.ElapsedMilliseconds, 1000, 4500);
        }
    }

    [Fact]
    public async Task A_dropped_line_fails_at_once_and_refuses_until_restored()
    {
        var (host, relay, pki) = await StartAsync();
        await using (host)
        await using (relay)
        {
            await using var client = await ConnectAsync(relay, host.EndpointUrl, pki, timeoutMs: 5000);

            relay.Drop();
            var watch = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<Exception>(() => client.ReadAsync(State));
            watch.Stop();
            await Assert.ThrowsAsync<UaConnectionException>(() => ConnectAsync(relay, host.EndpointUrl, pki));
            relay.Restore();
            await using var again = await ConnectAsync(relay, host.EndpointUrl, pki);

            Assert.True(watch.ElapsedMilliseconds < 4000, $"{watch.ElapsedMilliseconds} ms");
            Assert.True(relay.Dropped >= 1);
            Assert.True((await again.ReadAsync(State)).Good);
        }
    }

    [Fact]
    public void Through_names_the_relay_in_an_endpoint()
    {
        using var relay = TcpRelay.Start(4840);

        Assert.Equal($"opc.tcp://127.0.0.1:{relay.Port}/AMLOpcUa", relay.Through("opc.tcp://127.0.0.1:4840/AMLOpcUa"));
    }
}
