using System.Globalization;
using Aml.Engine.CAEX;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Industry round P3: the shells are built from what they take from the document once (AasExport.Plan) and the values read
/// for each request; the same as built in one pass, byte for byte, and a plan kept serves other values alike.
/// </summary>
public class AasSplitTests
{
    private static readonly AasServer Plant = new("Large plant", "opc.tcp://127.0.0.1:4840/AMLOpcUa", false, "urn:AMLOpcUa:NodeSetServer");

    /// <summary>The values of every <paramref name="every"/>-th binding, the others not read: some good, some bad.</summary>
    private static BoundValueAnswer Values(CAEXDocument doc, int every, string value) => new()
    {
        Values = BindingSet.Of(doc).Bindings.Where((_, i) => i % every == 0).Select((b, i) => new BoundValueRow(b.Owner.ID, b.Owner.Name, "Value", "Large plant",
            b.Binding, i % 7 == 3 ? null : value, i % 5 == 1 ? "mm" : null, i % 7 == 3 ? "BadNodeIdUnknown" : "Good") { Key = b.Key }).ToList(),
    };

    [Fact]
    public void The_shells_of_a_large_plant_are_built_as_in_one_pass()
    {
        var doc = LargePlant.Document(20, 50, bound: 1000, limitEvery: 10);
        var line = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!;

        foreach (var values in new[] { null, Values(doc, 1, "12.5"), Values(doc, 3, "77") })
            foreach (var aimc in new[] { AimcVersion.V1_0, AimcVersion.V2_0 })
                foreach (var perChild in new[] { true, false })
                    AasOnePass.AssertSame(AasOnePass.Build(doc, line, perChild, values, [Plant], aimc),
                        AasExport.Build(AasExport.Plan(doc, line, perChild), values, [Plant], aimc));
    }

    [Fact]
    public void A_plan_kept_builds_other_values_and_other_servers_as_a_plan_taken_now()
    {
        var doc = LargePlant.Document(3, 10, bound: 25, limitEvery: 4);
        var line = doc.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!;
        var plan = AasExport.Plan(doc, line, true);

        for (var round = 0; round < 4; round++)
        {
            var values = Values(doc, round + 1, (round * 11.25).ToString(CultureInfo.InvariantCulture));
            IReadOnlyList<AasServer> servers = round % 2 == 0 ? [Plant] : [];
            AasOnePass.AssertSame(AasOnePass.Build(doc, line, true, values, servers, AimcVersion.V1_0), AasExport.Build(plan, values, servers));
        }
    }
}
