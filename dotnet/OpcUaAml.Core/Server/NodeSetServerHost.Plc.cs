// What makes the practice plant behave like a PLC (PlcProfile): the limits the
// stack does not keep itself, the data blocks with their structures, values
// made Bad or Uncertain on request, and a namespace added while it runs, as an
// online change of a PLC program adds one.

using System.Globalization;
using System.Text.RegularExpressions;
using Opc.Ua;
using Opc.Ua.Server;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public sealed partial class NodeSetServerHost
{
    /// <summary>The PLC the plant behaves as; null for the plain practice plant.</summary>
    public PlcProfile? Like { get; private init; }

    private PlantNodeManager Manager => _server.NodeManager ?? throw new InvalidOperationException("The plant has not started.");

    /// <summary>
    /// Makes a variable report a status: BadSensorFailure, UncertainLastUsableValue
    /// and the like, until another is set; Good ends it. A Bad value or the last usable
    /// one stays where it was, any other moves on with the simulation.
    /// </summary>
    /// <exception cref="ArgumentException">The plant has no such variable.</exception>
    public void SetStatus(UaNodeAddress variable, uint status) => Manager.SetStatus(variable, status);

    /// <summary>
    /// Adds a namespace while the plant runs, with a variable in it below Objects,
    /// as an online change of a PLC program does: the server's NamespaceArray has it
    /// at once, a client's table only when it reads it again. Twice is once.
    /// </summary>
    /// <returns>The variable's address.</returns>
    public UaNodeAddress AddNamespace(string namespaceUri, string variableName = "Signal")
    {
        if (string.IsNullOrWhiteSpace(namespaceUri)) throw new ArgumentException("A namespace needs a URI.", nameof(namespaceUri));
        if (string.IsNullOrWhiteSpace(variableName)) throw new ArgumentException("The variable needs a name.", nameof(variableName));
        return Manager.AddNamespace(namespaceUri, variableName);
    }

    /// <summary>
    /// Does one command of the control file (<see cref="PlantControl"/>) and says what it did:
    /// <c>status &lt;node&gt; &lt;status&gt;</c> (a short name as bad-sensor, a name as
    /// BadSensorFailure, or a number) or <c>namespace &lt;uri&gt; [&lt;variable&gt;]</c>.
    /// </summary>
    /// <exception cref="ArgumentException">An unknown command, node or status.</exception>
    public string Control(string command)
    {
        var words = command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        switch (words.FirstOrDefault()?.ToLowerInvariant())
        {
            case "status" when words.Length == 3:
            {
                var node = UaNodeAddress.Parse(words[1], Manager.NamespaceTable);
                var status = PlantStatus.Parse(words[2]);
                SetStatus(node, status);
                return $"{node} reports {PlantStatus.Name(status)}.";
            }
            case "namespace" when words.Length is 2 or 3:
            {
                var added = AddNamespace(words[1], words.Length == 3 ? words[2] : "Signal");
                return $"Namespace {words[1]} added, with {added}.";
            }
            default:
                throw new ArgumentException(
                    $"Unknown command '{command}'. Commands: status <node> <status>, namespace <uri> [<variable>], quit.");
        }
    }

    private sealed partial class PlantServer
    {
        private readonly SemaphoreSlim _subscribing = new(1, 1);
        private readonly SemaphoreSlim _monitoring = new(1, 1);

        /// <summary>Advertises the limits of the session, subscription and item counts (OPC 10000-5 6.3.2), which the stack leaves at 0.</summary>
        protected override void OnServerStarted(IServerInternal server)
        {
            base.OnServerStarted(server);
            if (Like is not { } like) return;
            var capabilities = server.ServerObject.ServerCapabilities;
            lock (server.DiagnosticsLock)
            {
                if (like.Limits.MaxSessions is { } sessions && capabilities.MaxSessions != null) capabilities.MaxSessions.Value = (uint)sessions;
                if (like.Limits.MaxSubscriptionsPerSession is { } subscriptions && capabilities.MaxSubscriptionsPerSession != null)
                    capabilities.MaxSubscriptionsPerSession.Value = (uint)subscriptions;
                if (like.Limits.MaxMonitoredItems is { } items && capabilities.MaxMonitoredItems != null) capabilities.MaxMonitoredItems.Value = (uint)items;
            }
        }

        public int MonitoredItemCount => (int)ServerInternal.SubscriptionManager.GetSubscriptions().Sum(s => (long)s.MonitoredItemCount);

        public int SubscriptionCount => ServerInternal.SubscriptionManager.GetSubscriptions().Count;

        private Opc.Ua.Server.ISession? SessionOf(RequestHeader? header) =>
            header?.AuthenticationToken is { } token && !NodeId.IsNull(token) ? ServerInternal.SessionManager.GetSession(token) : null;

        /// <summary>The stack counts subscriptions per server only; a PLC counts them per session.</summary>
        public override async Task<CreateSubscriptionResponse> CreateSubscriptionAsync(SecureChannelContext secureChannelContext,
            RequestHeader requestHeader, double requestedPublishingInterval, uint requestedLifetimeCount, uint requestedMaxKeepAliveCount,
            uint maxNotificationsPerPublish, bool publishingEnabled, byte priority, CancellationToken ct)
        {
            if (Like?.Limits.MaxSubscriptionsPerSession is not { } most || SessionOf(requestHeader) is not { } session)
                return await base.CreateSubscriptionAsync(secureChannelContext, requestHeader, requestedPublishingInterval, requestedLifetimeCount,
                    requestedMaxKeepAliveCount, maxNotificationsPerPublish, publishingEnabled, priority, ct).ConfigureAwait(false);
            await _subscribing.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (ServerInternal.SubscriptionManager.GetSubscriptions().Count(s => s.SessionId == session.Id) >= most)
                    throw new ServiceResultException(StatusCodes.BadTooManySubscriptions);
                return await base.CreateSubscriptionAsync(secureChannelContext, requestHeader, requestedPublishingInterval, requestedLifetimeCount,
                    requestedMaxKeepAliveCount, maxNotificationsPerPublish, publishingEnabled, priority, ct).ConfigureAwait(false);
            }
            finally
            {
                _subscribing.Release();
            }
        }

        /// <summary>
        /// The stack has no limit of monitored items; a PLC has one for the whole server.
        /// Those beyond it are refused one by one, as a PLC refuses them, the others created.
        /// </summary>
        public override async Task<CreateMonitoredItemsResponse> CreateMonitoredItemsAsync(SecureChannelContext secureChannelContext,
            RequestHeader requestHeader, uint subscriptionId, TimestampsToReturn timestampsToReturn, MonitoredItemCreateRequestCollection itemsToCreate,
            CancellationToken ct)
        {
            if (Like?.Limits.MaxMonitoredItems is not { } most || itemsToCreate is not { Count: > 0 } || SessionOf(requestHeader) == null)
                return await base.CreateMonitoredItemsAsync(secureChannelContext, requestHeader, subscriptionId, timestampsToReturn, itemsToCreate, ct)
                    .ConfigureAwait(false);
            await _monitoring.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var used = ServerInternal.SubscriptionManager.GetSubscriptions().Sum(s => (long)s.MonitoredItemCount);
                var room = (int)Math.Clamp(most - used, 0, itemsToCreate.Count);
                if (room == itemsToCreate.Count)
                    return await base.CreateMonitoredItemsAsync(secureChannelContext, requestHeader, subscriptionId, timestampsToReturn, itemsToCreate, ct)
                        .ConfigureAwait(false);
                var response = room > 0
                    ? await base.CreateMonitoredItemsAsync(secureChannelContext, requestHeader, subscriptionId, timestampsToReturn,
                        new MonitoredItemCreateRequestCollection(itemsToCreate.Take(room)), ct).ConfigureAwait(false)
                    : new CreateMonitoredItemsResponse
                    {
                        ResponseHeader = new ResponseHeader { RequestHandle = requestHeader.RequestHandle, Timestamp = DateTime.UtcNow },
                        Results = new MonitoredItemCreateResultCollection(),
                        DiagnosticInfos = new DiagnosticInfoCollection(),
                    };
                var diagnostics = response.DiagnosticInfos is { Count: > 0 };
                for (var i = room; i < itemsToCreate.Count; i++)
                {
                    response.Results.Add(new MonitoredItemCreateResult { StatusCode = StatusCodes.BadTooManyMonitoredItems });
                    if (diagnostics) response.DiagnosticInfos!.Add(new DiagnosticInfo());
                }
                return response;
            }
            finally
            {
                _monitoring.Release();
            }
        }

        /// <summary>A PLC returns so many references per node, whatever a client asks; BrowseNext gives the rest.</summary>
        public override Task<BrowseResponse> BrowseAsync(SecureChannelContext secureChannelContext, RequestHeader requestHeader, ViewDescription view,
            uint requestedMaxReferencesPerNode, BrowseDescriptionCollection nodesToBrowse, CancellationToken ct)
        {
            if (Like?.Limits.MaxReferencesPerNode is { } most && (requestedMaxReferencesPerNode == 0 || requestedMaxReferencesPerNode > most))
                requestedMaxReferencesPerNode = (uint)most;
            return base.BrowseAsync(secureChannelContext, requestHeader, view, requestedMaxReferencesPerNode, nodesToBrowse, ct);
        }
    }

    internal sealed partial class PlantNodeManager
    {
        /// <summary>The statuses set by <see cref="SetStatus"/>, under Lock.</summary>
        private readonly Dictionary<BaseDataVariableState, StatusCode> _forced = new();
        private List<BaseDataVariableState>? _sensors;
        private readonly List<PlcStation> _stations = new();
        private NodeId? _dtlEncoding, _statusEncoding;

        /// <summary>The server's namespace table, as a client sees it.</summary>
        public IReadOnlyList<string> NamespaceTable => Server.NamespaceUris.ToArray();

        public void SetStatus(UaNodeAddress address, uint status)
        {
            var id = ServedAlarms.ToNodeId(address, Server.NamespaceUris);
            lock (Lock)
            {
                if (id == null || Find(id) is not BaseDataVariableState variable)
                    throw new ArgumentException($"The plant has no variable {address}.", nameof(address));
                if (StatusCode.IsGood(status)) _forced.Remove(variable);
                else _forced[variable] = status;
                variable.StatusCode = status;
                variable.Timestamp = DateTime.UtcNow;
                variable.ClearChangeMasks(SystemContext, false);
            }
        }

        /// <summary>What a value reports now: the status set for it, a broken sensor of the schedule, or Good; under Lock.</summary>
        private StatusCode StatusOf(BaseDataVariableState state, BaseDataVariableState? faulty) =>
            _forced.TryGetValue(state, out var forced) ? forced
            : ReferenceEquals(state, faulty) ? StatusCodes.BadSensorFailure
            : StatusCodes.Good;

        /// <summary>Whether a value with this status keeps the value it had: a Bad one, or the last usable.</summary>
        private static bool Frozen(StatusCode status) =>
            StatusCode.IsBad(status) || status.CodeBits == StatusCodes.UncertainLastUsableValue;

        /// <summary>The value whose sensor the schedule breaks now, if any; under Lock.</summary>
        private BaseDataVariableState? FaultySensor(double seconds)
        {
            if (Like?.SensorFaultEvery is not { } every) return null;
            // The sensors of the plant: moving numbers of the model served, not of the models it requires.
            var model = ServedModel is { } served ? Server.NamespaceUris.GetIndex(served) : -1;
            _sensors ??= _variables.Where(v => v.NodeId.NamespaceIndex == model && ValueSimulation.Moves(v.DataType) && v.DataType != DataTypeIds.Boolean)
                .ToList();
            return SensorFaults.Faulty(seconds, _sensors.Count, every, Like.SensorFaultLasts) is { } i ? _sensors[i] : null;
        }

        public UaNodeAddress AddNamespace(string uri, string name)
        {
            var address = new UaNodeAddress(uri, UaIdType.String, name);
            BaseDataVariableState? added = null;
            lock (Lock)
            {
                var index = Server.NamespaceUris.GetIndexOrAppend(uri);
                if (!NamespaceIndexes.Contains(index))
                {
                    SetNamespaces(NamespaceUris.Append(uri).ToArray());
                    Server.NodeManager.RegisterNamespaceManager(uri, this);
                }
                var id = new NodeId(name, index);
                if (Find(id) == null)
                {
                    added = new BaseDataVariableState(null)
                    {
                        NodeId = id, BrowseName = new QualifiedName(name, index), DisplayName = name,
                        TypeDefinitionId = VariableTypeIds.BaseDataVariableType, ReferenceTypeId = ReferenceTypeIds.Organizes,
                        DataType = DataTypeIds.Double, ValueRank = ValueRanks.Scalar,
                        AccessLevel = AccessLevels.CurrentRead, UserAccessLevel = AccessLevels.CurrentRead,
                        Value = 0.0, StatusCode = StatusCodes.Good, Timestamp = DateTime.UtcNow,
                    };
                    added.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
                    AddPredefinedNode(SystemContext, added);
                }
            }
            // Objects belongs to another node manager, which takes its own lock.
            if (added != null)
                Server.NodeManager.AddReferencesAsync(ObjectIds.ObjectsFolder,
                    new List<IReference> { new NodeStateReference(ReferenceTypeIds.Organizes, false, added.NodeId) }).AsTask().GetAwaiter().GetResult();
            return address;
        }

        /// <summary>A data block of a station: its status (UDT) and the end of its last cycle (DTL).</summary>
        private sealed class PlcStation(string name, BaseDataVariableState status, BaseDataVariableState lastCycleEnd, double offset)
        {
            public string Name { get; } = name;
            public BaseDataVariableState Status { get; } = status;
            public BaseDataVariableState LastCycleEnd { get; } = lastCycleEnd;
            public double Offset { get; } = offset;
            public long Cycle { get; set; } = -1;
            public uint Cycles { get; set; }
        }

        /// <summary>
        /// The PLC's data blocks with structures, as an S7-1500 shows them:
        /// Objects/PLC_1/DataBlocksGlobal/DB_ST10/Status and …/LastCycleEnd, the types
        /// DTL and StationStatus with their DataTypeDefinition and binary encoding.
        /// NodeIds as the S7 writes them ("DB_ST10"."Status", DT_"DTL", TE_"DTL").
        /// </summary>
        private void AddPlc()
        {
            var ns = (ushort)Server.NamespaceUris.GetIndex(PlcProfile.NamespaceUri);
            var dtl = AddStructure(ns, "DTL", PlcStructures.DtlFields, out var dtlEncoding);
            var status = AddStructure(ns, "StationStatus", PlcStructures.StatusFields(dtl), out var statusEncoding);
            _dtlEncoding = dtlEncoding;
            _statusEncoding = statusEncoding;

            var plc = Folder(null, "PLC_1", ns);
            plc.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
            var blocks = Folder(plc, "DataBlocksGlobal", ns);
            var now = DateTime.UtcNow;
            var i = 0;
            foreach (var name in StationNames())
            {
                var block = Folder(blocks, "DB_" + name, ns);
                var station = new PlcStation(name,
                    Variable(block, $"\"DB_{name}\".\"Status\"", "Status", ns, status),
                    Variable(block, $"\"DB_{name}\".\"LastCycleEnd\"", "LastCycleEnd", ns, dtl), i++ * 1.3);
                _stations.Add(station);
                Update(station, now, 0);
            }
            AddPredefinedNode(SystemContext, plc);
        }

        /// <summary>The stations of the served model (objects named ST10, ST20_Processing …), else one.</summary>
        private IReadOnlyList<string> StationNames()
        {
            var own = (ushort)Server.NamespaceUris.GetIndex(PlcProfile.NamespaceUri);
            var names = PredefinedNodes.Values.OfType<BaseObjectState>()
                .Where(o => o.BrowseName != null && o.BrowseName.NamespaceIndex != own)
                .Select(o => StationName().Match(o.BrowseName.Name))
                .Where(m => m.Success).Select(m => m.Groups[1].Value)
                .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
            return names.Count > 0 ? names : ["Station1"];
        }

        [GeneratedRegex(@"^(ST\d+)(_|$)")]
        private static partial Regex StationName();

        private DataTypeState AddStructure(ushort ns, string name, StructureFieldCollection fields, out NodeId encoding)
        {
            encoding = new NodeId($"TE_\"{name}\"", ns);
            var type = new DataTypeState
            {
                NodeId = new NodeId($"DT_\"{name}\"", ns), BrowseName = new QualifiedName(name, ns), DisplayName = name,
                SuperTypeId = DataTypeIds.Structure, IsAbstract = false,
                DataTypeDefinition = new ExtensionObject(new StructureDefinition
                {
                    DefaultEncodingId = encoding, BaseDataType = DataTypeIds.Structure, StructureType = StructureType.Structure, Fields = fields,
                }),
            };
            type.AddReference(ReferenceTypeIds.HasEncoding, false, encoding);
            var binary = new BaseObjectState(null)
            {
                NodeId = encoding, BrowseName = new QualifiedName(BrowseNames.DefaultBinary), DisplayName = BrowseNames.DefaultBinary,
                TypeDefinitionId = ObjectTypeIds.DataTypeEncodingType,
            };
            binary.AddReference(ReferenceTypeIds.HasEncoding, true, type.NodeId);
            AddPredefinedNode(SystemContext, type);
            AddPredefinedNode(SystemContext, binary);
            return type;
        }

        private static FolderState Folder(NodeState? parent, string name, ushort ns)
        {
            var folder = new FolderState(parent)
            {
                NodeId = new NodeId(name, ns), BrowseName = new QualifiedName(name, ns), DisplayName = name,
                TypeDefinitionId = ObjectTypeIds.FolderType, ReferenceTypeId = ReferenceTypeIds.Organizes,
            };
            parent?.AddChild(folder);
            return folder;
        }

        private static BaseDataVariableState Variable(NodeState parent, string id, string name, ushort ns, DataTypeState type)
        {
            var variable = new BaseDataVariableState(parent)
            {
                NodeId = new NodeId(id, ns), BrowseName = new QualifiedName(name, ns), DisplayName = name,
                TypeDefinitionId = VariableTypeIds.BaseDataVariableType, ReferenceTypeId = ReferenceTypeIds.HasComponent,
                DataType = type.NodeId, ValueRank = ValueRanks.Scalar,
                AccessLevel = AccessLevels.CurrentRead, UserAccessLevel = AccessLevels.CurrentRead,
                StatusCode = StatusCodes.Good, Timestamp = DateTime.UtcNow,
            };
            parent.AddChild(variable);
            return variable;
        }

        /// <summary>A station ends a cycle every five seconds, each at its own moment; under Lock.</summary>
        private void SimulatePlc(double seconds)
        {
            var now = DateTime.UtcNow;
            foreach (var station in _stations)
            {
                var cycle = (long)Math.Floor((seconds + station.Offset) / 5);
                if (cycle == station.Cycle) continue;
                station.Cycles++;
                Update(station, now, seconds);
                station.Cycle = cycle;
            }
        }

        /// <summary>Writes a station's structures anew; a status set for one of them stays.</summary>
        private void Update(PlcStation station, DateTime end, double seconds)
        {
            var context = Server.MessageContext;
            var cycleTime = Math.Round(4.8 + 0.4 * Math.Sin(seconds / 7 + station.Offset), 3);
            var status = PlcStructures.Status(context, running: true, mode: 1, station.Cycles, cycleTime, "", end);
            Set(station.Status, new ExtensionObject(new ExpandedNodeId(_statusEncoding), status), end);
            Set(station.LastCycleEnd, new ExtensionObject(new ExpandedNodeId(_dtlEncoding), PlcStructures.Dtl(context, end)), end);
        }

        private void Set(BaseDataVariableState variable, ExtensionObject value, DateTime time)
        {
            var status = StatusOf(variable, null);
            if (Frozen(status) && variable.Value != null) return;
            variable.Value = value;
            variable.StatusCode = status;
            variable.Timestamp = time;
            variable.ClearChangeMasks(SystemContext, false);
        }
    }
}
