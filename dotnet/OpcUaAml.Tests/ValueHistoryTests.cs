using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// The history of a value (2026-11-26, OPC 10000-11 HistoryRead): the practice
/// plant keeps what its values were, the client reads it page by page, and a
/// server without a history says so.
/// </summary>
[Trait("Speed", "Slow")]
public class ValueHistoryTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static readonly UaNodeAddress CycleTime = Node(1054), SwivelSpeed = Node(1074);

    private static async Task<(NodeSetServerHost Host, UaClient Client)> PlantAsync(bool simulate = true)
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-history-").FullName;
        var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions
            {
                Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server"), Simulate = simulate,
                HistoryEvery = TimeSpan.FromMilliseconds(100),
            });
        var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(pki, "client"),
        });
        return (host, client);
    }

    private static DateTime Ago(int seconds) => DateTime.UtcNow.AddSeconds(-seconds);

    [Fact]
    public async Task The_practice_plant_keeps_a_history_of_its_values()
    {
        var (host, client) = await PlantAsync();
        await using (host)
        await using (client)
        {
            Assert.True(await client.KeepsHistoryAsync(CycleTime));
            await Task.Delay(1600);

            var history = await client.ReadHistoryAsync(CycleTime, Ago(60), DateTime.UtcNow.AddSeconds(5));

            Assert.Equal("Good", history.Status);
            Assert.False(history.Truncated);
            Assert.True(history.Values.Count >= 3, $"{history.Values.Count} values");
            Assert.Equal(history.Values.Select(v => v.Time).Order(), history.Values.Select(v => v.Time));
            Assert.All(history.Values, v => Assert.IsType<double>(v.Value));
        }
    }

    // Review 2026-11-26: every value every five seconds for two hours, texts that never change too.
    [Fact]
    public async Task A_value_that_does_not_change_is_kept_once()
    {
        var (host, client) = await PlantAsync();
        await using (host)
        await using (client)
        {
            await Task.Delay(1600);

            var history = await client.ReadHistoryAsync(Node(1059), Ago(60), DateTime.UtcNow.AddSeconds(5));

            Assert.Single(history.Values);
        }
    }

    [Fact]
    public async Task A_written_value_is_in_the_history()
    {
        var (host, client) = await PlantAsync();
        await using (host)
        await using (client)
        {
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Task.Delay(300);

            var history = await client.ReadHistoryAsync(SwivelSpeed, Ago(60), DateTime.UtcNow.AddSeconds(5));

            Assert.Contains(history.Values, v => Equals(v.Value, 1500.0));
        }
    }

    [Fact]
    public async Task At_the_limit_the_history_says_it_is_cut_off()
    {
        var (host, client) = await PlantAsync();
        await using (host)
        await using (client)
        {
            await Task.Delay(1600);

            var history = await client.ReadHistoryAsync(CycleTime, Ago(60), DateTime.UtcNow.AddSeconds(5), max: 3, pageSize: 2);

            Assert.Equal(3, history.Values.Count);
            Assert.True(history.Truncated);
        }
    }

    [Fact]
    public async Task Small_pages_give_the_whole_history()
    {
        var (host, client) = await PlantAsync();
        await using (host)
        await using (client)
        {
            await Task.Delay(1600);
            var end = DateTime.UtcNow;

            var whole = await client.ReadHistoryAsync(CycleTime, Ago(60), end);
            var paged = await client.ReadHistoryAsync(CycleTime, Ago(60), end, pageSize: 2);

            Assert.Equal(whole.Values.Select(v => v.Time), paged.Values.Select(v => v.Time));
            Assert.False(paged.Truncated);
        }
    }

    [Fact]
    public async Task From_later_to_earlier_the_newest_come_first()
    {
        var (host, client) = await PlantAsync();
        await using (host)
        await using (client)
        {
            await Task.Delay(1200);

            var history = await client.ReadHistoryAsync(CycleTime, DateTime.UtcNow.AddSeconds(5), Ago(60));

            Assert.True(history.Values.Count >= 2);
            Assert.Equal(history.Values.Select(v => v.Time).OrderDescending(), history.Values.Select(v => v.Time));
        }
    }

    [Fact]
    public async Task A_server_without_a_history_says_so()
    {
        var (host, client) = await PlantAsync(simulate: false);
        await using (host)
        await using (client)
        {
            Assert.False(await client.KeepsHistoryAsync(CycleTime));

            var history = await client.ReadHistoryAsync(CycleTime, Ago(60), DateTime.UtcNow);

            Assert.Empty(history.Values);
            Assert.StartsWith("Bad", history.Status);
        }
    }
}
