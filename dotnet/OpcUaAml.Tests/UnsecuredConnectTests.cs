using System.Text.Json.Nodes;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Connections without security (industry round, P4): asked for once per connection when the
/// caller wants that, locked by the administrator for other computers, and serving to the
/// network locked as well.
/// </summary>
[Trait("Speed", "Slow")]
public class UnsecuredConnectTests : IClassFixture<NodeSetServerFixture>
{
    private readonly NodeSetServerFixture _server;

    public UnsecuredConnectTests(NodeSetServerFixture server) => _server = server;

    private static AdminPolicy Locked(string json)
    {
        var folder = Directory.CreateTempSubdirectory("amlopcua-policy-").FullName;
        File.WriteAllText(Path.Combine(folder, "policy.json"), json);
        return AdminPolicy.Load(Path.Combine(folder, "policy.json"));
    }

    private UaConnectOptions Options(bool secure, Func<string, Task<bool>>? ask = null, AdminPolicy? policy = null) => new()
    {
        EndpointUrl = _server.Host.EndpointUrl, UseSecurity = secure, AcceptUntrustedServerCertificates = true,
        PkiRoot = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]),
        ConfirmUnsecured = ask, Policy = policy ?? AdminPolicy.Open,
    };

    [Fact]
    public async Task An_unsecured_endpoint_is_asked_for_and_declining_does_not_connect()
    {
        var asked = new List<string>();

        await Assert.ThrowsAsync<UnsecuredDeclinedException>(() =>
            UaClient.ConnectAsync(Options(false, url => { asked.Add(url); return Task.FromResult(false); })));

        Assert.Single(asked);
        Assert.StartsWith("opc.tcp://", asked[0]);
    }

    [Fact]
    public async Task Agreeing_connects_unsecured()
    {
        var asked = 0;

        await using var client = await UaClient.ConnectAsync(Options(false, _ => { asked++; return Task.FromResult(true); }));

        Assert.Equal(1, asked);
        Assert.False(client.Secured);
    }

    [Fact]
    public async Task A_secured_connection_is_not_asked_for()
    {
        var asked = 0;

        await using var client = await UaClient.ConnectAsync(Options(true, _ => { asked++; return Task.FromResult(false); }));

        Assert.Equal(0, asked);
        Assert.True(client.Secured);
    }

    [Fact]
    public async Task This_computer_is_reached_unsecured_even_when_the_administrator_locked_it()
    {
        // The practice plant and the document server run here: their traffic never reaches a network.
        await using var client = await UaClient.ConnectAsync(Options(false, policy: Locked("""{ "allowInsecure": false }""")));

        Assert.False(client.Secured);
    }

    [Fact]
    public async Task Serving_to_the_network_is_refused_when_the_administrator_locked_it()
    {
        var policy = Locked("""{ "allowNetworkServe": false }""");
        var pki = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);

        var nodeSet = await Assert.ThrowsAsync<PolicyLockedException>(() => NodeSetServerHost.StartAsync([Fixtures.Path("writecall", "WriteCall.NodeSet2.xml")],
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = pki, Network = true, Policy = policy }));
        var document = await Assert.ThrowsAsync<PolicyLockedException>(() => AmlServerHost.StartAsync(
            Aml.Engine.CAEX.CAEXDocument.New_CAEXDocument(Aml.Engine.CAEX.CAEXDocument.CAEXSchema.CAEX3_0),
            new AmlServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = pki, Network = true, Policy = policy }));
        var page = await Assert.ThrowsAsync<PolicyLockedException>(() => LivePageServer.StartAsync(0, network: true, "x",
            _ => Task.FromResult("[]"), policy: policy));
        var aas = await Assert.ThrowsAsync<PolicyLockedException>(() => AasHttpServer.StartAsync(0, true, _ => Task.FromResult(new JsonObject()), policy));

        Assert.All(new[] { nodeSet, document, page, aas }, e => Assert.Equal(PolicyAction.NetworkServe, e.Action));
        await using var local = await LivePageServer.StartAsync(0, network: false, "x", _ => Task.FromResult("[]"), policy: policy);
    }
}
