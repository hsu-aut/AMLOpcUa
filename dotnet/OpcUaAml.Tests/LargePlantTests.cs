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

    // Measured 2026-12-03: proposing for 5000 values of a plant of 10 000 variables took 207 s; every variable has the
    // word "value", so each signal scored each variable. Those lacking a number of the signal's name are left out.
    [Fact]
    public void Proposing_for_thousands_of_values_scores_only_variables_with_their_numbers()
    {
        var variables = new List<OpcUaAml.Binding.ServerVariable>();
        for (var s = 1; s <= 60; s++)
            for (var v = 1; v <= 100; v++)
                variables.Add(new OpcUaAml.Binding.ServerVariable(LargePlant.Variable(s, v, 100), ["LargePlant", $"Station{s:000}", LargePlant.VariableName(s, v)], "Double"));
        var model = LargePlant.Document(60, 100, bound: 3000, limitEvery: 0);
        var signals = OpcUaAml.Binding.ModelBinder.Signals(model.CAEXFile.InstanceHierarchy["Plant"]!)
            .Select(s => s with { BoundTo = null }).ToList();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var plan = OpcUaAml.Binding.ModelBinder.Propose(signals, variables);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"{watch.Elapsed.TotalSeconds:0.0} s");
        var first = plan.Proposals[0];
        Assert.Equal("LargePlant/Station001/Station001_Value001", first.Variable?.PathText);
        Assert.Equal(3000, plan.Proposals.Count(p => p.Variable != null));
    }
}
