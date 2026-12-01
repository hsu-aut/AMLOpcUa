using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using OpcUaAml.Types;

namespace OpcUaAml.Tests;

[Trait("Speed", "Slow")]
public class AmlServerTests(DiDocument di) : IClassFixture<DiDocument>
{
    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private static string TempPki() => Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public async Task Serves_the_instance_hierarchies_and_mirrors_back_to_the_same_structure()
    {
        // A modelled line with values, and an instance of a DI type.
        var ih = di.Hierarchy("Served");
        var line = ih.InternalElement.Append("Line");
        var conveyor = line.InternalElement.Append("Conveyor");
        var speed = conveyor.InternalElement.Append("Speed");
        var v = speed.Attribute.Append("Value");
        v.AttributeDataType = "xs:double";
        v.Value = "1.5";
        var running = conveyor.InternalElement.Append("Running");
        var r = running.Attribute.Append("Value");
        r.AttributeDataType = "xs:boolean";
        r.Value = "true";
        var firmware = TypeInstantiator.Instantiate(di.Type("SoftwareVersionType"), "Firmware").Instance;
        ih.InternalElement.Insert(firmware, asFirst: false);
        AnnexANodeId.Write(ih.InternalElement["Firmware"]!, new UaNodeAddress("http://example.org/Plant/", UaIdType.Numeric, "5001"));

        var pki = TempPki();
        await using var host = await AmlServerHost.StartAsync(di.Document, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl,
            UseSecurity = false,
            AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(pki, "client"),
        });

        var folder = (await client.BrowseAsync()).Single(i => i.BrowseName == "Served");
        var top = await client.BrowseAsync(folder.Address);
        Assert.Contains(top, i => i.BrowseName == "Line");
        var fw = top.Single(i => i.BrowseName == "Firmware");
        Assert.Equal(new UaNodeAddress("http://example.org/Plant/", UaIdType.Numeric, "5001"), fw.Address);

        var speedNode = new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Served/Line/Conveyor/Speed");
        var read = await client.ReadAsync(speedNode);
        Assert.True(read.Good, read.Status);
        Assert.Equal("Double", read.DataType);
        Assert.Equal("1.5", read.ValueText);
        Assert.Contains(await client.BrowseAsync(fw.Address), i => i.BrowseName == "SoftwareRevision" && i.NodeClass == "Variable");

