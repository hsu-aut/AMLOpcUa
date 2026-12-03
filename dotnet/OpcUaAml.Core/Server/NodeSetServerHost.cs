// An OPC UA server whose address space is a NodeSet file: the model of a
// plant that does not exist yet, or a companion specification to try a client
// against. Where AmlServerHost serves the structure of an AML document, this
// one serves a model with its types, so a client sees what a real server of
// that specification would show: typed objects, state machines, DataTypes.
//
// The models a NodeSet requires are loaded before it, from the folders given
// and from the NodeSets that ship with this build. Each model is offered as
// the NamespaceFile of its namespace metadata (OPC 10000-5 6.3.13), so a
// client can fetch the NodeSet from the server instead of being handed a
// file. With Simulate the values move as a running plant's would.

using System.Globalization;
using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Server;

public sealed class NodeSetServerOptions
{
    /// <summary>
    /// The port OPC UA is registered for (IANA, opc.tcp). A server of a model
    /// stands in for a real one, so it listens where a real one does; the
    /// document server keeps 48400, and both can run at once. A port already
    /// taken is refused with a <see cref="PortInUseException"/>.
    /// </summary>
    public int Port { get; init; } = 4840;

    /// <summary>
    /// The server's name in its ApplicationUri ("urn:AMLOpcUa:" and this) and its
    /// ApplicationName: two NodeSet servers on one computer with names of their own are two
    /// servers to a client, as two PLCs of a line are.
    /// </summary>
    public string Instance { get; init; } = "NodeSetServer";

    /// <summary>The ApplicationName, where it is to differ from the one <see cref="Instance"/> gives: two PLCs of one type name themselves alike.</summary>
    public string? ApplicationName { get; init; }

    /// <summary>Where the server keeps its certificate.</summary>
    public string PkiRoot { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "pki-nodeset-server");

    /// <summary>
    /// Offer the server to other computers; as with the document server, off
    /// means the loopback address, an unsecured endpoint besides the secured
    /// ones and every client admitted.
    /// </summary>
    public bool Network { get; init; }

    /// <summary>Locks added to the machine's policy, which always holds: serving to the network may be locked.</summary>
    public AdminPolicy Policy { get; init; } = AdminPolicy.Open;

    /// <summary>Let the served values move (see <see cref="AmlServerOptions.Simulate"/>).</summary>
    public bool Simulate { get; init; }

    /// <summary>
    /// Offer each served model as the NamespaceFile of its namespace metadata.
    /// Off, a client has to rebuild the NodeSet by browsing, which is the other
    /// way "Types of the server" takes.
    /// </summary>
    public bool PublishNodeSets { get; init; } = true;

    /// <summary>Folders searched for the models a NodeSet requires, besides the bundled ones.</summary>
    public IReadOnlyList<string> Folders { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Alarms on variables of the served NodeSets (OPC 10000-9), raised as
    /// the simulated values cross their limits. Each hangs off the object above
    /// its variable by HasCondition only, so the model's hierarchy stays as it is.
    /// </summary>
    public IReadOnlyList<AlarmDefinition> Alarms { get; init; } = [];

    /// <summary>How fast the values an alarm watches move with <see cref="Simulate"/>.</summary>
    public SimulationPace WatchedPace { get; init; } = SimulationPace.Watched;

    /// <summary>
    /// With <see cref="Simulate"/>, each served value is kept this often as its
    /// history (OPC 10000-11), and every value a client writes; a client reads it
    /// with HistoryRead.
    /// </summary>
    public TimeSpan HistoryEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long the history goes back; older values are dropped.</summary>
    public TimeSpan HistoryKeep { get; init; } = TimeSpan.FromHours(2);

    /// <summary>
    /// Behave as a PLC does: its limits, its structures (<see cref="PlcProfile"/>).
    /// Null, the default, leaves the plant as it always was.
    /// </summary>
    public PlcProfile? Like { get; init; }

    /// <summary>
    /// The ApplicationUri, where it is to be a PLC's own rather than "urn:AMLOpcUa:" and
    /// <see cref="Instance"/>: two plants may then have the same one, as two PLCs of one
    /// project do that nobody renamed.
    /// </summary>
    public string? ApplicationUri { get; init; }

    /// <summary>
    /// For tests of a client's reconnect: the shortest session timeout and subscription
    /// lifetime the plant grants (the stack's are ten seconds each), so a test sees a
    /// session or a subscription expire within seconds. Null keeps the stack's.
    /// </summary>
    internal int? MinSessionTimeoutMs { get; init; }
    internal int? MinSubscriptionLifetimeMs { get; init; }

    /// <summary>
    /// For tests of a client's certificate checks: the certificate the server shows, with its private key, used as it
    /// is (expired, made for another host, signed by a CA), not made anew as the server's own would be.
    /// </summary>
    internal System.Security.Cryptography.X509Certificates.X509Certificate2? Certificate { get; init; }
}

public sealed partial class NodeSetServerHost : IAsyncDisposable
{
    private readonly PlantServer _server;

