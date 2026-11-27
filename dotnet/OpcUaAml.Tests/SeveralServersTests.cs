using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Several servers at once (2026-11-27): two NodeSet servers on one computer are two
/// servers, each with an ApplicationUri and a name of its own, so a client tells them apart.
/// </summary>
public class SeveralServersTests
{
    private static async Task<(NodeSetServerHost Host, UaClient Client)> StartAsync(string pki, string? instance)
    {
        var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server-" + (instance ?? "default")), Instance = instance ?? "NodeSetServer" });
        var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        return (host, client);
    }

    [Fact]
    [Trait("Speed", "Slow")]
    public async Task Two_servers_of_one_computer_have_their_own_uri_and_name()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-several-").FullName;
        var (first, a) = await StartAsync(pki, null);
        await using var _ = first;
        await using var __ = a;
        var (second, b) = await StartAsync(pki, "ST20");
        await using var ___ = second;
        await using var ____ = b;

        Assert.Equal(OwnApplicationUris.NodeSetServer, a.ServerUri);
        Assert.Equal("urn:AMLOpcUa:ST20", b.ServerUri);
        Assert.Equal("AMLOpcUa NodeSet server", a.ServerName);
        Assert.Equal("AMLOpcUa ST20", b.ServerName);
    }

    // Review 2026-11-27: with two servers connected, a binding naming none was read from both.
    [Fact]
    [Trait("Speed", "Slow")]
    public async Task A_binding_naming_no_server_is_skipped_by_a_client_that_takes_none()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-several-").FullName;
        var (host, client) = await StartAsync(pki, null);
        await using var _ = host;
        await using var __ = client;
        var doc = Aml.Engine.CAEX.CAEXDocument.New_CAEXDocument(Aml.Engine.CAEX.CAEXDocument.CAEXSchema.CAEX3_0);
        var speed = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Speed");
        OpcUaAml.Addressing.AnnexANodeId.Write(speed, new OpcUaAml.Addressing.UaNodeAddress("http://hsu-hh.de/UA/MPS500/", OpcUaAml.Addressing.UaIdType.Numeric, "1074"));
        speed.Attribute.Append("Value");

        var taken = await ValueSnapshot.ApplyAsync(doc, client);
        client.TakesUnnamedBindings = false;
        var skipped = await ValueSnapshot.ApplyAsync(doc, client);

        Assert.Equal((1, 0), (taken.Read, taken.Skipped));
        Assert.Equal((0, 1), (skipped.Read, skipped.Skipped));
        Assert.True(client.Serves(client.ServerUri));
        Assert.False(client.Serves(null));
    }
}
