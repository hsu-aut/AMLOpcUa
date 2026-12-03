using System.Globalization;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Client.ComplexTypes;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// The practice plant as a PLC behaves (<c>uaaml serve --nodeset ... --like s7</c>):
/// limits a real S7-1500 sets, structures (UDT, DTL), values that report a broken
/// sensor, a namespace added while it runs, a second plant with the same
/// ApplicationUri. What later work tests reconnects, quality and limits against.
/// </summary>
[Trait("Speed", "Slow")]
public class PlcProfileTests
{
    private static readonly string Mps500File = Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml");
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));

    /// <summary>ST30's drill spindle speed, a Double the simulation moves.</summary>
    private static readonly UaNodeAddress SpindleSpeed = Node(1167);

    private static UaNodeAddress Plc(string id) => new(PlcProfile.NamespaceUri, UaIdType.String, id);

    private static string NewPki() => Directory.CreateTempSubdirectory("opcuaaml-plc-").FullName;

    private static Task<NodeSetServerHost> StartAsync(string pki, PlcProfile? like, bool simulate = false, int? port = null,
        string? applicationUri = null, string server = "server") =>
        NodeSetServerHost.StartAsync(new[] { Mps500File }, new NodeSetServerOptions
        {
            Port = port ?? NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, server), Simulate = simulate,
            Like = like, ApplicationUri = applicationUri,
        });

    private static Task<UaClient> ConnectAsync(string endpoint, string pki, int timeoutMs = 15000) => UaClient.ConnectAsync(new UaConnectOptions
    {
        EndpointUrl = endpoint, UseSecurity = false, AcceptUntrustedServerCertificates = true,
        PkiRoot = Path.Combine(pki, "client"), OperationTimeoutMs = timeoutMs,
    });

    private static PlcProfile S7With(Func<PlcLimits, PlcLimits> change) => PlcProfile.S7 with { Limits = change(PlcLimits.S7) };

    private static async Task<DataValue> ReadRawAsync(ISession session, NodeId id)
    {
        var response = await session.ReadAsync(null, 0, TimestampsToReturn.Both,
            new ReadValueIdCollection { new ReadValueId { NodeId = id, AttributeId = Attributes.Value } }, CancellationToken.None);
        return response.Results[0];
    }

    [Fact]
    public void The_S7_profile_sets_the_limits_of_a_small_S7_1500()
    {
        var s7 = PlcLimits.S7;

        Assert.Equal(10, s7.MaxSessions);
        Assert.Equal(10, s7.MaxSubscriptionsPerSession);
        Assert.Equal(1000, s7.MaxMonitoredItems);
        Assert.Equal(5, s7.MaxBrowseContinuationPoints);
        Assert.Equal(1000, s7.MaxReferencesPerNode);
        Assert.Equal(1000, s7.MaxNodesPerRead);
        Assert.Equal(1000, s7.MaxNodesPerWrite);
        Assert.Equal(500, s7.MaxNodesPerBrowse);
        Assert.Equal(500, s7.MaxNodesPerTranslateBrowsePathsToNodeIds);
        Assert.Equal(1000, s7.MaxNodesPerRegisterNodes);
        Assert.Equal(500, s7.MaxMonitoredItemsPerCall);
        Assert.Equal(100, s7.MaxNodesPerMethodCall);
        Assert.Equal(1024 * 1024, s7.MaxMessageSize);
        Assert.Same(PlcProfile.S7, PlcProfile.Named("s7"));
        Assert.Null(PlcProfile.Named("rockwell"));
    }

    [Fact]
    public void A_limit_is_set_by_its_name()
    {
        var limits = PlcLimits.S7.With("MaxSessions", 3).With("maxmonitoreditems", 20);

        Assert.Equal(3, limits.MaxSessions);
        Assert.Equal(20, limits.MaxMonitoredItems);
        Assert.Throws<ArgumentException>(() => PlcLimits.S7.With("MaxCoffee", 1));
        Assert.Throws<ArgumentException>(() => PlcLimits.S7.With("MaxSessions", 0));
    }

    [Fact]
    public async Task The_eleventh_session_is_refused()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7);
        var clients = new List<UaClient>();
        try
        {
            for (var i = 0; i < 10; i++) clients.Add(await ConnectAsync(host.EndpointUrl, pki));

            var ex = await Assert.ThrowsAsync<UaConnectionException>(() => ConnectAsync(host.EndpointUrl, pki));

            Assert.Equal(StatusCodes.BadTooManySessions, Assert.IsType<ServiceResultException>(ex.InnerException).StatusCode);
        }
        finally
        {
            foreach (var c in clients) await c.DisposeAsync();
        }
    }

    [Fact]
    public async Task The_operation_limits_are_advertised_and_kept()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var session = client.Session;

        var advertised = new Dictionary<NodeId, int>
        {
            [VariableIds.Server_ServerCapabilities_OperationLimits_MaxNodesPerRead] = 1000,
            [VariableIds.Server_ServerCapabilities_OperationLimits_MaxNodesPerWrite] = 1000,
            [VariableIds.Server_ServerCapabilities_OperationLimits_MaxNodesPerBrowse] = 500,
            [VariableIds.Server_ServerCapabilities_OperationLimits_MaxNodesPerTranslateBrowsePathsToNodeIds] = 500,
            [VariableIds.Server_ServerCapabilities_OperationLimits_MaxNodesPerRegisterNodes] = 1000,
            [VariableIds.Server_ServerCapabilities_OperationLimits_MaxMonitoredItemsPerCall] = 500,
            [VariableIds.Server_ServerCapabilities_OperationLimits_MaxNodesPerMethodCall] = 100,
            [VariableIds.Server_ServerCapabilities_MaxBrowseContinuationPoints] = 5,
            // OPC 10000-5 6.3.2 (1.05): what this build keeps itself is advertised too.
            [VariableIds.Server_ServerCapabilities_MaxSessions] = 10,
            [VariableIds.Server_ServerCapabilities_MaxSubscriptionsPerSession] = 10,
            [VariableIds.Server_ServerCapabilities_MaxMonitoredItems] = 1000,
        };
        foreach (var (id, value) in advertised)
            Assert.Equal(value, Convert.ToInt32((await ReadRawAsync(session, id)).Value, CultureInfo.InvariantCulture));

        // One node more than MaxNodesPerRead: the whole request is refused. The stack's session
        // splits a request by the limits the server advertises; told none, it sends it whole.
        session.OperationLimits.MaxNodesPerRead = 0;
        var tooMany = new ReadValueIdCollection(Enumerable.Range(0, 1001)
            .Select(_ => new ReadValueId { NodeId = VariableIds.Server_ServerStatus_State, AttributeId = Attributes.Value }));
        var ex = await Assert.ThrowsAsync<ServiceResultException>(() =>
            session.ReadAsync(null, 0, TimestampsToReturn.Neither, tooMany, CancellationToken.None));
        Assert.Equal(StatusCodes.BadTooManyOperations, ex.StatusCode);
    }

    [Fact]
    public async Task Subscriptions_beyond_the_limit_of_a_session_are_refused()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, S7With(l => l with { MaxSubscriptionsPerSession = 2 }));
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        await using var other = await ConnectAsync(host.EndpointUrl, pki);

        async Task<Subscription> SubscribeAsync(ISession session)
        {
            var subscription = new Subscription(session.DefaultSubscription) { PublishingInterval = 1000 };
            session.AddSubscription(subscription);
            await subscription.CreateAsync();
            return subscription;
        }

        await SubscribeAsync(client.Session);
        await SubscribeAsync(client.Session);
        var ex = await Assert.ThrowsAsync<ServiceResultException>(() => SubscribeAsync(client.Session));
        Assert.Equal(StatusCodes.BadTooManySubscriptions, ex.StatusCode);
        // Per session: another session still gets its own.
        Assert.True((await SubscribeAsync(other.Session)).Created);
    }

    [Fact]
    public async Task Monitored_items_beyond_the_limit_of_the_server_are_refused()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, S7With(l => l with { MaxMonitoredItems = 20 }));
        await using var first = await ConnectAsync(host.EndpointUrl, pki);
        await using var second = await ConnectAsync(host.EndpointUrl, pki);

        async Task<IReadOnlyList<MonitoredItem>> WatchAsync(ISession session, int count)
        {
            var subscription = new Subscription(session.DefaultSubscription) { PublishingInterval = 1000 };
            session.AddSubscription(subscription);
            await subscription.CreateAsync();
            var items = Enumerable.Range(0, count).Select(_ => new MonitoredItem(subscription.DefaultItem)
            {
                StartNodeId = VariableIds.Server_ServerStatus_CurrentTime, AttributeId = Attributes.Value, SamplingInterval = 1000,
            }).ToList();
            subscription.AddItems(items);
            await subscription.ApplyChangesAsync();
            return items;
        }

        var fifteen = await WatchAsync(first.Session, 15);
        var ten = await WatchAsync(second.Session, 10);

        Assert.All(fifteen, i => Assert.True(i.Created, i.Status.Error?.ToString()));
        // Twenty in all, over every session: five of the second ten are refused.
        Assert.Equal(5, ten.Count(i => i.Created));
        Assert.Equal(5, ten.Count(i => i.Status.Error?.StatusCode == StatusCodes.BadTooManyMonitoredItems));
    }

    [Fact]
    public async Task Browsing_returns_continuation_points_and_the_sixth_drops_the_first()
    {
        var pki = NewPki();
        // The Server object has more than three references; the server cuts at three, whatever the client asks.
        await using var host = await StartAsync(pki, S7With(l => l with { MaxReferencesPerNode = 3 }));
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var session = client.Session;

        async Task<byte[]> BrowseAsync()
        {
            var response = await session.BrowseAsync(null, null, 0, new BrowseDescriptionCollection
            {
                new BrowseDescription
                {
                    NodeId = ObjectIds.Server, BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences, IncludeSubtypes = true,
                    NodeClassMask = 0, ResultMask = (uint)BrowseResultMask.All,
                },
            }, CancellationToken.None);
            var result = response.Results[0];
            Assert.True(StatusCode.IsGood(result.StatusCode), result.StatusCode.ToString());
            Assert.Equal(3, result.References.Count);
            Assert.NotNull(result.ContinuationPoint);
            return result.ContinuationPoint;
        }

        var points = new List<byte[]>();
        for (var i = 0; i < 6; i++) points.Add(await BrowseAsync());

        var next = await session.BrowseNextAsync(null, false, new ByteStringCollection { points[0], points[5] }, CancellationToken.None);

        Assert.Equal(StatusCodes.BadContinuationPointInvalid, next.Results[0].StatusCode.Code);
        Assert.True(StatusCode.IsGood(next.Results[1].StatusCode));
        Assert.NotEmpty(next.Results[1].References);
    }

    [Fact]
    public async Task A_response_larger_than_the_message_size_is_refused()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, S7With(l => l with { MaxMessageSize = 64 * 1024 }));
        await using var client = await ConnectAsync(host.EndpointUrl, pki);

        // The namespace array, 900 times: far more than 64 KB.
        var big = new ReadValueIdCollection(Enumerable.Range(0, 900)
            .Select(_ => new ReadValueId { NodeId = VariableIds.Server_NamespaceArray, AttributeId = Attributes.Value }));
        var ex = await Assert.ThrowsAsync<ServiceResultException>(() =>
            client.Session.ReadAsync(null, 0, TimestampsToReturn.Neither, big, CancellationToken.None));

        Assert.Contains(ex.StatusCode, new[] { StatusCodes.BadResponseTooLarge, StatusCodes.BadEncodingLimitsExceeded, StatusCodes.BadRequestTooLarge });
    }

    [Fact]
    public async Task Without_a_profile_the_plant_stays_as_it_was()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, null);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);

        Assert.DoesNotContain(PlcProfile.NamespaceUri, client.NamespaceTable);
        var points = await ReadRawAsync(client.Session, VariableIds.Server_ServerCapabilities_MaxBrowseContinuationPoints);
        Assert.NotEqual(5, Convert.ToInt32(points.Value, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Structures_of_the_PLC_are_decoded_by_a_client_with_a_complex_type_system()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7, simulate: true);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var session = client.Session;

        await new ComplexTypeSystem(session).LoadAsync();

        var ns = (ushort)session.NamespaceUris.GetIndex(PlcProfile.NamespaceUri);
        var end = (await ReadRawAsync(session, new NodeId("\"DB_ST10\".\"LastCycleEnd\"", ns))).Value;
        var dtl = Assert.IsAssignableFrom<BaseComplexType>(Assert.IsType<ExtensionObject>(end).Body);
        Assert.Equal((ushort)DateTime.UtcNow.Year, dtl["YEAR"]);
        Assert.InRange((byte)dtl["MONTH"], (byte)1, (byte)12);
        Assert.Equal(new[] { "YEAR", "MONTH", "DAY", "WEEKDAY", "HOUR", "MINUTE", "SECOND", "NANOSECOND" }, dtl.GetPropertyNames());

        var status = (await ReadRawAsync(session, new NodeId("\"DB_ST30\".\"Status\"", ns))).Value;
        var udt = Assert.IsAssignableFrom<BaseComplexType>(Assert.IsType<ExtensionObject>(status).Body);
        Assert.Equal(new[] { "Running", "Mode", "CycleCount", "CycleTime", "Message", "LastCycleEnd" }, udt.GetPropertyNames());
        Assert.IsType<bool>(udt["Running"]);
        Assert.IsType<uint>(udt["CycleCount"]);
        // A DTL inside the UDT: a nested structure.
        Assert.Equal((ushort)DateTime.UtcNow.Year, Assert.IsAssignableFrom<BaseComplexType>(udt["LastCycleEnd"])["YEAR"]);
    }

    [Fact]
    public async Task A_station_counts_its_cycles_in_its_status()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7, simulate: true);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var session = client.Session;
        await new ComplexTypeSystem(session).LoadAsync();
        var id = new NodeId("\"DB_ST10\".\"Status\"", (ushort)session.NamespaceUris.GetIndex(PlcProfile.NamespaceUri));

        async Task<uint> CyclesAsync() =>
            (uint)((BaseComplexType)((ExtensionObject)(await ReadRawAsync(session, id)).Value).Body)["CycleCount"];

        var before = await CyclesAsync();
        uint after = before;
        for (var i = 0; i < 30 && after == before; i++)
        {
            await Task.Delay(500);
            after = await CyclesAsync();
        }
        Assert.True(after > before);
    }

    [Fact]
    public async Task A_value_made_bad_or_uncertain_is_read_so_and_good_again()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7, simulate: true);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);

        host.SetStatus(SpindleSpeed, StatusCodes.BadSensorFailure);
        var bad = await client.ReadAsync(SpindleSpeed);
        // The simulation does not make it good again behind the test's back.
        await Task.Delay(1200);
        var stillBad = await client.ReadAsync(SpindleSpeed);
        host.SetStatus(SpindleSpeed, StatusCodes.UncertainLastUsableValue);
        var uncertain = await client.ReadAsync(SpindleSpeed);
        host.SetStatus(SpindleSpeed, StatusCodes.UncertainEngineeringUnitsExceeded);
        var exceeded = await client.ReadAsync(SpindleSpeed);
        host.SetStatus(SpindleSpeed, StatusCodes.Good);
        var good = await client.ReadAsync(SpindleSpeed);

        Assert.Equal("BadSensorFailure", bad.Status);
        Assert.Equal("BadSensorFailure", stillBad.Status);
        Assert.Equal("UncertainLastUsableValue", uncertain.Status);
        Assert.Equal("UncertainEngineeringUnitsExceeded", exceeded.Status);
        Assert.True(good.Good, good.Status);
    }

    [Fact]
    public async Task A_watching_client_is_told_of_a_broken_sensor()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();

        await using (await client.WatchAsync(new[] { SpindleSpeed }, r => seen.Enqueue(r.Status), 200))
        {
            for (var i = 0; i < 20 && seen.IsEmpty; i++) await Task.Delay(100);
            host.SetStatus(SpindleSpeed, StatusCodes.BadSensorFailure);
            for (var i = 0; i < 50 && !seen.Contains("BadSensorFailure"); i++) await Task.Delay(100);
        }

        Assert.Contains("BadSensorFailure", seen);
    }

    // Whole-branch review, M3: live values write an Uncertain value (marked); a snapshot, uaaml read and watch dropped it.
    [Fact]
    public async Task An_uncertain_value_is_taken_as_a_value_and_named_uncertain_by_the_snapshot_and_uaaml()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        host.Control($"status {SpindleSpeed} UncertainLastUsableValue");
        var doc = Aml.Engine.CAEX.CAEXDocument.New_CAEXDocument();
        var element = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Spindle");
        OpcUaAml.Addressing.AnnexANodeId.Write(element, SpindleSpeed with { ServerUri = client.ServerUri });
        element.Attribute.Append("Value");

        var snapshot = await ValueSnapshot.ApplyAsync(doc, client);
        var read = await client.ReadAsync(SpindleSpeed);
        var line = OpcUaAml.Tool.Program.ValueLine(read);

        Assert.Equal(1, snapshot.Read);
        Assert.False(string.IsNullOrEmpty(element.Attribute["Value"]!.Value));
        Assert.Contains(snapshot.Problems, p => p.Contains("uncertain (UncertainLastUsableValue)"));
        Assert.StartsWith(read.ValueText!, line);
        Assert.Contains("uncertain (UncertainLastUsableValue", line);
    }

    [Fact]
    public async Task Control_commands_set_a_status_and_add_a_namespace()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);

        var reply = host.Control($"status {SpindleSpeed} bad-sensor");
        var read = await client.ReadAsync(SpindleSpeed);
        host.Control($"status {SpindleSpeed} UncertainLastUsableValue");
        var uncertain = await client.ReadAsync(SpindleSpeed);
        host.Control($"status {SpindleSpeed} good");
        var good = await client.ReadAsync(SpindleSpeed);

        Assert.Contains("BadSensorFailure", reply);
        Assert.Equal("BadSensorFailure", read.Status);
        Assert.Equal("UncertainLastUsableValue", uncertain.Status);
        Assert.True(good.Good);
        Assert.Throws<ArgumentException>(() => host.Control("status nsu=urn:nothing;i=1 bad-sensor"));
        Assert.Throws<ArgumentException>(() => host.Control($"status {SpindleSpeed} rather-bad"));
        Assert.Throws<ArgumentException>(() => host.Control("dance"));
    }

    [Fact]
    public async Task A_namespace_added_while_running_is_in_the_namespace_array_with_its_node()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        const string uri = "urn:Line2:OnlineChange";

        var added = host.AddNamespace(uri, "NewSignal");
        var array = (string[])(await ReadRawAsync(client.Session, VariableIds.Server_NamespaceArray)).Value;
        // The session's table is from connect time; a client reads it again to resolve the new node.
        await client.Session.FetchNamespaceTablesAsync();
        var value = await ReadRawAsync(client.Session, ExpandedNodeId.ToNodeId(new ExpandedNodeId(added.Identifier, 0, uri, 0), client.Session.NamespaceUris));
        var objects = await client.BrowseAsync(null);

        Assert.Contains(uri, array);
        Assert.Equal(uri, added.NamespaceUri);
        Assert.True(StatusCode.IsGood(value.StatusCode), value.StatusCode.ToString());
        Assert.Contains(objects, o => o.Address == added);
        // Twice is once.
        Assert.Equal(added, host.AddNamespace(uri, "NewSignal"));
    }

    [Fact]
    public async Task The_control_file_is_followed_until_quit()
    {
        var pki = NewPki();
        await using var host = await StartAsync(pki, PlcProfile.S7);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var file = Path.Combine(pki, "control.txt");
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var follow = PlantControl.FollowAsync(file, host, log.Enqueue, TimeSpan.FromMilliseconds(100), cts.Token);
        await File.AppendAllTextAsync(file, $"# a comment\nstatus {SpindleSpeed} bad-sensor\nnonsense here\n");
        string status = "";
        for (var i = 0; i < 50 && status != "BadSensorFailure"; i++)
        {
            await Task.Delay(100);
            status = (await client.ReadAsync(SpindleSpeed)).Status;
        }
        await File.AppendAllTextAsync(file, "quit\n");
        await follow.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("BadSensorFailure", status);
        Assert.Contains(log, l => l.Contains("nonsense", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_plants_may_have_the_same_ApplicationUri_on_two_ports()
    {
        var pki = NewPki();
        const string uri = "urn:SIMATIC.S7-1500.OPC-UA.Application:PLC_1";
        await using var first = await StartAsync(pki, PlcProfile.S7, applicationUri: uri, server: "first");
        await using var second = await StartAsync(pki, PlcProfile.S7, applicationUri: uri, server: "second");
        await using var a = await ConnectAsync(first.EndpointUrl, pki);
        await using var b = await ConnectAsync(second.EndpointUrl, pki);

        Assert.NotEqual(first.EndpointUrl, second.EndpointUrl);
        Assert.Equal(uri, a.ServerUri);
        Assert.Equal(uri, b.ServerUri);
    }

    [Fact]
    public async Task A_restart_on_the_same_port_keeps_the_certificate()
    {
        var pki = NewPki();
        var port = NodeSetServerFixture.FreePort();
        string Thumbprint() => Directory.GetFiles(Path.Combine(pki, "server", "own", "certs"), "*.der").Single();

        var host = await StartAsync(pki, PlcProfile.S7, port: port);
        var before = await File.ReadAllBytesAsync(Thumbprint());
        await host.DisposeAsync();
        await using var again = await StartAsync(pki, PlcProfile.S7, port: port);
        await using var client = await ConnectAsync(again.EndpointUrl, pki);

        Assert.False(again.CertificateReplaced);
        Assert.Equal(before, await File.ReadAllBytesAsync(Thumbprint()));
    }

    [Fact]
    public async Task Serve_like_an_S7_follows_its_control_file_and_quits_by_it()
    {
        using var uaaml = new Uaaml();
        var control = Path.Combine(uaaml.Folder, "control.txt");
        var port = Uaaml.FreePort();
        var (output, error) = (new StringWriter(), new StringWriter());

        var run = uaaml.StartAsync(output, error, "serve", "--nodeset", Mps500File, "--port", port.ToString(CultureInfo.InvariantCulture),
            "--like", "s7", "--limit", "MaxSessions=2", "--application-uri", "urn:PLC_1", "--control", control, "--for", "60");
        for (var i = 0; i < 300 && !run.IsCompleted && !output.ToString().Contains("Serving", StringComparison.Ordinal); i++) await Task.Delay(100);
        Assert.False(run.IsCompleted, $"serve stopped: {output}{error}");
        await using (var client = await ConnectAsync($"opc.tcp://127.0.0.1:{port}/AMLOpcUa", uaaml.Folder))
        {
            Assert.Equal("urn:PLC_1", client.ServerUri);
            Assert.Contains(PlcProfile.NamespaceUri, client.NamespaceTable);
        }
        await File.WriteAllTextAsync(control, "quit\n");

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Contains("like an S7", output.ToString());
        Assert.Contains("MaxSessions 2", output.ToString());
    }

    [Fact]
    public async Task Serve_refuses_PLC_options_that_would_do_nothing()
    {
        using var uaaml = new Uaaml();

        var unknown = await uaaml.RunAsync("serve", "--nodeset", Mps500File, "--like", "rockwell");
        var limitAlone = await uaaml.RunAsync("serve", "--nodeset", Mps500File, "--limit", "MaxSessions=2");
        var onDocument = await uaaml.RunAsync("serve", "plant.aml", "--like", "s7");

        Assert.NotEqual(0, unknown.Exit);
        Assert.Contains("s7", unknown.Error);
        Assert.NotEqual(0, limitAlone.Exit);
        Assert.Contains("--like", limitAlone.Error);
        Assert.NotEqual(0, onDocument.Exit);
        Assert.Contains("--nodeset", onDocument.Error);
    }

    [Fact]
    public async Task With_sensor_faults_a_moving_value_reports_a_broken_sensor()
    {
        var pki = NewPki();
        // Always one broken, a new one every second.
        await using var host = await StartAsync(pki,
            PlcProfile.S7 with { SensorFaultEvery = TimeSpan.FromSeconds(1), SensorFaultLasts = TimeSpan.FromSeconds(1) }, simulate: true);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var nodes = Enumerable.Range(1000, 315).Select(Node).ToList();

        var broken = 0;
        for (var i = 0; i < 10 && broken == 0; i++)
        {
            await Task.Delay(300);
            broken = (await client.ReadManyAsync(nodes)).Count(r => r.Status == "BadSensorFailure");
        }

        Assert.Equal(1, broken);
    }

    [Fact]
    public void Sensor_faults_come_one_at_a_time_on_a_schedule()
    {
        var every = TimeSpan.FromSeconds(60);
        var lasts = TimeSpan.FromSeconds(10);

        Assert.Equal(0, SensorFaults.Faulty(5, 7, every, lasts));
        Assert.Null(SensorFaults.Faulty(15, 7, every, lasts));
        Assert.Equal(1, SensorFaults.Faulty(65, 7, every, lasts));
        Assert.Equal(2, SensorFaults.Faulty(125, 7, every, lasts));
        Assert.Equal(0, SensorFaults.Faulty(7 * 60 + 1, 7, every, lasts));
        Assert.Null(SensorFaults.Faulty(5, 0, every, lasts));
    }
}
