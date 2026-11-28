// How a server is secured, from what it says about itself (GetEndpoints, OPC 10000-4 5.4.4):
// the endpoints it offers with their security mode and policy, the users it admits, and its
// application instance certificate. Nothing is logged in; a server can be checked before it is
// trusted. The rules follow the security model (OPC 10000-2) and the profiles (OPC 10000-7, which
// mark Basic128Rsa15 and Basic256 deprecated). The findings help a risk assessment as the Cyber
// Resilience Act and NIS2 ask for one; they are no conformity assessment.

using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Opc.Ua;
using Opc.Ua.Security.Certificates;
using OpcUaAml.Server;

namespace OpcUaAml.Checks;

/// <summary>An endpoint as the server lists it: where, how secured, which users it admits.</summary>
public sealed record SecurityEndpoint(string Url, string SecurityMode, string SecurityPolicy, IReadOnlyList<string> UserTokens);

/// <summary>The server's application instance certificate, as far as the check reads it.</summary>
public sealed record CertificateInfo(string Subject, string Issuer, DateTime NotBefore, DateTime NotAfter, string SignatureAlgorithm,
    int KeyBits, bool SelfSigned, IReadOnlyList<string> Uris, IReadOnlyList<string> DnsNames, IReadOnlyList<string> IpAddresses, string Thumbprint);

/// <summary>What the check found about the server at <paramref name="Url"/>.</summary>
public sealed record SecurityCheckResult(string Url, string? ApplicationUri, IReadOnlyList<Finding> Findings,
    IReadOnlyList<SecurityEndpoint> Endpoints, CertificateInfo? Certificate);

public static class SecurityChecker
{
    /// <summary>A certificate that ends within this many days is named.</summary>
    public const int ExpiryWarningDays = 30;

    /// <summary>Asks the server at <paramref name="url"/> for its endpoints and checks them.</summary>
    public static async Task<SecurityCheckResult> CheckAsync(string url, string? pkiRoot = null, CancellationToken ct = default)
    {
        var endpoints = await UaDiscovery.GetEndpointDescriptionsAsync(url, pkiRoot, ct).ConfigureAwait(false);
        return Evaluate(url, endpoints, DateTime.UtcNow);
    }

