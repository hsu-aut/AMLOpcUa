// How a server is secured, from what it says about itself (GetEndpoints, OPC 10000-4 5.4.4):
// the endpoints it offers with their security mode and policy, the users it admits, and its
// application instance certificates. Nothing is logged in; a server can be checked before it is
// trusted. The rules follow the security model (OPC 10000-2) and the security policies of
// OPC 10000-7 (Basic128Rsa15 and Basic256 deprecated; current ones on an allow list). Host names are
// compared as the stack's certificate validator compares them (loopback names alike, the first label
// of a full name, DNS names and IP addresses in one list). The findings help a risk assessment as
// the Cyber Resilience Act and NIS2 ask for one; they are no conformity assessment.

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

/// <summary>An application instance certificate of the server, as far as the check reads it.</summary>
public sealed record CertificateInfo(string Subject, string Issuer, DateTime NotBefore, DateTime NotAfter, string SignatureAlgorithm,
    string KeyType, int KeyBits, bool SelfSigned, IReadOnlyList<string> Uris, IReadOnlyList<string> DnsNames, IReadOnlyList<string> IpAddresses, string Thumbprint);

/// <summary>What the check found about the server at <paramref name="Url"/>, at <paramref name="CheckedAt"/> (UTC).</summary>
public sealed record SecurityCheckResult(string Url, string? ApplicationUri, IReadOnlyList<Finding> Findings,
    IReadOnlyList<SecurityEndpoint> Endpoints, IReadOnlyList<CertificateInfo> Certificates, DateTime CheckedAt, bool IsDiscoveryServer = false)
{
    /// <summary>The first certificate the server shows.</summary>
    public CertificateInfo? Certificate => Certificates.Count > 0 ? Certificates[0] : null;
}

public static class SecurityChecker
{
    /// <summary>A certificate that ends within this many days is named.</summary>
    public const int ExpiryWarningDays = 30;

