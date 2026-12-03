// Many nodes in few requests (industry round P3, large plants): the paths of thousands of
// bound variables, what each holds for writing, and browse paths resolved, each in a handful
// of calls instead of one or more per node. The stack's batched session splits a request the
// server's OperationLimits do not take (MaxNodesPerRead, MaxNodesPerBrowse,
// MaxNodesPerTranslateBrowsePathsToNodeIds). The answers are those the one-node calls give.

using Opc.Ua;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public sealed partial class UaClient
{
    /// <summary>
    /// For each node, the DisplayNames of its path from below the Objects or Views folder, joined by
    /// "/", as <see cref="PathAsync"/> gives the path (its first node left out). A node the server
    /// lacks has no entry.
    /// </summary>
    public async Task<IReadOnlyDictionary<UaNodeAddress, string>> PathTextsAsync(IReadOnlyList<UaNodeAddress> nodes, CancellationToken ct = default)
    {
        var distinct = nodes.Distinct().ToList();
        var paths = new Dictionary<UaNodeAddress, string>();
        if (distinct.Count == 0) return paths;
        // The nodes themselves: their DisplayName, and whether the server has them (DescribeAsync reads the NodeClass).
        var read = new ReadValueIdCollection();
        var ids = new List<NodeId?>();
        foreach (var node in distinct)
        {
            NodeId? id;
            try { id = ToNodeId(node); }
            catch (Exception ex) when (ex is FormatException or ServiceResultException or AddressingException) { id = null; }
            ids.Add(id);
            if (id == null) continue;
            read.Add(new ReadValueId { NodeId = id, AttributeId = Attributes.DisplayName });
            read.Add(new ReadValueId { NodeId = id, AttributeId = Attributes.NodeClass });
        }
        var results = read.Count == 0 ? new DataValueCollection()
            : await ReadInPartsAsync(read, ct).ConfigureAwait(false);
        var self = new Dictionary<UaNodeAddress, string>();
        var at = 0;
        for (var i = 0; i < distinct.Count; i++)
        {
            if (ids[i] == null) continue;
            var (name, nodeClass) = (results[at], results[at + 1]);
            at += 2;
            if (StatusCode.IsBad(nodeClass.StatusCode)) continue;
            self[distinct[i] with { ServerUri = null }] = (name.Value as LocalizedText)?.Text ?? distinct[i].Identifier;
        }

        // Their holders, level by level, each node browsed once for all paths through it.
        var roots = new HashSet<UaNodeAddress> { FromExpanded(ObjectIds.ObjectsFolder), FromExpanded(ObjectIds.ViewsFolder) };
        var holders = new Dictionary<UaNodeAddress, IReadOnlyList<UaBrowseItem>?>();
        var chains = self.Keys.Select(n => (Node: n, Path: new List<string> { self[n] }, Seen: new HashSet<UaNodeAddress> { n }, Current: n, Done: false, Failed: false)).ToList();
        for (var level = 0; level < 64; level++)
        {
            var open = chains.Where(c => !c.Done && !roots.Contains(c.Current)).Select(c => c.Current).Distinct().Where(n => !holders.ContainsKey(n)).ToList();
            foreach (var (node, found) in await InverseHoldersAsync(open, ct).ConfigureAwait(false)) holders[node] = found;
            var moved = false;
            for (var k = 0; k < chains.Count; k++)
            {
                var c = chains[k];
                if (c.Done) continue;
                if (roots.Contains(c.Current)) { chains[k] = c with { Done = true }; continue; }
                // A node that could not be browsed: PathAsync fails for every path through it.
                if (holders[c.Current] is not { } above) { chains[k] = c with { Done = true, Failed = true }; continue; }
                var holder = above
                    .Where(h => h.ReferenceType != "HasSubtype" && !c.Seen.Contains(h.Address))
                    .OrderBy(h => Array.IndexOf(PreferredHolders, h.ReferenceType) is var p && p >= 0 ? p : PreferredHolders.Length)
                    .FirstOrDefault();
                if (holder == null) { chains[k] = c with { Done = true }; continue; }
                c.Path.Insert(0, holder.DisplayName);
                c.Seen.Add(holder.Address);
                chains[k] = c with { Current = holder.Address };
                moved = true;
            }
            if (!moved) break;
        }
        foreach (var c in chains.Where(c => !c.Failed)) paths[c.Node] = string.Join("/", c.Path.Skip(1));
        return paths;
    }

    /// <summary>
    /// What holds each node: the sources of its hierarchical references, as PathAsync browses them (a node
    /// reached by several references once, by the one that holds it), in one Browse; null where browsing failed.
    /// </summary>
    private async Task<List<(UaNodeAddress Node, IReadOnlyList<UaBrowseItem>? Holders)>> InverseHoldersAsync(IReadOnlyList<UaNodeAddress> nodes, CancellationToken ct)
    {
        var found = new List<(UaNodeAddress, IReadOnlyList<UaBrowseItem>?)>();
        if (nodes.Count == 0) return found;
        var browse = new BrowseDescriptionCollection(nodes.Select(n => new BrowseDescription
        {
            NodeId = ToNodeId(n),
            BrowseDirection = BrowseDirection.Inverse,
            ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
            IncludeSubtypes = true,
            NodeClassMask = (uint)(NodeClass.Object | NodeClass.Variable | NodeClass.View),
            ResultMask = (uint)BrowseResultMask.All,
        }));
        var results = await InPartsAsync(browse, MaxNodesPerRequest / 2, true, async part =>
            (IReadOnlyList<BrowseResult>)(await Online.BrowseAsync(null, null, 0, new BrowseDescriptionCollection(part), ct).ConfigureAwait(false)).Results).ConfigureAwait(false);
        for (var i = 0; i < nodes.Count; i++)
        {
            var result = results[i];
            var items = new List<UaBrowseItem>();
            var seen = new Dictionary<UaNodeAddress, int>();
            if (StatusCode.IsBad(result.StatusCode)) { found.Add((nodes[i], null)); continue; }
            void Add(ReferenceDescriptionCollection refs)
            {
                foreach (var r in refs)
                {
                    if (r.NodeId.ServerIndex != 0 || ExpandedNodeId.ToNodeId(r.NodeId, _session.NamespaceUris) == null) continue;
                    var item = new UaBrowseItem(FromExpanded(r.NodeId), r.BrowseName.Name, r.DisplayName.Text, r.NodeClass.ToString(),
                        null, ReferenceName(r.ReferenceTypeId));
                    if (seen.TryGetValue(item.Address, out var at))
                    {
                        if (EventReference(items[at].ReferenceType) && !EventReference(item.ReferenceType)) items[at] = item;
                        continue;
                    }
                    seen[item.Address] = items.Count;
                    items.Add(item);
                }
            }
            Add(result.References);
            var continuation = result.ContinuationPoint;
            var failed = false;
            while (continuation is { Length: > 0 })
            {
                // A continuation point the server dropped fails this node, not the others (review 2026-12-03, I3).
                try
                {
                    var next = await Online.BrowseNextAsync(null, false, new ByteStringCollection { continuation }, ct).ConfigureAwait(false);
                    if (StatusCode.IsBad(next.Results[0].StatusCode)) { failed = true; break; }
                    Add(next.Results[0].References);
                    continuation = next.Results[0].ContinuationPoint;
                }
                catch (ServiceResultException) { failed = true; break; }
            }
            found.Add((nodes[i], failed ? null : items));
        }
        return found;
    }

    /// <summary>
    /// What <see cref="DescribeVariableAsync"/> says of each variable, in one Read: the description, or
    /// the server's status where the node is no variable (BadNodeIdUnknown for an address it cannot have).
    /// </summary>
    public async Task<IReadOnlyList<(UaVariableInfo? Info, string? Status)>> DescribeVariablesAsync(IReadOnlyList<UaNodeAddress> variables,
        CancellationToken ct = default) =>
        (await DescribeForWriteManyAsync(variables, ct).ConfigureAwait(false)).Select(d => (d.Info, d.Status)).ToList();

    /// <summary>DescribeForWriteAsync for many variables: one Read of the six attributes of all, the types named once.</summary>
    private async Task<List<(UaVariableInfo? Info, string DisplayName, DataValue? Now, string? Status)>> DescribeForWriteManyAsync(
        IReadOnlyList<UaNodeAddress> variables, CancellationToken ct)
    {
        var described = new List<(UaVariableInfo?, string, DataValue?, string?)>();
        var read = new ReadValueIdCollection();
        var ids = new List<NodeId?>();
        foreach (var v in variables)
        {
            NodeId? id;
            try { id = ToNodeId(v); }
            catch (Exception ex) when (ex is FormatException or ServiceResultException or AddressingException) { id = null; }
            ids.Add(id);
            if (id == null) continue;
            foreach (var attribute in new[] { Attributes.DataType, Attributes.ValueRank, Attributes.AccessLevel, Attributes.UserAccessLevel, Attributes.DisplayName, Attributes.Value })
                read.Add(new ReadValueId { NodeId = id, AttributeId = attribute });
        }
        var r = read.Count == 0 ? new DataValueCollection()
            : await ReadInPartsAsync(read, ct).ConfigureAwait(false);
        var types = new List<NodeId>();
        for (var i = 0; i < r.Count; i += 6)
            if (StatusCode.IsGood(r[i].StatusCode) && r[i].Value is NodeId t && !types.Contains(t)) types.Add(t);
        var names = await DataTypeNamesAsync(types, ct).ConfigureAwait(false);
        var builtIns = new Dictionary<NodeId, string>();
        foreach (var t in types) builtIns[t] = (await TypeInfo.GetBuiltInTypeAsync(t, _session.TypeTree, ct).ConfigureAwait(false)).ToString();
        var at = 0;
        for (var k = 0; k < variables.Count; k++)
        {
            if (ids[k] == null) { described.Add((null, "", null, "BadNodeIdUnknown")); continue; }
            var (type, rankValue, accessValue, userValue, shown, now) = (r[at], r[at + 1], r[at + 2], r[at + 3], r[at + 4], r[at + 5]);
            at += 6;
            if (!StatusCode.IsGood(type.StatusCode) || type.Value is not NodeId dataType)
            {
                described.Add((null, "", null, Symbol(type.StatusCode)));
                continue;
            }
            var rank = rankValue.Value is int vr ? vr : ValueRanks.Scalar;
            var access = accessValue.Value is byte a ? a : (byte)0;
            var user = userValue.Value is byte u ? u : access;
            var info = new UaVariableInfo(names[types.IndexOf(dataType)], builtIns[dataType], rank,
                (access & AccessLevels.CurrentWrite) != 0 && (user & AccessLevels.CurrentWrite) != 0);
            described.Add((info, shown.Value is LocalizedText text ? text.Text ?? "" : "", now, null));
        }
        return described;
    }

    /// <summary>
    /// Writes many values in one Write, each as <see cref="WriteValueAsync"/> writes one: a variable
    /// the server lets only be read is not sent (BadNotWritable), nor a text that is no value of its
    /// type (BadTypeMismatch), nor a node that is no variable (its status). Each value sent leaves its
    /// own two rows in the write log. When the rows before cannot be written, none of the values is
    /// sent and <see cref="WriteAuditException"/> is thrown. A
    /// lost answer leaves every value of the request Unknown: it may have reached the plant. With
    /// <paramref name="stopAtFirstRefusal"/> the values after one refused before sending are not sent
    /// either; their results are null.
    /// </summary>
    public async Task<IReadOnlyList<UaWriteResult?>> WriteValuesAsync(IReadOnlyList<(UaNodeAddress Variable, string Text)> values,
        bool stopAtFirstRefusal = false, CancellationToken ct = default)
    {
        Policy.Demand(PolicyAction.Write);
        var results = new UaWriteResult?[values.Count];
        if (values.Count == 0) return results;
        // While the connection is being restored (or was refused) none is sent; each has its row, "Not sent", all in one
        // write of the log (whole-branch review, I1: one write of the log for each value).
        if (!ConnectionState.Reachable && LostNow() is { } lostNow)
        {
            var notSent = Audit.BeforeMany(AuditTarget, "Write", values.Select(v => (v.Variable.ToString(), "", (string?)null, (string?)v.Text)).ToList());
            Audit.AfterMany(notSent, notSent.Select(_ => NotSent(lostNow)).ToList());
            throw lostNow;
        }
        var described = await DescribeForWriteManyAsync(values.Select(v => v.Variable).ToList(), ct).ConfigureAwait(false);
        var send = new List<(int Index, WriteValue Write, string DisplayName, string? Before, string After)>();
        for (var i = 0; i < values.Count; i++)
        {
            if (stopAtFirstRefusal && i > 0 && results[i - 1] is { Good: false }) break;
            var (info, displayName, now, status) = described[i];
            if (info == null) { results[i] = new UaWriteResult(false, status ?? "BadNodeIdUnknown"); continue; }
            if (!info.Writable) { results[i] = new UaWriteResult(false, "BadNotWritable"); continue; }
            object parsed;
            try { parsed = ValueEntry.Parse(info.BuiltInType, info.ValueRank, values[i].Text); }
            catch (ValueEntryException) { results[i] = new UaWriteResult(false, "BadTypeMismatch"); continue; }
            var before = now != null && StatusCode.IsGood(now.StatusCode)
                ? ValueEntry.ToText(info.BuiltInType, info.ValueRank, Portable(now.Value, _session.NamespaceUris)) : null;
            send.Add((i, new WriteValue
            {
                NodeId = ToNodeId(values[i].Variable), AttributeId = Attributes.Value,
                Value = new DataValue(ValueEntry.ToVariant(info.BuiltInType, info.ValueRank, parsed)),
            }, displayName, before, ValueEntry.ToText(info.BuiltInType, info.ValueRank, parsed)));
        }
        if (send.Count == 0) return results;
        ct.ThrowIfCancellationRequested();
        // The rows before, all made durable before the request goes out; one write of the log for all (industry round P3).
        var entries = Audit.BeforeMany(AuditTarget, "Write",
            send.Select(s => (values[s.Index].Variable.ToString(), s.DisplayName, s.Before, (string?)s.After)).ToList());
        // In requests the server takes: at most its MaxNodesPerWrite, so the stack never splits one, and smaller ones when the
        // channel refuses a request as too large, which it does before sending (review 2026-12-03, I3 and M4).
        var size = WriteLimit;
        for (var at = 0; at < send.Count;)
        {
            var n = Math.Min(size, send.Count - at);
            var part = send.Skip(at).Take(n).ToList();
            var rows = entries.Skip(at).Take(n).ToList();
            void NotSentAfter(string why)
            {
                Audit.AfterMany(entries.Skip(at + n).ToList(), entries.Skip(at + n).Select(_ => why).ToList());
                foreach (var s in send.Skip(at + n)) results[s.Index] = new UaWriteResult(false, why) { NotSent = true };
            }
            WriteResponse response;
            try { response = await Online.WriteAsync(null, new WriteValueCollection(part.Select(s => s.Write)), ct).ConfigureAwait(false); }
            catch (ServiceResultException ex) when (n > 1 && RefusedBeforeSending.Contains(Symbol(ex.StatusCode)))
            {
                size = n / 2;
                continue;
            }
            catch (ObjectDisposedException)
            {
                Audit.AfterMany(rows, rows.Select(_ => "Not sent (the session was closed)").ToList());
                NotSentAfter("Not sent (the session was closed)");
                if (at == 0) throw;
                foreach (var s in part) results[s.Index] = new UaWriteResult(false, "Not sent (the session was closed)") { NotSent = true };
                return results;
            }
            catch (UaConnectionException ex) when (ex.Reconnecting || ex.Refusal != UaRefusal.None)
            {
                // Lost before this part went out (Online fails at once while the connection is being restored, or once it was refused).
                Audit.AfterMany(rows, rows.Select(_ => NotSent(ex)).ToList());
                NotSentAfter(NotSent(ex));
                if (at == 0) throw;
                foreach (var s in part) results[s.Index] = new UaWriteResult(false, NotSent(ex)) { NotSent = true };
                return results;
            }
            catch (Exception ex) when (LostAnswer(ex) is { } lost)
            {
                Audit.AfterMany(rows, rows.Select(_ => UnknownStatus(lost)).ToList());
                foreach (var s in part) results[s.Index] = new UaWriteResult(false, UnknownStatus(lost)) { Unknown = true };
                NotSentAfter("Not sent (an earlier request got no answer)");
                return results;
            }
            catch (Exception ex)
            {
                var failed = ex is ServiceResultException sre ? Symbol(sre.StatusCode) : "Failed: " + ex.Message;
                Audit.AfterMany(rows, rows.Select(_ => failed).ToList());
                NotSentAfter("Not sent (an earlier request failed)");
                throw;
            }
            var statuses = new List<string>();
            for (var k = 0; k < part.Count; k++)
            {
                var status = response.Results[k];
                var answer = Symbol(status);
                statuses.Add(LostCodes.Contains(answer) ? UnknownStatus(answer) : answer);
                results[part[k].Index] = new UaWriteResult(StatusCode.IsGood(status), answer);
            }
            Audit.AfterMany(rows, statuses);
            at += n;
        }
        return results;
    }

    /// <summary>
    /// The most values this client writes in one request: the server's MaxNodesPerWrite where it states one, at most
    /// <see cref="ModelValues.ChunkSize"/>.
    /// </summary>
    public int WriteLimit => _session.OperationLimits?.MaxNodesPerWrite is > 0 and var m ? (int)Math.Min(m, (uint)ModelValues.ChunkSize) : ModelValues.ChunkSize;

    /// <summary>
    /// <see cref="ResolveAsync(IndirectNodeId, CancellationToken)"/> for many: the browse paths in one
    /// TranslateBrowsePathsToNodeIds, an alias each on its own. Each gives its node, or the
    /// AddressingException ResolveAsync would throw for it.
    /// </summary>
    public async Task<IReadOnlyList<(UaNodeAddress? Address, AddressingException? Problem)>> ResolveManyAsync(IReadOnlyList<IndirectNodeId> ids,
        CancellationToken ct = default)
    {
        await KnowNamespacesAsync(ids.OfType<BrowsePathNodeId>().SelectMany(p => p.Steps.Select(s => s.TargetNamespace).Append(p.Root.NamespaceUri)), ct)
            .ConfigureAwait(false);
        var resolved = new (UaNodeAddress?, AddressingException?)[ids.Count];
        var request = new BrowsePathCollection();
        var asked = new List<int>();
        for (var i = 0; i < ids.Count; i++)
        {
            if (ids[i] is not BrowsePathNodeId path)
            {
                try { resolved[i] = (await ResolveAsync(ids[i], ct).ConfigureAwait(false), null); }
                catch (AddressingException ex) { resolved[i] = (null, ex); }
                catch (ServiceResultException ex) { resolved[i] = (null, new AddressingException($"{ids[i]}: {Symbol(ex.StatusCode)}.")); }
                continue;
            }
            try
            {
                var relative = new RelativePath();
                foreach (var step in path.Steps)
                {
                    var index = step.TargetNamespace == null ? (ushort)0 : (ushort)_session.NamespaceUris.GetIndex(step.TargetNamespace);
                    if (step.TargetNamespace != null && index == ushort.MaxValue)
                        throw new AddressingException($"{path}: the server does not know the namespace {step.TargetNamespace}.");
                    relative.Elements.Add(new RelativePathElement
                    {
                        ReferenceTypeId = step.ReferenceType == null ? ReferenceTypeIds.HierarchicalReferences : ToNodeId(step.ReferenceType),
                        IsInverse = step.IsInverse,
                        IncludeSubtypes = step.IncludeSubtypes,
                        TargetName = new QualifiedName(step.TargetName, index),
                    });
                }
                request.Add(new BrowsePath { StartingNode = ToNodeId(path.Root), RelativePath = relative });
                asked.Add(i);
            }
            catch (AddressingException ex) { resolved[i] = (null, ex); }
        }
        if (request.Count == 0) return resolved;
        var answers = await InPartsAsync(request, MaxNodesPerRequest / 2, true, async part =>
            (IReadOnlyList<BrowsePathResult>)(await Online.TranslateBrowsePathsToNodeIdsAsync(null, new BrowsePathCollection(part), ct).ConfigureAwait(false)).Results).ConfigureAwait(false);
        for (var k = 0; k < asked.Count; k++)
        {
            var path = (BrowsePathNodeId)ids[asked[k]];
            var result = answers[k];
            resolved[asked[k]] =
                StatusCode.IsBad(result.StatusCode) || result.Targets.Count == 0
                    ? (null, new AddressingException($"{path}: {StatusCode.LookupSymbolicId(result.StatusCode.Code) ?? result.StatusCode.ToString()}."))
                : result.Targets.Count > 1
                    ? (null, new AddressingException($"{path}: the path leads to {result.Targets.Count} nodes."))
                    : (FromExpanded(result.Targets[0].TargetId), null);
        }
        return resolved;
    }

    /// <summary>
    /// The most nodes this client asks of a server in one Read (half of it in one Browse or TranslateBrowsePaths), whatever
    /// its OperationLimits say: a server that states none may still take only small messages (review 2026-12-03, I3).
    /// </summary>
    internal const int MaxNodesPerRequest = 1000;

    /// <summary>The answers that say a request was too large for the server or the channel: asked again in smaller parts.</summary>
    private static readonly HashSet<string> TooLarge = new(StringComparer.Ordinal)
    {
        "BadRequestTooLarge", "BadResponseTooLarge", "BadEncodingLimitsExceeded", "BadTcpMessageTooLarge", "BadTooManyOperations",
    };

    /// <summary>A request too large for the channel is refused before it is sent: safe to ask again, a write too.</summary>
    private static readonly HashSet<string> RefusedBeforeSending = new(StringComparer.Ordinal) { "BadRequestTooLarge", "BadEncodingLimitsExceeded" };

    /// <summary>
    /// Reads in parts of at most <see cref="MaxNodesPerRequest"/>, smaller ones when the server refuses them as too large.
    /// Values asked with <paramref name="timestamps"/> carry the source's and the server's time (industry round P1b).
    /// </summary>
    internal async Task<IReadOnlyList<DataValue>> ReadInPartsAsync(ReadValueIdCollection read, CancellationToken ct,
        TimestampsToReturn timestamps = TimestampsToReturn.Neither) =>
        await InPartsAsync(read, MaxNodesPerRequest, true, async part =>
            (IReadOnlyList<DataValue>)(await Online.ReadAsync(null, 0, timestamps, new ReadValueIdCollection(part), ct).ConfigureAwait(false)).Results)
            .ConfigureAwait(false);

    /// <summary>
    /// Asks <paramref name="items"/> in parts of at most <paramref name="size"/>, halving a part the server or the channel finds
    /// too large (or, for a request that only reads, too slow) down to one item; the answers in the order asked.
    /// </summary>
    private static async Task<List<T>> InPartsAsync<TItem, T>(IReadOnlyList<TItem> items, int size, bool onlyReads,
        Func<IReadOnlyList<TItem>, Task<IReadOnlyList<T>>> ask)
    {
        var answers = new List<T>(items.Count);
        for (var at = 0; at < items.Count;)
        {
            var n = Math.Min(size, items.Count - at);
            try
            {
                answers.AddRange(await ask(items.Skip(at).Take(n).ToList()).ConfigureAwait(false));
                at += n;
            }
            catch (ServiceResultException ex) when (n > 1 && Smaller(Symbol(ex.StatusCode), onlyReads)) { size = n / 2; }
        }
        return answers;
    }

    private static bool Smaller(string code, bool onlyReads) =>
        onlyReads ? TooLarge.Contains(code) || code is "BadTimeout" or "BadRequestTimeout" : RefusedBeforeSending.Contains(code);
}
