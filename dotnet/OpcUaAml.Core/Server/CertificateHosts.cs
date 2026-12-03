// Whether a server's certificate names the host it was reached at (industry round P2b). The
// stack's client checks the certificate's trust, dates and chain, but not the host: a
// certificate made for another machine is taken once trusted, and with "accept untrusted"
// at once. Compared as the security check (SEC010) and the stack's validator compare hosts:
// loopback names alike, the first label of a full name, DNS names and IP addresses in one list;
// without any of them the subject's common name.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpcUaAml.Checks;

namespace OpcUaAml.Server;

internal static class CertificateHosts
{
    /// <summary>The hosts the certificate names when none is the host of <paramref name="endpointUrl"/>; null when it fits or cannot be read.</summary>
    public static string? Other(byte[]? certificate, string endpointUrl)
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
        return SecurityChecker.Names(info, url.Host) ? null : string.Join(", ", named);
    }

    /// <summary>Whether the user agreed to this very certificate before: it is in the trusted ones, or pinned by its SHA-256.</summary>
    public static bool Consented(byte[] certificate, UaConnectOptions options)
    {
        var sha = Convert.ToHexString(SHA256.HashData(certificate));
        if (options.AcceptCertificateSha256 is { } pin && UaClient.Fingerprint(pin) == sha)
            return true;
        var trusted = Path.Combine(options.PkiRoot, "trusted", "certs");
        if (!Directory.Exists(trusted)) return false;
        foreach (var file in Directory.EnumerateFiles(trusted))
        {
            try
            {
                if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) == sha) return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return false;
    }
}
