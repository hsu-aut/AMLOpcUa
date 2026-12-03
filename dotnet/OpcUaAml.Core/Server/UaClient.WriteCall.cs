// Writing a value into a running server and calling a method of it, from text
// a user typed. The client looks up what the text has to become (the
// variable's data type and value rank, the method's argument list) and
// refuses a variable the server lets only be read; everything else the
// server answers itself.

using Opc.Ua;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>What a variable holds and whether this client may write it.</summary>
public sealed record UaVariableInfo(string DataType, string BuiltInType, int ValueRank, bool Writable);

/// <summary>The server's answer to a write.</summary>
public sealed record UaWriteResult(bool Good, string Status)
{
    /// <summary>No answer came: the value may have reached the plant (review 2026-12-02); read it back.</summary>
    public bool Unknown { get; init; }

    /// <summary>Not sent: the connection was lost before it went out, or an earlier request got no answer (whole-branch review, I1).</summary>
    public bool NotSent { get; init; }
}

/// <summary>An argument of a method (OPC 10000-3, Argument).</summary>
public sealed record UaArgument(string Name, string DataType, string BuiltInType, int ValueRank, string Description);

public sealed record UaMethodInfo(IReadOnlyList<UaArgument> Inputs, IReadOnlyList<UaArgument> Outputs, bool Executable)
{
    /// <summary>The method's DisplayName, for the write log.</summary>
    public string DisplayName { get; init; } = "";
}

/// <summary>The server's answer to a call, with the output arguments as text.</summary>
public sealed record UaCallResult(bool Good, string Status, IReadOnlyList<(string Name, string? Value)> Outputs);


public sealed partial class UaClient
{
    /// <summary>What the administrator allows this client: writes, calls and acknowledgements it locked are refused.</summary>
    public AdminPolicy Policy { get; private init; } = AdminPolicy.Machine;

    /// <summary>The write log every write, call and acknowledgement of this client goes into.</summary>
    public WriteAudit Audit { get; private init; } = new(WriteAudit.DefaultFolder);

    /// <summary>Where this client's writes go, for the write log.</summary>
    internal AuditTarget AuditTarget => new(EndpointUrl, ServerUri, ChannelMode, SecurityPolicy, UserName);

    /// <summary>
    /// Sends <paramref name="send"/> between a row of the write log before and one with its answer after.
    /// Cancelled before: nothing sent, no row. No row before: nothing sent (<see cref="WriteAuditException"/>).
    /// A lost answer (the request timed out, the channel or connection closed) may have reached the plant:
    /// logged as "Unknown (code): may have reached the plant" and thrown as <see cref="WriteOutcomeUnknownException"/>.
    /// A session gone before sending is "Not sent"; a refusal keeps the server's code.
    /// </summary>
    // P1a (reconnect) note: Policy and Audit belong to this UaClient, not to a session, so a session the
    // reconnect handler creates anew keeps them. A new session made other than by the stack's reactivation
    // must go through CheckUnsecuredAsync and Pin (UaConnectOptions.Safety.cs) as ConnectAsync's does.
    internal async Task<T> LoggedAsync<T>(string action, string nodeId, string displayName, string? oldValue, string? newValue, string? onObject,
        Func<Task<T>> send, Func<T, string> status, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var entry = Audit.Before(AuditTarget, action, nodeId, displayName, oldValue, newValue, onObject);
        T result;
        try { result = await send().ConfigureAwait(false); }
        catch (ObjectDisposedException)
        {
            Audit.After(entry, "Not sent (the session was closed)");
            throw;
        }
        // Lost before sending (Online fails at once while the connection is being restored, or once it was refused).
        catch (UaConnectionException ex) when (ex.Reconnecting || ex.Refusal != UaRefusal.None)
        {
            Audit.After(entry, NotSent(ex));
            throw;
        }
        catch (Exception ex) when (LostAnswer(ex) is { } lost)
        {
            Audit.After(entry, UnknownStatus(lost));
            throw new WriteOutcomeUnknownException(lost, ex);
        }
        catch (Exception ex)
        {
            Audit.After(entry, ex is ServiceResultException s ? Symbol(s.StatusCode) : "Failed: " + ex.Message);
            throw;
        }
        var answer = status(result);
        // An answer that is itself a lost connection (Acknowledge turns the exception into its status).
        Audit.After(entry, LostCodes.Contains(answer) ? UnknownStatus(answer) : answer);
        return result;
    }

