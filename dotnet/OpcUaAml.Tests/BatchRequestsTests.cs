using OpcUaAml.Addressing;
using OpcUaAml.Server;
using OpcUaAml.Binding;

namespace OpcUaAml.Tests;

/// <summary>
/// Industry round P3: many nodes in few requests give what the one-node calls give: paths, what a
/// variable holds, browse paths resolved, and values written with their rows in the write log.
/// </summary>
[Trait("Speed", "Slow")]
public class BatchRequestsTests : IAsyncLifetime
{
    private const string Ns = "http://example.org/WriteCall/";
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private NodeSetServerHost _host = null!;
    private string _pki = null!;
    private readonly string _audit = Directory.CreateTempSubdirectory("amlopcua-batch-audit-").FullName;

    private static UaNodeAddress Node(uint id) => new(Ns, UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public async Task InitializeAsync()
    {
        _pki = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);
        _host = await NodeSetServerHost.StartAsync(
            new[] { Fixtures.Path("writecall", "WriteCall.NodeSet2.xml"), Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_pki, "server") });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<UaClient> Connect() => UaClient.ConnectAsync(new UaConnectOptions
    {
        EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
        PkiRoot = Path.Combine(_pki, "client"), AuditFolder = _audit, Policy = AdminPolicy.Open,
    });

    private string[][] Rows()
    {
        var file = Path.Combine(_audit, $"writes-{DateTime.UtcNow:yyyy-MM}.csv");
        return File.Exists(file) ? File.ReadAllLines(file).Skip(1).Select(l => l.Split(',')).ToArray() : [];
    }

    [Fact]
    public async Task The_paths_of_many_nodes_are_those_PathAsync_gives_each()
    {
        await using var client = await Connect();
        var variables = (await ServerVariables.CollectAsync(client)).Variables.Select(v => v.Address).Take(80).ToList();
        var unknown = new UaNodeAddress(Mps500, UaIdType.Numeric, "999999");

        var paths = await client.PathTextsAsync([.. variables, unknown]);

        foreach (var v in variables)
            Assert.Equal(string.Join("/", (await client.PathAsync(v)).Skip(1).Select(p => p.DisplayName)), paths[v]);
        Assert.False(paths.ContainsKey(unknown));
    }

    [Fact]
    public async Task Many_variables_are_described_as_each_alone_and_a_node_that_is_none_says_why()
    {
        await using var client = await Connect();
        List<UaNodeAddress> nodes = [Node(1003), Node(1002), Node(1006), Node(1007), Node(1005)];

        var described = await client.DescribeVariablesAsync([.. nodes, Node(1000), new UaNodeAddress(Ns, UaIdType.Numeric, "999999")]);

        for (var i = 0; i < nodes.Count; i++) Assert.Equal(await client.DescribeVariableAsync(nodes[i]), described[i].Info);
        Assert.Null(described[^2].Info);
        Assert.Equal("BadAttributeIdInvalid", described[^2].Status);
        Assert.Equal("BadNodeIdUnknown", described[^1].Status);
    }

    [Fact]
    public async Task Browse_paths_resolved_together_give_each_its_node_or_its_problem()
    {
        await using var client = await Connect();
        var objects = new UaNodeAddress("http://opcfoundation.org/UA/", UaIdType.Numeric, "85");
        BrowsePathNodeId Path(params string[] names) =>
            new(objects, names.Select(n => new PathStep(null, false, true, Mps500, n)).ToList(), null);
        List<IndirectNodeId> ids = [Path("MPS500", "ST30_Processing", "MD_Drilling_unit"), Path("MPS500", "ST99"), Path("MPS500", "ST10_Distributing")];

        var resolved = await client.ResolveManyAsync(ids);

        Assert.Equal(await client.ResolveAsync(ids[0]), resolved[0].Address);
        Assert.Null(resolved[1].Address);
        Assert.Equal((await Assert.ThrowsAsync<AddressingException>(() => client.ResolveAsync(ids[1]))).Message, resolved[1].Problem!.Message);
        Assert.Equal(await client.ResolveAsync(ids[2]), resolved[2].Address);
    }

    [Fact]
    public async Task Values_written_together_each_leave_two_rows_and_what_cannot_be_written_is_not_sent()
    {
        await using var client = await Connect();

        var results = await client.WriteValuesAsync([(Node(1003), "4.5"), (Node(1007), "x"), (Node(1002), "many"), (Node(1002), "7")]);

        Assert.Equal([(true, "Good"), (false, "BadNotWritable"), (false, "BadTypeMismatch"), (true, "Good")], results.Select(r => (r!.Good, r.Status)));
        Assert.Equal(4.5, (await client.ReadAsync(Node(1003))).Value);
        Assert.Equal(7, (await client.ReadAsync(Node(1002))).Value);
        // Two values sent, two rows each: before, before, after, after.
        var rows = Rows();
        Assert.Equal(["Speed", "Count", "Speed", "Count"], rows.Select(r => r[12]));
        Assert.Equal(["before", "before", "after", "after"], rows.Select(r => r[2]));
        Assert.Equal(rows[0][1], rows[2][1]);
    }