    /// <summary>Checks the endpoints a server listed, at the time <paramref name="now"/> (UTC).</summary>
    public static SecurityCheckResult Evaluate(string url, IReadOnlyList<EndpointDescription> endpoints, DateTime now)
    {
        var findings = new List<Finding>();
        var listed = endpoints.Select(e => new SecurityEndpoint(e.EndpointUrl ?? url, e.SecurityMode.ToString(), PolicyName(e.SecurityPolicyUri),
            (IReadOnlyList<string>?)e.UserIdentityTokens?.Select(TokenText).Distinct().ToList() ?? [])).ToList();
        string Where(EndpointDescription e) => $"{e.EndpointUrl ?? url} · {e.SecurityMode} {PolicyName(e.SecurityPolicyUri)}";

        foreach (var e in endpoints)
        {
            var policy = PolicyName(e.SecurityPolicyUri);
            if (e.SecurityMode == MessageSecurityMode.None || e.SecurityPolicyUri == SecurityPolicies.None)
                findings.Add(Finding.Of(Rules.SecurityNone, Severity.Error, Where(e), null, FindingTexts.SecurityNone));
            else if (e.SecurityMode == MessageSecurityMode.Sign)
                findings.Add(Finding.Of(Rules.SecuritySignOnly, Severity.Warning, Where(e), null, FindingTexts.SecuritySignOnly));
            if (e.SecurityPolicyUri == SecurityPolicies.Basic128Rsa15)
                findings.Add(Finding.Of(Rules.SecurityDeprecatedPolicy, Severity.Error, Where(e), null, FindingTexts.SecurityBrokenPolicy, policy));
            else if (e.SecurityPolicyUri == SecurityPolicies.Basic256)
                findings.Add(Finding.Of(Rules.SecurityDeprecatedPolicy, Severity.Warning, Where(e), null, FindingTexts.SecurityDeprecatedPolicy, policy));
            foreach (var token in e.UserIdentityTokens ?? [])
            {
                if (token.TokenType != UserTokenType.UserName) continue;
                // The password travels secured by the token's own policy, else by the channel's.
                var effective = string.IsNullOrEmpty(token.SecurityPolicyUri) ? e.SecurityPolicyUri : token.SecurityPolicyUri;
                if (effective is null or "" || effective == SecurityPolicies.None)
                {
                    findings.Add(Finding.Of(Rules.SecurityPlainPassword, Severity.Error, Where(e), null, FindingTexts.SecurityPlainPassword));
                    break;
                }
            }
        }

        var anonymous = endpoints.Where(e => e.UserIdentityTokens?.Any(t => t.TokenType == UserTokenType.Anonymous) == true).ToList();
        if (anonymous.Count > 0)
            findings.Add(Finding.Of(Rules.SecurityAnonymous, Severity.Warning, anonymous.Count == 1 ? Where(anonymous[0]) : url, null,
                FindingTexts.SecurityAnonymous, anonymous.Count.ToString(CultureInfo.InvariantCulture)));

        if (!endpoints.Any(e => e.SecurityMode == MessageSecurityMode.SignAndEncrypt && IsCurrent(e.SecurityPolicyUri)))
            findings.Add(Finding.Of(Rules.SecurityNoEncryption, Severity.Error, url, null, FindingTexts.SecurityNoEncryption));

        var applicationUri = endpoints.Select(e => e.Server?.ApplicationUri).FirstOrDefault(u => !string.IsNullOrEmpty(u));
        var certificate = Read(endpoints.Select(e => e.ServerCertificate).FirstOrDefault(c => c is { Length: > 0 }));
        if (certificate != null)
        {
            var at = $"{url} · {certificate.Subject}";
            if (certificate.NotAfter < now)
                findings.Add(Finding.Of(Rules.SecurityCertificateInvalid, Severity.Error, at, null, FindingTexts.SecurityCertificateExpired, Date(certificate.NotAfter)));
            else if (certificate.NotBefore > now)
                findings.Add(Finding.Of(Rules.SecurityCertificateInvalid, Severity.Error, at, null, FindingTexts.SecurityCertificateNotYetValid, Date(certificate.NotBefore)));
            else if (certificate.NotAfter < now.AddDays(ExpiryWarningDays))
                findings.Add(Finding.Of(Rules.SecurityCertificateExpiring, Severity.Warning, at, null, FindingTexts.SecurityCertificateExpiring,
                    Date(certificate.NotAfter), ((int)Math.Ceiling((certificate.NotAfter - now).TotalDays)).ToString(CultureInfo.InvariantCulture)));
            var weak = new List<string>();
            var algorithm = certificate.SignatureAlgorithm.ToLowerInvariant();
            if (algorithm.Contains("sha1") || algorithm.Contains("md5")) weak.Add(certificate.SignatureAlgorithm);
            if (certificate.KeyBits is > 0 and < 2048) weak.Add($"{certificate.KeyBits} bit");
            if (weak.Count > 0)
                findings.Add(Finding.Of(Rules.SecurityWeakCertificate, Severity.Warning, at, null, FindingTexts.SecurityWeakCertificate, string.Join(", ", weak)));
            if (applicationUri != null && !certificate.Uris.Any(u => string.Equals(u, applicationUri, StringComparison.Ordinal)))
                findings.Add(Finding.Of(Rules.SecurityUriMismatch, Severity.Warning, at, null, FindingTexts.SecurityUriMismatch, applicationUri,
                    certificate.Uris.Count == 0 ? "-" : string.Join(", ", certificate.Uris)));
            if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) && !Names(certificate, parsed.Host))
                findings.Add(Finding.Of(Rules.SecurityHostMismatch, Severity.Warning, at, null, FindingTexts.SecurityHostMismatch, parsed.Host,
                    string.Join(", ", certificate.DnsNames.Concat(certificate.IpAddresses).DefaultIfEmpty("-"))));
        }

        return new SecurityCheckResult(url, applicationUri, findings, listed, certificate);
    }

    /// <summary>The check as a Markdown report: what was asked, the endpoints, the certificate, the findings, and what it is not.</summary>
    public static string Report(SecurityCheckResult r, DateTime now)
    {
        var s = new StringBuilder();
        var errors = r.Findings.Count(f => f.Severity == Severity.Error);
        s.AppendLine($"# Security check of {r.Url}").AppendLine();
        s.AppendLine($"- Checked: {now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC, from the endpoints the server lists (GetEndpoints); nothing was logged in.");
        if (r.ApplicationUri != null) s.AppendLine($"- Application: `{r.ApplicationUri}`");
        s.AppendLine($"- Result: {errors} error(s), {r.Findings.Count - errors} warning(s).").AppendLine();
        s.AppendLine("## Endpoints").AppendLine();
        s.AppendLine("| Mode | Policy | Users admitted | URL |").AppendLine("|---|---|---|---|");
        foreach (var e in r.Endpoints) s.AppendLine($"| {e.SecurityMode} | {e.SecurityPolicy} | {string.Join(", ", e.UserTokens)} | {e.Url} |");
        s.AppendLine();
        if (r.Certificate is { } c)
        {
            s.AppendLine("## Certificate").AppendLine();
            s.AppendLine($"- Subject: {c.Subject}").AppendLine($"- Issuer: {c.Issuer}{(c.SelfSigned ? " (self-signed: every client has to trust it on its own)" : "")}");
            s.AppendLine($"- Valid: {Date(c.NotBefore)} to {Date(c.NotAfter)}").AppendLine($"- Signature: {c.SignatureAlgorithm}, key {c.KeyBits} bit");
            s.AppendLine($"- Names: {string.Join(", ", c.Uris.Concat(c.DnsNames).Concat(c.IpAddresses).DefaultIfEmpty("-"))}").AppendLine($"- Thumbprint: {c.Thumbprint}").AppendLine();
        }
        s.AppendLine("## Findings").AppendLine();
        if (r.Findings.Count == 0) s.AppendLine("None.").AppendLine();
        else
        {
            s.AppendLine("| Rule | Severity | Where | Finding |").AppendLine("|---|---|---|---|");
            foreach (var f in r.Findings) s.AppendLine($"| {f.Rule} | {f.Severity} | {f.ElementPath} | {f.Message} |");
            s.AppendLine();
            s.AppendLine("Rules: " + string.Join("; ", r.Findings.Select(f => f.Rule).Distinct().OrderBy(x => x).Select(x => $"{x} {Rules.Descriptions[x]}"))).AppendLine();
        }
        s.AppendLine("## What this is").AppendLine();
        s.AppendLine("The check reads what the server says about itself, following the OPC UA security model (OPC 10000-2) and the security policies of OPC 10000-7, which mark Basic128Rsa15 and Basic256 as deprecated. "
            + "It does not test the server's trust lists, its user management, the network around it or the software it runs. "
            + "The findings help a risk assessment as the Cyber Resilience Act (Regulation (EU) 2024/2847) and the NIS2 Directive ask for one; the report is not a conformity assessment.");
        return s.ToString();
    }

    private static bool IsCurrent(string? policy) =>
        !string.IsNullOrEmpty(policy) && policy != SecurityPolicies.None && policy != SecurityPolicies.Basic128Rsa15 && policy != SecurityPolicies.Basic256;

    private static string PolicyName(string? uri) => uri == null ? "" : SecurityPolicies.GetDisplayName(uri) ?? uri;

    private static string TokenText(UserTokenPolicy t) => t.TokenType.ToString();

    private static string Date(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool Names(CertificateInfo c, string host)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return c.IpAddresses.Any(a => IPAddress.TryParse(a, out var other) && other.Equals(ip));
        return c.DnsNames.Any(d => string.Equals(d, host, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first certificate of the blob a server sends (one certificate, or a chain).</summary>
    private static CertificateInfo? Read(byte[]? blob)
    {
        if (blob is not { Length: > 0 }) return null;
        X509Certificate2 cert;
        try { cert = Utils.ParseCertificateBlob(blob); }
        catch (Exception ex) when (ex is CryptographicException or ServiceResultException or ArgumentException) { return null; }
        using (cert)
        {
            var san = X509Extensions.FindExtension<X509SubjectAltNameExtension>(cert);
            using var rsa = cert.GetRSAPublicKey();
            using var ecdsa = rsa == null ? cert.GetECDsaPublicKey() : null;
            return new CertificateInfo(cert.Subject, cert.Issuer, cert.NotBefore.ToUniversalTime(), cert.NotAfter.ToUniversalTime(),
                cert.SignatureAlgorithm.FriendlyName ?? cert.SignatureAlgorithm.Value ?? "", rsa?.KeySize ?? ecdsa?.KeySize ?? 0,
                string.Equals(cert.Subject, cert.Issuer, StringComparison.Ordinal),
                (IReadOnlyList<string>?)san?.Uris?.ToList() ?? [], (IReadOnlyList<string>?)san?.DomainNames?.ToList() ?? [],
                (IReadOnlyList<string>?)san?.IPAddresses?.ToList() ?? [], cert.Thumbprint);
        }
    }
}
