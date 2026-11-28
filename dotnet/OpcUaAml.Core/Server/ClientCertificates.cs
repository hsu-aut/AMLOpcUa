// The certificates of the client (idea 23, 2026-11-28): the server certificates it trusts and
// those it refused, in its pki folder (trusted/certs, rejected/certs), and its own certificate
// (own/certs), which a server's administrator has to trust. Read with SecurityChecker's reader,
// so the window shows them as the security check does; matched to known servers by host as the
// stack matches a certificate to the host it was reached at.
//
// One certificate is one entry, known by its thumbprint: the stack keeps a copy in rejected/certs
// of every server it first refused, and the trust prompt writes another into trusted/certs, so a
// trusted server has a refused copy too (review 2026-11-28). The stack also keeps the issuers of
// a refused chain there; an issuer is no server, and trusting it would trust all it issued.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

/// <summary>A certificate of the client, what it says, and the files that hold it (<see cref="File"/> the first).</summary>
public sealed record StoredCertificate(CertificatePlace Place, string File, CertificateInfo Info, string Sha256)
{
    /// <summary>Every file of its place that holds this certificate.</summary>
    public IReadOnlyList<string> Files { get; init; } = [File];

    /// <summary>An issuer (CA) kept with a refused chain, not a server's own certificate.</summary>
    public bool IsAuthority { get; init; }
}

/// <summary>Lists, trusts, removes and exports the certificates of the client's pki folder.</summary>
public static class ClientCertificates
{
    /// <summary>The client's pki folder unless another is given.</summary>
    public static string DefaultPkiRoot => new UaConnectOptions { EndpointUrl = "" }.PkiRoot;

    private static readonly string[] Extensions = [".der", ".pem"];

    /// <summary>
    /// Everything in the pki folder the stack reads as a certificate (.der, .pem): trusted, refused,
    /// own; newest first within each. A refused copy of a trusted certificate is not listed. Files
    /// that cannot be read go to <paramref name="unreadable"/>.
    /// </summary>
    public static IReadOnlyList<StoredCertificate> List(string? pkiRoot = null, List<string>? unreadable = null)
    {
        var root = pkiRoot ?? DefaultPkiRoot;
        var result = new List<StoredCertificate>();
        foreach (var (place, folder) in new[] { (CertificatePlace.Trusted, "trusted"), (CertificatePlace.Rejected, "rejected"), (CertificatePlace.Own, "own") })
        {
            var entries = new List<StoredCertificate>();
            foreach (var file in Files(Path.Combine(root, folder, "certs"), unreadable))
            {
                var read = Read(place, file, unreadable);
                if (read == null) continue;
                var same = entries.FindIndex(e => e.Info.Thumbprint == read.Info.Thumbprint);
                if (same >= 0) entries[same] = entries[same] with { Files = [.. entries[same].Files, file] };
                else entries.Add(read);
            }
            var trusted = result.Where(c => c.Place == CertificatePlace.Trusted).Select(c => c.Info.Thumbprint).ToHashSet(StringComparer.OrdinalIgnoreCase);
            result.AddRange(place == CertificatePlace.Rejected ? entries.Where(e => !trusted.Contains(e.Info.Thumbprint)) : entries);
        }
        return result;
    }

