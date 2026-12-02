// The practice plant as a real PLC behaves (uaaml serve --nodeset ... --like s7):
// the limits a Siemens S7-1500 sets its OPC UA server, structures as its UDTs
// and DTL, values that report a broken sensor. A client that works against the
// plain practice plant may still fail on a PLC: too many sessions, monitored
// items or continuation points, a structure it cannot decode, a value that is
// Bad. With a profile the practice plant shows that on a desk, without a PLC.
//
// The numbers are those of a small S7-1500 CPU (1511, 1513), taken lower where
// Siemens' figures depend on CPU and firmware: a client that keeps within them
// keeps within every S7-1500. Each one is settable.

using System.Globalization;
using System.Reflection;
using Opc.Ua;

namespace OpcUaAml.Server;

/// <summary>
/// Limits of an OPC UA server, as a PLC sets them. Null leaves the stack's own
/// (which has none for most). <see cref="S7"/> holds those of a small S7-1500.
/// </summary>
public sealed record PlcLimits
{
    /// <summary>Sessions at once; one more is refused with BadTooManySessions (enforced by the stack).</summary>
    public int? MaxSessions { get; init; }

    /// <summary>Subscriptions of one session; one more is refused with BadTooManySubscriptions (enforced by this build).</summary>
    public int? MaxSubscriptionsPerSession { get; init; }

    /// <summary>Monitored items of the whole server, over all sessions; more are refused item by item with BadTooManyMonitoredItems (enforced by this build).</summary>
    public int? MaxMonitoredItems { get; init; }

    /// <summary>Browse continuation points of one session; a new one beyond them drops the oldest, which is then BadContinuationPointInvalid (enforced by the stack).</summary>
    public int? MaxBrowseContinuationPoints { get; init; }

    /// <summary>References a Browse returns per node, whatever the client asks; the rest comes by BrowseNext (enforced by this build).</summary>
    public int? MaxReferencesPerNode { get; init; }

    /// <summary>OperationLimits (OPC 10000-5 6.3.11), advertised under Server/ServerCapabilities and enforced by the stack with BadTooManyOperations.</summary>
    public int? MaxNodesPerRead { get; init; }
    public int? MaxNodesPerWrite { get; init; }
    public int? MaxNodesPerBrowse { get; init; }
    public int? MaxNodesPerTranslateBrowsePathsToNodeIds { get; init; }
    public int? MaxNodesPerRegisterNodes { get; init; }
    public int? MaxMonitoredItemsPerCall { get; init; }
    public int? MaxNodesPerMethodCall { get; init; }

    /// <summary>Bytes of one message; a larger response is refused with BadResponseTooLarge (enforced by the stack).</summary>
    public int? MaxMessageSize { get; init; }

    /// <summary>A small S7-1500 (CPU 1511, 1513), the lower figure where Siemens' depend on CPU and firmware.</summary>
    public static readonly PlcLimits S7 = new()
    {
        MaxSessions = 10,
        MaxSubscriptionsPerSession = 10,
        MaxMonitoredItems = 1000,
        MaxBrowseContinuationPoints = 5,
        MaxReferencesPerNode = 1000,
        MaxNodesPerRead = 1000,
        MaxNodesPerWrite = 1000,
        MaxNodesPerBrowse = 500,
        MaxNodesPerTranslateBrowsePathsToNodeIds = 500,
        MaxNodesPerRegisterNodes = 1000,
        MaxMonitoredItemsPerCall = 500,
        MaxNodesPerMethodCall = 100,
        MaxMessageSize = 1024 * 1024,
    };

