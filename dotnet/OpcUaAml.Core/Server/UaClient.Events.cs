// Events and alarms of a server (OPC 10000-4 Events, OPC 10000-9 Alarms and
// Conditions): one subscription with an event item at the Server object,
// which every event of the server reaches through its notifiers. The filter
// selects the fields of BaseEventType and, for conditions, those of
// AlarmConditionType. After it is set up the client asks for a
// ConditionRefresh, so alarms that were active before arrive at once.

using Opc.Ua;
using Opc.Ua.Client;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>The server does not send events: it refused the event subscription at its Server object.</summary>
public sealed class UaEventsUnavailableException(string status)
    : Exception($"The server sends no events ({status}).")
{
    public string Status { get; } = status;
}

public sealed partial class UaClient
{
    /// <summary>
    /// The server's application name, as its endpoint describes it; its URI
    /// when it has none. Never its address: a history saved with it may be
    /// passed on without naming computers.
    /// </summary>
    public string ServerName =>
        _session.Endpoint?.Server?.ApplicationName?.Text is { Length: > 0 } name ? name
        : ServerUri is { Length: > 0 } uri ? uri
        : "server";

    /// <summary>The fields the event filter selects, in the order <see cref="ToEvent"/> reads them.</summary>
    internal static readonly string[] EventFields =
    [
        "EventId", "EventType", "SourceNode", "SourceName", "Time", "Message", "Severity",
        "ConditionId", "ConditionName", "ActiveState/Id", "AckedState/Id", "Retain", "Comment", "ClientUserId",
    ];

    private static EventFilter Filter()
    {
        static SimpleAttributeOperand Field(NodeId type, string path) => new()
        {
            TypeDefinitionId = type,
            BrowsePath = new QualifiedNameCollection(path.Split('/').Select(p => new QualifiedName(p))),
            AttributeId = Attributes.Value,
        };
        var filter = new EventFilter();
        foreach (var name in EventFields)
        {
            filter.SelectClauses.Add(name switch
            {
                // The condition is the node the event is about: its NodeId, not a value.
                "ConditionId" => new SimpleAttributeOperand
                {
                    TypeDefinitionId = ObjectTypeIds.ConditionType,
                    BrowsePath = new QualifiedNameCollection(),
                    AttributeId = Attributes.NodeId,
                },
                "ConditionName" or "Retain" or "Comment" or "ClientUserId" => Field(ObjectTypeIds.ConditionType, name),
                "ActiveState/Id" => Field(ObjectTypeIds.AlarmConditionType, name),
                "AckedState/Id" => Field(ObjectTypeIds.AcknowledgeableConditionType, name),
                _ => Field(ObjectTypeIds.BaseEventType, name),
            });
        }
        return filter;
    }

    /// <summary>
    /// Receives the server's events until the result is disposed.
    /// <paramref name="onEvent"/> runs on a stack thread for each one; the
    /// markers around a ConditionRefresh are not passed on.
    /// </summary>
    /// <exception cref="UaEventsUnavailableException">The server refused the subscription.</exception>
    public async Task<IAsyncDisposable> SubscribeEventsAsync(Action<UaEvent> onEvent, CancellationToken ct = default)
    {
        var telemetry = Online.MessageContext.Telemetry;
        var (keepAlive, lifetime) = Counts(500);
        var subscription = new Subscription(telemetry, new SubscriptionOptions
        {
            DisplayName = "AMLOpcUa events",
            PublishingInterval = 500,
            PublishingEnabled = true,
            KeepAliveCount = keepAlive,
            LifetimeCount = lifetime,
        });
        var item = new MonitoredItem(telemetry, new MonitoredItemOptions
        {
            StartNodeId = ObjectIds.Server,
            AttributeId = Attributes.EventNotifier,
            SamplingInterval = 0,
            QueueSize = 1000,
            DiscardOldest = true,
            Filter = Filter(),
            DisplayName = "Server events",
        });
        // Made again after a lost connection, the alarms still open are asked for again.
        var tracked = new Tracked { Events = true };
        item.Notification += (monitored, e) =>
        {
            if (tracked.Accepts(monitored) && e.NotificationValue is EventFieldList list && ToEvent(list.EventFields, _session.NamespaceUris) is { } received)
                onEvent(received);
        };
        subscription.AddItem(item);
        ISession session;
        IAsyncDisposable watch;
        try
        {
            (session, watch) = await CreateTrackedAsync(subscription, tracked, ct).ConfigureAwait(false);
        }
        catch (ServiceResultException ex)
        {
            throw new UaEventsUnavailableException(Symbol(ex.StatusCode));
        }
        if (item.Status.Error is { } error && ServiceResult.IsBad(error))
        {
            await watch.DisposeAsync().ConfigureAwait(false);
            throw new UaEventsUnavailableException(Symbol(error.StatusCode));
        }

        await RefreshConditionsAsync(session, subscription.Id, ct).ConfigureAwait(false);
        return watch;
    }