    private static IEnumerable<string> Files(string folder, List<string>? unreadable)
    {
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.GetFiles(folder)
                .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderByDescending(System.IO.File.GetLastWriteTimeUtc).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            unreadable?.Add(folder);
            return [];
        }
    }

    private static StoredCertificate? Read(CertificatePlace place, string file, List<string>? unreadable)
    {
        byte[] leaf;
        try
        {
            leaf = Leaf(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            unreadable?.Add(file);
            return null;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException or Opc.Ua.ServiceResultException)
        {
            return null;   // not a certificate; the stack skips it too
        }
        var (info, _) = SecurityChecker.Read(leaf);
        if (info == null) return null;
        bool authority;
        using (var cert = new X509Certificate2(leaf))
            authority = !info.SelfSigned && cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority);
        return new StoredCertificate(place, file, info, Fingerprint(leaf)) { IsAuthority = authority };
    }

    /// <summary>The DER of the first certificate the file holds: a .pem's, or the first of a chain.</summary>
    private static byte[] Leaf(string file)
    {
        if (Path.GetExtension(file).Equals(".pem", StringComparison.OrdinalIgnoreCase))
        {
            using var pem = X509Certificate2.CreateFromPem(System.IO.File.ReadAllText(file));
            return pem.RawData;
        }
        using var cert = Opc.Ua.Utils.ParseCertificateBlob(System.IO.File.ReadAllBytes(file));
        return cert.RawData;
    }

    private static string Fingerprint(byte[] der) =>
        string.Join(":", Convert.ToHexString(SHA256.HashData(der)).Chunk(2).Select(c => new string(c)));

    /// <summary>
    /// The addresses among <paramref name="urls"/> whose host the certificate names. Addresses on
    /// this computer are left out: its servers differ only in their port, which no certificate
    /// names, so every local certificate would name every local server (<see cref="RunsHere"/>).
    /// </summary>
    public static IReadOnlyList<string> ServersOf(StoredCertificate certificate, IEnumerable<string> urls) =>
        urls.Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && !IsThisComputer(uri.IdnHost)
                        && SecurityChecker.Names(certificate.Info, uri.IdnHost))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Whether the certificate names this computer: a loopback address, localhost, or its name.</summary>
    public static bool RunsHere(StoredCertificate certificate) =>
        certificate.Info.DnsNames.Concat(certificate.Info.IpAddresses).Any(IsThisComputer);

    private static readonly Lazy<HashSet<string>> LocalNames = new(() =>
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "localhost" };
        try
        {
            names.Add(System.Net.Dns.GetHostName());
            names.Add(System.Net.Dns.GetHostEntry("").HostName);
        }
        catch (System.Net.Sockets.SocketException) { /* localhost and the loopback addresses stay */ }
        return names;
    });

    private static bool IsThisComputer(string host)
    {
        host = host.Trim('[', ']');
        if (System.Net.IPAddress.TryParse(host, out var ip)) return System.Net.IPAddress.IsLoopback(ip);
        return LocalNames.Value.Contains(host) || LocalNames.Value.Contains(host.Split('.')[0]);
    }

    /// <summary>
    /// Trusts a refused server certificate: it moves to the trusted ones, never over another
    /// certificate of the same file name. Already trusted, only the refused copy goes.
    /// </summary>
    public static StoredCertificate Trust(StoredCertificate refused, string? pkiRoot = null)
    {
        if (refused.Place != CertificatePlace.Rejected) throw new InvalidOperationException("Only a refused certificate can be trusted.");
        if (refused.IsAuthority) throw new InvalidOperationException("An issuer is not trusted as a server: that would trust every server it issued a certificate.");
        var root = pkiRoot ?? DefaultPkiRoot;
        var trusted = Path.Combine(root, "trusted", "certs");
        Directory.CreateDirectory(trusted);
        var kept = List(root).FirstOrDefault(c => c.Place == CertificatePlace.Trusted && c.Info.Thumbprint == refused.Info.Thumbprint);
        var target = kept?.File ?? Free(Path.Combine(trusted, Path.GetFileName(refused.File)));
        if (kept == null) System.IO.File.Copy(refused.File, target);
        foreach (var file in refused.Files) System.IO.File.Delete(file);
        return refused with { Place = CertificatePlace.Trusted, File = target, Files = [target] };
    }

    /// <summary>The path, or with " (2)", " (3)" … before the extension when a file is there.</summary>
    private static string Free(string path)
    {
        var candidate = path;
        for (var n = 2; System.IO.File.Exists(candidate); n++)
            candidate = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
        return candidate;
    }

    /// <summary>
    /// Removes a trusted or refused server certificate, every file of its place that holds it.
    /// A server whose certificate is no longer trusted is asked about again at its next
    /// connection. The own certificate is never removed here.
    /// </summary>
    public static void Remove(StoredCertificate certificate)
    {
        if (certificate.Place == CertificatePlace.Own) throw new InvalidOperationException("The client's own certificate is not removed here.");
        foreach (var file in certificate.Files) System.IO.File.Delete(file);
    }

    /// <summary>Deletes the refused copies of a certificate just trusted (the stack writes one when it first refuses it).</summary>
    public static void ForgetRefused(byte[] certificate, string? pkiRoot = null)
    {
        string thumbprint;
        try
        {
            using var cert = Opc.Ua.Utils.ParseCertificateBlob(certificate);
            thumbprint = cert.Thumbprint;
        }
        catch (CryptographicException) { return; }
        // The folder itself: the list leaves out a refused copy of a trusted certificate.
        foreach (var file in Files(Path.Combine(pkiRoot ?? DefaultPkiRoot, "rejected", "certs"), null))
            if (Read(CertificatePlace.Rejected, file, null)?.Info.Thumbprint == thumbprint)
                try { System.IO.File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Writes the certificate (only the public part, DER) to <paramref name="path"/>, for a server's administrator to trust.</summary>
    public static void Export(StoredCertificate certificate, string path) =>
        System.IO.File.WriteAllBytes(path, Leaf(certificate.File));

    /// <summary>Whether the certificate is expired, not valid yet, or expires within the days the security check warns about.</summary>
    public static CertificateState State(StoredCertificate certificate, DateTime now)
    {
        now = now.ToUniversalTime();
        var info = certificate.Info;
        if (info.NotAfter < now) return CertificateState.Expired;
        if (info.NotBefore > now) return CertificateState.NotYetValid;
        return info.NotAfter < now.AddDays(SecurityChecker.ExpiryWarningDays) ? CertificateState.ExpiresSoon : CertificateState.Valid;
    }
}

/// <summary>How a certificate stands now.</summary>
public enum CertificateState { Valid, ExpiresSoon, Expired, NotYetValid }
