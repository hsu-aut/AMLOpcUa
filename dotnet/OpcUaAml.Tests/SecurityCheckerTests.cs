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

    private static byte[] Certificate(int validDays = 365, string uri = AppUri, string[]? dns = null, string? hash = null, int bits = 2048,
        int startedDaysAgo = 30)
    {
        using var rsa = RSA.Create(bits);
        var req = new CertificateRequest("CN=Plant PLC", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(uri));
        foreach (var d in dns ?? ["plc1"]) san.AddDnsName(d);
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

        var report = SecurityChecker.Report(result, Now);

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
    }
}