    /// <summary>
    /// Acknowledges a condition (OPC 10000-9 Acknowledge) with the EventId of
    /// the state acknowledged, which must be its newest, and a comment. The
    /// server's answer is returned, also when the server is gone: BadEventIdUnknown
    /// says the alarm changed meanwhile. <paramref name="displayName"/> names the alarm in the write log.
    /// </summary>
    public async Task<UaWriteResult> AcknowledgeAsync(UaNodeAddress condition, byte[] eventId, string comment, string? displayName = null,
        CancellationToken ct = default)
    {
        Policy.Demand(PolicyAction.Acknowledge);
        var request = new CallMethodRequestCollection
        {
            new CallMethodRequest
            {
                ObjectId = ToNodeId(condition),
                MethodId = MethodIds.AcknowledgeableConditionType_Acknowledge,
                InputArguments = new VariantCollection { new Variant(eventId), new Variant(new LocalizedText(comment)) },
            },
        };
        // The answer is the status, also while the connection is being restored: nothing is sent then,
        // and the write log says so.
        if (!ConnectionState.Reachable)
        {
            NotSentWhileLost("Acknowledge", condition.ToString(), "comment: " + comment, null, throwAfter: false);
            return new UaWriteResult(false, Symbol(StatusCodes.BadNotConnected));
        }
        return await LoggedAsync("Acknowledge", condition.ToString(), displayName ?? "", null, "comment: " + comment, null, async () =>
        {
            try
            {
                var result = (await Online.CallAsync(null, request, ct).ConfigureAwait(false)).Results[0];
                return new UaWriteResult(StatusCode.IsGood(result.StatusCode), Symbol(result.StatusCode));
            }
            catch (ServiceResultException ex)
            {
                // A lost answer is no refusal: the acknowledgement may have reached the controller.
                return new UaWriteResult(false, Symbol(ex.StatusCode)) { Unknown = LostCodes.Contains(Symbol(ex.StatusCode)) };
            }
            catch (UaConnectionException ex) when (ex.Reconnecting || ex.Refusal != UaRefusal.None)
            {
                // Lost just before sending: not sent.
                return new UaWriteResult(false, Symbol(StatusCodes.BadNotConnected));
            }
        }, r => r.Status, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the condition is acknowledged now: its AckedState/Id (OPC 10000-9), read once, for an
    /// acknowledgement whose answer got lost. Null where the server does not say (no such node, the
    /// connection gone).
    /// </summary>
    public async Task<bool?> ReadAckedAsync(UaNodeAddress condition, CancellationToken ct = default)
    {

        try

        {
            var path = new BrowsePathCollection
            {
                new BrowsePath
                {
                    StartingNode = ToNodeId(condition),
                    RelativePath = new RelativePath
                    {
                        Elements = new RelativePathElementCollection
                        {
                            // Forward, said so: the stack's RelativePathElement is inverse unless told otherwise, and the path
                            // then found nothing on any server (industry round P2b).
                            new RelativePathElement { ReferenceTypeId = ReferenceTypeIds.HasComponent, IsInverse = false, IncludeSubtypes = true, TargetName = new QualifiedName(BrowseNames.AckedState) },
                            new RelativePathElement { ReferenceTypeId = ReferenceTypeIds.HasProperty, IsInverse = false, IncludeSubtypes = true, TargetName = new QualifiedName(BrowseNames.Id) },
                        },
                    },
                },
            };
            var found = (await Online.TranslateBrowsePathsToNodeIdsAsync(null, path, ct).ConfigureAwait(false)).Results[0];
            NodeId id;
            if (StatusCode.IsGood(found.StatusCode) && found.Targets.Count > 0)
                id = ExpandedNodeId.ToNodeId(found.Targets[0].TargetId, _session.NamespaceUris);
            else
            {
                // A server that does not resolve the path is browsed: two small requests.
                var state = (await BrowseAsync(condition, ct).ConfigureAwait(false)).FirstOrDefault(c => c.BrowseName == BrowseNames.AckedState);
                var idItem = state == null ? null : (await BrowseAsync(state.Address, ct).ConfigureAwait(false)).FirstOrDefault(c => c.BrowseName == BrowseNames.Id);
                if (idItem == null) return null;
                id = ToNodeId(idItem.Address);
            }
            var read = new ReadValueIdCollection { new ReadValueId { NodeId = id, AttributeId = Attributes.Value } };
            var value = (await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false)).Results[0];
            return StatusCode.IsGood(value.StatusCode) && value.Value is bool acked ? acked : null;
        }
        catch (Exception ex) when (ex is ServiceResultException or FormatException or ObjectDisposedException) { return null; }
    }

    /// <summary>
    /// The selected fields of an event (<see cref="EventFields"/>) as a
    /// <see cref="UaEvent"/>; null for the markers of a ConditionRefresh and
    /// for an event without an EventId.
    /// </summary>
    internal static UaEvent? ToEvent(IList<Variant> fields, NamespaceTable table)
    {
        object? At(int i) => i < fields.Count ? fields[i].Value : null;
        if (At(0) is not byte[] eventId || eventId.Length == 0) return null;
        var eventType = At(1) as NodeId;
        if (eventType == ObjectTypeIds.RefreshStartEventType || eventType == ObjectTypeIds.RefreshEndEventType) return null;
        UaNodeAddress? Node(int i) => At(i) is NodeId id && !NodeId.IsNull(id) ? Address(id, table) : null;
        static string? Text(object? v) => v switch
        {
            LocalizedText t => string.IsNullOrEmpty(t.Text) ? null : t.Text,
            string s => s.Length == 0 ? null : s,
            _ => null,
        };
        var time = At(4) is DateTime t ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : DateTime.MinValue;
        return new UaEvent(
            eventId,
            eventType == null || NodeId.IsNull(eventType) ? null : Address(eventType, table),
            Node(2),
            Text(At(3)) ?? "",
            time,
            Text(At(5)) ?? "",
            At(6) is ushort severity ? severity : (ushort)0,
            Node(7),
            Text(At(8)),
            At(9) as bool?,
            At(10) as bool?,
            At(11) as bool?,
            Text(At(12)),
            Text(At(13)));
    }
}
