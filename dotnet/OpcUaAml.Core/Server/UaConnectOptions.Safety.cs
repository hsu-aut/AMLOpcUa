// What a connection may do beyond reading, and what it asks first: the write log it
// keeps, the administrator's policy it obeys, and the question before a connection
// that is neither signed nor encrypted.

using Opc.Ua;

namespace OpcUaAml.Server;

public sealed partial class UaConnectOptions
{
    /// <summary>Where the client logs what it writes, calls and acknowledges; <see cref="WriteAudit.DefaultFolder"/> when null.</summary>
    public string? AuditFolder { get; init; }

    /// <summary>
    /// Locks of the caller's own (a host, a test), added to the policy of this computer, which always holds:
    /// a policy given here cannot loosen the administrator's (<see cref="AdminPolicy.Effective"/>).
    /// </summary>
    public AdminPolicy Policy { get; init; } = AdminPolicy.Open;

    /// <summary>
    /// Asked, with the endpoint's URL, before a session goes over an endpoint without security;
    /// false does not connect (<see cref="UnsecuredDeclinedException"/>). Null: not asked, as for
    /// the practice plant on this computer.
    /// </summary>
    public Func<string, Task<bool>>? ConfirmUnsecured { get; init; }

    /// <summary>
    /// Trust the server certificate with exactly this SHA-256 fingerprint for this connection, as
    /// <see cref="ServerCertificate.Sha256"/> gives it (colons, spaces and case do not matter); it is
    /// not kept. Any other certificate the client does not know is refused as usual.
    /// </summary>
    public string? AcceptCertificateSha256 { get; init; }
}

/// <summary>The user did not want a connection without security.</summary>
public sealed class UnsecuredDeclinedException(string endpointUrl)
    : Exception($"Connecting to '{endpointUrl}' without security was declined.")
{
    public string EndpointUrl { get; } = endpointUrl;
}

public sealed partial class UaClient
{
    /// <summary>
    /// A SHA-256 fingerprint as 64 hex digits in capitals; colons, spaces and dashes left out. Throws
    /// ArgumentException for anything else.
    /// </summary>
    public static string Fingerprint(string text)
    {
        var hex = new string(text.Where(c => c is not (':' or ' ' or '-')).ToArray()).ToUpperInvariant();
        if (hex.Length != 64 || !hex.All(Uri.IsHexDigit))
            throw new ArgumentException($"'{text}' is no SHA-256 fingerprint: 64 hex digits, colons allowed (AB:CD:…).");
        return hex;
    }

    /// <summary>Lets the validator take the one certificate the options pin, when it would refuse it as unknown.</summary>
    private static void Pin(ApplicationConfiguration config, UaConnectOptions options)
    {
        if (options.AcceptCertificateSha256 is not { } pin) return;
        var wanted = Fingerprint(pin);
        config.CertificateValidator.CertificateValidation += (_, e) =>
        {
            if (e.Error.StatusCode.Code is not (StatusCodes.BadCertificateUntrusted or StatusCodes.BadCertificateChainIncomplete)) return;
            if (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(e.Certificate.RawData)) == wanted) e.Accept = true;
        };
    }

    /// <summary>
    /// Before a session over an endpoint without security: refused when the administrator locked
    /// such connections to other computers, else asked when the caller wants that.
    /// </summary>
    private static async Task CheckUnsecuredAsync(UaConnectOptions options, EndpointDescription endpoint)
    {
        if (endpoint.SecurityMode != MessageSecurityMode.None) return;
        var policy = AdminPolicy.Effective(options.Policy);
        if (!policy.AllowsUnsecured(options.EndpointUrl) || !policy.AllowsUnsecured(endpoint.EndpointUrl ?? options.EndpointUrl))
            policy.Demand(PolicyAction.Insecure);
        var url = endpoint.EndpointUrl ?? options.EndpointUrl;
        if (options.ConfirmUnsecured != null && !await options.ConfirmUnsecured(url).ConfigureAwait(false))
            throw new UnsecuredDeclinedException(url);
    }
}
