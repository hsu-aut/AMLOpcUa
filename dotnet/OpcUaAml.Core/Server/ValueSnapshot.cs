// Current values from a running server into the document, for everything
// that is bound to a node: elements with an Annex A NodeId (their Value
// attribute), BPR DataVariables (the variable attribute itself) and the older
// "aml-opcua-variable" binding of Kühnert et al. (its parent attribute). The result
// is a document "as is" at one point in time; nothing is subscribed.
// Awaits resume on the caller's context, where the document is written.

using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public sealed record SnapshotResult(int Read, int Failed, int Skipped, IReadOnlyList<string> Problems)
{
    public override string ToString() =>
        $"{Read} value(s) read, {Failed} failed, {Skipped} skipped";
}

public static class ValueSnapshot
{
    /// <summary>
    /// Reads every bound value in the instance hierarchies. Bindings to
    /// another server (a ServerInstanceUri or data source endpoint that
    /// differs) are skipped.
    /// </summary>
    public static async Task<SnapshotResult> ApplyAsync(CAEXDocument doc, UaClient client, CancellationToken ct = default)
    {
        var (targets, problems, skipped) = await ResolvedTargetsAsync(doc, client, ct);

        var read = 0;
        var failed = 0;
        if (targets.Count > 0)
        {
            var results = await client.ReadManyAsync(targets.Select(t => t.Address).ToList(), ct);
            // One value after the other: in the editor its services would follow each one.
            Import.EditorServices.WithoutUndo(doc, () =>
            {
                for (var i = 0; i < results.Count; i++)
                {
                    // An Uncertain value is a value, written and named, as live values write it (whole-branch review, M3).
                    if (results[i].Quality != UaQuality.Bad)
                    {
                        targets[i].Write(results[i]);
                        read++;
                        if (results[i].Quality == UaQuality.Uncertain) problems.Add($"{targets[i].What}: uncertain ({results[i].Status}); the value was written");
                    }
                    else { failed++; problems.Add($"{targets[i].What}: {results[i].Status}"); }
                }
            });
            await FillUnitsAsync(doc, client, targets.Select(t => (t.Address, t.Attribute)).ToList(), ct);
        }
        return new SnapshotResult(read, failed, skipped, problems);
    }

    /// <summary>The targets held by <paramref name="under"/> or an element below it; all of them without one.</summary>
    internal static List<Target> Below(List<Target> targets, InternalElementType? under) => under == null ? targets
        : targets.Where(t => t.Owner.Node == under.Node || t.Owner.Node.Ancestors().Contains(under.Node)).ToList();

    /// <summary>A binding that could not be resolved: the element that holds it, a name for messages and why.</summary>
    internal sealed record Unresolved(InternalElementType Owner, string What, string Reason);

    /// <summary>A bound value in the document: how to write it, which node, a name for messages, its attribute and the element that holds it.</summary>
    internal sealed record Target(Action<UaReadResult> Write, UaNodeAddress Address, string What, Func<AttributeType?> Attribute, InternalElementType Owner)
    {
        /// <summary>What BindingSet keys this binding by: the element for a NodeId, else the attribute.</summary>
        public System.Xml.Linq.XElement? Key { get; init; }
    }

    /// <summary>
    /// The units the server states (EngineeringUnits) for bound values whose
    /// attribute has none yet, written as the attribute's CAEX Unit; a unit the
    /// model gives stays. A server that cannot say is no failure: the values
    /// are in, the units are a gain. The number of units written.
    /// </summary>
    internal static async Task<int> FillUnitsAsync(CAEXDocument doc, UaClient client,
        IReadOnlyList<(UaNodeAddress Address, Func<AttributeType?> Attribute)> bound, CancellationToken ct)
    {
        var open = bound.Where(b => b.Attribute() is { } a && string.IsNullOrEmpty(a.Unit)).ToList();
        if (open.Count == 0) return 0;
        var addresses = open.Select(o => o.Address).Distinct().ToList();
        IReadOnlyList<EngineeringUnit?> units;
        try { units = await client.ReadEngineeringUnitsAsync(addresses, ct); }
        catch (Opc.Ua.ServiceResultException) { return 0; }
        var byAddress = new Dictionary<UaNodeAddress, EngineeringUnit>();
        for (var i = 0; i < addresses.Count; i++)
            if (units[i] is { DisplayName.Length: > 0 } unit) byAddress[addresses[i]] = unit;
        if (byAddress.Count == 0) return 0;
        var filled = 0;
        Import.EditorServices.WithoutUndo(doc, () =>
        {
            foreach (var (address, attribute) in open)
            {
                if (!byAddress.TryGetValue(address, out var unit) || attribute() is not { } a || !string.IsNullOrEmpty(a.Unit)) continue;
                a.Unit = unit.DisplayName;
                filled++;
            }
        });
        return filled;
    }