    private static readonly PropertyInfo[] Limits = typeof(PlcLimits).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.PropertyType == typeof(int?)).ToArray();

    /// <summary>The names of the limits, as <see cref="With"/> takes them.</summary>
    public static IReadOnlyList<string> Names { get; } = Limits.Select(p => p.Name).ToArray();

    /// <summary>These limits with one set by its name (any case), as the command line gives it.</summary>
    public PlcLimits With(string name, int value)
    {
        var property = Limits.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"No limit '{name}'. Limits: {string.Join(", ", Names)}.");
        if (value < 1) throw new ArgumentException($"{property.Name} needs a number of 1 or more.");
        var copy = this with { };
        property.SetValue(copy, value);
        return copy;
    }

    /// <summary>The limits set, as "MaxSessions 10, MaxMonitoredItems 1000, …".</summary>
    public override string ToString() => string.Join(", ",
        Limits.Select(p => (p.Name, Value: (int?)p.GetValue(this))).Where(l => l.Value != null)
            .Select(l => l.Name + " " + l.Value!.Value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Sets what the stack enforces itself into a server's configuration, before it starts.</summary>
    internal void ApplyTo(ApplicationConfiguration configuration)
    {
        var server = configuration.ServerConfiguration;
        if (MaxSessions is { } sessions) server.MaxSessionCount = sessions;
        if (MaxBrowseContinuationPoints is { } points) server.MaxBrowseContinuationPoints = points;
        var limits = server.OperationLimits ?? new OperationLimits();
        if (MaxNodesPerRead is { } read) limits.MaxNodesPerRead = (uint)read;
        if (MaxNodesPerWrite is { } write) limits.MaxNodesPerWrite = (uint)write;
        if (MaxNodesPerBrowse is { } browse) limits.MaxNodesPerBrowse = (uint)browse;
        if (MaxNodesPerTranslateBrowsePathsToNodeIds is { } translate) limits.MaxNodesPerTranslateBrowsePathsToNodeIds = (uint)translate;
        if (MaxNodesPerRegisterNodes is { } register) limits.MaxNodesPerRegisterNodes = (uint)register;
        if (MaxMonitoredItemsPerCall is { } items) limits.MaxMonitoredItemsPerCall = (uint)items;
        if (MaxNodesPerMethodCall is { } calls) limits.MaxNodesPerMethodCall = (uint)calls;
        server.OperationLimits = limits;
        if (MaxMessageSize is { } size) configuration.TransportQuotas.MaxMessageSize = size;
    }
}

/// <summary>
/// How the practice plant is to behave like a PLC (<c>--like s7</c>): its limits, its
/// structures, and, when asked, a broken sensor now and then.
/// </summary>
public sealed record PlcProfile
{
    /// <summary>The namespace of what the profile adds: the PLC's data blocks and their structure types.</summary>
    public const string NamespaceUri = "http://hsu-hh.de/UA/AMLOpcUa/PlcLike/";

    /// <summary>The name the command line knows it by.</summary>
    public required string Name { get; init; }

    /// <summary>What it stands for, in the sentence <c>uaaml serve</c> prints.</summary>
    public required string Description { get; init; }

    public PlcLimits Limits { get; init; } = new();

    /// <summary>
    /// Data blocks with structures: per station of the model (an object named ST10…,
    /// else one "Station1") a <c>Status</c> of the UDT StationStatus and a
    /// <c>LastCycleEnd</c> of the DTL, below Objects/PLC_1/DataBlocksGlobal.
    /// </summary>
    public bool Structures { get; init; } = true;

    /// <summary>
    /// With the simulation, one moving value after another reports BadSensorFailure
    /// for <see cref="SensorFaultLasts"/>, every this often; off when null.
    /// </summary>
    public TimeSpan? SensorFaultEvery { get; init; }

    public TimeSpan SensorFaultLasts { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>A small Siemens S7-1500 (<see cref="PlcLimits.S7"/>).</summary>
    public static readonly PlcProfile S7 = new() { Name = "s7", Description = "an S7-1500", Limits = PlcLimits.S7 };

    /// <summary>The profiles by the name the command line gives.</summary>
    public static IReadOnlyList<PlcProfile> All { get; } = [S7];

    public static PlcProfile? Named(string name) =>
        All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>When the simulation's sensors break: one at a time, in turn.</summary>
public static class SensorFaults
{
    /// <summary>
    /// Which of <paramref name="count"/> values reports a broken sensor at
    /// <paramref name="seconds"/> after the start: in each period of <paramref name="every"/>
    /// the next one, for the first <paramref name="lasts"/> of it; null when none.
    /// </summary>
    public static int? Faulty(double seconds, int count, TimeSpan every, TimeSpan lasts)
    {
        if (count <= 0 || every <= TimeSpan.Zero || seconds < 0) return null;
        var period = (long)Math.Floor(seconds / every.TotalSeconds);
        var into = seconds - period * every.TotalSeconds;
        return into < lasts.TotalSeconds ? (int)(period % count) : null;
    }
}

/// <summary>The status of a value as a test or the control file names it.</summary>
public static class PlantStatus
{
    private static readonly Dictionary<string, uint> Short = new(StringComparer.OrdinalIgnoreCase)
    {
        ["good"] = StatusCodes.Good,
        ["bad-sensor"] = StatusCodes.BadSensorFailure,
        ["bad-device"] = StatusCodes.BadDeviceFailure,
        ["bad-comm"] = StatusCodes.BadCommunicationError,
        ["bad-config"] = StatusCodes.BadConfigurationError,
        ["bad-out-of-service"] = StatusCodes.BadOutOfService,
        ["uncertain-last"] = StatusCodes.UncertainLastUsableValue,
        ["uncertain-eu"] = StatusCodes.UncertainEngineeringUnitsExceeded,
        ["uncertain-sensor"] = StatusCodes.UncertainSensorNotAccurate,
    };

    /// <summary>The short names (bad-sensor, uncertain-last …).</summary>
    public static IReadOnlyCollection<string> Names => Short.Keys;

    /// <summary>A short name, a symbolic one (BadSensorFailure) or a number (0x808D0000).</summary>
    public static uint Parse(string text)
    {
        if (Short.TryGetValue(text, out var code)) return code;
        var field = typeof(StatusCodes).GetField(text, BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase);
        if (field?.GetValue(null) is uint symbolic) return symbolic;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number)) return number;
        throw new ArgumentException($"No status '{text}'. Give {string.Join(", ", Short.Keys)}, a name as BadSensorFailure, or a number as 0x808D0000.");
    }

    public static string Name(uint code) => new StatusCode(code).SymbolicId ?? "0x" + code.ToString("X8", CultureInfo.InvariantCulture);
}
