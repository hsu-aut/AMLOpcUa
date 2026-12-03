using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Review 2026-12-03 (P3, I3): a server that states no OperationLimits but takes only small messages (as small PLCs do)
/// refused the requests for thousands of nodes at once (BadRequestTooLarge); they go in parts now, smaller ones when refused.
/// </summary>
[Trait("Speed", "Slow")]
public class SmallMessagesTests : IAsyncLifetime
{
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;
    private readonly string _folder = Directory.CreateTempSubdirectory("opcuaaml-small-messages-").FullName;

    public async Task InitializeAsync()
    {
        var nodeSet = LargePlant.WriteNodeSet(_folder, 50, 100);
        _host = await NodeSetServerHost.StartAsync(new[] { nodeSet }, new NodeSetServerOptions
        {
            Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_folder, "server"), Like = LimitsOnly(new PlcLimits { MaxMessageSize = 65536 }),
        });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(_folder, "client"), AuditFolder = Path.Combine(_folder, "audit"), Policy = AdminPolicy.Open,
        });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
    }

    private static List<UaNodeAddress> All() =>
        Enumerable.Range(1, 50).SelectMany(s => Enumerable.Range(1, 100).Select(v => LargePlant.Variable(s, v, 100))).ToList();

    [Fact]
    public async Task Five_thousand_values_are_read_in_parts()
    {
        var read = await _client.ReadManyAsync(All());

        Assert.All(read, r => Assert.True(r.Good, r.Status));
    }

    [Fact]
    public async Task Five_thousand_variables_are_described_and_their_paths_found_in_parts()
    {
        var all = All();

        var described = await _client.DescribeVariablesAsync(all);
        var paths = await _client.PathTextsAsync(all);

        Assert.All(described, d => Assert.Equal("Double", d.Info?.DataType));
        Assert.Equal(5000, paths.Count);
        Assert.Equal("LargePlant/Station007/Station007_Value042", paths[LargePlant.Variable(7, 42, 100)]);
    }

    [Fact]
    public async Task Thousands_of_browse_paths_are_resolved_in_parts()
    {
        var ids = Enumerable.Range(1, 30).SelectMany(s => Enumerable.Range(1, 100).Select(v => (IndirectNodeId)new BrowsePathNodeId(LargePlant.Station(s),
            [new PathStep(null, false, true, LargePlant.NamespaceUri, LargePlant.VariableName(s, v))], null))).ToList();

        var resolved = await _client.ResolveManyAsync(ids);

        Assert.All(resolved, r => Assert.NotNull(r.Address));
        Assert.Equal(LargePlant.Variable(3, 6, 100), resolved[205].Address);
    }

    [Fact]
    public async Task Five_thousand_values_are_written_in_requests_the_server_takes_each_with_its_rows()
    {
        var values = All().Select(a => (a, "33.5")).ToList();

        var results = await _client.WriteValuesAsync(values);

        Assert.All(results, r => Assert.True(r!.Good, r.Status));
        var rows = File.ReadAllLines(Path.Combine(_folder, "audit", $"writes-{DateTime.UtcNow:yyyy-MM}.csv")).Skip(1).Select(l => l.Split(',')).ToList();
        Assert.Equal(5000, rows.Count(r => r[2] == "before"));
        Assert.Equal(5000, rows.Count(r => r[2] == "after" && r[15] == "Good"));
    }

    // Review 2026-12-03 (P3, I3): the path of a variable is only shown; a server that could not give it failed the whole
    // comparison, or made a readable variable "unreadable".
    [Fact]
    public async Task Values_whose_paths_cannot_be_read_are_compared_and_shown_by_their_NodeId()
    {
        var doc = LargePlant.Document(1, 100, bound: 3, limitEvery: 0);
        foreach (var e in doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!.InternalElement["Station001"]!.InternalElement)
            e.Attribute["Value"]!.Value = "44";

        var failing = await ModelValues.CompareAsync(doc, _client, null, (_, _) => throw new Opc.Ua.ServiceResultException(Opc.Ua.StatusCodes.BadTooManyOperations));
        var missing = await ModelValues.CompareAsync(doc, _client, null, (_, _) => Task.FromResult<IReadOnlyDictionary<UaNodeAddress, string>>(new Dictionary<UaNodeAddress, string>()));

        foreach (var rows in new[] { failing, missing })
        {
            Assert.Equal(3, rows.Count);
            Assert.All(rows, r => Assert.Equal(ModelValueState.Differs, r.State));
            Assert.Equal(LargePlant.Variable(1, 1, 100).ToString(), rows[0].VariablePath);
        }
    }

    // Review 2026-12-03 (P3, M4): a request of more values than the server's MaxNodesPerWrite was split by the stack; the
    // client keeps to it itself, and model values grow their requests up to it only.
    [Fact]
    public async Task Values_go_in_requests_no_larger_than_the_servers_MaxNodesPerWrite()
    {
        await using var host = await NodeSetServerHost.StartAsync(new[] { LargePlant.WriteNodeSet(Path.Combine(_folder, "limited"), 1, 20) }, new NodeSetServerOptions
        {
            Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_folder, "server-limited"), Like = LimitsOnly(new PlcLimits { MaxNodesPerWrite = 5 }),
        });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(_folder, "client"), AuditFolder = Path.Combine(_folder, "audit-limited"), Policy = AdminPolicy.Open,
        });
        var rows = Enumerable.Range(1, 20).Select(v => new ModelValueRow(null, $"V{v}", LargePlant.Variable(1, v, 20), null, "7", "1",
            ModelValueState.Differs, null, null)).ToList();
        var sizes = new List<int>();

        Assert.Equal(5, client.WriteLimit);
        var report = await ModelValues.WriteThroughAsync(async (values, stop, ct) => { sizes.Add(values.Count); return await client.WriteValuesAsync(values, stop, ct); },
            rows, stopAtFirstRefusal: false, limit: client.WriteLimit);

        Assert.Equal(20, report.Written);
        Assert.Equal([1, 5, 5, 5, 4], sizes);
    }

    /// <summary>The practice plant with these limits only, as a small PLC has them (no PLC structures).</summary>
    private static PlcProfile LimitsOnly(PlcLimits limits) =>
        new() { Name = "limits", Description = "a server with small limits", Structures = false, Limits = limits };
}