    /// <summary>
    /// Every bound value of the instance hierarchies that this client's server
    /// serves, with NodeIds given by browse path or alias resolved by the server.
    /// </summary>
    internal static async Task<(List<Target> Targets, List<string> Problems, int Skipped)> ResolvedTargetsAsync(
        CAEXDocument doc, UaClient client, CancellationToken ct) => await ResolvedTargetsAsync(doc, client, null, ct);

    /// <summary>
    /// <see cref="ResolvedTargetsAsync(CAEXDocument, UaClient, CancellationToken)"/>, with each binding that
    /// could not be resolved also named with its element in <paramref name="unresolved"/>.
    /// </summary>
    internal static Task<(List<Target> Targets, List<string> Problems, int Skipped)> ResolvedTargetsAsync(
        CAEXDocument doc, UaClient client, List<Unresolved>? unresolved, CancellationToken ct) => ResolvedTargetsAsync(doc, client, unresolved, null, ct);

    /// <summary>
    /// <see cref="ResolvedTargetsAsync(CAEXDocument, UaClient, List{Unresolved}, CancellationToken)"/> for the elements
    /// <paramref name="within"/> takes only: the others are neither read nor resolved, which asks the server once per indirect NodeId.
    /// </summary>
    internal static async Task<(List<Target> Targets, List<string> Problems, int Skipped)> ResolvedTargetsAsync(
        CAEXDocument doc, UaClient client, List<Unresolved>? unresolved, Func<InternalElementType, bool>? within, CancellationToken ct)
    {
        var indirect = new List<(InternalElementType Element, IndirectNodeId Id)>();
        var (targets, problems, skipped) = Targets(doc, client, indirect, unresolved, within);
        var asked = new List<(InternalElementType Element, IndirectNodeId Id)>();
        foreach (var (ie, id) in indirect)
        {
            if (OtherServer(id.ServerUri, client)) { skipped++; continue; }
            asked.Add((ie, id));
        }
        // All browse paths in one request, not one each (industry round P3).
        var answers = await client.ResolveManyAsync(asked.Select(a => a.Id).ToList(), ct);
        for (var i = 0; i < asked.Count; i++)
        {
            var ie = asked[i].Element;
            if (answers[i].Address is { } address)
                targets.Add(new Target(r => SetValue(ie, r), address, ie.Name, () => ie.Attribute["Value"], ie) { Key = ie.Node });
            else
            {
                var message = answers[i].Problem!.Message;
                problems.Add($"{ie.Name}: {message}");
                unresolved?.Add(new Unresolved(ie, ie.Name, message));
            }
        }
        return (targets, problems, skipped);
    }

