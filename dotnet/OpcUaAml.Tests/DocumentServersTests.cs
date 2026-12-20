using System.Globalization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Several servers, step 3 (2026-11-28): which servers the bindings of a document name,
/// which bindings name none, whether a variable is on a server, and naming a binding's
/// server afterwards.
/// </summary>
public class DocumentServersTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));

    private static (CAEXDocument Doc, InternalElementType Plant) NewDocument()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var plant = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
        return (doc, plant);
    }

    private static InternalElementType Bound(InternalElementType parent, string name, UaNodeAddress address)
    {
        var e = parent.InternalElement.Append(name);
        AnnexANodeId.Write(e, address);
        e.Attribute.Append("Value");
        return e;
    }

    [Fact]
    public void Servers_are_named_by_their_uri_once_with_their_bindings_counted()
    {
        var (doc, plant) = NewDocument();
        Bound(plant, "A", Node(1074) with { ServerUri = "urn:plc:ST10" });
        Bound(plant, "B", Node(1059) with { ServerUri = "urn:plc:ST10" });
        Bound(plant, "C", Node(1074) with { ServerUri = "urn:plc:ST20" });

        var found = DocumentServers.Of(doc);

        Assert.Equal(new[] { ("urn:plc:ST10", 2), ("urn:plc:ST20", 1) },
            found.Named.Select(s => (s.ServerUri!, s.Bindings)).ToArray());
        Assert.Empty(found.Unnamed);
    }

    private static InternalElementType Described(CAEXDocument doc, string name, string uri, string? endpoint, string? mode = null)
    {
        var ih = doc.CAEXFile.InstanceHierarchy["Servers"] ?? doc.CAEXFile.InstanceHierarchy.Append("Servers");
        var server = ih.InternalElement.Append(name);
        server.Attribute.Append("ServerInstanceUri").Value = uri;
        if (endpoint != null) server.Attribute.Append("EndpointURL").Value = endpoint;
        if (mode != null) server.Attribute.Append("MessageSecurityMode").Value = mode;
        return server;
    }

    [Fact]
    public void A_server_described_in_the_document_brings_its_address()
    {
        var (doc, plant) = NewDocument();
        Bound(plant, "A", Node(1074) with { ServerUri = "urn:plc:ST10" });
        Bound(plant, "B", Node(1059) with { ServerUri = "urn:plc:ST20" });
        Described(doc, "ST10", "urn:plc:ST10", "opc.tcp://127.0.0.1:4841");

        var named = DocumentServers.Of(doc).Named;

        Assert.Equal("opc.tcp://127.0.0.1:4841", named[0].Url);
        Assert.Null(named[0].Secure);
        Assert.Null(named[1].Url);
    }

    [Fact]
    public void A_described_server_without_security_is_named_insecure()
    {
        var (doc, plant) = NewDocument();
        Bound(plant, "A", Node(1074) with { ServerUri = "urn:plc:ST10" });
        Bound(plant, "B", Node(1059) with { ServerUri = "urn:plc:ST20" });
        Described(doc, "ST10", "urn:plc:ST10", "opc.tcp://a:4841", "None");
        Described(doc, "ST20", "urn:plc:ST20", "opc.tcp://a:4842", "SignAndEncrypt");

        var named = DocumentServers.Of(doc).Named;

        Assert.False(named[0].Secure);
        Assert.True(named[1].Secure);
    }

    [Fact]
    public void A_description_without_an_address_or_for_no_binding_changes_nothing()
    {
        var (doc, plant) = NewDocument();
        Bound(plant, "A", Node(1074) with { ServerUri = "urn:plc:ST10" });
        Described(doc, "ST10", "urn:plc:ST10", null);
        Described(doc, "Other", "urn:plc:ST99", "opc.tcp://a:4899");

        var named = Assert.Single(DocumentServers.Of(doc).Named);

        Assert.Equal("urn:plc:ST10", named.ServerUri);
        Assert.Null(named.Url);
        Assert.Equal(1, named.Bindings);
    }

    [Fact]
    public void A_binding_naming_its_server_by_address_names_the_address()
    {
        var (doc, plant) = NewDocument();
        var value = plant.InternalElement.Append("Motor").Attribute.Append("Temperature");
        var legacy = value.Attribute.Append(LegacyOpcUaVariable.SubAttribute);
        legacy.Attribute.Append("ServerAddress").Value = "opc.tcp://plc30:4840";
        legacy.Attribute.Append("VariableNodeId").Value = "ns=2;i=5";

        var named = Assert.Single(DocumentServers.Of(doc).Named);

        Assert.Null(named.ServerUri);
        Assert.Equal("opc.tcp://plc30:4840", named.Url);
    }

    [Fact]
    public void Bindings_without_a_server_are_listed_with_their_element()
    {
        var (doc, plant) = NewDocument();
        var station = plant.InternalElement.Append("ST10");
        var speed = Bound(station, "Speed", Node(1074));
        Bound(plant, "Named", Node(1059) with { ServerUri = "urn:plc:ST10" });

        var found = DocumentServers.Of(doc);

        var unnamed = Assert.Single(found.Unnamed);
        Assert.Same(speed.Node, unnamed.Owner.Node);
        Assert.Equal(Node(1074), unnamed.Address);
        Assert.Equal("Plant/Line/ST10/Speed", unnamed.Path);
    }

    [Fact]
    public void An_element_without_a_value_is_no_binding()
    {
        var (doc, plant) = NewDocument();
        AnnexANodeId.Write(plant.InternalElement.Append("Folder"), Node(1000));

        var found = DocumentServers.Of(doc);

        Assert.Empty(found.Named);
        Assert.Empty(found.Unnamed);
    }

    [Fact]
    public void Naming_the_server_of_a_binding_writes_its_server_instance_uri()
    {
        var (doc, plant) = NewDocument();
        var speed = Bound(plant, "Speed", Node(1074));
        var unnamed = Assert.Single(DocumentServers.Of(doc).Unnamed);

        DocumentServers.Name(unnamed, "urn:plc:ST20");

        Assert.Equal(Node(1074) with { ServerUri = "urn:plc:ST20" }, AnnexANodeId.Of(speed));
        Assert.Empty(DocumentServers.Of(doc).Unnamed);
    }

    [Fact]
    public void Naming_the_server_of_an_indirect_binding_keeps_its_path()
    {
        var (doc, plant) = NewDocument();
        var speed = plant.InternalElement.Append("Speed");
        speed.Attribute.Append("Value");
        var nodeId = speed.Attribute.Append(AnnexANodeId.AttributeName);
        var alias = nodeId.Attribute.Append("Alias");
        alias.Attribute.Append("AliasName").Value = "SwivelSpeed";
        var unnamed = Assert.Single(DocumentServers.Of(doc).Unnamed);
        Assert.Null(unnamed.Address);

        DocumentServers.Name(unnamed, "urn:plc:ST20");

        var id = Assert.IsType<AliasNodeId>(AnnexANodeId.IndirectOf(speed));
        Assert.Equal(("SwivelSpeed", "urn:plc:ST20"), (id.AliasName, id.ServerUri));
    }

    [Fact]
    public void A_server_is_served_by_a_client_of_its_uri_or_its_address()
    {
        Assert.True(DocumentServers.Serves("urn:plc:ST10", "opc.tcp://a:4840", new NamedServer("urn:plc:ST10", null, 1)));
        Assert.False(DocumentServers.Serves("urn:plc:ST20", "opc.tcp://a:4840", new NamedServer("urn:plc:ST10", null, 1)));
        Assert.True(DocumentServers.Serves("urn:x", "opc.tcp://plc30:4840/", new NamedServer(null, "OPC.TCP://plc30:4840", 1)));
        // A server of this build named by an earlier one, with a computer's name in its URI.
        Assert.True(DocumentServers.Serves(OwnApplicationUris.NodeSetServer, "opc.tcp://a:4840",
            new NamedServer("urn:LAB-PC:AMLOpcUa:NodeSetServer", null, 1)));
    }

    [Fact]
    public async Task Whether_a_variable_is_on_a_server()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-docservers-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var (doc, plant) = NewDocument();
        Bound(plant, "Speed", Node(1074));
        Bound(plant, "Gone", Node(999999));
        Bound(plant, "Elsewhere", new UaNodeAddress("http://example.com/Other/", UaIdType.Numeric, "1"));
        var unnamed = DocumentServers.Of(doc).Unnamed;

        var on = await DocumentServers.OnServerAsync(unnamed, client);

        Assert.Equal(new bool?[] { true, false, false }, on);
    }

    // Review 2026-11-28 (I3): an Uncertain value is a variable the server has.
    [Fact]
    public void A_variable_read_uncertain_or_refused_is_on_the_server()
    {
        Assert.True(DocumentServers.Exists(new UaReadResult(Node(1074), null, null, false, "UncertainInitialValue")));
        Assert.True(DocumentServers.Exists(new UaReadResult(Node(1074), null, null, false, "BadNotReadable")));
        Assert.False(DocumentServers.Exists(new UaReadResult(Node(1074), null, null, false, "BadNodeIdUnknown")));
    }

    // Review 2026-11-28 (C1): a server that does not answer does not say "not here"; nobody knows.
    [Fact]
    public async Task A_server_that_does_not_answer_knows_nothing_of_the_variables()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-docservers-gone-").FullName;
        var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
            OperationTimeoutMs = 3000,
        });
        var (doc, plant) = NewDocument();
        Bound(plant, "Speed", Node(1074));
        var speed = plant.InternalElement.Append("Aliased");
        speed.Attribute.Append("Value");
        speed.Attribute.Append(AnnexANodeId.AttributeName).Attribute.Append("Alias").Attribute.Append("AliasName").Value = "SwivelSpeed";
        var unnamed = DocumentServers.Of(doc).Unnamed;
        await host.DisposeAsync();

        var on = await DocumentServers.OnServerAsync(unnamed, client);

        Assert.Equal(new bool?[] { null, null }, on);
    }

    // Review 2026-11-28 (I5): what changed while the servers were asked is not overwritten.
    [Fact]
    public void A_binding_changed_since_it_was_listed_is_no_longer_unnamed()
    {
        var (doc, plant) = NewDocument();
        var named = Bound(plant, "Named", Node(1074));
        var moved = Bound(plant, "Moved", Node(1074));
        var gone = Bound(plant, "Gone", Node(1074));
        var kept = Bound(plant, "Kept", Node(1074));
        var listed = DocumentServers.Of(doc).Unnamed;

        AnnexANodeId.Write(named, Node(1074) with { ServerUri = "urn:by:hand" });
        AnnexANodeId.Write(moved, Node(1059));
        gone.Node.Remove();

        Assert.Equal(new[] { false, false, false, true }, listed.Select(DocumentServers.StillUnnamed).ToArray());
    }
}
