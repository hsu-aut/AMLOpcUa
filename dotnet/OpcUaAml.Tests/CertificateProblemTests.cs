using System.Security.Cryptography.X509Certificates;
using Opc.Ua;
using Opc.Ua.Security.Certificates;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Industry round P2b: what is wrong with a PLC's certificate, said plainly. A CA-signed certificate whose issuer
/// this computer lacked was "not trusted", and once trusted the failure was taken for the server refusing this
/// computer's certificate. An expired one, or one made while the PLC's clock was wrong, gave the stack's raw text.
/// The practice plant shows a certificate a test makes: expired, signed by a CA.
/// </summary>
[Trait("Speed", "Slow")]
public class CertificateProblemTests
{
    private const string AppUri = "urn:AMLOpcUa:NodeSetServer";

    private static X509Certificate2 Plc(DateTime from, DateTime to, X509Certificate2? issuer = null, string host = "127.0.0.1")
    {
        var builder = CertificateBuilder.Create("CN=Press PLC, O=Plant")
            .AddExtension(new X509SubjectAltNameExtension(AppUri, new[] { host }))
            .SetNotBefore(from).SetNotAfter(to);
        return issuer == null ? builder.SetRSAKeySize(2048).CreateForRSA() : builder.SetIssuer(issuer).SetRSAKeySize(2048).CreateForRSA();
    }

    private static X509Certificate2 PlantCa() => CertificateBuilder.Create("CN=Plant CA, O=Plant").SetCAConstraint(-1)
        .SetNotBefore(DateTime.UtcNow.AddDays(-10)).SetNotAfter(DateTime.UtcNow.AddYears(5)).SetRSAKeySize(2048).CreateForRSA();

