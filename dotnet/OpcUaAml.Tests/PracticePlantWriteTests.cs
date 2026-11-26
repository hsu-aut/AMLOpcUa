using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// The practice plant has parameters to write (2026-11-26): the speeds of its
/// axes. A written speed stays, as a parameter of a PLC would; the measured
/// values go on moving.
/// </summary>
[Trait("Speed", "Slow")]
public class PracticePlantWriteTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static readonly UaNodeAddress SwivelSpeed = Node(1074), CycleTime = Node(1054);

    private static async Task<(NodeSetServerHost Host, UaClient Client)> StartAsync(string pki)
    {
        var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server"), Simulate = true });
        var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        return (host, client);
    }

    [Fact]
    public async Task The_speed_of_an_axis_may_be_written_and_stays()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-plantwrite-").FullName;
        var (host, client) = await StartAsync(pki);
        await using (host)
        await using (client)
        {
            Assert.True((await client.DescribeVariableAsync(SwivelSpeed)).Writable);
            var result = await client.WriteValueAsync(SwivelSpeed, "1500");
            Assert.True(result.Good, result.Status);
            await Task.Delay(1500);
            Assert.Equal(1500.0, (await client.ReadAsync(SwivelSpeed)).Value);
        }
    }

    // The alarm "Drill spindle overloaded" watches the spindle's speed: a speed nobody wrote moves on.
    [Fact]
    public async Task A_speed_nobody_wrote_moves_on()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-plantwrite-").FullName;
        var (host, client) = await StartAsync(pki);
        await using (host)
        await using (client)
        {
            var seen = new HashSet<object?>();
            for (var i = 0; i < 4 && seen.Count < 2; i++)
            {
                seen.Add((await client.ReadAsync(SwivelSpeed)).Value);
                await Task.Delay(700);
            }
            Assert.True(seen.Count > 1);
        }
    }

    [Fact]
    public async Task Measured_values_still_move_and_may_only_be_read()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-plantwrite-").FullName;
        var (host, client) = await StartAsync(pki);
        await using (host)
        await using (client)
        {
            Assert.False((await client.DescribeVariableAsync(CycleTime)).Writable);
            var seen = new HashSet<object?>();
            for (var i = 0; i < 4 && seen.Count < 2; i++)
            {
                seen.Add((await client.ReadAsync(CycleTime)).Value);
                await Task.Delay(700);
            }
            Assert.True(seen.Count > 1);
        }
    }
}
