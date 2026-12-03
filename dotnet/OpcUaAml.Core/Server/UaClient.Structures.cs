// Structures of a server (industry round P2b): an UDT or the DTL of an S7 comes as an
// ExtensionObject the stack decodes only when it knows the type. The types are loaded from
// the server (its DataTypeDefinitions, or its type dictionaries for older servers) with the
// stack's complex type system the first time a structure arrives undecoded, once per
// session (a session the stack makes anew after a lost connection keeps the types it decoded with:
// checked in the review of P2b, M6, they are not loaded again). Until then a value read is read
// again once they are there. A value watched waits: of each node only the latest, and once the
// types are there all waiting nodes are read again in one request, so 200 UDTs arriving while the
// types load for half a minute make one read, not one per notification (review of P2b, I2).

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

    /// <summary>For tests: runs before the types are loaded, so structures arrive while they load.</summary>
    internal Func<CancellationToken, Task>? BeforeTypesLoad { get; set; }

    /// <summary>For tests: how many reads were made to read structures again once the types were there.</summary>
    internal int StructureReads => _structureReads;
    private int _structureReads;

    /// <summary>For tests: how often the server's types were loaded by the complex type system.</summary>
    internal int TypeLoads => _typeLoads;
    private int _typeLoads;

    /// <summary>
    /// Whether <paramref name="candidate"/> is older than <paramref name="last"/>, by the source's time, else by the
    /// server's where a server gives no source time (final review, M2).
    /// </summary>
    internal static bool Older(UaReadResult candidate, UaReadResult? last) =>
        last?.SourceTimestamp is { } newer && candidate.SourceTimestamp is { } time ? time < newer
        : last?.ServerTimestamp is { } newerAtServer && candidate.ServerTimestamp is { } atServer && atServer < newerAtServer;

    /// <summary>Structures that arrived undecoded at a watch, waiting for the types: of each watch and node the latest.</summary>
    private readonly Dictionary<(Shared Shared, UaNodeAddress Address), DataValue> _waitingForTypes = new();

    /// <summary>Whether the waiting structures are being passed on: one at a time, however many arrive.</summary>
    private bool _passingOn;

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
            if (BeforeTypesLoad is { } hook) await hook(_disposing.Token).ConfigureAwait(false);
            Interlocked.Increment(ref _typeLoads);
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
        // The load is shared by every caller; a caller that gives up does not wait for it (review of P2b, M5).
        if (TypesSettled(session) || !await TypesAsync(session).WaitAsync(ct).ConfigureAwait(false)) return;
        Interlocked.Increment(ref _structureReads);
        var again = await ReadInPartsAsync(new ReadValueIdCollection(undecoded.Select(k => request[k])), ct, TimestampsToReturn.Both).ConfigureAwait(false);
        for (var j = 0; j < undecoded.Count && j < again.Count; j++) values[undecoded[j]] = again[j];
    }

    /// <summary>A structure that arrived undecoded at a watch waits for the types, in place of what waited for its node before.</summary>
    private void AwaitTypes(Shared shared, UaNodeAddress address, DataValue arrived)
    {
        lock (_typesLock)
        {
            _waitingForTypes[(shared, address)] = arrived;
            if (_passingOn) return;
            _passingOn = true;
        }
        _ = PassOnDecodedAsync();
    }

    /// <summary>
    /// Passes on the structures that waited for the types: once they are loaded, all read anew in one request, as they
    /// are now; undecoded still (types the server does not describe, or the load failed), as they came. A value received
    /// meanwhile, newer than the one read, is not replaced (review of P2b, M4).
    /// </summary>
    private async Task PassOnDecodedAsync()
    {
        await Task.Yield();
        while (true)
        {
            KeyValuePair<(Shared Shared, UaNodeAddress Address), DataValue>[] waiting;
            lock (_typesLock)
            {
                if (_waitingForTypes.Count == 0 || _disposed)
                {
                    _waitingForTypes.Clear();
                    _passingOn = false;
                    return;
                }
                waiting = _waitingForTypes.ToArray();
                _waitingForTypes.Clear();
            }
            var results = waiting.Select(w => ResultOf(w.Key.Address, w.Value)).ToArray();
            try
            {
                if (await TypesAsync(_session).ConfigureAwait(false) && Reachable)
                {
                    var addresses = waiting.Select(w => w.Key.Address).Distinct().ToList();
                    Interlocked.Increment(ref _structureReads);
                    var read = await ReadManyAsync(addresses, _disposing.Token).ConfigureAwait(false);
                    var byAddress = new Dictionary<UaNodeAddress, UaReadResult>();
                    for (var i = 0; i < addresses.Count && i < read.Count; i++) byAddress[addresses[i]] = read[i];
                    for (var i = 0; i < results.Length; i++)
                        if (byAddress.TryGetValue(waiting[i].Key.Address, out var now)) results[i] = now;
                }
            }
            catch (Exception ex) when (!_disposed)
            {
                Log($"{EndpointUrl}: reading {waiting.Length} structure(s) again after loading the structure types failed: {Describe(ex)}");
            }
            catch (Exception)
            {
                lock (_typesLock) _passingOn = false;
                return;
            }
            // A watch that throws must not leave the pass-on taken for good (final review, M2).
            try
            {
                for (var i = 0; i < waiting.Length; i++)
                {
                    var shared = waiting[i].Key.Shared;
                    if (!shared.Tracked.Ended) shared.Received(results[i], unlessOlder: true);
                }
            }
            catch (Exception ex)
            {
                Log($"{EndpointUrl}: passing on structures read again failed: {ex.Message}");
            }
        }
    }
}
