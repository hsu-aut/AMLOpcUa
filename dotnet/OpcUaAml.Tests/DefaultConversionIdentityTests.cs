using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;

namespace OpcUaAml.Tests;

/// <summary>
/// Without an addition to Annex A the converter writes what it wrote before
/// the additions (Opc2Aml patches 0026 and later): the AML file of a default
/// conversion is byte for byte the one of commit 59413ee, the last commit
/// without them. Fixtures/identity/59413ee.sha256 holds the SHA-256 of each
/// file as the uaaml of 59413ee wrote it (convert, no options), after masking
/// what changes with the time and the build: LastWritingDateTime, the package
/// version (OriginVersion) and the version and build date of Opc2Aml, which
/// numbers its builds (1.2.*), and the offset of a dateTime value, which 59413ee wrote
/// for the time zone of the machine (patch 0034 writes UTC). Line ends count as LF. Patch 0033 changes the
/// default conversion of a value written &lt;LocalizedText/&gt;, which none of
/// these files holds.
/// </summary>
[Trait("Speed", "Slow")]
public class DefaultConversionIdentityTests
{
    private static readonly Dictionary<string, string[]> Inputs = new(StringComparer.Ordinal)
    {
        ["Mini.aml"] = new[] { "modeldesign", "Mini.NodeSet2.xml" },
        ["Machine.aml"] = new[] { "modeldesign", "Machine.NodeSet2.xml" },
        ["Check.aml"] = new[] { "servercheck", "Check.NodeSet2.xml" },
        ["Plant.aml"] = new[] { "instances", "Plant.NodeSet2.xml" },
    };

    public static TheoryData<string> Files()
    {
        var data = new TheoryData<string>();
        foreach (var name in Inputs.Keys) data.Add(name);
        return data;
    }

    /// <summary>The recorded hashes, by file name.</summary>
    private static Dictionary<string, string> Recorded() =>
        File.ReadAllLines(Fixtures.Path("identity", "59413ee.sha256"))
            .Where(l => l.Trim().Length > 0)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(p => p[1], p => p[0], StringComparer.Ordinal);

    /// <summary>The SHA-256 of an AML file with the time and the build masked, as the recorded ones.</summary>
    internal static string MaskedHash(string amlPath)
    {
        var text = File.ReadAllText(amlPath, Encoding.UTF8).Replace("\r\n", "\n");
        text = Regex.Replace(text, "LastWritingDateTime=\"[^\"]*\"", "LastWritingDateTime=\"\"");
        text = Regex.Replace(text, "OriginVersion=\"[^\"]*\"", "OriginVersion=\"\"");
        text = Regex.Replace(text, "<Nodeset2AmlToolVersion>[^<]*</Nodeset2AmlToolVersion>", "<Nodeset2AmlToolVersion />");
        text = Regex.Replace(text, "<Nodeset2AmlToolBuildDate>[^<]*</Nodeset2AmlToolBuildDate>", "<Nodeset2AmlToolBuildDate />");
        text = Regex.Replace(text, @"(<Value>\d{4}-\d{2}-\d{2}T[0-9:.]+)(?:Z|[+-]\d{2}:\d{2})(</Value>)", "$1$2");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void A_default_conversion_is_byte_identical_to_the_one_before_the_additions(string name)
    {
        var expected = Recorded();
        Assert.True(expected.ContainsKey(name), $"No hash recorded for {name}.");

        var catalog = NodeSetCatalog.Create(Array.Empty<string>());
        var result = NodeSetImporter.Convert(Fixtures.Path(Inputs[name]), catalog);
        var folder = Directory.CreateTempSubdirectory("opcuaaml-identity-").FullName;
        try
        {
            // As uaaml convert writes it.
            var aml = Path.Combine(folder, name);
            ConversionTransfer.Write(result, catalog.Warnings, aml);
            Assert.Equal(expected[name], MaskedHash(aml));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Every_recorded_file_is_tested()
    {
        Assert.Equal(Inputs.Keys.OrderBy(k => k, StringComparer.Ordinal), Recorded().Keys.OrderBy(k => k, StringComparer.Ordinal));
    }
}
