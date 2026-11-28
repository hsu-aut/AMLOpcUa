// The servers a document's bindings name, for connecting them from the document:
// an Annex A NodeId names its server by ServerInstanceUri, the older
// aml-opcua-variable and a BPR data variable by the address of its data source.
// Bindings that name no server (an Annex A NodeId without ServerInstanceUri) are
// listed with their element, so they can be given one: with several servers
// connected such a binding belongs to none (UaClient.TakesUnnamedBindings).
// A BPR data variable whose data source has no address names no server either;
// it cannot be given one here, as its address lies on the data source element.
//
// Nothing here connects; whether a variable is on a server is asked of a client.

using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

/// <summary>A server the bindings name: by its ApplicationUri, else by the address of its data source; how many bindings name it.</summary>
public sealed record NamedServer(string? ServerUri, string? Url, int Bindings);

/// <summary>An Annex A binding that names no server: its element, its path in the tree, and its node when it names one directly.</summary>
public sealed record UnnamedBinding(InternalElementType Owner, string Path, UaNodeAddress? Address, IndirectNodeId? Indirect);

/// <summary>What the bindings of a document name: the servers, the bindings naming none, and how many BPR data variables have no address.</summary>
public sealed record DocumentServerList(IReadOnlyList<NamedServer> Named, IReadOnlyList<UnnamedBinding> Unnamed, int UnnamedDataVariables);

public static class DocumentServers
{
    /// <summary>The servers the bindings of the instance hierarchies name, in the order they first appear.</summary>
    public static DocumentServerList Of(CAEXDocument doc)
    {
        var named = new List<(string? Uri, string? Url, int Count)>();
        var unnamed = new List<UnnamedBinding>();
        var dataVariables = 0;

        void Name(string? uri, string? url)
        {
            var i = named.FindIndex(n => uri != null
                ? n.Uri != null && OwnApplicationUris.Same(n.Uri, uri)
                : n.Uri == null && Normalize(n.Url!) == Normalize(url!));
            if (i < 0) named.Add((uri, url, 1));
            else named[i] = (named[i].Uri, named[i].Url, named[i].Count + 1);
        }

        foreach (var ih in doc.CAEXFile.InstanceHierarchy)
        foreach (var ie in ih.Descendants<InternalElementType>())
        {
            if (ie.Attribute["Value"] != null)
            {
                try
                {
                    var indirect = AnnexANodeId.IndirectOf(ie);
                    var address = indirect == null ? AnnexANodeId.Of(ie) : null;
                    var server = indirect?.ServerUri ?? address?.ServerUri;
                    if (indirect != null || address != null)
                    {
                        if (server != null) Name(server, null);
                        else unnamed.Add(new UnnamedBinding(ie, PathOf(ie), address, indirect));
                    }
                }
                catch (AddressingException) { /* unreadable: the check names it */ }
            }
            foreach (var legacy in AllAttributes(ie).Where(LegacyOpcUaVariable.IsBound))
            {
                try { Name(null, LegacyOpcUaVariable.Read(legacy).ServerAddress); }
                catch (AddressingException) { }
            }
            foreach (var dv in ie.Attribute.Where(BprDataVariable.IsDataVariable))
            {
                try
                {
                    var (_, source) = BprDataVariable.Read(dv, doc);
                    if (source.Url != null) Name(null, source.Url);
                    else dataVariables++;
                }
                catch (Exception ex) when (ex is AddressingException or FormatException) { }
            }
        }
        return new DocumentServerList(named.Select(n => new NamedServer(n.Uri, n.Url, n.Count)).ToList(), unnamed, dataVariables);
    }

    /// <summary>Whether the server connected at <paramref name="url"/> with <paramref name="serverUri"/> is the one named.</summary>
    public static bool Serves(string? serverUri, string url, NamedServer named) =>
        named.ServerUri != null
            ? serverUri != null && OwnApplicationUris.Same(serverUri, named.ServerUri)
            : named.Url != null && Normalize(named.Url) == Normalize(url);

    /// <summary>Names the server of a binding: its NodeId gets the ServerInstanceUri; what it addresses stays.</summary>
    public static void Name(UnnamedBinding binding, string serverUri)
    {
        var nodeId = binding.Owner.Attribute[AnnexANodeId.AttributeName]
            ?? throw new AddressingException($"'{binding.Owner.Name}' has no NodeId any more.");
        var server = nodeId.Attribute["ServerInstanceUri"] ?? nodeId.Attribute.Append("ServerInstanceUri");
        AnnexANodeId.Set(server, "xs:anyURI", serverUri);
    }

    /// <summary>For each binding, whether its variable is on the server of <paramref name="client"/>.</summary>
    public static async Task<IReadOnlyList<bool>> OnServerAsync(IReadOnlyList<UnnamedBinding> bindings, UaClient client, CancellationToken ct = default)
    {
        var on = new bool[bindings.Count];
        var direct = Enumerable.Range(0, bindings.Count).Where(i => bindings[i].Address != null).ToList();
        if (direct.Count > 0)
        {
            var results = await client.ReadManyAsync(direct.Select(i => bindings[i].Address!).ToList(), ct);
            for (var k = 0; k < direct.Count; k++) on[direct[k]] = Exists(results[k]);
        }
        for (var i = 0; i < bindings.Count; i++)
        {
            if (bindings[i].Indirect is not { } id) continue;
            try
            {
                await client.ResolveAsync(id with { ServerUri = null }, ct);
                on[i] = true;
            }
            catch (Exception ex) when (ex is AddressingException or Opc.Ua.ServiceResultException) { }
        }
        return on;
    }

    /// <summary>
    /// A node the server has: read well, or refused for another reason than not having it. A namespace
    /// the server does not know fails before it is asked, with no "Bad" status.
    /// </summary>
    private static bool Exists(UaReadResult r) =>
        r.Good || (r.Status.StartsWith("Bad", StringComparison.Ordinal) && r.Status is not ("BadNodeIdUnknown" or "BadNodeIdInvalid"));

    /// <summary>"Hierarchy/Element/Sub" as the editor's tree leads to it.</summary>
    private static string PathOf(InternalElementType ie)
    {
        var names = new List<string>();
        for (var node = ie.Node; node != null && node.Name.LocalName is "InternalElement" or "InstanceHierarchy"; node = node.Parent)
            names.Insert(0, (string?)node.Attribute("Name") ?? "");
        return string.Join("/", names);
    }

    private static string Normalize(string u) => u.TrimEnd('/').ToLowerInvariant().Replace("://127.0.0.1", "://localhost");

    private static IEnumerable<AttributeType> AllAttributes(IObjectWithAttributes owner) =>
        owner.Attribute.SelectMany(a => new[] { a }.Concat(AllAttributes(a)));
}
