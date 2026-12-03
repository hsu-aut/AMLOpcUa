// What is wrong with a server's certificate, said plainly (industry round P2b). The stack
// reports a chain of statuses; the plugin showed "not trusted" for a CA-signed certificate
// whose issuer was missing, and after it was trusted "the server did not accept this
// computer's certificate", which was not the case. Trusting the server's certificate helps
// only when that is all that is wrong; a wrong clock, a missing issuer or revocation list,
// another host or a revoked certificate need something else, and the text says what.

using Opc.Ua;

namespace OpcUaAml.Server;

/// <summary>What is wrong with a server's certificate, beyond its not being trusted yet.</summary>
public enum CertificateProblem
{
    None,

    /// <summary>Not valid now: the PLC's clock (or this computer's) is wrong, or the certificate expired.</summary>
    TimeInvalid,

    /// <summary>Signed by a CA whose certificate this computer lacks.</summary>
    IssuerMissing,

    /// <summary>Signed by a CA whose revocation list (CRL) this computer lacks.</summary>
    RevocationListMissing,

    /// <summary>Made for another host than the one connected to.</summary>
    HostNameInvalid,

    /// <summary>Revoked by its issuer.</summary>
    Revoked,

    /// <summary>Another problem of the certificate (its use, its application URI, its encoding).</summary>
    Invalid,
}

public static class CertificateProblems
{
    /// <summary>The statuses of the stack's certificate checks, anywhere in an exception and its results.</summary>
    internal static IReadOnlyList<StatusCode> Statuses(Exception ex)
    {
        var found = new List<StatusCode>();
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            if (e is not ServiceResultException s) continue;
            for (ServiceResult? r = s.Result; r != null; r = r.InnerResult)
                if (IsCertificate(r.StatusCode) && !found.Contains(r.StatusCode)) found.Add(r.StatusCode);
        }
        return found;
    }

    /// <summary>
    /// Whether the statuses may be a server's about this computer's certificate: not trusted, not valid now or revoked are
    /// what a server says of a client's; a missing issuer, revocation list or another host are this client's findings about
    /// the server's (final review, M3).
    /// </summary>
    internal static bool MayBeAboutOurs(IReadOnlyList<StatusCode> statuses) =>
        statuses.Count > 0 && statuses.All(s => s.Code is StatusCodes.BadCertificateUntrusted or StatusCodes.BadCertificateTimeInvalid or StatusCodes.BadCertificateRevoked);

    private static bool IsCertificate(StatusCode code) =>
        (StatusCode.LookupSymbolicId(code.Code) ?? "").StartsWith("BadCertificate", StringComparison.Ordinal);

    /// <summary>
    /// The problem that trusting the certificate would not solve, from the statuses the stack gave; None when
    /// not being trusted is all (or no certificate status came).
    /// </summary>
    public static CertificateProblem Of(IReadOnlyList<StatusCode> statuses)
    {
        bool Has(params uint[] codes) => statuses.Any(s => codes.Contains(s.Code));
        if (Has(StatusCodes.BadCertificateTimeInvalid, StatusCodes.BadCertificateIssuerTimeInvalid)) return CertificateProblem.TimeInvalid;
        if (Has(StatusCodes.BadCertificateChainIncomplete)) return CertificateProblem.IssuerMissing;
        if (Has(StatusCodes.BadCertificateRevoked, StatusCodes.BadCertificateIssuerRevoked)) return CertificateProblem.Revoked;
        if (Has(StatusCodes.BadCertificateRevocationUnknown, StatusCodes.BadCertificateIssuerRevocationUnknown)) return CertificateProblem.RevocationListMissing;
        if (Has(StatusCodes.BadCertificateHostNameInvalid)) return CertificateProblem.HostNameInvalid;
        if (statuses.Any(s => s.Code != StatusCodes.BadCertificateUntrusted)) return CertificateProblem.Invalid;
        return CertificateProblem.None;
    }

    /// <summary>What to tell, in English (the plugin says the same in its language).</summary>
    public static string Text(CertificateProblem problem, string endpointUrl, ServerCertificate? certificate, string pkiRoot, DateTime nowUtc)
    {
        var issuer = certificate?.Issuer ?? "its issuer";
        return problem switch
        {
            CertificateProblem.TimeInvalid =>
                $"The certificate of {endpointUrl} is not valid now ({Validity(certificate)}; now is {nowUtc:yyyy-MM-dd HH:mm} UTC). " +
                "Check the clock of the PLC and of this computer: a PLC whose clock was not set makes its certificate in the past or the future. " +
                "If both clocks are right, the certificate has expired: make the PLC a new one. Trusting it does not help.",
            CertificateProblem.IssuerMissing =>
                $"The certificate of {endpointUrl} is issued by '{issuer}', whose certificate this computer lacks. " +
                $"Copy the issuer's certificate (the CA of the plant) into '{Path.Combine(pkiRoot, "issuer", "certs")}' and its revocation list into " +
                $"'{Path.Combine(pkiRoot, "issuer", "crl")}'. Trusting the server's certificate alone does not help.",
            CertificateProblem.RevocationListMissing =>
                $"The certificate of {endpointUrl} is issued by '{issuer}', whose revocation list (CRL) this computer lacks, so it cannot tell whether " +
                $"the certificate was revoked. Copy the CA's revocation list into '{Path.Combine(pkiRoot, "issuer", "crl")}' " +
                $"(into '{Path.Combine(pkiRoot, "trusted", "crl")}' where the CA is trusted).",
            CertificateProblem.HostNameInvalid =>
                $"The certificate of {endpointUrl} was made for another host than {Host(endpointUrl)}. Connect by a name or address the " +
                "certificate names, or make the PLC a certificate for this address.",
            CertificateProblem.Revoked =>
                $"The certificate of {endpointUrl} was revoked by '{issuer}'. Ask the plant's administrator for the PLC's new certificate.",
            CertificateProblem.Invalid =>
                $"The certificate of {endpointUrl} cannot be used for this connection. Check it under Check security, or make the PLC a new one.",
            _ => $"The server certificate of '{endpointUrl}' is not trusted.",
        };
    }

    private static string Validity(ServerCertificate? certificate) =>
        certificate == null ? "its validity unknown"
        : $"valid from {certificate.NotBefore.ToUniversalTime():yyyy-MM-dd} to {certificate.NotAfter.ToUniversalTime():yyyy-MM-dd}";

    private static string Host(string endpointUrl) => Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri) ? uri.Host : endpointUrl;
}