        // Back into AML: the structure and the values come back.
        var back = CAEXDocument.New_CAEXDocument();
        var backIh = back.CAEXFile.InstanceHierarchy.Append("Back");
        await AddressSpaceMirror.MirrorAsync(client, folder, backIh, new MirrorOptions { Depth = 5 });
        var served = backIh.InternalElement["Served"]!;
        Assert.Equal("1.5", served.InternalElement["Line"]!.InternalElement["Conveyor"]!.InternalElement["Speed"]!.Attribute["Value"]!.Value);
        Assert.Equal("true", served.InternalElement["Line"]!.InternalElement["Conveyor"]!.InternalElement["Running"]!.Attribute["Value"]!.Value);
        Assert.Equal(
            firmware.InternalElement.Select(c => c.Name).OrderBy(n => n),
            served.InternalElement["Firmware"]!.InternalElement.Select(c => c.Name).OrderBy(n => n));
    }

    [Fact]
    public async Task Served_values_follow_the_document()
    {
        var doc = CAEXDocument.New_CAEXDocument();
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Live");
        var speed = ih.InternalElement.Append("Line").InternalElement.Append("Speed");
        var value = speed.Attribute.Append("Value");
        value.AttributeDataType = "xs:double";
        value.Value = "1.5";

        var pki = TempPki();
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        using var follow = host.FollowDocument(refresh => refresh(), quiet: TimeSpan.FromMilliseconds(50));
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl,
            UseSecurity = false,
            AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(pki, "client"),
        });
        var node = new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Live/Line/Speed");
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        await using (await client.WatchAsync(new[] { node }, r => seen.Enqueue(r.ValueText), publishingIntervalMs: 100))
        {
            value.Value = "2.5";
            for (var i = 0; i < 50 && !seen.Contains("2.5"); i++) await Task.Delay(100);
        }

        Assert.Contains("2.5", seen);
        Assert.Equal("2.5", (await client.ReadAsync(node)).ValueText);
        Assert.False(host.StructureChanged);

        ih.InternalElement.Append("Pump");
        host.RefreshValues();
        Assert.True(host.StructureChanged);
    }

    /// <summary>
    /// The unit CAEX gives a value (the Unit of its attribute) reaches a client
    /// as the variable's EngineeringUnits property, as OPC 10000-8 states units;
    /// a value without a unit has none.
    /// </summary>
    [Fact]
    public async Task A_value_with_a_unit_is_served_with_its_engineering_units()
    {
        var doc = CAEXDocument.New_CAEXDocument();
        var drill = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drill");
        var speed = drill.InternalElement.Append("SpindleSpeed").Attribute.Append("Value");
        speed.AttributeDataType = "xs:double";
        speed.Value = "1450";
        speed.Unit = "1/min";
        var count = drill.InternalElement.Append("Holes").Attribute.Append("Value");
        count.AttributeDataType = "xs:int";
        count.Value = "3";

        var pki = TempPki();
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl,
            UseSecurity = false,
            AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(pki, "client"),
        });
        var units = (await client.BrowseAsync(new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Plant/Drill/SpindleSpeed")))
            .Single(i => i.BrowseName == "EngineeringUnits");
        var read = await client.ReadAsync(units.Address);
        var eu = read.Value switch
        {
            Opc.Ua.EUInformation e => e,
            Opc.Ua.ExtensionObject { Body: Opc.Ua.EUInformation e } => e,
            _ => null,
        };

        Assert.Equal("Variable", units.NodeClass);
        Assert.NotNull(eu);
        Assert.Equal(4405556, eu!.UnitId);
        Assert.Equal("min⁻¹", eu.DisplayName.Text);
        Assert.Equal("reciprocal minute", eu.Description.Text);
        Assert.Equal("http://www.opcfoundation.org/UA/units/un/cefact", eu.NamespaceUri);
        Assert.DoesNotContain(await client.BrowseAsync(new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Plant/Drill/Holes")),
            i => i.BrowseName == "EngineeringUnits");

        // What a client makes of it: the unit, or nothing where a variable has none.
        var unit = await client.ReadEngineeringUnitsAsync(new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Plant/Drill/SpindleSpeed"));
        Assert.Equal("min⁻¹", unit?.DisplayName);
        Assert.Equal("C94", unit?.Code);
        Assert.Null(await client.ReadEngineeringUnitsAsync(new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Plant/Drill/Holes")));
    }

    [Fact]
    public async Task Its_certificate_names_this_build_not_the_OPC_Foundation()
    {
        // A client shows the subject when it is asked to trust the server.
        var doc = CAEXDocument.New_CAEXDocument();
        doc.CAEXFile.InstanceHierarchy.Append("Named");
        var serverPki = Path.Combine(TempPki(), "server");
        await using (await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = serverPki })) { }

        var file = Directory.GetFiles(Path.Combine(serverPki, "own", "certs"), "*.der").Single();
        var subject = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(file).Subject;

        Assert.Equal("CN=AMLOpcUa document server, O=AMLOpcUa", subject);
    }

    [Fact]
    public async Task A_certificate_with_the_organisation_the_stack_filled_in_is_replaced()
    {
        // Before 0.2.0 the subject had no organisation, and the stack filled in
        // "O=OPC Foundation". It keeps such a certificate for the new subject, so
        // the server makes it anew itself, once.
        var serverPki = Path.Combine(TempPki(), "server");
        await ServerStartup.PrepareAsync("AMLOpcUa document server", "DocumentServer", "CN=AMLOpcUa document server",
            FreePort(), false, serverPki, CancellationToken.None);
        Assert.Equal("CN=AMLOpcUa document server, O=OPC Foundation", OwnSubject(serverPki));
        var doc = CAEXDocument.New_CAEXDocument();
        doc.CAEXFile.InstanceHierarchy.Append("Renamed");

        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = serverPki });

        Assert.Equal("CN=AMLOpcUa document server, O=AMLOpcUa", OwnSubject(serverPki));
        Assert.True(host.CertificateReplaced);
    }

    private static string OwnSubject(string pki) =>
        System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(
            Directory.GetFiles(Path.Combine(pki, "own", "certs"), "*.der").Single()).Subject;

    [Fact]
    public async Task By_default_the_server_is_reachable_from_this_computer_only()
    {
        var doc = CAEXDocument.New_CAEXDocument();
        doc.CAEXFile.InstanceHierarchy.Append("Local");
        var port = FreePort();
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = port, PkiRoot = Path.Combine(TempPki(), "server") });

        // Tried by connecting, not by the listener table: Windows 11 build 26300 lists the
        // listening socket as a connection in an unknown state, and the table came back empty.
        using (var local = new System.Net.Sockets.TcpClient())
        {
            await local.ConnectAsync(System.Net.IPAddress.Loopback, port);
            Assert.True(local.Connected);
        }
        var addresses = System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName())
            .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)).ToList();
        foreach (var address in addresses)
        {
            using var remote = new System.Net.Sockets.TcpClient();
            await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() => remote.ConnectAsync(address, port));
        }
    }

    [Fact]
    public async Task Offered_to_the_network_the_server_admits_trusted_clients_only()
    {
        var doc = CAEXDocument.New_CAEXDocument();
        var value = doc.CAEXFile.InstanceHierarchy.Append("Net").InternalElement.Append("Speed").Attribute.Append("Value");
        value.AttributeDataType = "xs:int";
        value.Value = "3000000000"; // more than an Int32 holds: served as text, not a failure
        var pki = TempPki();
        var serverPki = Path.Combine(pki, "server");
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = serverPki, Network = true });
        var options = new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = true, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        };

        await Assert.ThrowsAsync<UaConnectionException>(() => UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        }));
        await Assert.ThrowsAsync<UaConnectionException>(() => UaClient.ConnectAsync(options));
        var rejected = Assert.Single(await RejectedClientsSoon(serverPki));
        Assert.Contains("AMLOpcUa", rejected.Subject);

        AmlServerHost.TrustClient(rejected, serverPki);
        await using var client = await UaClient.ConnectAsync(options);
        Assert.StartsWith("SignAndEncrypt", client.SecurityMode);
        // 2026-12-01: mode and policy on their own, for the AID's opcua_channel_sc.
        Assert.Equal("SignAndEncrypt", client.ChannelMode);
        Assert.False(string.IsNullOrEmpty(client.SecurityPolicy));
        Assert.DoesNotContain("#", client.SecurityPolicy);
        var read = await client.ReadAsync(new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Net/Speed"));
        Assert.Equal("3000000000", read.ValueText);
        Assert.Single(AmlServerHost.TrustedClients(serverPki));
    }

    /// <summary>
    /// The refused clients of a server, once there are any. The server files a
    /// refused certificate after the client has its answer: in a full test run
    /// the list was once still empty right after the refusal.
    /// </summary>
    internal static async Task<IReadOnlyList<ClientCertificate>> RejectedClientsSoon(string serverPki)
    {
        var rejected = AmlServerHost.RejectedClients(serverPki);
        for (var i = 0; i < 100 && rejected.Count == 0; i++)
        {
            await Task.Delay(100);
            rejected = AmlServerHost.RejectedClients(serverPki);
        }
        return rejected;
    }

    [Fact]
    public async Task Simulated_values_move_around_the_document_value_and_follow_its_edits()
    {
        var doc = CAEXDocument.New_CAEXDocument();
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Sim");
        var value = ih.InternalElement.Append("Speed").Attribute.Append("Value");
        value.AttributeDataType = "xs:double";
        value.Value = "100";
        var running = ih.InternalElement.Append("Running").Attribute.Append("Value");
        running.AttributeDataType = "xs:boolean";
        running.Value = "false";
        var pki = TempPki();
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server"), Simulate = true });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var speed = new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Sim/Speed");

        var seen = new HashSet<double>();
        for (var i = 0; i < 8; i++)
        {
            seen.Add(double.Parse((await client.ReadAsync(speed)).ValueText!, System.Globalization.CultureInfo.InvariantCulture));
            await Task.Delay(600);
        }

        Assert.True(host.Simulating);
        Assert.True(seen.Count > 2, "the value moves");
        Assert.All(seen, v => Assert.InRange(v, 80, 120)); // within 20 % of the document's 100
        Assert.Equal("100", value.Value); // the document keeps its value

        value.Value = "1000";
        host.RefreshValues();
        await Task.Delay(1200);
        Assert.InRange(double.Parse((await client.ReadAsync(speed)).ValueText!, System.Globalization.CultureInfo.InvariantCulture), 800, 1200);
    }

    [Fact]
    public async Task While_simulating_edited_texts_and_dates_are_served_at_once()
    {
        // The simulation moves numbers and booleans; a text or a date it does
        // not move, so an edit of the Manufacturer has to reach the clients itself.
        var doc = CAEXDocument.New_CAEXDocument();
        var ih = doc.CAEXFile.InstanceHierarchy.Append("SimText");
        var manufacturer = ih.InternalElement.Append("Manufacturer").Attribute.Append("Value");
        manufacturer.AttributeDataType = "xs:string";
        manufacturer.Value = "Festo";
        var built = ih.InternalElement.Append("Built").Attribute.Append("Value");
        built.AttributeDataType = "xs:dateTime";
        built.Value = "2020-01-01T00:00:00Z";
        var pki = TempPki();
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server"), Simulate = true });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        UaNodeAddress Node(string name) => new("urn:amlopcua:document", UaIdType.String, "SimText/" + name);

        manufacturer.Value = "Siemens";
        built.Value = "2026-11-10T08:00:00Z";
        var changed = host.RefreshValues();
        await Task.Delay(700); // a simulation step, which must not undo the edit

        var read = await client.ReadManyAsync(new[] { Node("Manufacturer"), Node("Built") });
        Assert.Equal(2, changed);
        Assert.Equal("Siemens", read[0].ValueText);
        Assert.Equal("2026-11-10T08:00:00Z", read[1].ValueText);
    }

    [Fact]
    public async Task A_certificate_made_for_another_address_is_replaced()
    {
        // Served to the network first, the certificate names the computer; served
        // locally afterwards it must name 127.0.0.1. The stack refuses the old one.
        var doc = CAEXDocument.New_CAEXDocument();
        doc.CAEXFile.InstanceHierarchy.Append("Again");
        var serverPki = Path.Combine(TempPki(), "server");
        await using (await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = serverPki, Network = true })) { }

        await using var local = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = serverPki });

        Assert.StartsWith("opc.tcp://127.0.0.1:", local.EndpointUrl);
        Assert.True(local.CertificateReplaced);
    }

    [Fact]
    public async Task A_server_that_goes_away_is_noticed()
    {
        var doc = CAEXDocument.New_CAEXDocument();
        doc.CAEXFile.InstanceHierarchy.Append("Gone");
        var pki = TempPki();
        var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var lost = new TaskCompletionSource();
        client.ReachableChanged += reachable => { if (!reachable) lost.TrySetResult(); };
        Assert.True(client.Reachable);

        await host.DisposeAsync();

        await lost.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(client.Reachable);
    }

    [Fact]
    public async Task An_element_with_a_value_and_children_is_served_as_a_variable_without_its_type()
    {
        // A variable taken from a server whose type is not in the document (an
        // AnalogItem with its EURange, say) has no UA class, a Value and children;
        // it was served as an Object, and its value was lost.
        var doc = CAEXDocument.New_CAEXDocument();
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Untyped");
        var level = ih.InternalElement.Append("Tank").InternalElement.Append("Level");
        var value = level.Attribute.Append("Value");
        value.AttributeDataType = "xs:double";
        value.Value = "4.2";
        level.InternalElement.Append("EURange").Attribute.Append("Value").Value = "0 10";
        var pki = TempPki();
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        var tank = new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Untyped/Tank");

        var below = await client.BrowseAsync(tank);
        var read = await client.ReadAsync(new UaNodeAddress("urn:amlopcua:document", UaIdType.String, "Untyped/Tank/Level"));

        Assert.Equal("Variable", below.Single(i => i.BrowseName == "Level").NodeClass);
        Assert.Equal("4.2", read.ValueText);
        Assert.Contains(await client.BrowseAsync(below.Single(i => i.BrowseName == "Level").Address), i => i.BrowseName == "EURange");
    }

    [Fact]
    public async Task A_decimal_comma_is_served_as_text_not_as_a_thousands_separator()
    {
        // "3,5" typed in a German habit is not 35; it is no xs:double at all.
        var doc = CAEXDocument.New_CAEXDocument();
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Comma");
        void Add(string name, string type, string text)
        {
            var value = ih.InternalElement.Append(name).Attribute.Append("Value");
            value.AttributeDataType = type;
            value.Value = text;
        }
        Add("Pressure", "xs:double", "3,5");
        Add("Flow", "xs:float", "1,250");
        Add("Mass", "xs:decimal", "2,5");
        Add("Exponent", "xs:double", "1.5E3");
        var pki = TempPki();
        await using var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        UaNodeAddress Node(string name) => new("urn:amlopcua:document", UaIdType.String, "Comma/" + name);

        var read = await client.ReadManyAsync(new[] { Node("Pressure"), Node("Flow"), Node("Mass"), Node("Exponent") });

        Assert.Equal(new[] { "3,5", "1,250", "2,5", "1500" }, read.Select(r => r.ValueText));
        Assert.Equal(new[] { "String", "String", "String", "Double" }, read.Select(r => r.DataType));
    }

    [Fact]
    public async Task Stopping_with_a_client_connected_does_not_keep_the_caller_waiting()
    {
        // The stack waits its shutdown delay (5 s) while sessions exist, on the
        // thread that stops it: the editor's, which froze.
        var doc = CAEXDocument.New_CAEXDocument();
        doc.CAEXFile.InstanceHierarchy.Append("Stop");
        var pki = TempPki();
        var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await host.DisposeAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"stopping took {watch.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public async Task A_second_server_on_the_same_port_is_refused_in_a_sentence()
    {
        // A second serve, or the editor serving while uaaml does: the stack's
        // "Failed to establish tcp listener sockets" says nothing to a user.
        var doc = CAEXDocument.New_CAEXDocument();
        doc.CAEXFile.InstanceHierarchy.Append("Twice");
        var port = FreePort();
        await using var first = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = port, PkiRoot = Path.Combine(TempPki(), "server") });

        var ex = await Assert.ThrowsAsync<PortInUseException>(() =>
            AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = port, PkiRoot = Path.Combine(TempPki(), "server") }));

        Assert.Equal(port, ex.Port);
        Assert.Equal($"Port {port} is in use (another server, a second serve or editor). Stop it or choose another port.", ex.Message);
    }

    [Fact]
    public void Duplicate_NodeIds_are_made_unique()
    {
        var doc = CAEXDocument.New_CAEXDocument();
        var ih = doc.CAEXFile.InstanceHierarchy.Append("Dup");
        var a = new UaNodeAddress("http://example.org/Plant/", UaIdType.Numeric, "7");
        AnnexANodeId.Write(ih.InternalElement.Append("A"), a);
        AnnexANodeId.Write(ih.InternalElement.Append("B"), a);

        var space = AmlAddressSpace.From(doc, "urn:test");

        var addresses = space.Roots[0].Children.Select(c => c.Address).ToList();
        Assert.Equal(2, addresses.Distinct().Count());
        Assert.Contains("http://example.org/Plant/", space.NamespaceUris);
    }
}
