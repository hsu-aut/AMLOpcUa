using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Industry round P2b: an online change of a PLC program adds a namespace. The session's table was the
/// one read when connecting, so a binding into the new namespace was "not on this server" until the next
/// connection. The client reads the server's namespaces once more before it says so.
/// </summary>
[Trait("Speed", "Slow")]
public class OnlineNamespaceTests : IAsyncLifetime
{
    private const string Added = "urn:online-change:line1";
    private static readonly UaNodeAddress Late = new(Added, UaIdType.String, "Late");
    private string _pki = "";
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;

    public async Task InitializeAsync()
    {
        _pki = Directory.CreateTempSubdirectory("opcuaaml-online-ns-").FullName;
        _host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_pki, "server"), Like = PlcProfile.S7 });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(_pki, "client"),
        });
        // The online change, as the control file of uaaml serve gives it.
        _host.Control($"namespace {Added} Late");
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
        try { Directory.Delete(_pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task A_node_in_a_namespace_added_while_connected_is_read()
    {
        Assert.DoesNotContain(Added, _client.NamespaceTable);

        var read = await _client.ReadAsync(Late);

        Assert.True(read.Good, read.Status);
        Assert.Equal(0.0, read.Value);
        Assert.Contains(Added, _client.NamespaceTable);
    }

    [Fact]
    public async Task A_node_in_a_namespace_added_while_connected_is_watched_at_once()
    {
        var seen = new List<UaReadResult>();

        await using var watch = await _client.WatchAsync(new[] { Late }, r => { lock (seen) seen.Add(r); }, 200);

        for (var i = 0; i < 50 && !Saw(seen, r => r.Good); i++) await Task.Delay(100);
        Assert.True(Saw(seen, r => r.Good), string.Join(", ", seen.Select(r => r.Status)));
        Assert.False(Saw(seen, r => !r.Good), "told refused first");
    }

    [Fact]
    public async Task A_browse_path_into_a_namespace_added_while_connected_is_resolved()
    {
        var objects = new UaNodeAddress("http://opcfoundation.org/UA/", UaIdType.Numeric, "85");

        var found = await _client.ResolveAsync(new BrowsePathNodeId(objects, [new PathStep(null, false, true, Added, "Late")], null));

        Assert.Equal(Late, found);
    }

    private static bool Saw(List<UaReadResult> seen, Func<UaReadResult, bool> what) { lock (seen) return seen.Any(what); }
}