    private static (List<Target> Targets, List<string> Problems, int Skipped) Targets(CAEXDocument doc, UaClient client,
        List<(InternalElementType Element, IndirectNodeId Id)> indirect, List<Unresolved>? unresolved, Func<InternalElementType, bool>? within = null)
    {
        var targets = new List<Target>();
        var problems = new List<string>();
        var skipped = 0;

        foreach (var ie in doc.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()))
        {
            if (within != null && !within(ie)) continue;
            UaNodeAddress? address = null;
            try
            {
                if (AnnexANodeId.IndirectOf(ie) is { } id)
                {
                    if (ie.Attribute["Value"] != null) indirect.Add((ie, id));
                }
                else address = AnnexANodeId.Of(ie);
            }
            catch (AddressingException ex)
            {
                problems.Add($"{ie.Name}: {ex.Message}");
                unresolved?.Add(new Unresolved(ie, ie.Name, ex.Message));
            }
            if (address != null && ie.Attribute["Value"] != null)
            {
                if (OtherServer(address.ServerUri, client)) skipped++;
                else targets.Add(new Target(r => SetValue(ie, r), address with { ServerUri = null }, ie.Name, () => ie.Attribute["Value"], ie) { Key = ie.Node });
            }

            foreach (var legacy in AllAttributes(ie).Where(LegacyOpcUaVariable.IsBound))
            {
                try
                {
                    var (server, nodeId) = LegacyOpcUaVariable.Read(legacy);
                    if (!SameUrl(server, client)) { skipped++; continue; }
                    // The index belongs to exactly this server, so its table resolves it.
                    targets.Add(new Target(r => SetAttribute(legacy, r), UaNodeAddress.Parse(nodeId, client.NamespaceTable), $"{ie.Name}/{legacy.Name}", () => legacy, ie) { Key = legacy.Node });
                }
                catch (Exception ex) when (ex is AddressingException or FormatException)
                {
                    problems.Add($"{ie.Name}/{legacy.Name}: {ex.Message}");
                    unresolved?.Add(new Unresolved(ie, $"{ie.Name}/{legacy.Name}", ex.Message));
                }
            }

            foreach (var dv in ie.Attribute.Where(BprDataVariable.IsDataVariable))
            {
                try
                {
                    var (a, source) = BprDataVariable.Read(dv, doc);
                    if (!SameEndpoint(source, client)) { skipped++; continue; }
                    targets.Add(new Target(r => SetAttribute(dv, r), a, $"{ie.Name}/{dv.Name}", () => dv, ie) { Key = dv.Node });
                }
                catch (Exception ex) when (ex is AddressingException or FormatException)
                {
                    problems.Add($"{ie.Name}/{dv.Name}: {ex.Message}");
                    unresolved?.Add(new Unresolved(ie, $"{ie.Name}/{dv.Name}", ex.Message));
                }
            }
        }
        return (targets, problems, skipped);
    }

    /// <summary>Writes a value into the element's Value attribute, creating it if needed.</summary>
    public static void SetValue(InternalElementType element, UaReadResult result)
    {
        var value = element.Attribute["Value"] ?? element.Attribute.Append("Value");
        SetAttribute(value, result);
    }

    private static void SetAttribute(AttributeType attribute, UaReadResult result)
    {
        // A structure the session could not decode is no value: the attribute keeps the last one, the lists say it
        // (review of P2b, M7).
        if (result.ValueText == ValueFormatting.Undecoded) return;
        attribute.Value = result.ValueText;
        // An array's text ("1 2 3") is no value of its elements' type; it gets none.
        var array = result.Value is Array and not byte[];
        if (!array && string.IsNullOrEmpty(attribute.AttributeDataType) && XsdType(result.DataType) is { } xs)
            attribute.AttributeDataType = xs;
    }

    private static string? XsdType(string? builtIn) => builtIn switch
    {
        "Boolean" => "xs:boolean",
        "SByte" => "xs:byte",
        "Byte" => "xs:unsignedByte",
        "Int16" => "xs:short",
        "UInt16" => "xs:unsignedShort",
        "Int32" => "xs:int",
        "UInt32" => "xs:unsignedInt",
        "Int64" => "xs:long",
        "UInt64" => "xs:unsignedLong",
        "Float" => "xs:float",
        "Double" => "xs:double",
        "String" or "LocalizedText" or "QualifiedName" => "xs:string",
        "DateTime" => "xs:dateTime",
        "ByteString" => "xs:base64Binary",
        _ => null,
    };

    /// <summary>
    /// A binding to another server; a server of this build named by an earlier
    /// build, with a computer's name in its URI, is the same (<see cref="OwnApplicationUris.Same"/>).
    /// </summary>
    private static bool OtherServer(string? serverUri, UaClient client) => !client.Serves(serverUri);

    private static bool SameEndpoint(DataSource source, UaClient client) => source.Url == null ? client.TakesUnnamedBindings : SameUrl(source.Url, client);

    private static bool SameUrl(string url, UaClient client) => Normalize(url) == Normalize(client.EndpointUrl);

    private static string Normalize(string u) => u.TrimEnd('/').ToLowerInvariant().Replace("://127.0.0.1", "://localhost");

    private static IEnumerable<AttributeType> AllAttributes(IObjectWithAttributes owner) =>
        owner.Attribute.SelectMany(a => new[] { a }.Concat(AllAttributes(a)));
}
