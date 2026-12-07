namespace OpcUaAml.Tests;

/// <summary>
/// A NodeSet without Models that lists namespaces of other models
/// (Pumps/instanceexample.xml of UA-Nodeset) is refused by every command that
/// converts it, with the sentence that names them and a non-zero exit code.
/// </summary>
public class UndeclaredModelsCliTests
{
    private static string Write(Uaaml uaaml)
    {
        var file = Path.Combine(uaaml.Folder, "Legacy.NodeSet2.xml");
        File.WriteAllText(file, NodeSetCatalogTests.LegacyNodeSet);
        return file;
    }

    private const string Refusal = "'Legacy.NodeSet2.xml' declares no models (no <Models> element), but uses the namespaces "
                                   + "urn:test:legacy, urn:test:other; add a <Models> element with the model and its RequiredModels.";

    [Fact]
    public async Task Convert_refuses_it_with_the_namespaces_and_exit_code_1()
    {
        using var uaaml = new Uaaml();
        var file = Write(uaaml);
        var output = Path.Combine(uaaml.Folder, "out.aml");

        var run = await uaaml.RunAsync("convert", file, "-o", output);

        Assert.Equal(1, run.Exit);
        Assert.Contains("error: " + Refusal, run.Error);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Import_refuses_it_with_the_namespaces_and_exit_code_1()
    {
        using var uaaml = new Uaaml();
        var file = Write(uaaml);

        var run = await uaaml.RunAsync("import", file, "-o", Path.Combine(uaaml.Folder, "out.aml"));

        Assert.Equal(1, run.Exit);
        Assert.Contains("error: " + Refusal, run.Error);
    }

    [Theory]
    [InlineData("--inverse")]
    [InlineData(null)]
    public async Task Roundtrip_stops_on_it_with_the_namespaces_and_exit_code_1(string? chain)
    {
        using var uaaml = new Uaaml();
        var file = Write(uaaml);

        var run = await uaaml.RunAsync(chain == null ? new[] { "roundtrip", file } : new[] { "roundtrip", chain, file });

        Assert.Equal(1, run.Exit);
        Assert.Contains(Refusal, run.Out);
    }
}