    private NodeSetServerHost(PlantServer server, string endpointUrl, IReadOnlyList<string> served)
    {
        _server = server;
        EndpointUrl = endpointUrl;
        Served = served;
    }

    public string EndpointUrl { get; }

    /// <summary>The models served, in the order they were loaded.</summary>
    public IReadOnlyList<string> Served { get; }

    /// <summary>Number of nodes created from the NodeSets.</summary>
    public int Nodes => _server.NodeManager?.Nodes ?? 0;

    /// <summary>The server's certificate was made anew, because the old one named other addresses.</summary>
    public bool CertificateReplaced { get; private init; }

    public bool Simulating => _server.NodeManager?.Simulating == true;

    /// <summary>How many of the alarms given are served.</summary>
    public int Alarms => _server.NodeManager?.Alarms ?? 0;

    /// <summary>The alarms given whose variable the served NodeSets do not have, by name.</summary>
    public IReadOnlyList<string> SkippedAlarms => _server.NodeManager?.SkippedAlarms ?? [];

    /// <summary>For tests: the monitored items of every session now, as a PLC counts them against its limit.</summary>
    internal int MonitoredItems => _server.MonitoredItemCount;

    /// <summary>For tests: the subscriptions of every session now.</summary>
    internal int Subscriptions => _server.SubscriptionCount;

    /// <summary>
    /// Starts a server for the NodeSets given, with the models they require.
    /// A path may name a file or a model URI the catalog knows.
    /// </summary>
    public static async Task<NodeSetServerHost> StartAsync(IEnumerable<string> nodeSets, NodeSetServerOptions? options = null, CancellationToken ct = default)
    {
        options ??= new NodeSetServerOptions();
        if (options.Network) AdminPolicy.Effective(options.Policy).Demand(PolicyAction.NetworkServe);
        var files = Resolve(nodeSets, options.Folders);
        if (files.Count == 0) throw new ArgumentException("No NodeSet to serve.", nameof(nodeSets));

        var name = options.ApplicationName ?? (options.Instance == "NodeSetServer" ? "AMLOpcUa NodeSet server" : "AMLOpcUa " + options.Instance);
        var (app, url, replaced) = await ServerStartup.PrepareAsync(
            name, options.Instance, $"CN={name}, O=AMLOpcUa",
            options.Port, options.Network, options.PkiRoot, ct, options.ApplicationUri, options.Certificate).ConfigureAwait(false);
        options.Like?.Limits.ApplyTo(app.ApplicationConfiguration);
        if (options.MinSessionTimeoutMs is { } session) app.ApplicationConfiguration.ServerConfiguration.MinSessionTimeout = session;
        if (options.MinSubscriptionLifetimeMs is { } lifetime) app.ApplicationConfiguration.ServerConfiguration.MinSubscriptionLifetime = lifetime;

        var server = new PlantServer(files, options.PublishNodeSets, options.Simulate, options.Alarms, options.WatchedPace, options.HistoryEvery, options.HistoryKeep, options.Like);
        try
        {
            await ServerStartup.StartAsync(app, server, options.Port).ConfigureAwait(false);
        }
        catch
        {
            server.Dispose();
            throw;
        }
        if (options.Simulate) server.NodeManager?.StartSimulation(TimeSpan.FromMilliseconds(500));
        return new NodeSetServerHost(server, url, files.Select(f => f.ModelUri).ToList()) { CertificateReplaced = replaced, Like = options.Like };
    }

