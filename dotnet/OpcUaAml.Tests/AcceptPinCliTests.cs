using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// uaaml and unknown server certificates (industry round, P4): --accept trusts whatever the
/// server shows, so it is refused together with --user, whose password would go to it;
/// --accept=&lt;sha256&gt; trusts exactly the certificate with that fingerprint, as the plugin's
/// trust dialog shows it.
/// </summary>
[Trait("Speed", "Slow")]
public class AcceptPinCliTests(TestServer server) : IClassFixture<TestServer>
{
    /// <summary>The server's certificate fingerprint, as the trust dialog and the error show it ("AB:CD:…").</summary>
    private async Task<string> Fingerprint()
    {
        var refused = await Assert.ThrowsAsync<UaConnectionException>(() => UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = server.EndpointUrl, UseSecurity = true,
            PkiRoot = Path.Combine(Path.GetTempPath(), "amlopcua-pin-pki-" + Guid.NewGuid().ToString("N")[..8]),
        }));
        return refused.UntrustedCertificate!.Sha256;
    }

    [Fact]
    public async Task Accept_together_with_a_user_is_refused_before_anything_connects()
    {
        using var uaaml = new Uaaml();
        var before = Environment.GetEnvironmentVariable("AMLOPCUA_PASSWORD");
        Environment.SetEnvironmentVariable("AMLOPCUA_PASSWORD", "secret");
        try
        {
            var run = await uaaml.RunAsync("read", server.EndpointUrl, "/Plant/Pump1/Speed", "--accept", "--user", "operator");

            Assert.Equal(1, run.Exit);
            Assert.Contains("--accept=", run.Error);
            Assert.Contains("--user", run.Error);
        }
        finally { Environment.SetEnvironmentVariable("AMLOPCUA_PASSWORD", before); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_pinned_fingerprint_with_or_without_colons_connects(bool colons)
    {
        using var uaaml = new Uaaml();
        var sha = await Fingerprint();

        var run = await uaaml.RunAsync("read", server.EndpointUrl, "/Plant/Pump1/Speed", "--accept=" + (colons ? sha.ToLowerInvariant() : sha.Replace(":", "")));

        Assert.True(run.Exit == 0, run.Error);
        Assert.Contains("/Plant/Pump1/Speed", run.Out);
    }

    [Fact]
    public async Task Another_fingerprint_does_not_connect_and_names_the_one_shown()
    {
        using var uaaml = new Uaaml();
        var sha = await Fingerprint();

        var run = await uaaml.RunAsync("read", server.EndpointUrl, "/Plant/Pump1/Speed", "--accept=" + new string('0', 64));

        Assert.Equal(1, run.Exit);
        Assert.Contains(sha, run.Error);
    }

    [Fact]
    public async Task A_fingerprint_that_is_none_is_refused()
    {
        using var uaaml = new Uaaml();

        var run = await uaaml.RunAsync("read", server.EndpointUrl, "/Plant/Pump1/Speed", "--accept=12:34");

        Assert.Equal(1, run.Exit);
        Assert.Contains("SHA-256", run.Error);
    }

    [Fact]
    public async Task The_help_names_the_pinned_form()
    {
        using var uaaml = new Uaaml();

        var run = await uaaml.RunAsync("help");

        Assert.Contains("--accept=<sha256>", run.Out);
        // Review 2026-12-02 (M9): the pin forgives only that the certificate is unknown, not a revocation unknown.
        Assert.Contains("revocation", run.Out);
    }
}