    private static string NotSent(UaConnectionException ex) =>
        ex.Reconnecting ? "Not sent (the connection is being restored)" : "Not sent (the connection was not restored)";

    /// <summary>Why nothing is sent now: the connection is being restored, or was refused; null while it is up.</summary>
    private UaConnectionException? LostNow()
    {
        if (ConnectionState.Reachable) return null;
        try { _ = Online; return null; }
        catch (UaConnectionException ex) { return ex; }
    }

    /// <summary>
    /// A write, call or acknowledgement asked for while the connection is being restored or was refused:
    /// it fails at once, as every request does then, and the write log has its row, "Not sent".
    /// </summary>
    private void NotSentWhileLost(string action, string nodeId, string? newValue, string? onObject, bool throwAfter = true)
    {
        if (ConnectionState.Reachable) return;
        UaConnectionException lost;
        try { _ = Online; return; }
        catch (UaConnectionException ex) { lost = ex; }
        var entry = Audit.Before(AuditTarget, action, nodeId, "", null, newValue, onObject);
        Audit.After(entry, NotSent(lost));
        if (throwAfter) throw lost;
    }

    /// <summary>The codes that say the answer was lost, not that the server refused (review 2026-12-02).</summary>
    internal static readonly IReadOnlySet<string> LostCodes = new HashSet<string>
    {
        "BadRequestTimeout", "BadTimeout", "BadSecureChannelClosed", "BadConnectionClosed", "BadServerNotConnected",
        "BadCommunicationError", "BadNoCommunication", "BadSessionClosed", "BadRequestInterrupted", "BadDisconnect",
    };

    /// <summary>The status of a write that may have reached the plant, for the log and the user.</summary>
    internal static string UnknownStatus(string code) => $"Unknown ({code}): may have reached the plant";

    /// <summary>The code of a lost answer; null for anything else.</summary>
    private static string? LostAnswer(Exception ex) => ex switch
    {
        ServiceResultException s when LostCodes.Contains(Symbol(s.StatusCode)) => Symbol(s.StatusCode),
        TimeoutException => "Timeout",
        OperationCanceledException => "Cancelled while waiting",
        System.Net.Sockets.SocketException or IOException => "Connection lost",
        _ => null,
    };

    /// <summary>The data type (its name and built-in type), value rank and write access of a variable.</summary>
    public async Task<UaVariableInfo> DescribeVariableAsync(UaNodeAddress variable, CancellationToken ct = default) =>
        (await DescribeForWriteAsync(variable, ct).ConfigureAwait(false)).Info;

