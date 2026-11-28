using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Opc.Ua;
using OpcUaAml.Checks;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// Idea 22 (2026-11-28): how a server is secured, from what it says about itself (GetEndpoints):
/// its endpoints, the users it admits, its certificate.
/// </summary>
public class SecurityCheckerTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
    private const string Url = "opc.tcp://plc1:4840";
    private const string AppUri = "urn:plc1:Plant";

    private static byte[] EccCertificate(int validDays = 365)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=Plant PLC ECC", ecdsa, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(AppUri));
        san.AddDnsName("plc1");
        req.CertificateExtensions.Add(san.Build());
        return req.CreateSelfSigned(Now.AddDays(-30), Now.AddDays(validDays)).RawData;
    }

    private static byte[] Certificate(int validDays = 365, string uri = AppUri, string[]? dns = null, string? hash = null, int bits = 2048,
        int startedDaysAgo = 30, string[]? ips = null)
    {
        using var rsa = RSA.Create(bits);
        var req = new CertificateRequest("CN=Plant PLC", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(uri));
        foreach (var d in dns ?? ["plc1"]) san.AddDnsName(d);
        foreach (var ip in ips ?? []) san.AddIpAddress(System.Net.IPAddress.Parse(ip));
        req.CertificateExtensions.Add(san.Build());
        if (hash != "SHA1") return req.CreateSelfSigned(Now.AddDays(-startedDaysAgo), Now.AddDays(validDays)).RawData;
        // .NET no longer signs certificates with SHA-1; servers in the field still carry them.
        return req.Create(req.SubjectName, new Sha1Signer(rsa), Now.AddDays(-startedDaysAgo), Now.AddDays(validDays), [1, 2, 3, 4]).RawData;
    }

    /// <summary>Signs with SHA-1 and RSA (sha1WithRSAEncryption), as old certificates are.</summary>
    private sealed class Sha1Signer(RSA rsa) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm) =>
            [0x30, 0x0D, 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x01, 0x05, 0x05, 0x00];
        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => rsa.SignData(data, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
        protected override PublicKey BuildPublicKey() => X509SignatureGenerator.CreateForRSA(rsa, RSASignaturePadding.Pkcs1).PublicKey;
    }

    private static EndpointDescription Endpoint(MessageSecurityMode mode, string policy, byte[]? certificate = null, string url = Url,
        params UserTokenPolicy[] tokens) => new()
    {
        EndpointUrl = url,
        SecurityMode = mode,
        SecurityPolicyUri = policy,
        ServerCertificate = certificate ?? Certificate(),
        Server = new ApplicationDescription { ApplicationUri = AppUri },
        UserIdentityTokens = new UserTokenPolicyCollection(tokens.Length > 0 ? tokens : [new UserTokenPolicy(UserTokenType.UserName)]),
    };

    private static EndpointDescription Secure(byte[]? certificate = null, string url = Url, params UserTokenPolicy[] tokens) =>
        Endpoint(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic256Sha256, certificate, url, tokens);

    private static string[] Rules(SecurityCheckResult r) => r.Findings.Select(f => $"{f.Rule} {f.Severity}").OrderBy(x => x).ToArray();

    [Fact]
    public void A_server_with_one_secure_current_endpoint_has_no_findings()
    {
        var result = SecurityChecker.Evaluate(Url, [Secure()], Now);

        Assert.Empty(result.Findings);
        Assert.NotNull(result.Certificate);
        Assert.True(result.Certificate!.SelfSigned);
    }

    [Fact]
    public void An_endpoint_without_security_is_an_error_even_beside_a_secure_one()
    {
        var result = SecurityChecker.Evaluate(Url, [Secure(), Endpoint(MessageSecurityMode.None, SecurityPolicies.None)], Now);

        Assert.Contains("SEC001 Error", Rules(result));
    }

    [Fact]
    public void Signing_without_encryption_is_a_warning()
    {
        var result = SecurityChecker.Evaluate(Url, [Secure(), Endpoint(MessageSecurityMode.Sign, SecurityPolicies.Basic256Sha256)], Now);

        Assert.Equal(new[] { "SEC002 Warning" }, Rules(result));
    }

    [Fact]
    public void Basic128Rsa15_is_an_error_and_Basic256_a_warning()
    {
        var result = SecurityChecker.Evaluate(Url, [Secure(),
            Endpoint(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic128Rsa15),
            Endpoint(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic256)], Now);

        Assert.Equal(new[] { "SEC003 Error", "SEC003 Warning" }, Rules(result));
    }

    [Fact]
    public void Anonymous_access_is_a_warning()
    {
        var result = SecurityChecker.Evaluate(Url, [Secure(null, Url, new UserTokenPolicy(UserTokenType.Anonymous))], Now);

        Assert.Equal(new[] { "SEC004 Warning" }, Rules(result));
    }

    [Fact]
    public void A_password_over_an_endpoint_without_security_and_without_its_own_policy_is_an_error()
    {
        var plain = Endpoint(MessageSecurityMode.None, SecurityPolicies.None, null, Url, new UserTokenPolicy(UserTokenType.UserName));
        var guarded = Endpoint(MessageSecurityMode.None, SecurityPolicies.None, null, Url,
            new UserTokenPolicy(UserTokenType.UserName) { SecurityPolicyUri = SecurityPolicies.Basic256Sha256 });

        Assert.Contains("SEC005 Error", Rules(SecurityChecker.Evaluate(Url, [Secure(), plain], Now)));
        Assert.DoesNotContain("SEC005 Error", Rules(SecurityChecker.Evaluate(Url, [Secure(), guarded], Now)));
    }

    [Fact]
    public void An_expired_certificate_is_an_error_and_one_that_soon_expires_a_warning()
    {
        Assert.Equal(new[] { "SEC006 Error" }, Rules(SecurityChecker.Evaluate(Url, [Secure(Certificate(validDays: -2))], Now)));
        Assert.Equal(new[] { "SEC006 Error" }, Rules(SecurityChecker.Evaluate(Url, [Secure(Certificate(startedDaysAgo: -5))], Now)));
        Assert.Equal(new[] { "SEC007 Warning" }, Rules(SecurityChecker.Evaluate(Url, [Secure(Certificate(validDays: 10))], Now)));
    }

    [Fact]
    public void A_weak_certificate_is_a_warning()
    {
        Assert.Equal(new[] { "SEC008 Warning" }, Rules(SecurityChecker.Evaluate(Url, [Secure(Certificate(hash: "SHA1"))], Now)));
        Assert.Equal(new[] { "SEC008 Warning" }, Rules(SecurityChecker.Evaluate(Url, [Secure(Certificate(bits: 1024))], Now)));
    }

    [Fact]
    public void A_certificate_naming_another_application_or_host_is_a_warning()
    {
        Assert.Equal(new[] { "SEC009 Warning" }, Rules(SecurityChecker.Evaluate(Url, [Secure(Certificate(uri: "urn:other:App"))], Now)));
        Assert.Equal(new[] { "SEC010 Warning" }, Rules(SecurityChecker.Evaluate(Url, [Secure(Certificate(dns: ["plc2"]))], Now)));
    }

    [Fact]
    public void A_server_that_encrypts_with_no_current_policy_is_an_error()
    {
        var result = SecurityChecker.Evaluate(Url, [Endpoint(MessageSecurityMode.Sign, SecurityPolicies.Basic256Sha256)], Now);

        Assert.Contains("SEC011 Error", Rules(result));
    }

    [Fact]
    public void The_report_lists_endpoints_certificate_and_findings_and_is_honest_about_what_it_is()
    {
        var result = SecurityChecker.Evaluate(Url, [Secure(), Endpoint(MessageSecurityMode.None, SecurityPolicies.None)], Now);

        var report = SecurityChecker.Report(result);

        Assert.Contains("| SignAndEncrypt | Basic256Sha256 |", report);
        Assert.Contains("| None | None |", report);
        Assert.Contains("SEC001", report);
        Assert.Contains("CN=Plant PLC", report);
        Assert.Contains("not a conformity assessment", report);
    }

    [Fact]
    public async Task A_running_server_is_checked_from_its_endpoints()
    {
        var pki = Directory.CreateTempSubdirectory("opcuaaml-security-").FullName;
        await using var host = await NodeSetServerHost.StartAsync(new[] { Path.Combine(Repository.Root, "examples", "mps500", "MPS500.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });

        var result = await SecurityChecker.CheckAsync(host.EndpointUrl, Path.Combine(pki, "client"));

        Assert.NotEmpty(result.Endpoints);
        Assert.NotNull(result.Certificate);
        Assert.Contains(result.Endpoints, e => e.SecurityMode == "SignAndEncrypt");
        // The NodeSet server offers None and anonymous access for practice; its certificate names the host it answers at.
        Assert.Contains(result.Findings, f => f.Rule == "SEC001");
        Assert.Contains(result.Findings, f => f.Rule == "SEC004");
        Assert.DoesNotContain(result.Findings, f => f.Rule == "SEC010");
    }
    // Review 2026-11-28 (1): an ECC key of 256 bit is strong; every certificate the server shows is checked.
    [Fact]
    public void An_ecc_certificate_of_256_bit_is_not_weak_and_each_certificate_is_checked()
    {
        var ecc = Endpoint(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.ECC_nistP256, EccCertificate());
        Assert.Empty(SecurityChecker.Evaluate(Url, [ecc], Now).Findings);

        var result = SecurityChecker.Evaluate(Url, [ecc, Secure(Certificate(validDays: -3))], Now);
        Assert.Equal(new[] { "SEC006 Error" }, Rules(result));
        Assert.Equal(2, result.Certificates.Count);
    }

    // Review 2026-11-28 (2): a password inside an encrypted channel is secured, whatever its token names.
    [Fact]
    public void A_password_is_unsecured_only_where_neither_token_nor_channel_encrypts()
    {
        var none = new UserTokenPolicy(UserTokenType.UserName) { SecurityPolicyUri = SecurityPolicies.None };
        Assert.Empty(SecurityChecker.Evaluate(Url, [Secure(null, Url, none)], Now).Findings);
        Assert.Equal(new[] { "SEC002 Warning" }, Rules(SecurityChecker.Evaluate(Url, [Secure(),
            Endpoint(MessageSecurityMode.Sign, SecurityPolicies.Basic256Sha256, null, Url, new UserTokenPolicy(UserTokenType.UserName))], Now)));
        Assert.Contains("SEC005 Error", Rules(SecurityChecker.Evaluate(Url, [Secure(),
            Endpoint(MessageSecurityMode.Sign, SecurityPolicies.Basic256Sha256, null, Url, none)], Now)));
    }

    // Review 2026-11-28 (4): hosts are compared as the OPC UA stack compares them.
    [Fact]
    public void A_host_matches_its_certificate_as_clients_match_it()
    {
        Assert.Empty(SecurityChecker.Evaluate("opc.tcp://plc1.plant.local:4840", [Secure()], Now).Findings);
        Assert.Empty(SecurityChecker.Evaluate("opc.tcp://PLC1:4840", [Secure()], Now).Findings);
        Assert.Empty(SecurityChecker.Evaluate("opc.tcp://localhost:4840", [Secure(Certificate(dns: [], ips: ["127.0.0.1"]))], Now).Findings);
        Assert.Empty(SecurityChecker.Evaluate("opc.tcp://10.0.0.5:4840", [Secure(Certificate(dns: ["10.0.0.5"]))], Now).Findings);
        Assert.Equal(new[] { "SEC010 Warning" }, Rules(SecurityChecker.Evaluate("opc.tcp://plc2:4840", [Secure()], Now)));
    }

    // Review 2026-11-28 (7): a policy the check does not know is no current one, and is shown by its URI.
    [Fact]
    public void An_unknown_policy_is_not_counted_as_current_and_shown_by_its_uri()
    {
        var result = SecurityChecker.Evaluate(Url, [Endpoint(MessageSecurityMode.SignAndEncrypt, "http://vendor.example/Policy#Custom")], Now);

        Assert.Contains("SEC011 Error", Rules(result));
        Assert.Equal("http://vendor.example/Policy#Custom", result.Endpoints[0].SecurityPolicy);
    }

    // Review 2026-11-28 (13): a deprecated policy named by a user token is reported like one of an endpoint.
    [Fact]
    public void A_token_with_a_deprecated_policy_is_reported()
    {
        var token = new UserTokenPolicy(UserTokenType.UserName) { SecurityPolicyUri = SecurityPolicies.Basic128Rsa15 };

        Assert.Equal(new[] { "SEC003 Error" }, Rules(SecurityChecker.Evaluate(Url, [Secure(null, Url, token)], Now)));
    }

    // Review 2026-11-28 (11, 12): what cannot be read, and a server that lists nothing, are said.
    [Fact]
    public void An_unreadable_certificate_and_an_empty_list_are_findings()
    {
        Assert.Equal(new[] { "SEC012 Warning" }, Rules(SecurityChecker.Evaluate(Url, [Secure([1, 2, 3])], Now)));
        Assert.Equal(new[] { "SEC013 Error" }, Rules(SecurityChecker.Evaluate(Url, [], Now)));
    }

    // Review 2026-11-28 (6): the report names when the server was checked.
    [Fact]
    public void The_report_names_the_time_of_the_check()
    {
        var result = SecurityChecker.Evaluate(Url, [Secure()], Now);

        Assert.Contains("2026-11-28 12:00 UTC", SecurityChecker.Report(result));
    }
}