    /// <summary>One NodeSet to serve: where it is, what it declares, and its namespaces.</summary>
    internal sealed record ServedSet(string Path, string ModelUri, string? Version, DateTime? PublicationDate, IReadOnlyList<string> Namespaces);

    /// <summary>
    /// The files to load, required models first. A name that is no file is
    /// looked up as a model URI; the bundled NodeSets and the folders given
    /// provide what a NodeSet requires.
    /// </summary>
    private static IReadOnlyList<ServedSet> Resolve(IEnumerable<string> nodeSets, IReadOnlyList<string> folders)
    {
        var searched = new List<string>(folders);
        foreach (var name in nodeSets)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(name));
            if (File.Exists(name) && folder != null && !searched.Contains(folder)) searched.Add(folder);
        }
        var catalog = NodeSetCatalog.Create(searched);

        var result = new List<ServedSet>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        void Take(NodeSetInfo info)
        {
            foreach (var dependency in catalog.Dependencies(info)) Add(dependency);
            Add(info);
        }
        void Add(NodeSetInfo info)
        {
            // The base model is the server's own address space; serving it again
            // would define every standard node twice.
            if (info.PrimaryModel.Model.ModelUri == NodeSetInfo.UaNamespace || !taken.Add(info.PrimaryModel.Model.ModelUri)) return;
            result.Add(new ServedSet(info.FilePath, info.PrimaryModel.Model.ModelUri,
                info.PrimaryModel.Model.Version, info.PrimaryModel.Model.PublicationDate, NamespacesOf(info.FilePath)));
        }

