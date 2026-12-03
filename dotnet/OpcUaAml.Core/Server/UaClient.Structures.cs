// Structures of a server (industry round P2b): an UDT or the DTL of an S7 comes as an
// ExtensionObject the stack decodes only when it knows the type. The types are loaded from
// the server (its DataTypeDefinitions, or its type dictionaries for older servers) with the
// stack's complex type system the first time a structure arrives undecoded, once per
// session: a session made anew after a lost connection loads them again. Until then a value
// read is read again once they are there, a value watched is passed on once they are.

using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Client.ComplexTypes;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public sealed partial class UaClient
{
    private readonly object _typesLock = new();

    /// <summary>The session the types were loaded for, the load, and when it failed (it is tried again a minute later).</summary>
    private ISession? _typesFor;
    private Task<bool>? _typesLoading;
    private DateTime _typesFailedAt;

    /// <summary>Whether a value is, or holds, a structure the session could not decode: its body still the bytes or XML of the wire.</summary>
    internal static bool Undecoded(object? value) => value switch
    {
        ExtensionObject e => e.Body is byte[] or System.Xml.XmlElement,
        ExtensionObject[] list => list.Any(e => e?.Body is byte[] or System.Xml.XmlElement),
        _ => false,
    };

    /// <summary>Loads the server's structure types for <paramref name="session"/>, once; true when they are loaded.</summary>
    private Task<bool> TypesAsync(ISession session)
    {
        lock (_typesLock)
        {
            if (ReferenceEquals(_typesFor, session) && _typesLoading is { } loading
                && (!loading.IsCompleted || loading.Result || DateTime.UtcNow - _typesFailedAt < TimeSpan.FromMinutes(1)))
                return loading;
            _typesFor = session;
            return _typesLoading = LoadTypesAsync(session);
        }
    }

    /// <summary>Whether the types of <paramref name="session"/> are loaded or were tried lately: a structure undecoded then stays so.</summary>
    private bool TypesSettled(ISession session)
    {
        lock (_typesLock)
            return ReferenceEquals(_typesFor, session) && _typesLoading is { IsCompleted: true } loading
                   && (loading.Result || DateTime.UtcNow - _typesFailedAt < TimeSpan.FromMinutes(1));
    }

    private async Task<bool> LoadTypesAsync(ISession session)
    {
        await Task.Yield();
        try
        {
            var loaded = await new ComplexTypeSystem(session).LoadAsync(false, false, _disposing.Token).ConfigureAwait(false);
            Log($"{EndpointUrl}: the server's structure types " + (loaded ? "were loaded." : "were loaded in part; some structures stay undecoded."));
            return true;
        }
        catch (Exception ex) when (!_disposed)
        {
            lock (_typesLock) _typesFailedAt = DateTime.UtcNow;
            Log($"{EndpointUrl}: the server's structure types could not be loaded: {Describe(ex)}");
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Reads again the values of <paramref name="values"/> that are undecoded structures, once the types are loaded.</summary>
    private async Task DecodeStructuresAsync(ReadValueIdCollection request, DataValue[] values, CancellationToken ct)
    {
        var undecoded = Enumerable.Range(0, values.Length).Where(k => Undecoded(values[k].Value)).ToList();
        if (undecoded.Count == 0) return;
        var session = _session;
        if (TypesSettled(session) || !await TypesAsync(session).ConfigureAwait(false)) return;
        var again = await ReadInPartsAsync(new ReadValueIdCollection(undecoded.Select(k => request[k])), ct, TimestampsToReturn.Both).ConfigureAwait(false);
        for (var j = 0; j < undecoded.Count && j < again.Count; j++) values[undecoded[j]] = again[j];
    }

    /// <summary>
    /// A structure that arrived undecoded at a watch, passed on once the types are loaded: read anew then,
    /// as it is now. Undecoded still (a type the server does not describe), it is passed on as it came.
    /// </summary>
    private async Task PassOnDecodedAsync(Shared shared, UaNodeAddress address, DataValue arrived)
    {
        var result = ResultOf(address, arrived);
        try
        {
            if (await TypesAsync(_session).ConfigureAwait(false) && Reachable)
                result = (await ReadManyAsync(new[] { address }, _disposing.Token).ConfigureAwait(false))[0];
        }
        catch (Exception ex) when (!_disposed)
        {
            Log($"{EndpointUrl}: reading {address} again after loading the structure types failed: {Describe(ex)}");
        }
        catch (Exception)
        {
            return;
        }
        if (!shared.Tracked.Ended) shared.Received(result);
    }
}
