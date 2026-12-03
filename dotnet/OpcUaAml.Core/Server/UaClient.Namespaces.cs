// A namespace the server added while connected (industry round P2b). An online change of a
// PLC program can add a namespace; the session's table is the one read when connecting, so a
// binding into the new namespace counted as not on the server until the next connection.
// Before an address counts so, the server's NamespaceArray is read once more, and namespaces
// it added at its end are taken into the session's table. A table that changed otherwise (an
// index moved, a PLC program downloaded anew) is taken as a lost connection (review of P2b, I5):
// nothing is read or written until the restore has read the table again and made the
// subscriptions anew with it (UaClient.Reconnect.cs), so no value goes to the wrong node.

using Opc.Ua;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public sealed partial class UaClient
{
    /// <summary>When the NamespaceArray was last read for an unknown namespace: at most every few seconds.</summary>
    private DateTime _namespacesAskedUtc;

    /// <summary>How often the server is asked again for its namespaces when an address names one the session lacks.</summary>
    internal static readonly TimeSpan NamespacesAskedEvery = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Makes sure the session knows the namespaces of <paramref name="addresses"/> where the server has them:
    /// a namespace the session lacks has the server's NamespaceArray read once more.
    /// </summary>
    private Task KnowNamespacesAsync(IEnumerable<UaNodeAddress?> addresses, CancellationToken ct) =>
        KnowNamespacesAsync(addresses.Select(a => a?.NamespaceUri), ct);

    private async Task KnowNamespacesAsync(IEnumerable<string?> uris, CancellationToken ct)
    {
        var table = _session.NamespaceUris;
        var unknown = uris.Where(u => !string.IsNullOrEmpty(u) && table.GetIndex(u) < 0).Distinct().ToList();
        if (unknown.Count == 0) return;
        lock (_stateLock)
        {
            if (DateTime.UtcNow - _namespacesAskedUtc < NamespacesAskedEvery) return;
            _namespacesAskedUtc = DateTime.UtcNow;
        }
        var session = Online;
        var read = new ReadValueIdCollection { new ReadValueId { NodeId = VariableIds.Server_NamespaceArray, AttributeId = Attributes.Value } };
        DataValue value;
        // Not answered: the addresses count as before, not on the server; the request that follows says why if it fails too.
        try { value = (await session.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false)).Results[0]; }
        catch (ServiceResultException) { return; }
        if (!StatusCode.IsGood(value.StatusCode) || value.Value is not string[] now) return;
        var before = session.NamespaceUris.ToArray();
        if (now.Length < before.Length || before.Where((uri, i) => now[i] != uri).Any())
        {
            Log($"{EndpointUrl}: the server's namespace table changed while connected, not only at its end; nothing is read or written until it is read again.");
            RestoreForNamespaces();
            throw new UaConnectionException(
                $"The namespace table of the server at {EndpointUrl} changed while connected (a program downloaded anew); the connection is being restored " +
                "with the new one. Try again once it is back.") { Reconnecting = true };
        }
        foreach (var uri in now.Skip(before.Length)) session.NamespaceUris.Append(uri);
        if (now.Length > before.Length)
            Log($"{EndpointUrl}: the server added namespace(s) while connected: {string.Join(", ", now.Skip(before.Length))}.");
    }

    /// <summary>
    /// A namespace table that moved while connected: taken as a lost connection, so requests fail at once with
    /// "being restored" and the restore reads the table again and makes the subscriptions anew with it.
    /// </summary>
    private void RestoreForNamespaces()
    {
        int generation;
        lock (_stateLock)
        {
            if (_disposed || _handlerRunning || _state.Kind is UaConnectionKind.Reconnecting or UaConnectionKind.Refused) return;
            _restoreGeneration++;
            generation = _restoreGeneration;
        }
        foreach (var tracked in TrackedNow()) tracked.Verified = null;
        ForgetLastValues();
        SetState(s => s.Kind == UaConnectionKind.Reconnecting ? s
            : new UaConnectionState(UaConnectionKind.Reconnecting, DateTime.UtcNow) { Attempt = 1, Reason = "namespace table changed" });
        _restoring = RestoreLoopAsync(false, generation);
    }
}
