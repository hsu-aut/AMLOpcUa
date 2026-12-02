using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>The generated plant for measuring large plants (industry round P3) serves and binds as a real one.</summary>
[Trait("Speed", "Slow")]
public class LargePlantTests
{
    [Fact]
    public async Task A_generated_plant_is_served_with_its_stations_and_flat_folder_and_its_document_is_bound_to_it()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-largeplant-").FullName;
        try
        {
            var nodeSet = LargePlant.WriteNodeSet(folder, stations: 3, perStation: 4);
            await using var host = await NodeSetServerHost.StartAsync(new[] { nodeSet }, new NodeSetServerOptions
            {
                Port = Uaaml.FreePort(), PkiRoot = Path.Combine(folder, "server"), Simulate = true,
            });
            await using var client = await UaClient.ConnectAsync(new UaConnectOptions
            {
                EndpointUrl = host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(folder, "client"),
            });

            Assert.Equal(12, (await client.BrowseAsync(LargePlant.Signals)).Count);
            Assert.Equal(["Station003_Value001", "Station003_Value002", "Station003_Value003", "Station003_Value004"],
                (await client.BrowseAsync(LargePlant.Station(3))).Select(i => i.BrowseName).Order());
            var read = await client.ReadAsync(LargePlant.Variable(2, 3, 4));
            Assert.True(read.Good, read.Status);
            Assert.Equal("Double", read.DataType);

            var doc = LargePlant.Document(3, 4, bound: 6, limitEvery: 2);
            var bindings = BindingSet.Of(doc);
            Assert.Equal(6, bindings.Count);
            Assert.Equal(LargePlant.Variable(2, 2, 4), AnnexANodeId.Of(bindings.Bindings[5].Owner));
            Assert.Equal(3, (await LimitWatch.LimitsAsync(doc, client)).Count);
            var snapshot = await ValueSnapshot.ApplyAsync(doc, client);
            Assert.Equal(6, snapshot.Read);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }
}
