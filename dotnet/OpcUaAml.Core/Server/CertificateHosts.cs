// Whether a server's certificate names the host it was reached at (industry round P2b). The
// stack's client checks the certificate's trust, dates and chain, but not the host: a
// certificate made for another machine is taken once trusted, and with "accept untrusted"
// at once. Compared as the security check (SEC010) compares hosts (review of P2b, I4): an IP
// address with the certificate's IP addresses, a name with its DNS names (the same, the short
// form either way, a wildcard for the first label) and the addresses the name resolves to with
// its IP addresses (TIA Portal makes certificates with IP addresses only); loopback names alike;
// without any of them the subject's common name.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpcUaAml.Checks;

namespace OpcUaAml.Server;

internal static class CertificateHosts
{
    /// <summary>The hosts the certificate names when none is the host of <paramref name="endpointUrl"/>; null when it fits or cannot be read.</summary>
    public static string? Other(byte[]? certificate, string endpointUrl, Func<string, IReadOnlyList<System.Net.IPAddress>>? resolve = null)
    {
        if (certificate is not { Length: > 0 } || !Uri.TryCreate(endpointUrl, UriKind.Absolute, out var url)) return null;
        var (info, _) = SecurityChecker.Read(certificate);
        if (info == null) return null;
        var named = info.DnsNames.Concat(info.IpAddresses).ToList();
        if (named.Count == 0)
        {
            // No subject alternative names: the common name is the host, as older certificates have it.
            var cn = new X500DistinguishedName(info.Subject).Format(true).Split('\n')
                .Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))?[3..];
            if (cn == null) return null;
            info = info with { DnsNames = [cn] };
            named.Add(cn);
        }
        return SecurityChecker.Names(info, url.Host, resolve ?? SecurityChecker.Resolve) ? null : string.Join(", ", named);
    }

    /// <summary>
    /// Whether the user agreed to this very certificate before: it is in the trusted ones, pinned by its SHA-256, or
    /// signed by a CA in the trusted ones, as the stack trusts it then (review of P2b, I4).
    /// </summary>
    public static bool Consented(byte[] certificate, UaConnectOptions options)
    {
        var sha = Convert.ToHexString(SHA256.HashData(certificate));
        if (options.AcceptCertificateSha256 is { } pin && UaClient.Fingerprint(pin) == sha)
            return true;
        var trusted = Read(Path.Combine(options.PkiRoot, "trusted", "certs"));
        var issuers = new List<X509Certificate2>();
        try
        {
            if (trusted.Any(c => Convert.ToHexString(SHA256.HashData(c.RawData)) == sha)) return true;
            issuers = Read(Path.Combine(options.PkiRoot, "issuer", "certs"));
            return ChainTrusted(certificate, trusted, issuers);
        }
        finally
        {
            // Every certificate read here, also where no CA was trusted (final review, M8).
            foreach (var c in trusted.Concat(issuers)) c.Dispose();
        }
    }

    /// <summary>Whether the certificate chains up to a CA among <paramref name="trusted"/>, with <paramref name="issuers"/> between.</summary>
    private static bool ChainTrusted(byte[] certificate, IReadOnlyList<X509Certificate2> trusted, IReadOnlyList<X509Certificate2> issuers)
    {
        var roots = trusted.Where(c => c.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority)).ToList();
        if (roots.Count == 0) return false;
        try
        {
            using var leaf = new X509Certificate2(certificate);
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(roots.ToArray());
            chain.ChainPolicy.ExtraStore.AddRange(issuers.Concat(roots).ToArray());
            // Whose certificate it is, not whether it is valid now or revoked: the stack checks that itself.
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid | X509VerificationFlags.IgnoreCtlNotTimeValid;
            return chain.Build(leaf) && chain.ChainElements.Count > 1;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The certificates in a folder of the client's PKI; one that cannot be read is left out.</summary>
    private static List<X509Certificate2> Read(string folder)
    {
        var found = new List<X509Certificate2>();
        if (!Directory.Exists(folder)) return found;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            try { found.Add(new X509Certificate2(File.ReadAllBytes(file))); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (CryptographicException) { }
        }
        return found;
    }
}
