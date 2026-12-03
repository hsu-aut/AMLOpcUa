using System.Globalization;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Industry round P2b: values of a structured DataType (an UDT or the DTL of an S7) came as the
/// stack prints an ExtensionObject it cannot decode. The client loads the server's types when a
/// structure first arrives, once per session, and a structure is shown field by field, JSON-like.
/// </summary>
[Trait("Speed", "Slow")]
public class StructureValuesTests
{
    private static readonly string Mps500File = Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml");
    private static UaNodeAddress Plc(string id) => new(PlcProfile.NamespaceUri, UaIdType.String, id);
    private static readonly UaNodeAddress Status = Plc("\"DB_ST10\".\"Status\"");
    private static readonly UaNodeAddress LastCycleEnd = Plc("\"DB_ST10\".\"LastCycleEnd\"");

    private const string Dtl = @"\{""YEAR"":\d{4},""MONTH"":\d+,""DAY"":\d+,""WEEKDAY"":\d,""HOUR"":\d+,""MINUTE"":\d+,""SECOND"":\d+,""NANOSECOND"":\d+\}";
    private const string StationStatus = @"^\{""Running"":true,""Mode"":1,""CycleCount"":\d+,""CycleTime"":\d+(\.\d+)?,""Message"":"""",""LastCycleEnd"":" + Dtl + @"\}$";

    private static Task<NodeSetServerHost> StartAsync(string pki, int port) =>
        NodeSetServerHost.StartAsync(new[] { Mps500File }, new NodeSetServerOptions
        {
            Port = port, PkiRoot = Path.Combine(pki, "server"), Simulate = true, Like = PlcProfile.S7,
            MinSessionTimeoutMs = 1000, MinSubscriptionLifetimeMs = 1000,
        });

    private static Task<UaClient> ConnectAsync(string endpoint, string pki) => UaClient.ConnectAsync(new UaConnectOptions
    {
        EndpointUrl = endpoint, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        KeepAliveIntervalMs = 500, SessionTimeoutMs = 4000, ReconnectPeriodMs = 250, MaxReconnectPeriodMs = 1000, OperationTimeoutMs = 2500,
    });

    private static async Task<bool> Until(Func<bool> condition, int seconds)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    [Fact]
    public async Task A_structure_read_is_shown_field_by_field()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-structures-").FullName;
        await using var host = await StartAsync(pki, NodeSetServerFixture.FreePort());
        await using var client = await ConnectAsync(host.EndpointUrl, pki);

        var status = await client.ReadAsync(Status);
        var end = await client.ReadAsync(LastCycleEnd);

        Assert.Matches(StationStatus, status.ValueText);
        Assert.Matches("^" + Dtl + "$", end.ValueText);
    }

    [Fact]
    public async Task A_structure_watched_is_shown_field_by_field_from_its_first_value_on()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-structures-").FullName;
        await using var host = await StartAsync(pki, NodeSetServerFixture.FreePort());
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        var seen = new List<string?>();

        await using var watch = await client.WatchAsync(new[] { Status }, r => { lock (seen) seen.Add(r.ValueText); }, 200);

        Assert.True(await Until(() => { lock (seen) return seen.Count > 0; }, 10));
        lock (seen) Assert.All(seen, text => Assert.Matches(StationStatus, text));
    }

    [Fact]
    public async Task Structures_are_decoded_again_after_a_reconnect_with_a_new_session()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-structures-").FullName;
        var port = NodeSetServerFixture.FreePort();
        var host = await StartAsync(pki, port);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        try
        {
            Assert.Matches(StationStatus, (await client.ReadAsync(Status)).ValueText);

            // The PLC restarts: it has forgotten the session, the client makes a new one.
            await host.DisposeAsync();
            Assert.True(await Until(() => client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
            host = await StartAsync(pki, port);
            Assert.True(await Until(() => client.ConnectionState.Kind == UaConnectionKind.Restored, 30));
            Assert.True(client.ConnectionState.NewSession);

            Assert.Matches(StationStatus, (await client.ReadAsync(Status)).ValueText);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    /// <summary>The structures of the practice plant's five stations: Status and LastCycleEnd of each.</summary>
    private static readonly UaNodeAddress[] AllStructures = new[] { "ST10", "ST20", "ST30", "ST40", "ST50" }
        .SelectMany(s => new[] { Plc($"\"DB_{s}\".\"Status\""), Plc($"\"DB_{s}\".\"LastCycleEnd\"") }).ToArray();

    [Fact]
    public async Task Structures_arriving_before_the_types_are_loaded_are_read_again_in_one_request()
    {
        // Review of P2b, I2: each undecoded notification started a read of its own; 200 UDTs at 500 ms while the
        // types load for 30 s flooded the PLC with reads.
        var pki = Directory.CreateTempSubdirectory("opcuaaml-structures-").FullName;
        await using var host = await StartAsync(pki, NodeSetServerFixture.FreePort());
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        client.BeforeTypesLoad = _ => Task.Delay(1500);
        var seen = new List<UaReadResult>();

        await using var watch = await client.WatchAsync(AllStructures, r => { lock (seen) seen.Add(r); }, 100);

        Assert.True(await Until(() => { lock (seen) return AllStructures.All(a => seen.Any(r => r.Address == a)); }, 15));
        lock (seen) Assert.All(seen, r => Assert.DoesNotContain(ValueFormatting.Undecoded, r.ValueText ?? ""));
        Assert.InRange(client.StructureReads, 1, 2);
    }

    [Fact]
    public async Task A_read_waiting_for_the_types_ends_when_its_caller_cancels()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-structures-").FullName;
        await using var host = await StartAsync(pki, NodeSetServerFixture.FreePort());
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        client.BeforeTypesLoad = ct => Task.Delay(30_000, ct);
        using var cancel = new CancellationTokenSource(500);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReadManyAsync(new[] { Status }, cancel.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public async Task The_types_are_loaded_once_for_a_server_across_its_sessions()
    {
        // Review of P2b, M6: each load makes a dynamic assembly that is never unloaded; a PLC that drops the
        // connection now and then had its types loaded, and an assembly made, for every new session.
        var pki = Directory.CreateTempSubdirectory("opcuaaml-structures-").FullName;
        var port = NodeSetServerFixture.FreePort();
        var host = await StartAsync(pki, port);
        await using var client = await ConnectAsync(host.EndpointUrl, pki);
        try
        {
            Assert.Matches(StationStatus, (await client.ReadAsync(Status)).ValueText);
            await host.DisposeAsync();
            Assert.True(await Until(() => client.ConnectionState.Kind == UaConnectionKind.Reconnecting, 10));
            host = await StartAsync(pki, port);
            Assert.True(await Until(() => client.ConnectionState.Kind == UaConnectionKind.Restored, 30));
            Assert.True(client.ConnectionState.NewSession);

            Assert.Matches(StationStatus, (await client.ReadAsync(Status)).ValueText);
            Assert.Equal(1, client.TypeLoads);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [Fact]
    public void Writing_a_structure_is_refused_with_a_text_that_says_so()
    {
        var ex = Assert.Throws<ValueEntryException>(() => ValueEntry.Parse("ExtensionObject", -1, "{\"Running\":false}"));

        Assert.Equal(ValueProblem.Structure, ex.Problem);
        Assert.Contains("structure", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public class StructureFormattingTests
{
    [Fact]
    public void A_value_read_again_does_not_replace_a_newer_one_received_meanwhile()
    {
        // Review of P2b, M4.
        var address = new UaNodeAddress("urn:plant", UaIdType.String, "Status");
        var t = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
        var newer = new UaReadResult(address, 2, "Int32", true, "Good") { SourceTimestamp = t.AddSeconds(5) };
        var older = new UaReadResult(address, 1, "Int32", true, "Good") { SourceTimestamp = t };

        Assert.True(UaClient.Older(older, newer));
        Assert.False(UaClient.Older(newer, older));
        Assert.False(UaClient.Older(older, null));
        Assert.False(UaClient.Older(older with { SourceTimestamp = null }, newer with { SourceTimestamp = null }));
        // Without the source's time, the server's (final review, M2).
        Assert.True(UaClient.Older(older with { SourceTimestamp = null, ServerTimestamp = t }, newer with { SourceTimestamp = null, ServerTimestamp = t.AddSeconds(1) }));
    }

    [Fact]
    public void An_array_of_strings_keeps_each_string_whole()
    {
        Assert.Equal("\"Line 1\" Line2 \"\" \"say \"\"hi\"\"\"", ValueFormatting.ToAml(new[] { "Line 1", "Line2", "", "say \"hi\"" }));
        // As a value typed for writing reads it back.
        Assert.Equal(new[] { "Line 1", "Line2", "", "say \"hi\"" }, (string[])ValueEntry.Parse("String", 1, ValueFormatting.ToAml(new[] { "Line 1", "Line2", "", "say \"hi\"" })!));
        Assert.Equal("1 2 3", ValueFormatting.ToAml(new[] { 1, 2, 3 }));
    }

    [Fact]
    public void A_structure_of_the_stack_is_written_in_the_invariant_culture_whatever_the_users_is()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var range = new Opc.Ua.ExtensionObject(new Opc.Ua.Range { Low = 0.5, High = 1500 });
            var unit = new Opc.Ua.ExtensionObject(new Opc.Ua.EUInformation("°C", "degree \"Celsius\"", "http://www.opcfoundation.org/UA/units/un/cefact") { UnitId = 4408652 });

            Assert.Equal("{\"Low\":0.5,\"High\":1500}", ValueFormatting.ToAml(range));
            Assert.Equal("{\"NamespaceUri\":\"http://www.opcfoundation.org/UA/units/un/cefact\",\"UnitId\":4408652,\"DisplayName\":\"°C\",\"Description\":\"degree \\\"Celsius\\\"\"}",
                ValueFormatting.ToAml(unit));
            Assert.Equal("[{\"Low\":0.5,\"High\":1500},{\"Low\":0,\"High\":1}]",
                ValueFormatting.ToAml(new[] { range, new Opc.Ua.ExtensionObject(new Opc.Ua.Range { Low = 0, High = 1 }) }));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }
}