    /// <summary>
    /// What <see cref="DescribeVariableAsync"/> says, with the DisplayName and the value now, in the same
    /// request: the write log keeps the value a write replaced.
    /// </summary>
    private async Task<(UaVariableInfo Info, string DisplayName, DataValue Now)> DescribeForWriteAsync(UaNodeAddress variable, CancellationToken ct)
    {
        var id = ToNodeId(variable);
        var read = new ReadValueIdCollection
        {
            new ReadValueId { NodeId = id, AttributeId = Attributes.DataType },
            new ReadValueId { NodeId = id, AttributeId = Attributes.ValueRank },
            new ReadValueId { NodeId = id, AttributeId = Attributes.AccessLevel },
            new ReadValueId { NodeId = id, AttributeId = Attributes.UserAccessLevel },
            new ReadValueId { NodeId = id, AttributeId = Attributes.DisplayName },
            new ReadValueId { NodeId = id, AttributeId = Attributes.Value },
        };
        var r = (await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false)).Results;
        if (!StatusCode.IsGood(r[0].StatusCode) || r[0].Value is not NodeId dataType)
            throw new InvalidOperationException($"{variable} is not a variable: {Symbol(r[0].StatusCode)}.");
        var rank = r[1].Value is int vr ? vr : ValueRanks.Scalar;
        var access = r[2].Value is byte a ? a : (byte)0;
        var user = r[3].Value is byte u ? u : access;
        var builtIn = await TypeInfo.GetBuiltInTypeAsync(dataType, Online.TypeTree, ct).ConfigureAwait(false);
        var name = (await DataTypeNamesAsync([dataType], ct).ConfigureAwait(false))[0];
        var info = new UaVariableInfo(name, builtIn.ToString(), rank,
            (access & AccessLevels.CurrentWrite) != 0 && (user & AccessLevels.CurrentWrite) != 0);
        return (info, r[4].Value is LocalizedText shown ? shown.Text ?? "" : "", r[5]);
    }

    /// <summary>
    /// Writes <paramref name="text"/> as the variable's value. A variable the
    /// server lets this client only read is not written (BadNotWritable); a
    /// text that is no value of its type throws ValueEntryException.
    /// </summary>
    public async Task<UaWriteResult> WriteValueAsync(UaNodeAddress variable, string text, CancellationToken ct = default)
    {
        Policy.Demand(PolicyAction.Write);
        NotSentWhileLost("Write", variable.ToString(), text, null);
        var (info, displayName, now) = await DescribeForWriteAsync(variable, ct).ConfigureAwait(false);
        if (!info.Writable) return new UaWriteResult(false, "BadNotWritable");
        var parsed = ValueEntry.Parse(info.BuiltInType, info.ValueRank, text);
        var value = ValueEntry.ToVariant(info.BuiltInType, info.ValueRank, parsed);
        var write = new WriteValueCollection
        {
            new WriteValue { NodeId = ToNodeId(variable), AttributeId = Attributes.Value, Value = new DataValue(value) },
        };
        // The value before as typed for the variable; none when the server gave no good one.
        var before = StatusCode.IsGood(now.StatusCode) ? ValueEntry.ToText(info.BuiltInType, info.ValueRank, Portable(now.Value, _session.NamespaceUris)) : null;
        return await LoggedAsync("Write", variable.ToString(), displayName, before, ValueEntry.ToText(info.BuiltInType, info.ValueRank, parsed), null,
            async () =>
            {
                var response = await Online.WriteAsync(null, write, ct).ConfigureAwait(false);
                var status = response.Results[0];
                return new UaWriteResult(StatusCode.IsGood(status), Symbol(status));
            }, r => r.Status, ct).ConfigureAwait(false);
    }

    /// <summary>The input and output arguments of a method (its properties InputArguments and OutputArguments) and whether it may be called.</summary>
    public async Task<UaMethodInfo> DescribeMethodAsync(UaNodeAddress method, CancellationToken ct = default)
    {
        var id = ToNodeId(method);
        var paths = new BrowsePathCollection();
        foreach (var name in new[] { BrowseNames.InputArguments, BrowseNames.OutputArguments })
            paths.Add(new BrowsePath
            {
                StartingNode = id,
                RelativePath = new RelativePath
                {
                    Elements = new RelativePathElementCollection
                    {
                        new RelativePathElement { ReferenceTypeId = ReferenceTypeIds.HasProperty, IsInverse = false, IncludeSubtypes = true, TargetName = new QualifiedName(name) },
                    },
                },
            });
        var found = await Online.TranslateBrowsePathsToNodeIdsAsync(null, paths, ct).ConfigureAwait(false);
        var read = new ReadValueIdCollection
        {
            new ReadValueId { NodeId = id, AttributeId = Attributes.Executable },
            new ReadValueId { NodeId = id, AttributeId = Attributes.UserExecutable },
            new ReadValueId { NodeId = id, AttributeId = Attributes.DisplayName },
        };
        var lists = new List<int>();
        for (var k = 0; k < found.Results.Count; k++)
        {
            if (!StatusCode.IsGood(found.Results[k].StatusCode) || found.Results[k].Targets.Count == 0) continue;
            read.Add(new ReadValueId { NodeId = ExpandedNodeId.ToNodeId(found.Results[k].Targets[0].TargetId, _session.NamespaceUris), AttributeId = Attributes.Value });
            lists.Add(k);
        }
        var values = (await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false)).Results;
        var executable = values[0].Value is not false && values[1].Value is not false;

        var arguments = new List<Argument>[] { [], [] };
        for (var j = 0; j < lists.Count; j++)
            if (values[3 + j].Value is ExtensionObject[] list)
                arguments[lists[j]].AddRange(list.Select(e => e.Body).OfType<Argument>());
        var types = arguments.SelectMany(a => a).Select(a => a.DataType).Distinct().ToList();
        var names = await DataTypeNamesAsync(types, ct).ConfigureAwait(false);
        var builtIns = new Dictionary<NodeId, string>();
        for (var t = 0; t < types.Count; t++)
            builtIns[types[t]] = (await TypeInfo.GetBuiltInTypeAsync(types[t], Online.TypeTree, ct).ConfigureAwait(false)).ToString();
        UaArgument Of(Argument a) => new(a.Name ?? "", names[types.IndexOf(a.DataType)], builtIns[a.DataType], a.ValueRank, a.Description?.Text ?? "");
        return new UaMethodInfo(arguments[0].Select(Of).ToList(), arguments[1].Select(Of).ToList(), executable)
        {
            DisplayName = values[2].Value is LocalizedText shown ? shown.Text ?? "" : "",
        };
    }

    /// <summary>
    /// Calls <paramref name="method"/> on <paramref name="target"/> with the
    /// input arguments as typed. A text that is no value of its argument's type
    /// throws ValueEntryException naming the argument; the server's status
    /// names a bad argument too.
    /// </summary>
    public async Task<UaCallResult> CallAsync(UaNodeAddress target, UaNodeAddress method, IReadOnlyList<string> inputs, CancellationToken ct = default)
    {
        Policy.Demand(PolicyAction.Call);
        NotSentWhileLost("Call", method.ToString(), string.Join("; ", inputs), target.ToString());
        var info = await DescribeMethodAsync(method, ct).ConfigureAwait(false);
        if (inputs.Count != info.Inputs.Count)
            throw new ArgumentException($"{method} takes {info.Inputs.Count} input argument(s), not {inputs.Count}.", nameof(inputs));
        var arguments = new VariantCollection();
        for (var i = 0; i < inputs.Count; i++)
        {
            try
            {
                var input = info.Inputs[i];
                arguments.Add(ValueEntry.ToVariant(input.BuiltInType, input.ValueRank, ValueEntry.Parse(input.BuiltInType, input.ValueRank, inputs[i])));
            }
            catch (ValueEntryException ex) { throw ex.For(info.Inputs[i].Name); }
        }
        var request = new CallMethodRequestCollection
        {
            new CallMethodRequest { ObjectId = ToNodeId(target), MethodId = ToNodeId(method), InputArguments = arguments },
        };
        var typed = string.Join("; ", info.Inputs.Select((a, i) => $"{a.Name}={inputs[i]}"));
        return await LoggedAsync("Call", method.ToString(), info.DisplayName, null, typed, target.ToString(), async () =>
        {
            var result = (await Online.CallAsync(null, request, ct).ConfigureAwait(false)).Results[0];
            var status = Symbol(result.StatusCode);
            for (var k = 0; k < result.InputArgumentResults.Count && k < info.Inputs.Count; k++)
                if (StatusCode.IsBad(result.InputArgumentResults[k]))
                    status += $"; {info.Inputs[k].Name}: {Symbol(result.InputArgumentResults[k])}";
            var outputs = result.OutputArguments
                .Select((v, k) => (k < info.Outputs.Count ? info.Outputs[k].Name : $"#{k + 1}", ValueFormatting.ToAml(Portable(v.Value, _session.NamespaceUris))))
                .ToList();
            return new UaCallResult(StatusCode.IsGood(result.StatusCode), status, outputs);
        }, r => r.Status, ct).ConfigureAwait(false);
    }

    /// <summary>The names of data types (their BrowseNames), in the order given.</summary>
    private async Task<IReadOnlyList<string>> DataTypeNamesAsync(IReadOnlyList<NodeId> types, CancellationToken ct)
    {
        if (types.Count == 0) return [];
        var read = new ReadValueIdCollection(types.Select(t => new ReadValueId { NodeId = t, AttributeId = Attributes.BrowseName }));
        var r = (await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false)).Results;
        return r.Select((v, k) => v.Value is QualifiedName q ? q.Name : types[k].ToString()).ToList();
    }

    private static string Symbol(StatusCode status) => StatusCode.LookupSymbolicId(status.Code) ?? status.ToString();
}
