// What a connection may do beyond reading, and what it asks first: the write log it
// keeps, the administrator's policy it obeys, and the question before a connection
// that is neither signed nor encrypted.

using Opc.Ua;

namespace OpcUaAml.Server;

public sealed partial class UaConnectOptions
{
    /// <summary>Where the client logs what it writes, calls and acknowledges; <see cref="WriteAudit.DefaultFolder"/> when null.</summary>
    public string? AuditFolder { get; init; }

    /// <summary>What the administrator allows; the policy of this computer by default.</summary>
    public AdminPolicy Policy { get; init; } = AdminPolicy.Machine;

    /// <summary>
    /// Asked, with the endpoint's URL, before a session goes over an endpoint without security;
    /// false does not connect (<see cref="UnsecuredDeclinedException"/>). Null: not asked, as for
    /// the practice plant on this computer.
    /// </summary>
    public Func<string, Task<bool>>? ConfirmUnsecured { get; init; }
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
    /// Before a session over an endpoint without security: refused when the administrator locked
    /// such connections to other computers, else asked when the caller wants that.
    /// </summary>
    private static async Task CheckUnsecuredAsync(UaConnectOptions options, EndpointDescription endpoint)
    {
        if (endpoint.SecurityMode != MessageSecurityMode.None) return;
        if (!options.Policy.AllowsUnsecured(options.EndpointUrl) || !options.Policy.AllowsUnsecured(endpoint.EndpointUrl ?? options.EndpointUrl))
            options.Policy.Demand(PolicyAction.Insecure);
        var url = endpoint.EndpointUrl ?? options.EndpointUrl;
        if (options.ConfirmUnsecured != null && !await options.ConfirmUnsecured(url).ConfigureAwait(false))
            throw new UnsecuredDeclinedException(url);
    }
}
