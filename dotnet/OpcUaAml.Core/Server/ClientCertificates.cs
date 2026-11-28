// The certificates of the client (idea 23, 2026-11-28): the server certificates it trusts and
// those it refused, in its pki folder (trusted/certs, rejected/certs), and its own certificate
// (own/certs), which a server's administrator has to trust. Read with SecurityChecker's reader,
// so the window shows them as the security check does; matched to known servers by host as the
// stack matches a certificate to the host it was reached at.

using OpcUaAml.Checks;

namespace OpcUaAml.Server;

/// <summary>Where a certificate of the client is kept.</summary>
public enum CertificatePlace
{
    /// <summary>A server certificate the client trusts.</summary>
    Trusted,
    /// <summary>A server certificate the client refused.</summary>
    Rejected,
    /// <summary>The client's own application instance certificate.</summary>
    Own,
}

/// <summary>A certificate file of the client and what it says.</summary>
public sealed record StoredCertificate(CertificatePlace Place, string File, CertificateInfo Info, string Sha256);

/// <summary>Lists, trusts, removes and exports the certificates of the client's pki folder.</summary>
public static class ClientCertificates
{
    /// <summary>The client's pki folder unless another is given.</summary>
    public static string DefaultPkiRoot => new UaConnectOptions { EndpointUrl = "" }.PkiRoot;

    /// <summary>Everything in the pki folder that reads as a certificate: trusted, refused, own; newest first within each.</summary>
    public static IReadOnlyList<StoredCertificate> List(string? pkiRoot = null)
    {
        var root = pkiRoot ?? DefaultPkiRoot;
        var result = new List<StoredCertificate>();
        foreach (var (place, folder) in new[] { (CertificatePlace.Trusted, "trusted"), (CertificatePlace.Rejected, "rejected"), (CertificatePlace.Own, "own") })
        {
            var certs = Path.Combine(root, folder, "certs");
            if (!Directory.Exists(certs)) continue;
            foreach (var file in Directory.EnumerateFiles(certs).OrderByDescending(System.IO.File.GetLastWriteTimeUtc))
            {
                byte[] raw;
                try { raw = System.IO.File.ReadAllBytes(file); }
                catch (IOException) { continue; }
                var (info, _) = SecurityChecker.Read(raw);
                if (info == null) continue;
                var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw));
                result.Add(new StoredCertificate(place, file, info, string.Join(":", sha.Chunk(2).Select(c => new string(c)))));
            }
        }
        return result;
    }

    /// <summary>The addresses among <paramref name="urls"/> whose host the certificate names.</summary>
    public static IReadOnlyList<string> ServersOf(StoredCertificate certificate, IEnumerable<string> urls) =>
        urls.Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && SecurityChecker.Names(certificate.Info, uri.Host))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Trusts a refused server certificate: it moves to the trusted ones, and the next connection to that server passes.</summary>
    public static StoredCertificate Trust(StoredCertificate refused, string? pkiRoot = null)
    {
        if (refused.Place != CertificatePlace.Rejected) throw new InvalidOperationException("Only a refused certificate can be trusted.");
        var trusted = Path.Combine(pkiRoot ?? DefaultPkiRoot, "trusted", "certs");
        Directory.CreateDirectory(trusted);
        var target = Path.Combine(trusted, Path.GetFileName(refused.File));
        System.IO.File.Move(refused.File, target, overwrite: true);
        return refused with { Place = CertificatePlace.Trusted, File = target };
    }

    /// <summary>
    /// Removes a trusted or refused server certificate. A server whose certificate is no longer
    /// trusted is asked about again at its next connection. The own certificate is never removed here.
    /// </summary>
    public static void Remove(StoredCertificate certificate)
    {
        if (certificate.Place == CertificatePlace.Own) throw new InvalidOperationException("The client's own certificate is not removed here.");
        System.IO.File.Delete(certificate.File);
    }

    /// <summary>Writes the certificate (only the public part, DER) to <paramref name="path"/>, for a server's administrator to trust.</summary>
    public static void Export(StoredCertificate certificate, string path)
    {
        using var cert = Opc.Ua.Utils.ParseCertificateBlob(System.IO.File.ReadAllBytes(certificate.File));
        System.IO.File.WriteAllBytes(path, cert.RawData);
    }

    /// <summary>Whether the certificate is expired, not valid yet, or expires within the days the security check warns about.</summary>
    public static CertificateState State(StoredCertificate certificate, DateTime now)
    {
        var info = certificate.Info;
        if (info.NotAfter < now) return CertificateState.Expired;
        if (info.NotBefore > now) return CertificateState.NotYetValid;
        return info.NotAfter < now.AddDays(SecurityChecker.ExpiryWarningDays) ? CertificateState.ExpiresSoon : CertificateState.Valid;
    }
}

/// <summary>How a certificate stands now.</summary>
public enum CertificateState { Valid, ExpiresSoon, Expired, NotYetValid }