        foreach (var name in nodeSets)
        {
            var info = File.Exists(name) ? catalog.AddFile(Path.GetFullPath(name)) : catalog.Find(name);
            if (info == null) throw new FileNotFoundException($"No NodeSet for '{name}'.", name);
            Take(info);
        }
        return result;
    }

    /// <summary>
    /// The NodeSets of models given by their URIs, required models first, from
    /// the bundled NodeSets and the folders given; a model none of them holds
    /// is added to <paramref name="missing"/>.
    /// </summary>
    internal static IReadOnlyList<ServedSet> ResolveModels(IEnumerable<string> modelUris, IReadOnlyList<string> folders, List<string> missing)
    {
        var catalog = NodeSetCatalog.Create(folders);
        var result = new List<ServedSet>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        void Add(NodeSetInfo info)
        {
            if (info.PrimaryModel.Model.ModelUri == NodeSetInfo.UaNamespace || !taken.Add(info.PrimaryModel.Model.ModelUri)) return;
            result.Add(new ServedSet(info.FilePath, info.PrimaryModel.Model.ModelUri,
                info.PrimaryModel.Model.Version, info.PrimaryModel.Model.PublicationDate, NamespacesOf(info.FilePath)));
        }
        foreach (var uri in modelUris.Where(u => u != NodeSetInfo.UaNamespace).Distinct())
        {
            if (catalog.Find(uri) is not { } info) { missing.Add(uri); continue; }
            foreach (var dependency in catalog.Dependencies(info)) Add(dependency);
            Add(info);
        }
        return result;
    }

    /// <summary>The namespaces a NodeSet writes, so the node manager can register them before importing.</summary>
    private static IReadOnlyList<string> NamespacesOf(string path)
    {
        using var stream = File.OpenRead(path);
        var set = Opc.Ua.Export.UANodeSet.Read(stream);
        return set.NamespaceUris ?? Array.Empty<string>();
    }

    public async ValueTask DisposeAsync()
    {
        _server.NodeManager?.StopSimulation();
        try { await _server.StopAsync().ConfigureAwait(false); }
        catch (Exception) { /* already stopped */ }
        _server.Dispose();
    }

    private sealed partial class PlantServer(IReadOnlyList<ServedSet> sets, bool publish, bool simulate, IReadOnlyList<AlarmDefinition> alarms, SimulationPace watchedPace,
        TimeSpan historyEvery, TimeSpan historyKeep, PlcProfile? like) : StandardServer
    {
        public PlantNodeManager? NodeManager { get; private set; }

        /// <summary>The PLC it behaves as, if any.</summary>
        private PlcProfile? Like { get; } = like;

        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        {
            NodeManager = new PlantNodeManager(server, configuration, sets, publish, simulate, like: Like)
            {
                AlarmDefinitions = alarms, WatchedPace = watchedPace, HistoryEvery = historyEvery, HistoryKeep = historyKeep,
            };
            return new(server, configuration, null, NodeManager);
        }
    }

    /// <summary>
    /// Serves NodeSets. With <paramref name="typesOnly"/> only their types come
    /// along, with what belongs to them (instance declarations, encodings,
    /// dictionaries, namespace metadata), not the instances a model declares
    /// (DI's DeviceSet): the document server serves the document's instances
    /// as instances of these types.
    /// </summary>
    internal sealed partial class PlantNodeManager(IServerInternal server, ApplicationConfiguration configuration,
        IReadOnlyList<ServedSet> sets, bool publish, bool simulate, bool typesOnly = false, PlcProfile? like = null)
        : CustomNodeManager2(server, configuration, sets.SelectMany(s => s.Namespaces)
            .Concat(like?.Structures == true ? [PlcProfile.NamespaceUri] : [])
            .Where(u => u != NodeSetInfo.UaNamespace).Distinct().ToArray())
    {
        /// <summary>The PLC it behaves as, if any.</summary>
        private PlcProfile? Like { get; } = like;

        /// <summary>The model served, the others being those it requires.</summary>
        private string? ServedModel { get; } = sets.Count > 0 ? sets[^1].ModelUri : null;

        private readonly List<BaseDataVariableState> _variables = new();
        private readonly Dictionary<BaseDataVariableState, object?> _middle = new();
        /// <summary>The variables a client wrote: parameters now, which stay as written.</summary>
        private readonly HashSet<BaseDataVariableState> _written = new();
        private Timer? _simulation;
        private readonly DateTime _started = DateTime.UtcNow;
        private ServedAlarms? _alarms;
        private readonly List<string> _skippedAlarms = new();

        public int Nodes { get; private set; }

        /// <summary>The alarms to raise on the served variables.</summary>
        public IReadOnlyList<AlarmDefinition> AlarmDefinitions { get; init; } = [];

        public SimulationPace WatchedPace { get; init; } = SimulationPace.Watched;

        public TimeSpan HistoryEvery { get; init; } = TimeSpan.FromSeconds(5);

        public TimeSpan HistoryKeep { get; init; } = TimeSpan.FromHours(2);

        /// <summary>What each value was, oldest first, while the simulation runs; under Lock.</summary>
        private readonly Dictionary<BaseDataVariableState, List<DataValue>> _history = new();
        private readonly Dictionary<BaseDataVariableState, DateTime> _kept = new();

        public int Alarms => _alarms?.Count ?? 0;

        public IReadOnlyList<string> SkippedAlarms => _skippedAlarms;

        public bool Simulating => _simulation != null;

        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            lock (Lock)
            {
                foreach (var set in sets)
                {
                    using var stream = File.OpenRead(set.Path);
                    var nodeSet = Opc.Ua.Export.UANodeSet.Read(stream);
                    var nodes = new NodeStateCollection();
                    nodeSet.Import(SystemContext, nodes);
                    var keep = typesOnly ? OfTypes(nodes) : null;
                    NodeState? own = null;
                    foreach (var node in nodes)
                    {
                        if (keep != null && !keep.Contains(node)) continue;
                        AddPredefinedNode(SystemContext, node);
                        Nodes++;
                        Collect(node);
                        // A NodeSet may bring the metadata of its own namespace
                        // (DI does); the file then belongs there, not on a
                        // second metadata object beside it. An imported node
                        // is a plain object, so it is known by its BrowseName,
                        // which is the namespace it describes.
                        if (node.BrowseName?.Name == set.ModelUri) own = node;
                    }
                    if (publish) Publish(set, own);
                }
                // Before the reverse references: its folder hangs below Objects, its types below Structure.
                if (Like?.Structures == true) AddPlc();
                AddReverseReferences(externalReferences);
                AddAlarms();
            }
        }

        /// <summary>The alarms given, on the variables the NodeSets declare; one whose variable is missing is skipped.</summary>
        private void AddAlarms()
        {
            if (AlarmDefinitions.Count == 0) return;
            _alarms = new ServedAlarms(SystemContext, NamespaceIndexes[0], n => AddPredefinedNode(SystemContext, n), AddRootNotifier, Lock);
            foreach (var d in AlarmDefinitions)
            {
                var id = ServedAlarms.ToNodeId(d.Input, Server.NamespaceUris);
                if (id == null || Find(id) is not BaseDataVariableState input || ParentOf(input) is not { } source)
                {
                    _skippedAlarms.Add(d.Name);
                    continue;
                }
                var ns = (ushort)Server.NamespaceUris.GetIndex(d.Input.NamespaceUri);
                _alarms.Add(d, source, input, new NodeId("Alarms/" + d.Name, ns), asComponent: false);
            }
        }

        /// <summary>The node that holds a node of a flat import: its ParentNodeId, or else an inverse HasComponent or HasProperty.</summary>
        private NodeState? ParentOf(NodeState node)
        {
            if (node is BaseInstanceState { Parent: { } parent }) return parent;
            if (node is BaseInstanceState { Handle: NodeId handle } && Find(handle) is { } byHandle) return byHandle;
            var references = new List<IReference>();
            node.GetReferences(SystemContext, references);
            foreach (var r in references)
                if (r.IsInverse && Hierarchical.Contains(r.ReferenceTypeId) && Find(ExpandedNodeId.ToNodeId(r.TargetId, Server.NamespaceUris)) is { } held)
                    return held;
            return null;
        }

        /// <summary>The states of the alarms still open, to every event item that asked (ConditionRefresh).</summary>
        public override ServiceResult ConditionRefresh(OperationContext context, IList<IEventMonitoredItem> monitoredItems)
        {
            if (_alarms == null) return base.ConditionRefresh(context, monitoredItems);
            var events = new List<IFilterTarget>();
            lock (Lock) _alarms.ConditionRefresh(events);
            foreach (var item in monitoredItems)
                foreach (var e in events)
                    item.QueueEvent(e);
            return ServiceResult.Good;
        }

        /// <summary>Instances that describe types rather than being a part of the plant.</summary>
        private static readonly HashSet<NodeId> Describing =
        [
            ObjectTypeIds.DataTypeEncodingType, ObjectTypeIds.DataTypeSystemType, ObjectTypeIds.NamespaceMetadataType,
            VariableTypeIds.DataTypeDictionaryType, VariableTypeIds.DataTypeDescriptionType,
        ];

        private static readonly NodeId[] Hierarchical =
            [ReferenceTypeIds.HasComponent, ReferenceTypeIds.HasProperty, ReferenceTypeIds.HasOrderedComponent, ReferenceTypeIds.HasAddIn];

        /// <summary>
        /// The nodes of a flat import that are types or belong to one: the topmost
        /// node above each (by ParentNodeId, or else an inverse HasComponent,
        /// HasProperty and the like) is a type or describes types.
        /// </summary>
        private HashSet<NodeState> OfTypes(NodeStateCollection nodes)
        {
            var byId = new Dictionary<NodeId, NodeState>();
            foreach (var node in nodes) if (!NodeId.IsNull(node.NodeId)) byId.TryAdd(node.NodeId, node);
            NodeState? Parent(NodeState node)
            {
                if (node is BaseInstanceState { Handle: NodeId handle }) return byId.GetValueOrDefault(handle);
                var references = new List<IReference>();
                node.GetReferences(SystemContext, references);
                foreach (var r in references)
                    if (r.IsInverse && Hierarchical.Contains(r.ReferenceTypeId) && byId.TryGetValue(ExpandedNodeId.ToNodeId(r.TargetId, Server.NamespaceUris), out var p))
                        return p;
                return null;
            }
            var keep = new HashSet<NodeState>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
            foreach (var node in nodes)
            {
                var top = node;
                var seen = new HashSet<NodeState>(System.Collections.Generic.ReferenceEqualityComparer.Instance) { node };
                for (var p = Parent(top); p != null && seen.Add(p); p = Parent(p)) top = p;
                if (top is BaseTypeState || top is BaseInstanceState i && Describing.Contains(i.TypeDefinitionId)) keep.Add(node);
            }
            return keep;
        }

        /// <summary>The variables whose values the simulation moves.</summary>
        private void Collect(NodeState node)
        {
            if (node is BaseDataVariableState variable && variable.Value != null)
            {
                _variables.Add(variable);
                // Called under the manager's lock, as the simulation runs.
                if ((variable.AccessLevel & AccessLevels.CurrentWrite) != 0)
                    variable.OnSimpleWriteValue = (ISystemContext _, NodeState _, ref object value) =>
                    {
                        _written.Add(variable);
                        // Written is history too, at once, not at the next sample.
                        Keep(variable, value, DateTime.UtcNow);
                        // A watched value written past its limit raises its alarm now (cleanup 2026-12-01).
                        _alarms?.Evaluate(variable, value);
                        return ServiceResult.Good;
                    };
            }
            var children = new List<BaseInstanceState>();
            node.GetChildren(SystemContext, children);
            foreach (var child in children) Collect(child);
        }

        /// <summary>
        /// Offers the file as the NamespaceFile of the model's namespace
        /// metadata, which the server keeps under Server/Namespaces. A client
        /// then reads the NodeSet from the server (FileType Open, Read, Close).
        /// </summary>
        private void Publish(ServedSet set, NodeState? own)
        {
            var configuration = Server.NodeManager.ConfigurationNodeManager;
            NodeState? metadata = own
                ?? configuration.GetNamespaceMetadataState(set.ModelUri)
                ?? configuration.CreateNamespaceMetadataState(set.ModelUri);
            if (metadata == null) return;
            if (metadata is NamespaceMetadataState typed)
            {
                if (typed.NamespaceVersion != null && string.IsNullOrEmpty(typed.NamespaceVersion.Value))
                    typed.NamespaceVersion.Value = set.Version;
                if (typed.NamespacePublicationDate != null && set.PublicationDate is { } published
                    && typed.NamespacePublicationDate.Value == default)
                    typed.NamespacePublicationDate.Value = published;
            }

            var content = File.ReadAllBytes(set.Path);
            var file = new AddressSpaceFileState(metadata) { ReferenceTypeId = ReferenceTypeIds.HasComponent };
            file.Create(SystemContext, new NodeId(set.ModelUri + "/NamespaceFile", NamespaceIndexes[0]),
                new QualifiedName(BrowseNames.NamespaceFile), BrowseNames.NamespaceFile, true);
            // Create gives the children (Open, Read, Close and their arguments)
            // NodeIds of the base namespace, which another node manager owns:
            // a call on them would not reach this one, and even their
            // BrowseName could not be read. They get NodeIds of this manager.
            AssignIds(file, set.ModelUri + "/NamespaceFile");
            file.Size.Value = (ulong)content.Length;
            file.Writable.Value = false;
            file.UserWritable.Value = false;
            file.OpenCount.Value = 0;
            if (metadata is NamespaceMetadataState holder) holder.NamespaceFile = file;
            metadata.AddChild(file);

            var position = 0;
            file.Open.OnCall = (ISystemContext _, MethodState _, NodeId _, byte mode, ref uint handle) =>
            {
                if (mode != 1) return StatusCodes.BadNotWritable;   // read only
                position = 0;
                handle = 1;
                return ServiceResult.Good;
            };
            file.Read.OnCall = (ISystemContext _, MethodState _, NodeId _, uint handle, int length, ref byte[] data) =>
            {
                var n = Math.Max(0, Math.Min(Math.Min(length, 65536), content.Length - position));
                data = content.AsSpan(position, n).ToArray();
                position += n;
                return ServiceResult.Good;
            };
            file.Close.OnCall = (ISystemContext _, MethodState _, NodeId _, uint handle) => ServiceResult.Good;
            // The file's NodeId is of a namespace this manager owns, so calls
            // on Open, Read and Close are routed here: it has to be indexed
            // here too, however the metadata object came about.
            AddPredefinedNode(SystemContext, file);
            metadata.ClearChangeMasks(SystemContext, true);
        }

        /// <summary>Gives every node below one a NodeId of this manager, named after its path.</summary>
        private void AssignIds(NodeState node, string prefix)
        {
            var children = new List<BaseInstanceState>();
            node.GetChildren(SystemContext, children);
            foreach (var child in children)
            {
                var path = prefix + "/" + child.BrowseName.Name;
                child.NodeId = new NodeId(path, NamespaceIndexes[0]);
                AssignIds(child, path);
            }
        }

        public void StartSimulation(TimeSpan every)
        {
            lock (Lock)
            {
                var now = DateTime.UtcNow;
                foreach (var state in _variables)
                {
                    _middle[state] = state.Value;
                    // A history to read: HistoryRead in the access levels, and the value kept from now on.
                    state.AccessLevel |= AccessLevels.HistoryRead;
                    state.UserAccessLevel |= AccessLevels.HistoryRead;
                    state.Historizing = true;
                    _history[state] = new List<DataValue>();
                    Keep(state, state.Value, now);
                }
            }
            // As often as the history asks, when that is more often than the values move.
            var tick = HistoryEvery < every ? HistoryEvery : every;
            _simulation = new Timer(_ => Simulate(), null, tick, tick);
        }

        public void StopSimulation()
        {
            _simulation?.Dispose();
            _simulation = null;
        }

        /// <summary>The same movement the document server simulates, on the NodeSet's values.</summary>
        private void Simulate()
        {
            var seconds = (DateTime.UtcNow - _started).TotalSeconds;
            lock (Lock)
            {
                var faulty = FaultySensor(seconds);
                var i = 0;
                foreach (var state in _variables)
                {
                    var phase = i++ * 0.7;
                    // A value a client wrote is a parameter: it stays as written, as on a PLC.
                    if (_written.Contains(state)) continue;
                    // A broken sensor keeps its last value; one past its range moves on (StatusOf).
                    var status = StatusOf(state, faulty);
                    _middle.TryGetValue(state, out var middle);
                    var watched = _alarms?.Watches(state) == true;
                    var next = Frozen(status) ? null
                        : ValueSimulation.Next(state.DataType, middle, seconds, phase, state.BrowseName?.Name, watched ? WatchedPace : null);
                    var moves = next != null && !Equals(next, state.Value);
                    if (!moves && state.StatusCode == status) continue;
                    if (moves) state.Value = next;
                    state.StatusCode = status;
                    state.Timestamp = DateTime.UtcNow;
                    state.ClearChangeMasks(SystemContext, false);
                    if (watched && moves) _alarms!.Evaluate(state);
                }
                SimulatePlc(seconds);
                var now = DateTime.UtcNow;
                foreach (var state in _variables)
                    // A value that stays is kept again once a minute only: texts and parameters fill no memory.
                    if (_kept.TryGetValue(state, out var last) && now - last >= HistoryEvery
                        && (!Equals(_history[state][^1].Value, state.Value) || now - last >= TimeSpan.FromMinutes(1)))
                        Keep(state, state.Value, now);
            }
        }

        /// <summary>Adds a value to the history of a variable and drops what is older than HistoryKeep; under Lock.</summary>
        private void Keep(BaseDataVariableState state, object? value, DateTime time)
        {
            if (!_history.TryGetValue(state, out var list)) return;
            list.Add(new DataValue(new Variant(value), StatusCodes.Good, time, time));
            _kept[state] = time;
            var old = list.FindIndex(v => v.SourceTimestamp >= time - HistoryKeep);
            if (old > 0) list.RemoveRange(0, old);
            // A client writing in a loop adds a value each time: no more than the samples of HistoryKeep, twice.
            var most = (int)Math.Min(100_000, 2 * HistoryKeep.TotalSeconds / Math.Max(0.001, HistoryEvery.TotalSeconds)) + 16;
            if (list.Count > most) list.RemoveRange(0, list.Count - most);
        }

        /// <summary>
        /// HistoryRead of raw values (OPC 10000-11 6.4.3): those between StartTime and
        /// EndTime, the newest first when StartTime is the later; NumValuesPerNode at a
        /// time, the continuation point the number given so far. Modified values there are none.
        /// </summary>
        protected override void HistoryReadRawModified(ServerSystemContext context, ReadRawModifiedDetails details, TimestampsToReturn timestampsToReturn,
            IList<HistoryReadValueId> nodesToRead, IList<HistoryReadResult> results, IList<ServiceResult> errors,
            List<NodeHandle> nodesToProcess, IDictionary<NodeId, NodeState> cache)
        {
            foreach (var handle in nodesToProcess)
            {
                var i = handle.Index;
                List<DataValue> values;
                lock (Lock)
                {
                    if (details.IsReadModified || handle.Node is not BaseDataVariableState variable || !_history.TryGetValue(variable, out var list))
                    {
                        errors[i] = StatusCodes.BadHistoryOperationUnsupported;
                        continue;
                    }
                    var (start, end) = (details.StartTime, details.EndTime);
                    var backward = start != DateTime.MinValue && end != DateTime.MinValue && start > end;
                    var (from, to) = backward ? (end, start) : (start, end);
                    var found = list.Where(v => (from == DateTime.MinValue || v.SourceTimestamp >= from) && (to == DateTime.MinValue || v.SourceTimestamp <= to));
                    values = (backward ? found.Reverse() : found).ToList();
                }
                var skip = nodesToRead[i].ContinuationPoint is { Length: 4 } point ? BitConverter.ToInt32(point) : 0;
                var page = details.NumValuesPerNode == 0 ? values.Skip(skip).ToList() : values.Skip(skip).Take((int)details.NumValuesPerNode).ToList();
                var more = skip + page.Count < values.Count;
                results[i] = new HistoryReadResult
                {
                    StatusCode = StatusCodes.Good,
                    HistoryData = new ExtensionObject(new HistoryData { DataValues = new DataValueCollection(page) }),
                    ContinuationPoint = more ? BitConverter.GetBytes(skip + page.Count) : null,
                };
                errors[i] = ServiceResult.Good;
            }
        }
    }
}
