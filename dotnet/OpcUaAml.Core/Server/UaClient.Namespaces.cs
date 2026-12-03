// A namespace the server added while connected (industry round P2b). An online change of a
// PLC program can add a namespace; the session's table is the one read when connecting, so a
// binding into the new namespace counted as not on the server until the next connection.
// Before an address counts so, the server's NamespaceArray is read once more, and namespaces
// it added at its end are taken into the session's table. A table that changed otherwise (an
// index moved) is not taken: the subscriptions' NodeIds were made with the old one. A lost
// connection reads it anew in any case (UaClient.Reconnect.cs).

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
            Log($"{EndpointUrl}: the server's namespace table changed while connected, not only at its end; connect again to use it.");
            return;
        }
        foreach (var uri in now.Skip(before.Length)) session.NamespaceUris.Append(uri);
        if (now.Length > before.Length)
            Log($"{EndpointUrl}: the server added namespace(s) while connected: {string.Join(", ", now.Skip(before.Length))}.");
    }
}