    [Fact]
    public async Task With_stop_at_the_first_refusal_nothing_after_a_known_refusal_is_sent()
    {
        await using var client = await Connect();

        var results = await client.WriteValuesAsync([(Node(1003), "2.5"), (Node(1007), "x"), (Node(1002), "9")], stopAtFirstRefusal: true);

        Assert.True(results[0]!.Good);
        Assert.Equal("BadNotWritable", results[1]!.Status);
        Assert.Null(results[2]);
        Assert.NotEqual(9, (await client.ReadAsync(Node(1002))).Value);
    }

    [Fact]
    public async Task Model_values_go_in_requests_of_one_then_more_and_a_stop_is_looked_at_between_them()
    {
        await using var client = await Connect();
        var rows = Enumerable.Range(1, 25).Select(i => new ModelValueRow(null, "Speed", Node(1003), "Machine/Speed",
            i.ToString(System.Globalization.CultureInfo.InvariantCulture), "1.5", ModelValueState.Differs, null, null)).ToList();
        using var stop = new CancellationTokenSource();

        // Stopped after the first answer: the first request held one value, so the other 24 were not attempted.
        var report = await ModelValues.WriteEachAsync(client, rows, stopAtFirstRefusal: false, (_, _) => stop.Cancel(), stop.Token);

        Assert.Equal(ModelValueStop.Cancelled, report.Stopped);
        Assert.Single(report.Results);
        Assert.Equal(24, report.NotAttempted.Count);
        Assert.Equal(1.0, (await client.ReadAsync(Node(1003))).Value);

        var all = await ModelValues.WriteEachAsync(client, rows, stopAtFirstRefusal: false);
        Assert.Equal((ModelValueStop.None, 25), (all.Stopped, all.Written));
        Assert.Equal(25.0, (await client.ReadAsync(Node(1003))).Value);
        Assert.Equal(2 * 26, Rows().Length);
    }

    // Ruling 2026-12-03: with Stop at the first refusal, nothing after a value the server refuses is sent.
    [Fact]
    public async Task With_stop_at_the_first_refusal_nothing_after_a_value_the_server_refuses_is_sent()
    {
        await using var client = await Connect();
        var rows = Enumerable.Range(1, 5).Select(i => new ModelValueRow(null, $"Speed{i}", Node(1003), "Machine/Speed",
            (i * 10).ToString(System.Globalization.CultureInfo.InvariantCulture), "1.5", ModelValueState.Differs, null, null)).ToList();
        var asked = new List<string>();
        // The server refuses the second value; every other goes to the server as it is.
        async Task<IReadOnlyList<UaWriteResult?>> Server(IReadOnlyList<(UaNodeAddress Variable, string Text)> values, bool stopAtFirstRefusal, CancellationToken ct)
        {
            asked.AddRange(values.Select(v => v.Text));
            var results = new UaWriteResult?[values.Count];
            for (var k = 0; k < values.Count; k++)
                results[k] = values[k].Text == "20" ? new UaWriteResult(false, "BadOutOfRange")
                    : (await client.WriteValuesAsync([values[k]], stopAtFirstRefusal, ct))[0];
            return results;
        }

        var report = await ModelValues.WriteThroughAsync(Server, rows, stopAtFirstRefusal: true);

        Assert.Equal(["10", "20"], asked);
        Assert.Equal(ModelValueStop.Refused, report.Stopped);
        Assert.Equal(["Speed3", "Speed4", "Speed5"], report.NotAttempted.Select(r => r.What));
        Assert.Equal(10.0, (await client.ReadAsync(Node(1003))).Value);
        Assert.Equal(["10", "10"], Rows().Select(r => r[14]));
    }

    // Review 2026-12-03 (P3, M8): when the request for all browse paths failed, no value bound by one kept its variable from
    // the others; they are asked one at a time then.
    [Fact]
    public async Task Browse_paths_are_resolved_one_at_a_time_when_asking_all_at_once_fails()
    {
        await using var client = await Connect();
        var doc = Aml.Engine.CAEX.CAEXDocument.New_CAEXDocument();
        var element = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drilling");
        element.Attribute.Append("Value");
        var nodeId = element.Attribute.Append(AnnexANodeId.AttributeName);
        var root = nodeId.Attribute.Append("RootNodeId");
        root.Attribute.Append("NamespaceUri").Value = "http://opcfoundation.org/UA/";
        root.Attribute.Append("NumericId").Value = "85";
        var elements = nodeId.Attribute.Append("BrowsePath").Attribute.Append("Elements");
        var steps = new[] { "MPS500", "ST30_Processing", "MD_Drilling_unit" };
        for (var i = 0; i < steps.Length; i++)
        {
            var target = elements.Attribute.Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture)).Attribute.Append("TargetName");
            target.Attribute.Append("NamespaceUri").Value = Mps500;
            target.Attribute.Append("Name").Value = steps[i];
        }

        var resolved = await ModelBinder.ResolveIndirectAsync(doc, client,
            (_, _) => throw new Opc.Ua.ServiceResultException(Opc.Ua.StatusCodes.BadTooManyOperations));

        Assert.Equal(await client.ResolveAsync(AnnexANodeId.IndirectOf(element)!) with { ServerUri = null }, Assert.Single(resolved).Value);
    }
}