    private static void Put(string clientPki, string store, X509Certificate2 certificate)
    {
        var folder = Path.Combine(clientPki, store, "certs");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".der"), certificate.RawData);
    }

    /// <summary>Connects securely to a plant showing <paramref name="certificate"/>; what failed.</summary>
    private static async Task<UaConnectionException> FailureAsync(X509Certificate2 certificate, Action<string>? prepare = null)
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-cert-").FullName;
        try
        {
            await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
                new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server"), Certificate = certificate });
            var client = Path.Combine(pki, "client");
            prepare?.Invoke(client);
            return await Assert.ThrowsAsync<UaConnectionException>(() =>
                UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = host.EndpointUrl, UseSecurity = true, PkiRoot = client }));
        }
        finally
        {
            try { Directory.Delete(pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task An_expired_certificate_is_said_to_be_not_valid_now_and_trusting_is_not_offered()
    {
        var expired = Plc(DateTime.UtcNow.AddYears(-2), DateTime.UtcNow.AddDays(-1));

        var untrusted = await FailureAsync(expired);
        var trusted = await FailureAsync(expired, pki => Put(pki, "trusted", expired));

        foreach (var ex in new[] { untrusted, trusted })
        {
            Assert.Equal(CertificateProblem.TimeInvalid, ex.CertificateProblem);
            Assert.Null(ex.UntrustedCertificate);
            Assert.Contains("clock", ex.Message);
        }
    }

    [Fact]
    public async Task A_certificate_of_a_CA_this_computer_lacks_names_the_issuer_also_after_the_certificate_was_trusted()
    {
        var ca = PlantCa();
        var signed = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1), ca);

        var unknown = await FailureAsync(signed);
        var leafTrusted = await FailureAsync(signed, pki => Put(pki, "trusted", signed));

        foreach (var ex in new[] { unknown, leafTrusted })
        {
            Assert.Equal(CertificateProblem.IssuerMissing, ex.CertificateProblem);
            Assert.Null(ex.UntrustedCertificate);
            Assert.Contains("issued by 'CN=Plant CA, O=Plant'", ex.Message);
            Assert.Contains(Path.Combine("issuer", "certs"), ex.Message);
        }
    }

    [Fact]
    public async Task A_CA_trusted_without_its_revocation_list_asks_for_the_list()
    {
        var ca = PlantCa();
        var signed = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1), ca);

        var ex = await FailureAsync(signed, pki => Put(pki, "trusted", ca));

        Assert.Equal(CertificateProblem.RevocationListMissing, ex.CertificateProblem);
        Assert.Contains("revocation list", ex.Message);
    }

    [Fact]
    public async Task A_certificate_only_not_trusted_yet_is_offered_for_trust()
    {
        var plc = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1));

        var ex = await FailureAsync(plc);

        Assert.Equal(CertificateProblem.None, ex.CertificateProblem);
        Assert.NotNull(ex.UntrustedCertificate);
    }

    [Fact]
    public async Task A_connection_refused_on_restore_for_an_expired_certificate_says_to_check_the_clock()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-cert-").FullName;
        var port = NodeSetServerFixture.FreePort();
        var valid = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1));
        NodeSetServerHost Start(X509Certificate2 certificate) => NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = port, PkiRoot = Path.Combine(pki, "server"), Certificate = certificate, MinSessionTimeoutMs = 1000 }).GetAwaiter().GetResult();
        var host = Start(valid);
        var client = Path.Combine(pki, "client");
        Put(client, "trusted", valid);
        await using var connected = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = host.EndpointUrl, UseSecurity = true, PkiRoot = client, KeepAliveIntervalMs = 500, ReconnectPeriodMs = 250,
            MaxReconnectPeriodMs = 1000, OperationTimeoutMs = 2500, SessionTimeoutMs = 4000,
        });
        try
        {
            // The PLC comes back with a certificate made while its clock was wrong.
            await host.DisposeAsync();
            for (var i = 0; i < 100 && connected.ConnectionState.Kind != UaConnectionKind.Reconnecting; i++) await Task.Delay(100);
            var expired = Plc(DateTime.UtcNow.AddYears(-2), DateTime.UtcNow.AddDays(-1));
            Put(client, "trusted", expired);
            host = Start(expired);
            for (var i = 0; i < 400 && connected.ConnectionState.Kind != UaConnectionKind.Refused; i++) await Task.Delay(100);

            var state = connected.ConnectionState;
            Assert.Equal((UaConnectionKind.Refused, CertificateProblem.TimeInvalid), (state.Kind, state.CertificateProblem));
            var ex = await Assert.ThrowsAsync<UaConnectionException>(() => connected.ReadAsync(new OpcUaAml.Addressing.UaNodeAddress("http://opcfoundation.org/UA/", OpcUaAml.Addressing.UaIdType.Numeric, "2258")));
            Assert.Contains("clock", ex.Message);
            Assert.Contains("not restored", ex.Message);
        }
        finally
        {
            await host.DisposeAsync();
            try { Directory.Delete(pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Connects to a plant showing <paramref name="certificate"/>, the client prepared by <paramref name="prepare"/>; the client or the failure.</summary>
    private static async Task<(UaClient? Client, UaConnectionException? Failure, string Pki, NodeSetServerHost Host)> TryAsync(X509Certificate2 certificate,
        bool accept, Action<string>? prepare = null)
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-cert-").FullName;
        var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server"), Certificate = certificate });
        prepare?.Invoke(Path.Combine(pki, "client"));
        try
        {
            return (await UaClient.ConnectAsync(new UaConnectOptions
            {
                EndpointUrl = host.EndpointUrl, UseSecurity = true, PkiRoot = Path.Combine(pki, "client"), AcceptUntrustedServerCertificates = accept,
            }), null, pki, host);
        }
        catch (UaConnectionException ex) { return (null, ex, pki, host); }
    }

    private static async Task EndAsync((UaClient? Client, UaConnectionException? Failure, string Pki, NodeSetServerHost Host) run)
    {
        if (run.Client != null) await run.Client.DisposeAsync();
        await run.Host.DisposeAsync();
        try { Directory.Delete(run.Pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // The stack's client takes a certificate made for another host once it is trusted, and with --accept trusts it at once.
    [Fact]
    public async Task A_certificate_for_another_host_is_not_accepted_unasked_is_named_when_asked_and_warned_of_when_trusted()
    {
        var wrongHost = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1), host: "plc1.example");
        var right = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1));

        var accepted = await TryAsync(wrongHost, accept: true);
        var asked = await TryAsync(wrongHost, accept: false);
        var trusted = await TryAsync(wrongHost, accept: false, pki => Put(pki, "trusted", wrongHost));
        var fitting = await TryAsync(right, accept: false, pki => Put(pki, "trusted", right));
        try
        {
            Assert.Null(accepted.Client);
            Assert.Equal(CertificateProblem.HostNameInvalid, accepted.Failure!.CertificateProblem);
            Assert.Contains("another host than 127.0.0.1", accepted.Failure.Message);

            Assert.NotNull(asked.Failure!.UntrustedCertificate);
            Assert.Equal("plc1.example", asked.Failure.CertificateHostNames);

            Assert.NotNull(trusted.Client);
            Assert.Equal("plc1.example", trusted.Client!.CertificateHostNames);

            Assert.NotNull(fitting.Client);
            Assert.Null(fitting.Client!.CertificateHostNames);
        }
        finally
        {
            foreach (var run in new[] { accepted, asked, trusted, fitting }) await EndAsync(run);
        }
    }

    [Fact]
    public async Task Uaaml_says_when_a_certificate_agreed_to_was_made_for_another_host()
    {
        // Review of P2b, M9: the plugin warned of such a certificate at every connect, uaaml said nothing.
        var wrongHost = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1), host: "plc1.example");
        var pki = Directory.CreateTempSubdirectory("opcuaaml-cert-").FullName;
        try
        {
            await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
                new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server"), Certificate = wrongHost });
            using var uaaml = new Uaaml();
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(wrongHost.RawData));

            var run = await uaaml.RunAsync("read", host.EndpointUrl, "i=2258", "--accept=" + sha);

            Assert.True(run.Exit == 0, run.Error);
            Assert.Contains("plc1.example", run.Error);
            Assert.Contains("another host", run.Error);
        }
        finally
        {
            try { Directory.Delete(pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task A_certificate_status_is_the_servers_refusal_of_ours_where_its_own_certificate_passes_here()
    {
        // Review of P2b, M10: a PLC refusing this computer's certificate (BadCertificateUntrusted, or TimeInvalid for an
        // expired client certificate, in the fault of CreateSession) was told as a problem of the PLC's certificate.
        var pki = Directory.CreateTempSubdirectory("opcuaaml-cert-").FullName;
        try
        {
            var config = await UaClient.CreateConfigurationAsync(new UaConnectOptions
            {
                EndpointUrl = "opc.tcp://127.0.0.1:4840", PkiRoot = pki, AcceptUntrustedServerCertificates = true,
            }, CancellationToken.None);
            var valid = Plc(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddYears(1));
            var expired = Plc(DateTime.UtcNow.AddYears(-2), DateTime.UtcNow.AddDays(-1));

            Assert.True(await UaClient.RefusedOursAsync(config, valid.RawData));
            Assert.False(await UaClient.RefusedOursAsync(config, expired.RawData));
            Assert.False(await UaClient.RefusedOursAsync(config, null));
        }
        finally
        {
            try { Directory.Delete(pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // Final review, M3: only statuses a server gives about a client's certificate are taken as its refusal of ours.
    [Fact]
    public void Only_untrusted_not_valid_now_or_revoked_may_be_the_servers_refusal_of_ours()
    {
        Assert.True(CertificateProblems.MayBeAboutOurs([StatusCodes.BadCertificateUntrusted]));
        Assert.True(CertificateProblems.MayBeAboutOurs([StatusCodes.BadCertificateTimeInvalid]));
        Assert.True(CertificateProblems.MayBeAboutOurs([StatusCodes.BadCertificateRevoked]));
        Assert.False(CertificateProblems.MayBeAboutOurs([StatusCodes.BadCertificateHostNameInvalid]));
        Assert.False(CertificateProblems.MayBeAboutOurs([StatusCodes.BadCertificateChainIncomplete]));
        Assert.False(CertificateProblems.MayBeAboutOurs([StatusCodes.BadCertificateUntrusted, StatusCodes.BadCertificateRevocationUnknown]));
    }

    [Fact]
    public void Each_problem_is_read_from_the_statuses_the_stack_gives()
    {
        CertificateProblem Of(params uint[] codes) => CertificateProblems.Of(codes.Select(c => new StatusCode(c)).ToList());

        Assert.Equal(CertificateProblem.None, Of(StatusCodes.BadCertificateUntrusted));
        Assert.Equal(CertificateProblem.TimeInvalid, Of(StatusCodes.BadCertificateUntrusted, StatusCodes.BadCertificateTimeInvalid));
        Assert.Equal(CertificateProblem.IssuerMissing, Of(StatusCodes.BadCertificateChainIncomplete, StatusCodes.BadCertificateUntrusted));
        Assert.Equal(CertificateProblem.RevocationListMissing, Of(StatusCodes.BadCertificateIssuerRevocationUnknown));
        Assert.Equal(CertificateProblem.HostNameInvalid, Of(StatusCodes.BadCertificateHostNameInvalid));
        Assert.Equal(CertificateProblem.Revoked, Of(StatusCodes.BadCertificateRevoked));
        Assert.Contains("another host than plc1", CertificateProblems.Text(CertificateProblem.HostNameInvalid, "opc.tcp://plc1:4840", null, "pki", DateTime.UtcNow));
    }
}
