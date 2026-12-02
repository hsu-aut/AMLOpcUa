using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Binding;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>The variables of a running server, collected for binding a model to them.</summary>
[Trait("Speed", "Slow")]
public class ServerVariablesTests
{
    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static string TempPki() => Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>The practice plant, as the plugin serves it, and a client of it.</summary>
    private static async Task<(NodeSetServerHost Host, UaClient Client)> PracticePlantAsync()
    {
        var pki = TempPki();
        var example = Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml");
        var host = await NodeSetServerHost.StartAsync(new[] { example }, new NodeSetServerOptions
        {
            Port = FreePort(), PkiRoot = Path.Combine(pki, "server"), Simulate = true,
        });
        var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(pki, "client"),
        });
        return (host, client);
    }

    [Fact]
    public async Task The_variables_of_the_practice_plant_come_with_their_paths_and_kinds()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;

        var found = await ServerVariables.CollectAsync(client);

        var speed = found.Variables.Single(v => v.PathText == "MPS500/ST30_Processing/MD_Drilling_unit/DV_Drill_spindle/Speed");
        Assert.Equal("Double", speed.DataType);
        Assert.Contains(found.Variables, v => v.PathText == "MPS500/ST30_Processing/ParameterSet/PartsProduced" && v.DataType == "UInt32");
        // Not the server's own diagnostics, and not what describes a variable rather than being one.
        Assert.DoesNotContain(found.Variables, v => v.Address.NamespaceUri == "http://opcfoundation.org/UA/");
        Assert.DoesNotContain(found.Variables, v => v.Path[^1] is "EngineeringUnits" or "EURange");
        Assert.False(found.Truncated);
    }

    // Review of 2026-11-18: below a NodeId the server does not have (a typo), the search
    // found nothing and said nothing; uaaml bind printed "(none)" for every value and passed.
    [Fact]
    public async Task Collecting_below_a_node_the_server_does_not_have_is_an_error()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;

        await Assert.ThrowsAsync<UaConnectionException>(() =>
            ServerVariables.CollectAsync(client, new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.String, "Typo")));
    }

    // Review of 2026-11-18: a value bound by a browse path kept its binding, but its variable
    // was free for the others, so another value of the model could be proposed it.
    [Fact]
    public async Task A_value_bound_by_a_browse_path_keeps_its_variable_from_the_others()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;
        async Task<UaBrowseItem> Child(UaNodeAddress? parent, string name) =>
            (await client.BrowseAsync(parent)).Single(i => i.BrowseName == name);
        var parameters = await Child((await Child((await Child(null, "MPS500")).Address, "ST30_Processing")).Address, "ParameterSet");
        var parts = await Child(parameters.Address, "PartsProduced");

        var doc = CAEXDocument.New_CAEXDocument();
        var plant = doc.CAEXFile.InstanceHierarchy.Append("Plant");
        var bound = plant.InternalElement.Append("Station").InternalElement.Append("PartsProduced");
        bound.Attribute.Append("Value");
        var nodeId = bound.Attribute.Append("NodeId");
        var root = nodeId.Attribute.Append("RootNodeId");
        root.Attribute.Append("NamespaceUri").Value = parameters.Address.NamespaceUri;
        root.Attribute.Append(parameters.Address.IdType == UaIdType.Numeric ? "NumericId" : "StringId").Value = parameters.Address.Identifier;
        var target = nodeId.Attribute.Append("BrowsePath").Attribute.Append("Elements").Attribute.Append("0").Attribute.Append("TargetName");
        target.Attribute.Append("NamespaceUri").Value = parts.Address.NamespaceUri;
        target.Attribute.Append("Name").Value = "PartsProduced";
        plant.InternalElement.Append("Line").InternalElement.Append("PartsProduced");

        var resolved = await ModelBinder.ResolveIndirectAsync(doc, client);
        var found = await ServerVariables.CollectAsync(client);
        var plan = ModelBinder.Propose(ModelBinder.OwnSignals(plant, resolved), found.Variables);

        var mine = plan.Proposals.Single(p => p.Signal.PathText == "Plant/Station/PartsProduced");
        var other = plan.Proposals.Single(p => p.Signal.PathText == "Plant/Line/PartsProduced");
        Assert.True(mine.BoundAlready);
        Assert.Equal(parts.Address with { ServerUri = null }, mine.Variable?.Address with { ServerUri = null });
        Assert.NotEqual(parts.Address with { ServerUri = null }, other.Variable?.Address with { ServerUri = null });
    }

    [Fact]
    public async Task Collecting_stops_at_the_limit_and_says_so()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;

        var found = await ServerVariables.CollectAsync(client, limit: 10);

        Assert.Equal(10, found.Variables.Count);
        Assert.True(found.Truncated);
    }

    [Fact]
    public async Task The_model_of_the_binding_lesson_is_bound_to_the_practice_plant_and_read()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;
        var doc = CAEXDocument.New_CAEXDocument();
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Plant");
        var station = ih.InternalElement.Append("ProcessingStation");
        var speed = station.InternalElement.Append("Drill").InternalElement.Append("SpindleSpeed");
        station.InternalElement.Append("PartsCounter");
        station.InternalElement.Append("Turntable");

        var plan = ModelBinder.Propose(ModelBinder.Signals(ih), (await ServerVariables.CollectAsync(client)).Variables);
        var bound = ModelBinder.Apply(plan.Proposals.Where(p => p.Keep), client.ServerUri);
        var read = await ValueSnapshot.ApplyAsync(doc, client);

        Assert.True(plan.Proposals.Single(p => p.Signal.PathText.EndsWith("SpindleSpeed", StringComparison.Ordinal)).Keep, string.Join("\n", plan.Proposals));
        Assert.True(bound >= 1);
        Assert.False(string.IsNullOrEmpty(speed.Attribute["Value"]?.Value), read.ToString());
    }

    private static async Task<UaBrowseItem> StationAsync(UaClient client, string name)
    {
        var plant = (await client.BrowseAsync(null)).Single(i => i.BrowseName == "MPS500");
        return (await client.BrowseAsync(plant.Address)).Single(i => i.BrowseName == name);
    }

    [Fact]
    public async Task Variables_found_below_an_object_carry_their_path_from_the_top()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;

        var found = await ServerVariables.CollectAsync(client, (await StationAsync(client, "ST30_Processing")).Address);

        Assert.Contains(found.Variables, v => v.PathText == "MPS500/ST30_Processing/MD_Drilling_unit/DV_Drill_spindle/Speed");
        Assert.All(found.Variables, v => Assert.StartsWith("MPS500/ST30_Processing/", v.PathText));
    }

    // A model of each station of the practice plant in engineering words, as an engineer would name its parts,
    // with no OPC UA in it; ProcessingStation is the model of the AAS example (examples/aas-runtimes/model.aml).
    private static readonly string[] Common =
    [
        "Manufacturer:string", "Model:string", "SerialNumber:string", "StationNumber:string", "State:string", "CycleCount:unsignedInt",
        "PartsProduced:unsignedInt", "CycleTime:double", "Ready:boolean",
    ];

    private static readonly string[] Control =
    [
        "Control/Ready:boolean", "Control/PLC/Online:boolean", "Control/PLC/CpuLoad:double", "Control/ValveTerminal/Online:boolean",
        "Control/ValveTerminal/CpuLoad:double",
    ];

    private static readonly (string Model, string Station, string[] Values)[] Stations =
    [
        ("DistributingStation", "ST10_Distributing", [.. Common,
            "Magazine/Ready:boolean", "Magazine/EjectionCylinder/Moving:boolean", "Magazine/EjectionCylinder/Position:double",
            "Magazine/EmptySensor/Signal:boolean", "Magazine/EjectionEndSensor/Signal:boolean",
            "TransferArm/Ready:boolean", "TransferArm/SwivelDrive/Moving:boolean", "TransferArm/SwivelDrive/Position:double",
            "TransferArm/SwivelDrive/Speed:double", "TransferArm/VacuumGripper/Moving:boolean", "TransferArm/VacuumGripper/Position:double",
            .. Control]),
        ("PartsDistributingStation", "ST20_PartsDistributing", [.. Common,
            "PartsMagazine/Ready:boolean", "PartsMagazine/FeederCylinder/Moving:boolean", "PartsMagazine/FeederCylinder/Position:double",
            "PartsMagazine/PartSensor/Signal:boolean",
            "PickAndPlace/Ready:boolean", "PickAndPlace/XAxis/Moving:boolean", "PickAndPlace/XAxis/Position:double", "PickAndPlace/XAxis/Speed:double",
            "PickAndPlace/LiftCylinder/Moving:boolean", "PickAndPlace/LiftCylinder/Position:double",
            "PickAndPlace/Gripper/Moving:boolean", "PickAndPlace/Gripper/Position:double",
            .. Control]),
        ("ProcessingStation", "ST30_Processing", [.. Common,
            "IndexingTable/Ready:boolean", "IndexingTable/IndexDrive/Moving:boolean",
            "IndexingTable/IndexDrive/Position:double", "IndexingTable/IndexDrive/Speed:double", "IndexingTable/IndexSensor/Signal:boolean",
            "ClampingUnit/Ready:boolean", "ClampingUnit/ClampCylinder/Moving:boolean", "ClampingUnit/ClampCylinder/Position:double", "Drill/Ready:boolean",
            "Drill/Spindle/Moving:boolean", "Drill/Spindle/Position:double", "Drill/Spindle/SpindleSpeed:double", "Drill/ZAxis/Moving:boolean",
            "Drill/ZAxis/Position:double", "Drill/ZAxis/Speed:double", "Drill/ZEndSensor/Signal:boolean", "TestingUnit/Ready:boolean",
            "TestingUnit/ProbeCylinder/Moving:boolean", "TestingUnit/ProbeCylinder/Position:double", "TestingUnit/DepthProbe/Signal:boolean",
            "HandlingUnit/Ready:boolean", "HandlingUnit/TransferCylinder/Moving:boolean", "HandlingUnit/TransferCylinder/Position:double",
            .. Control]),
        ("AssemblyStation", "ST40_Assembly", [.. Common,
            "Robot/Ready:boolean", "Robot/Arm/Moving:boolean", "Robot/Arm/Position:double", "Robot/Arm/Speed:double",
            "Robot/Controller/Online:boolean", "Robot/Controller/CpuLoad:double", "Robot/Gripper/Moving:boolean", "Robot/Gripper/Position:double",
            "PartsBuffer/Ready:boolean", "PartsBuffer/BufferSensor/Signal:boolean",
            .. Control]),
        ("StorageStation", "ST50_Storage", [.. Common,
            "Rack/Ready:boolean", "StackerCrane/Ready:boolean",
            "StackerCrane/XAxis/Moving:boolean", "StackerCrane/XAxis/Position:double", "StackerCrane/XAxis/Speed:double",
            "StackerCrane/ZAxis/Moving:boolean", "StackerCrane/ZAxis/Position:double", "StackerCrane/ZAxis/Speed:double",
            "StackerCrane/Gripper/Moving:boolean", "StackerCrane/Gripper/Position:double",
            .. Control]),
    ];

    private static List<ModelSignal> SignalsOf(string model) =>
        Stations.Single(s => s.Model == model).Values.Select(v => v.Split(':'))
            .Select(v => new ModelSignal((model + "/" + v[0]).Split('/'), "xs:" + v[1], null)).ToList();

    // AAS example 2026-12-02: against the whole plant all 37 values of the station were sure or likely; searched
    // below ST30_Processing only 1 was, 35 were left to check and Ready got nothing, though the variables were the same.
    [Fact]
    public async Task A_station_searched_below_its_object_is_rated_as_against_the_whole_server()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;
        var signals = SignalsOf("ProcessingStation");

        var whole = ModelBinder.Propose(signals, (await ServerVariables.CollectAsync(client)).Variables);
        var below = ModelBinder.Propose(signals,
            (await ServerVariables.CollectAsync(client, (await StationAsync(client, "ST30_Processing")).Address)).Variables);

        Assert.All(whole.Proposals, p => Assert.True(p.Keep, p.ToString()));
        for (var i = 0; i < signals.Count; i++)
        {
            var (w, b) = (whole.Proposals[i], below.Proposals[i]);
            Assert.Equal(w.Variable!.Address, b.Variable?.Address);
            Assert.True(b.Confidence >= w.Confidence, $"whole: {w}\nbelow: {b}");
        }
    }

    // Review 2026-12-02: the model of ST30 searched below ST10 bound ST10's swivel drive to the indexing drive,
    // its ejection cylinder to the clamp cylinder and its ejection sensor to the drill's end sensor, as likely.
    // Below another station a model keeps nothing; only where one station's name is the other's with a word more
    // (Distributing, PartsDistributing) the words cannot tell them apart, and what is kept there is the other
    // station's own counterpart of the value (its Manufacturer, its magazine's Ready), no part it lacks.
    [Fact]
    public async Task A_station_model_searched_below_another_station_keeps_no_part_of_it()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;
        var below = new Dictionary<string, IReadOnlyList<ServerVariable>>();
        foreach (var (_, station, _) in Stations)
            below[station] = (await ServerVariables.CollectAsync(client, (await StationAsync(client, station)).Address)).Variables;
        static IEnumerable<string> Words(string name) => NameWords.Of(name).Where(w => !char.IsDigit(w[0]));
        static bool Counterpart(ServerVariable own, ServerVariable other) =>
            own.Path[^1] == other.Path[^1]
            && (!Words(own.Path[^2]).Except(Words(other.Path[^2])).Any() || !Words(other.Path[^2]).Except(Words(own.Path[^2])).Any());

        var wrong = new List<string>();
        foreach (var (model, own, _) in Stations)
        {
            var right = ModelBinder.Propose(SignalsOf(model), below[own]).Proposals;
            foreach (var other in Stations.Select(s => s.Station).Where(s => s != own))
            {
                var alike = (own, other) is ("ST10_Distributing", "ST20_PartsDistributing") or ("ST20_PartsDistributing", "ST10_Distributing");
                var proposals = ModelBinder.Propose(SignalsOf(model), below[other]).Proposals;
                for (var i = 0; i < proposals.Count; i++)
                    if (proposals[i].Keep && !(alike && Counterpart(right[i].Variable!, proposals[i].Variable!)))
                        wrong.Add($"{model} below {other}: {proposals[i]}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public async Task Each_station_model_keeps_all_its_values_below_its_station_and_only_its_own_against_the_whole_server()
    {
        var (host, client) = await PracticePlantAsync();
        await using var _ = host;
        await using var __ = client;
        var whole = (await ServerVariables.CollectAsync(client)).Variables;

        foreach (var (model, station, _) in Stations)
        {
            var below = ModelBinder.Propose(SignalsOf(model), (await ServerVariables.CollectAsync(client, (await StationAsync(client, station)).Address)).Variables);
            Assert.All(below.Proposals, p => Assert.True(p.Keep && p.Variable!.PathText.StartsWith($"MPS500/{station}/", StringComparison.Ordinal), p.ToString()));
            var all = ModelBinder.Propose(SignalsOf(model), whole);
            Assert.All(all.Proposals.Where(p => p.Keep), p => Assert.StartsWith($"MPS500/{station}/", p.Variable!.PathText));
        }
    }
}
