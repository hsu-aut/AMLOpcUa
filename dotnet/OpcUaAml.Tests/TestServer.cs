using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// An OPC UA server in the test process, on a free port, with a small address
/// space in <see cref="Namespace"/>:
/// <code>
/// Objects/Plant (folder)
///   Pump1 (object)   Speed: Double 12.5, Running: Boolean true, Label: String "Pump 1"
///     Motor (object) Temperature: Int32 42, Samples: Int32[] {1, 2, 3}
///   Counter: UInt32, incremented every 100 ms
/// Views/Maintenance (view) organizes Motor
/// Objects/Aliases (OPC 10000-17) with FindAlias: "PumpSpeed" stands for Speed
/// </code>
/// </summary>
public class TestServer : IAsyncLifetime
{
    public const string Namespace = "http://example.org/Plant/";

    private ApplicationInstance? _app;
    private PlantServer? _server;

    public string EndpointUrl { get; private set; } = "";
    public string PkiRoot { get; } = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);

    public async Task InitializeAsync()
    {
        var port = FreePort();
        EndpointUrl = $"opc.tcp://localhost:{port}/AMLOpcUaTest";
        _app = new ApplicationInstance { ApplicationName = "AMLOpcUaTestServer", ApplicationType = ApplicationType.Server };
        var policies = _app.Build("urn:localhost:AMLOpcUaTestServer", "uri:test:AMLOpcUaTestServer")
            .AsServer(new[] { EndpointUrl })
            .AddUnsecurePolicyNone();
        if (OffersSecured) policies = policies.AddSignAndEncryptPolicies();
        var config = await policies
            .AddSecurityConfiguration("CN=AMLOpcUaTestServer", Path.Combine(PkiRoot, "server"))
            .SetAutoAcceptUntrustedCertificates(true)
            .CreateAsync();
        await _app.CheckApplicationInstanceCertificatesAsync(false, null);
        _server = new PlantServer(CreateNodeManager);
        await _app.StartAsync(_server);
    }

    public async Task DisposeAsync()
    {
        if (_server != null) await _server.StopAsync();
        try { Directory.Delete(PkiRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Whether the server offers secured endpoints besides the one without security; it does by default.</summary>
    protected virtual bool OffersSecured => true;

    /// <summary>The address space of the server; the plant by default.</summary>
    protected virtual INodeManager CreateNodeManager(IServerInternal server, ApplicationConfiguration configuration) =>
        new PlantNodeManager(server, configuration);

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class PlantServer(Func<IServerInternal, ApplicationConfiguration, INodeManager> nodeManager) : StandardServer
    {
        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration) =>
            new(server, configuration, null, nodeManager(server, configuration));
    }

    private sealed class PlantNodeManager : CustomNodeManager2
    {
        private BaseDataVariableState _counter = null!;
        private Timer? _timer;

        public PlantNodeManager(IServerInternal server, ApplicationConfiguration configuration)
            : base(server, configuration, Namespace) { }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer?.Dispose();
            base.Dispose(disposing);
        }

        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            lock (Lock)
            {
                var ns = NamespaceIndexes[0];
                var plant = new FolderState(null)
                {
                    NodeId = new NodeId("Plant", ns),
                    BrowseName = new QualifiedName("Plant", ns),
                    DisplayName = "Plant",
                    TypeDefinitionId = ObjectTypeIds.FolderType,
                };
                plant.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
                if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out var refs))
                    externalReferences[ObjectIds.ObjectsFolder] = refs = new List<IReference>();
                refs.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, plant.NodeId));

                var pump = Object(plant, "Pump1", ns);
                Variable(pump, "Speed", ns, DataTypeIds.Double, 12.5);
                Variable(pump, "Running", ns, DataTypeIds.Boolean, true);
                Variable(pump, "Label", ns, DataTypeIds.String, "Pump 1");
                var motor = Object(pump, "Motor", ns);
                Variable(motor, "Temperature", ns, DataTypeIds.Int32, 42);
                var samples = Variable(motor, "Samples", ns, DataTypeIds.Int32, new[] { 1, 2, 3 });
                samples.ValueRank = ValueRanks.OneDimension;

                _counter = Variable(plant, "Counter", ns, DataTypeIds.UInt32, 0u);
                _timer = new Timer(_ =>
                {
                    lock (Lock)
                    {
                        _counter.Value = (uint)_counter.Value + 1;
                        _counter.Timestamp = DateTime.UtcNow;
                        _counter.ClearChangeMasks(SystemContext, false);
                    }
                }, null, 100, 100);

                AddPredefinedNode(SystemContext, plant);

                // A View that shows the motor for maintenance.
                var view = new ViewState
                {
                    NodeId = new NodeId("Maintenance", ns),
                    BrowseName = new QualifiedName("Maintenance", ns),
                    DisplayName = "Maintenance",
                    ContainsNoLoops = true,
                };
                view.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ViewsFolder);
                view.AddReference(ReferenceTypeIds.Organizes, false, motor.NodeId);
                if (!externalReferences.TryGetValue(ObjectIds.ViewsFolder, out var viewRefs))
                    externalReferences[ObjectIds.ViewsFolder] = viewRefs = new List<IReference>();
                viewRefs.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, view.NodeId));
                AddPredefinedNode(SystemContext, view);

                // Alias names (OPC 10000-17): one alias, found through FindAlias.
                var aliases = new BaseObjectState(null)
                {
                    NodeId = new NodeId("Aliases", ns),
                    BrowseName = new QualifiedName("Aliases", 0),
                    DisplayName = "Aliases",
                    TypeDefinitionId = ObjectTypeIds.BaseObjectType,
                };
                aliases.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
                refs.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, aliases.NodeId));
                var speedId = new NodeId("Plant.Pump1.Speed", ns);
                var find = new MethodState(aliases)
                {
                    NodeId = new NodeId("Aliases.FindAlias", ns),
                    BrowseName = new QualifiedName("FindAlias", 0),
                    DisplayName = "FindAlias",
                    ReferenceTypeId = ReferenceTypeIds.HasComponent,
                    Executable = true,
                    UserExecutable = true,
                    OnCallMethod = (_, _, input, output) =>
                    {
                        var pattern = input.Count > 0 ? input[0] as string : null;
                        var found = pattern == "PumpSpeed"
                            ? new[] { new ExtensionObject(new AliasNameDataType { AliasName = new QualifiedName("PumpSpeed"), ReferencedNodes = new ExpandedNodeIdCollection { speedId } }) }
                            : Array.Empty<ExtensionObject>();
                        output[0] = found;
                        return ServiceResult.Good;
                    },
                };
                find.InputArguments = new PropertyState<Argument[]>(find)
                {
                    NodeId = new NodeId("Aliases.FindAlias.InputArguments", ns),
                    BrowseName = BrowseNames.InputArguments,
                    DisplayName = BrowseNames.InputArguments,
                    TypeDefinitionId = VariableTypeIds.PropertyType,
                    ReferenceTypeId = ReferenceTypeIds.HasProperty,
                    DataType = DataTypeIds.Argument,
                    ValueRank = ValueRanks.OneDimension,
                    Value = new[]
                    {
                        new Argument { Name = "AliasNameSearchPattern", DataType = DataTypeIds.String, ValueRank = ValueRanks.Scalar },
                        new Argument { Name = "ReferenceTypeFilter", DataType = DataTypeIds.NodeId, ValueRank = ValueRanks.Scalar },
                    },
                };
                find.OutputArguments = new PropertyState<Argument[]>(find)
                {
                    NodeId = new NodeId("Aliases.FindAlias.OutputArguments", ns),
                    BrowseName = BrowseNames.OutputArguments,
                    DisplayName = BrowseNames.OutputArguments,
                    TypeDefinitionId = VariableTypeIds.PropertyType,
                    ReferenceTypeId = ReferenceTypeIds.HasProperty,
                    DataType = DataTypeIds.Argument,
                    ValueRank = ValueRanks.OneDimension,
                    Value = new[] { new Argument { Name = "AliasNodeList", DataType = DataTypeIds.AliasNameDataType, ValueRank = ValueRanks.OneDimension } },
                };
                aliases.AddChild(find);
                AddPredefinedNode(SystemContext, aliases);
            }
        }

        private static BaseObjectState Object(NodeState parent, string name, ushort ns)
        {
            var o = new BaseObjectState(parent)
            {
                NodeId = new NodeId($"{parent.NodeId.Identifier}.{name}", ns),
                BrowseName = new QualifiedName(name, ns),
                DisplayName = name,
                TypeDefinitionId = ObjectTypeIds.BaseObjectType,
                ReferenceTypeId = ReferenceTypeIds.Organizes,
            };
            parent.AddChild(o);
            return o;
        }

        private static BaseDataVariableState Variable(NodeState parent, string name, ushort ns, NodeId dataType, object value)
        {
            var v = new BaseDataVariableState(parent)
            {
                NodeId = new NodeId($"{parent.NodeId.Identifier}.{name}", ns),
                BrowseName = new QualifiedName(name, ns),
                DisplayName = name,
                TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
                ReferenceTypeId = ReferenceTypeIds.HasComponent,
                DataType = dataType,
                ValueRank = ValueRanks.Scalar,
                AccessLevel = AccessLevels.CurrentRead,
                UserAccessLevel = AccessLevels.CurrentRead,
                Value = value,
                StatusCode = StatusCodes.Good,
                Timestamp = DateTime.UtcNow,
            };
            parent.AddChild(v);
            return v;
        }
    }
}