    /// <summary>The policies OPC 10000-7 lists as current; anything else does not count as encrypting well.</summary>
    private static readonly HashSet<string> Current = new(StringComparer.Ordinal)
    {
        SecurityPolicies.Basic256Sha256, SecurityPolicies.Aes128_Sha256_RsaOaep, SecurityPolicies.Aes256_Sha256_RsaPss,
        SecurityPolicies.ECC_nistP256, SecurityPolicies.ECC_nistP384, SecurityPolicies.ECC_brainpoolP256r1,
        SecurityPolicies.ECC_brainpoolP384r1, SecurityPolicies.ECC_curve25519, SecurityPolicies.ECC_curve448,
    };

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
            (IReadOnlyList<string>?)e.UserIdentityTokens?.Select(t => t.TokenType.ToString()).Distinct().ToList() ?? [])).ToList();
        string Where(EndpointDescription e) => $"{e.EndpointUrl ?? url} · {e.SecurityMode} {PolicyName(e.SecurityPolicyUri)}";

        if (endpoints.Count == 0)
            findings.Add(Finding.Of(Rules.SecurityNoEndpoints, Severity.Error, url, null, FindingTexts.SecurityNoEndpoints));

        foreach (var e in endpoints)
        {
            var policy = PolicyName(e.SecurityPolicyUri);
            if (e.SecurityMode == MessageSecurityMode.None || e.SecurityPolicyUri == SecurityPolicies.None)
                findings.Add(Finding.Of(Rules.SecurityNone, Severity.Error, Where(e), null, FindingTexts.SecurityNone));
            else if (e.SecurityMode == MessageSecurityMode.Sign)
                findings.Add(Finding.Of(Rules.SecuritySignOnly, Severity.Warning, Where(e), null, FindingTexts.SecuritySignOnly));
            Deprecated(findings, e.SecurityPolicyUri, Where(e));
            foreach (var token in e.UserIdentityTokens ?? [])
            {
                Deprecated(findings, token.SecurityPolicyUri, $"{Where(e)} · {token.TokenType}");
                if (token.TokenType is not (UserTokenType.UserName or UserTokenType.IssuedToken)) continue;
                // A secret travels secured by the token's own policy (OPC 10000-4 7.42), else by the channel's; inside
                // an encrypted channel it is secured whatever the token names.
                var effective = string.IsNullOrEmpty(token.SecurityPolicyUri) ? e.SecurityPolicyUri : token.SecurityPolicyUri;
                if ((effective is null or "" || effective == SecurityPolicies.None) && e.SecurityMode != MessageSecurityMode.SignAndEncrypt)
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

        if (endpoints.Count > 0 && !endpoints.Any(e => e.SecurityMode == MessageSecurityMode.SignAndEncrypt && Current.Contains(e.SecurityPolicyUri ?? "")))
            findings.Add(Finding.Of(Rules.SecurityNoEncryption, Severity.Error, url, null, FindingTexts.SecurityNoEncryption));

        var applicationUri = endpoints.Select(e => e.Server?.ApplicationUri).FirstOrDefault(u => !string.IsNullOrEmpty(u));
        var certificates = new List<CertificateInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in endpoints)
        {
            if (e.ServerCertificate is not { Length: > 0 } blob || !seen.Add(Convert.ToBase64String(blob))) continue;
            var (certificate, problem) = Read(blob);
            if (certificate == null)
            {
                findings.Add(Finding.Of(Rules.SecurityCertificateUnreadable, Severity.Warning, Where(e), null, FindingTexts.SecurityCertificateUnreadable, problem ?? "?"));
                continue;
            }
            if (certificates.Any(c => c.Thumbprint == certificate.Thumbprint)) continue;
            certificates.Add(certificate);
            CheckCertificate(findings, certificate, url, applicationUri, now);
        }

        var discovery = endpoints.Any(e => e.Server?.ApplicationType == ApplicationType.DiscoveryServer);
        return new SecurityCheckResult(url, applicationUri, findings, listed, certificates, now, discovery);
    }

    private static void Deprecated(List<Finding> findings, string? policyUri, string where)
    {
        if (policyUri == SecurityPolicies.Basic128Rsa15)
            findings.Add(Finding.Of(Rules.SecurityDeprecatedPolicy, Severity.Error, where, null, FindingTexts.SecurityBrokenPolicy, PolicyName(policyUri)));
        else if (policyUri == SecurityPolicies.Basic256)
            findings.Add(Finding.Of(Rules.SecurityDeprecatedPolicy, Severity.Warning, where, null, FindingTexts.SecurityDeprecatedPolicy, PolicyName(policyUri)));
    }

    private static void CheckCertificate(List<Finding> findings, CertificateInfo c, string url, string? applicationUri, DateTime now)
    {
        var at = $"{url} · {c.Subject}";
        if (c.NotAfter < now)
            findings.Add(Finding.Of(Rules.SecurityCertificateInvalid, Severity.Error, at, null, FindingTexts.SecurityCertificateExpired, Date(c.NotAfter)));
        else if (c.NotBefore > now)
            findings.Add(Finding.Of(Rules.SecurityCertificateInvalid, Severity.Error, at, null, FindingTexts.SecurityCertificateNotYetValid, Date(c.NotBefore)));
        else if (c.NotAfter < now.AddDays(ExpiryWarningDays))
            findings.Add(Finding.Of(Rules.SecurityCertificateExpiring, Severity.Warning, at, null, FindingTexts.SecurityCertificateExpiring,
                Date(c.NotAfter), ((int)Math.Ceiling((c.NotAfter - now).TotalDays)).ToString(CultureInfo.InvariantCulture)));
        var weak = new List<string>();
        var algorithm = c.SignatureAlgorithm.ToLowerInvariant();
        if (algorithm.Contains("sha1") || algorithm.Contains("md5")) weak.Add(c.SignatureAlgorithm);
        // RSA wants 2048 bit at least, an elliptic curve 256.
        if (c.KeyBits > 0 && (c.KeyType == "RSA" ? c.KeyBits < 2048 : c.KeyBits < 256)) weak.Add($"{c.KeyType} {c.KeyBits} bit");
        if (weak.Count > 0)
            findings.Add(Finding.Of(Rules.SecurityWeakCertificate, Severity.Warning, at, null, FindingTexts.SecurityWeakCertificate, string.Join(", ", weak)));
        if (applicationUri != null && !c.Uris.Any(u => string.Equals(u, applicationUri, StringComparison.Ordinal)))
            findings.Add(Finding.Of(Rules.SecurityUriMismatch, Severity.Warning, at, null, FindingTexts.SecurityUriMismatch, applicationUri,
                c.Uris.Count == 0 ? "-" : string.Join(", ", c.Uris)));
        if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) && !Names(c, parsed.Host, Resolve))
            findings.Add(Finding.Of(Rules.SecurityHostMismatch, Severity.Warning, at, null, FindingTexts.SecurityHostMismatch, parsed.Host,
                string.Join(", ", c.DnsNames.Concat(c.IpAddresses).DefaultIfEmpty("-"))));
    }

    /// <summary>
    /// The check as a Markdown report: what was asked, the endpoints, the certificates, the findings, and what it is not;
    /// the texts through <paramref name="t"/> (FileTexts, FindingTexts, the rules' descriptions), English without.
    /// </summary>
    public static string Report(SecurityCheckResult r, Func<string, object?[], string>? t = null)
    {
        string T(string format, params object?[] args) => FileTexts.T(t, format, args);
        var s = new StringBuilder();
        var errors = r.Findings.Count(f => f.Severity == Severity.Error);
        s.AppendLine("# " + T(FileTexts.SecurityTitle, r.Url)).AppendLine();
        s.AppendLine("- " + T(FileTexts.SecurityChecked, r.CheckedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        if (r.ApplicationUri != null) s.AppendLine("- " + T(FileTexts.SecurityApplication, $"`{r.ApplicationUri}`"));
        if (r.IsDiscoveryServer) s.AppendLine("- " + T(FileTexts.SecurityDiscovery));
        s.AppendLine("- " + T(FileTexts.SecurityResult, errors, r.Findings.Count - errors)).AppendLine();
        s.AppendLine("## " + T(FileTexts.SecurityEndpoints)).AppendLine();
        s.AppendLine($"| {T(FileTexts.SecurityMode)} | {T(FileTexts.SecurityPolicyColumn)} | {T(FileTexts.SecurityUsers)} | {T(FileTexts.SecurityUrl)} |").AppendLine("|---|---|---|---|");
        foreach (var e in r.Endpoints) s.AppendLine($"| {e.SecurityMode} | {e.SecurityPolicy} | {string.Join(", ", e.UserTokens)} | {e.Url} |");
        s.AppendLine();
        foreach (var c in r.Certificates)
        {
            s.AppendLine("## " + T(FileTexts.SecurityCertificate)).AppendLine();
            s.AppendLine("- " + T(FileTexts.SecuritySubject, c.Subject))
                .AppendLine("- " + T(FileTexts.SecurityIssuer, c.Issuer) + (c.SelfSigned ? " " + T(FileTexts.SecuritySelfSigned) : ""));
            s.AppendLine("- " + T(FileTexts.SecurityValid, Date(c.NotBefore), Date(c.NotAfter)))
                .AppendLine("- " + T(FileTexts.SecuritySignature, c.SignatureAlgorithm, c.KeyType, c.KeyBits));
            s.AppendLine("- " + T(FileTexts.SecurityNames, string.Join(", ", c.Uris.Concat(c.DnsNames).Concat(c.IpAddresses).DefaultIfEmpty("-"))))
                .AppendLine("- " + T(FileTexts.SecurityThumbprint, c.Thumbprint)).AppendLine();
        }
        s.AppendLine("## " + T(FileTexts.SecurityFindings)).AppendLine();
        if (r.Findings.Count == 0) s.AppendLine(T(FileTexts.SecurityNone)).AppendLine();
        else
        {
            s.AppendLine($"| {T(FileTexts.SecurityRule)} | {T(FileTexts.SecuritySeverity)} | {T(FileTexts.SecurityWhere)} | {T(FileTexts.SecurityFinding)} |").AppendLine("|---|---|---|---|");
            foreach (var f in r.Findings)
            {
                var message = t != null && f.Format is { } format ? t(format, f.Args.Cast<object?>().ToArray()) : f.Message;
                s.AppendLine($"| {f.Rule} | {T(f.Severity == Severity.Error ? FileTexts.Error : FileTexts.Warning)} | {f.ElementPath} | {message} |");
            }
            s.AppendLine();
            s.AppendLine(T(FileTexts.SecurityRules, string.Join("; ", r.Findings.Select(f => f.Rule).Distinct().OrderBy(x => x).Select(x => $"{x} {T(Rules.Descriptions[x])}")))).AppendLine();
        }
        s.AppendLine("## " + T(FileTexts.SecurityWhat)).AppendLine();
        s.AppendLine(T(FileTexts.SecurityWhatText));
        return s.ToString();
    }

    private static string PolicyName(string? uri)
    {
        if (string.IsNullOrEmpty(uri)) return "";
        var name = SecurityPolicies.GetDisplayName(uri);
        return string.IsNullOrEmpty(name) ? uri : name;
    }

    private static string Date(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static readonly string[] Loopback = ["localhost", "127.0.0.1", "::1"];

    /// <summary>
    /// Whether the certificate names <paramref name="host"/> as clients see it (review of P2b, I4): an IP address against
    /// the certificate's IP addresses (an IPv6 zone left out); a name against its DNS names, the same name, its short form
    /// ("plc1" for "plc1.plant.local", either way, where no other label differs) or a wildcard for its first label
    /// (RFC 6125); and, with <paramref name="resolve"/>, the addresses the name resolves to against its IP addresses
    /// (TIA Portal makes certificates with IP addresses only). Loopback names and this computer's name alike.
    /// </summary>
    internal static bool Names(CertificateInfo c, string host, Func<string, IReadOnlyList<IPAddress>>? resolve = null)
    {
        host = WithoutZone(host.Trim('[', ']')).TrimEnd('.');
        var addresses = c.IpAddresses.Concat(c.DnsNames).Select(Address).Where(a => a != null).Select(a => a!).ToList();
        var names = c.DnsNames.Where(n => Address(n) == null).Select(n => n.TrimEnd('.')).ToList();
        var candidates = new List<string> { host };
        if (Loopback.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            candidates.AddRange(Loopback);
            try
            {
                candidates.Add(Dns.GetHostName());
                candidates.Add(Dns.GetHostEntry("").HostName);
            }
            catch (System.Net.Sockets.SocketException) { /* the loopback names stay */ }
        }
        foreach (var candidate in candidates)
        {
            if (Address(candidate) is { } ip)
            {
                if (addresses.Any(a => a.Equals(ip))) return true;
                continue;
            }
            if (names.Any(n => NameFits(n, candidate))) return true;
        }
        if (resolve == null || addresses.Count == 0 || Address(host) != null) return false;
        IReadOnlyList<IPAddress> resolved;
        try { resolved = resolve(host); }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException) { return false; }
        return resolved.Select(a => Plain(a)).Any(r => addresses.Any(a => a.Equals(r)));
    }

    /// <summary>The addresses a host name resolves to; none where it does not resolve.</summary>
    internal static IReadOnlyList<IPAddress> Resolve(string host)
    {
        try { return Dns.GetHostAddresses(host); }
        catch (System.Net.Sockets.SocketException) { return []; }
    }

    private static string WithoutZone(string host)
    {
        var zone = host.IndexOf('%');
        return zone >= 0 && host.Contains(':') ? host[..zone] : host;
    }

    /// <summary>An address without its IPv6 zone, an IPv4 address mapped into IPv6 as IPv4; null for a name.</summary>
    private static IPAddress? Address(string text) =>
        IPAddress.TryParse(WithoutZone(text.Trim('[', ']')), out var a) ? Plain(a) : null;

    private static IPAddress Plain(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) return a.MapToIPv4();
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && a.ScopeId != 0) return new IPAddress(a.GetAddressBytes());
        return a;
    }

    /// <summary>
    /// Whether a DNS name of a certificate fits a host name: the same; a wildcard for exactly the first label, the rest
    /// having two labels at least ("*.plant.local", not "*.local"); or one the short form of the other.
    /// </summary>
    private static bool NameFits(string named, string host)
    {
        if (string.Equals(named, host, StringComparison.OrdinalIgnoreCase)) return true;
        if (named.StartsWith("*.", StringComparison.Ordinal))
        {
            var rest = named[2..];
            var dot = host.IndexOf('.');
            return rest.Contains('.') && dot > 0 && string.Equals(host[(dot + 1)..], rest, StringComparison.OrdinalIgnoreCase);
        }
        if (named.Contains('*')) return false;
        var namedShort = !named.Contains('.');
        var hostShort = !host.Contains('.');
        if (namedShort == hostShort) return false;
        var (full, single) = namedShort ? (host, named) : (named, host);
        return string.Equals(full.Split('.')[0], single, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The first certificate of the blob a server sends (one certificate, or a chain); null and why when it cannot be read.</summary>
    internal static (CertificateInfo? Certificate, string? Problem) Read(byte[] blob)
    {
        try
        {
            using var cert = Utils.ParseCertificateBlob(blob);
            var san = X509Extensions.FindExtension<X509SubjectAltNameExtension>(cert);
            using var rsa = cert.GetRSAPublicKey();
            using var ecdsa = rsa == null ? cert.GetECDsaPublicKey() : null;
            return (new CertificateInfo(cert.Subject, cert.Issuer, cert.NotBefore.ToUniversalTime(), cert.NotAfter.ToUniversalTime(),
                cert.SignatureAlgorithm.FriendlyName ?? cert.SignatureAlgorithm.Value ?? "", rsa != null ? "RSA" : ecdsa != null ? "EC" : "?",
                rsa?.KeySize ?? ecdsa?.KeySize ?? 0, X509Utils.IsSelfSigned(cert),
                (IReadOnlyList<string>?)san?.Uris?.ToList() ?? [], (IReadOnlyList<string>?)san?.DomainNames?.ToList() ?? [],
                (IReadOnlyList<string>?)san?.IPAddresses?.ToList() ?? [], cert.Thumbprint), null);
        }
        catch (Exception ex) when (ex is CryptographicException or ServiceResultException or ArgumentException or FormatException)
        {
            return (null, ex.Message);
        }
    }
}
