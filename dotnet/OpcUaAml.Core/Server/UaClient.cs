// A small OPC UA client for what engineering needs from a running server:
// connect, browse the address space, read values and the namespace table.
//
// Wraps the OPC Foundation .NET Standard stack. Addresses cross this boundary
// as UaNodeAddress (namespace URI, never an index), so nothing above this
// class depends on a session's namespace table.

using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;
using OpcUaAml.Addressing;

namespace OpcUaAml.Server;

public sealed partial class UaConnectOptions
{
    public required string EndpointUrl { get; init; }

    /// <summary>
    /// Connect secured (Sign or SignAndEncrypt) only; a server that offers no
    /// secured endpoint is refused rather than used unsecured. Off: the
    /// unsecured endpoint is taken, and a user name is refused, since its
    /// password would travel in clear text.
    /// </summary>
    public bool UseSecurity { get; init; } = true;

    /// <summary>Anonymous when null.</summary>
    public string? UserName { get; init; }
    public string? Password { get; init; }

    /// <summary>
    /// Trust a server certificate the client has not seen before. Off by
    /// default: the first connection to an unknown server then fails with a
    /// message naming the certificate, and the caller decides.
    /// </summary>
    public bool AcceptUntrustedServerCertificates { get; init; }

    /// <summary>Where the client keeps its own certificate and the trust lists.</summary>
    public string PkiRoot { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "pki");

    public int OperationTimeoutMs { get; init; } = 15000;

    /// <summary>How often the client asks whether the server is there; a lost connection shows within about twice this.</summary>
    public int KeepAliveIntervalMs { get; init; } = 5000;

    /// <summary>How long the server keeps the session of a client it does not hear from.</summary>
    public int SessionTimeoutMs { get; init; } = 60000;

    /// <summary>
    /// The wait before the first attempt to restore a lost connection; it doubles after each
    /// that fails, up to <see cref="MaxReconnectPeriodMs"/>. The attempts go on until the
    /// client is disposed.
    /// </summary>
    public int ReconnectPeriodMs { get; init; } = 1000;
    public int MaxReconnectPeriodMs { get; init; } = 30000;

    /// <summary>
    /// How long the server keeps a subscription it sends nothing for (no one asks): null
    /// for a hundred publishing intervals (50 s for a watch at 500 ms). Shorter for tests.
    /// </summary>
    public int? SubscriptionLifetimeMs { get; init; }

    /// <summary>
    /// How often, while connected, nodes the server refused to watch (a node a download removed,
    /// a namespace an online change has not added yet) are asked for again.
    /// </summary>
    public int RefusedRecheckMs { get; init; } = 30000;
}

public sealed class UaConnectionException : Exception
{
    public UaConnectionException(string message, Exception? inner = null) : base(message, inner) { }

    /// <summary>The server's certificate, when the connection failed because it is not trusted.</summary>
    public ServerCertificate? UntrustedCertificate { get; init; }

    /// <summary>The request was not sent: the connection is lost and being restored.</summary>
    public bool Reconnecting { get; init; }

    /// <summary>The server refused this computer's certificate (its status about it), not the other way round.</summary>
    public bool ClientRefused { get; init; }

    /// <summary>Security was asked for and the server offers only endpoints without it (editor campaign 06).</summary>
    public bool NoSecuredEndpoint { get; init; }

    /// <summary>The request was not sent: the connection was refused for good when it was to be restored.</summary>
    public UaRefusal Refusal { get; init; }

    /// <summary>What is wrong with the server's certificate beyond its not being trusted: trusting it would not help (P2b).</summary>
    public CertificateProblem CertificateProblem { get; init; }

    /// <summary>The server's certificate, where <see cref="CertificateProblem"/> is about it.</summary>
    public ServerCertificate? ProblemCertificate { get; init; }

    /// <summary>
    /// The hosts the server's certificate names, where none is the host connected to (a certificate offered for trust
    /// that was made for another host): to be said beside the question whether to trust it. Null where it fits.
    /// </summary>
    public string? CertificateHostNames { get; init; }
}

/// <summary>A server's certificate, as the user checks it before trusting it.</summary>
public sealed record ServerCertificate(string Subject, string Issuer, string Sha256, DateTime NotBefore, DateTime NotAfter, byte[] Raw)
{
    public static ServerCertificate From(byte[] raw)
    {
        using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(raw);
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw));
        return new ServerCertificate(cert.Subject, cert.Issuer, string.Join(":", sha.Chunk(2).Select(c => new string(c))),
            cert.NotBefore, cert.NotAfter, raw);
    }
}

/// <summary>A node found while browsing.</summary>
public sealed record UaBrowseItem(
    UaNodeAddress Address,
    string BrowseName,
    string DisplayName,
    string NodeClass,
    UaNodeAddress? TypeDefinition,
    string ReferenceType)
{
    /// <summary>The namespace index of the BrowseName in the session's table.</summary>
    public ushort BrowseNameIndex { get; init; }
}

/// <summary>What a status says of its value (OPC 10000-4 7.39): good, usable with care, or none to use.</summary>
public enum UaQuality { Good, Uncertain, Bad }

/// <summary>The value of a variable as read, with its status.</summary>
public sealed record UaReadResult(UaNodeAddress Address, object? Value, string? DataType, bool Good, string Status)
{
    private readonly UaQuality? _quality;

    /// <summary>The value as AML stores it: invariant culture, arrays space separated.</summary>
    public string? ValueText => ValueFormatting.ToAml(Value);

    /// <summary>
    /// Good, Uncertain (a value, to be used with care: a sensor out of its range, the last usable
    /// value) or Bad (no value to use). Taken from <see cref="Status"/> where not given.
    /// UncertainInitialValue counts as Bad: the server has not measured yet, and the value it
    /// gives (often 0 at its start) is none (review 2026-12-04, I5).
    /// </summary>
    public UaQuality Quality
    {
        get => _quality ?? (Good ? UaQuality.Good
            : Status == "UncertainInitialValue" ? UaQuality.Bad
            : Status.StartsWith("Uncertain", StringComparison.Ordinal) ? UaQuality.Uncertain : UaQuality.Bad);
        init => _quality = value;
    }

    /// <summary>When the source (the PLC, the sensor) gave the value, UTC; null where the server does not say.</summary>
    public DateTime? SourceTimestamp { get; init; }

    /// <summary>When the server had the value, UTC; null where it does not say.</summary>
    public DateTime? ServerTimestamp { get; init; }
}

public sealed partial class UaClient : IAsyncDisposable
{
    /// <summary>The session now: another one after a reconnect that needed a new session.</summary>
    private volatile ISession _session;

    private readonly UaConnectOptions _options;

    /// <summary>For tests: a client over a session given, such as one that fails as a server may.</summary>
    internal static UaClient Over(ISession session, string endpointUrl) => new(session, endpointUrl, "", new UaConnectOptions { EndpointUrl = endpointUrl });

    private UaClient(ISession session, string endpointUrl, string securityMode, UaConnectOptions options)
    {
        _session = session;
        _options = options;
        EndpointUrl = endpointUrl;
        SecurityMode = securityMode;
        StartFollowing(session, options);
    }

    public string EndpointUrl { get; }
    public string SecurityMode { get; }

    /// <summary>The user the session was opened as; null for anonymous. The password is not kept.</summary>
    public string? UserName { get; private init; }

    /// <summary>Whether the connection is secured (signed, or signed and encrypted).</summary>
    public bool Secured { get; private init; }

    /// <summary>The message security mode alone (None, Sign, SignAndEncrypt) and the policy's name (Basic256Sha256 …).</summary>
    public string ChannelMode { get; private init; } = "";
    public string SecurityPolicy { get; private init; } = "";

    /// <summary>More references of one node than any real server has: a server that sends more is not answered further.</summary>
    public const int MaxReferencesPerNode = 100000;

    /// <summary>The session now, for the classes of this library that need more than browsing and reading.</summary>
    internal ISession Session => _session;

    /// <summary>The server's namespace table, as read when connecting and again after each reconnect.</summary>
    public IReadOnlyList<string> NamespaceTable => _session.NamespaceUris.ToArray();

    /// <summary>The server's ApplicationUri (ServerArray[0]).</summary>
    public string? ServerUri => _session.ServerUris.Count > 0 ? _session.ServerUris.GetString(0) : null;

    /// <summary>
    /// Whether bindings that name no server (no ServerInstanceUri, a BPR data variable without
    /// a data source) are this client's: yes while it is the only connection; with several,
    /// such a binding belongs to none, so no value is read twice or written to the wrong plant.
    /// </summary>
    public bool TakesUnnamedBindings { get; set; } = true;

    /// <summary>
    /// Whether bindings that name this client's server by its ApplicationUri are this client's: yes, unless
    /// another server connected earlier calls itself the same (serial machines from one TIA Portal project).
    /// Bindings cannot tell the two apart; only the first connected takes them, so no value is read twice
    /// or written to the other machine (industry round P2b).
    /// </summary>
    public bool TakesBindingsNamingItsServer { get; set; } = true;

    /// <summary>Whether a binding naming <paramref name="serverUri"/> (or none) is one of this client's server.</summary>
    public bool Serves(string? serverUri) =>
        serverUri == null ? TakesUnnamedBindings
        : ServerUri == null || (OwnApplicationUris.Same(serverUri, ServerUri) && TakesBindingsNamingItsServer);

    /// <summary>
    /// The SHA-256 of the server's certificate (hex), also for a connection without security, where the server shows it
    /// on its secured endpoints only; null where it shows none. Two machines of a series may share an ApplicationUri;
    /// their certificates tell them apart.
    /// </summary>
    public string? ServerCertificateSha256 { get; private init; }

    /// <summary>
    /// The hosts the server's certificate names, where none is the host connected to (a secured connection to a
    /// certificate trusted before, or pinned): the stack does not refuse it, so it is said at every connect. Null where it fits.
    /// </summary>
    public string? CertificateHostNames { get; private init; }

    public static async Task<UaClient> ConnectAsync(UaConnectOptions options, CancellationToken ct = default)
    {
        OpcUaStack.UseOwnTypes();
        ApplicationConfiguration config;
        try
        {
            config = await CreateConfigurationAsync(options, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new UaConnectionException($"The client's certificate in '{options.PkiRoot}' could not be set up: {ex.Message}", ex);
        }
        EndpointDescription endpoint;
        try
        {
            endpoint = await CoreClientUtils.SelectEndpointAsync(config, options.EndpointUrl, options.UseSecurity,
                options.OperationTimeoutMs, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new UaConnectionException($"No endpoint at '{options.EndpointUrl}': {ex.Message}", ex);
        }
        if (options.UseSecurity && endpoint.SecurityMode == MessageSecurityMode.None)
            throw new UaConnectionException($"'{options.EndpointUrl}' offers no secured endpoint. Switch security off to connect unsecured.")
            {
                NoSecuredEndpoint = true,
            };
        if (!options.UseSecurity && endpoint.SecurityMode == MessageSecurityMode.None && options.UserName != null)
            throw new UaConnectionException("A user name over an unsecured connection would send its password in clear text. Switch security on, or connect anonymously.");
        await CheckUnsecuredAsync(options, endpoint).ConfigureAwait(false);
        var shownAtStart = endpoint.ServerCertificate is { Length: > 0 } offered ? ServerCertificate.From(offered) : null;
        // The stack's client does not refuse a certificate made for another host. Accepted without asking (--accept),
        // such a certificate could be anyone's at that address: it is refused then; a person asked is told; one trusted
        // or pinned before is used, and said at every connect (industry round P2b).
        var otherHosts = endpoint.SecurityMode == MessageSecurityMode.None ? null : CertificateHosts.Other(endpoint.ServerCertificate, options.EndpointUrl);
        if (otherHosts != null && options.AcceptUntrustedServerCertificates && !CertificateHosts.Consented(endpoint.ServerCertificate!, options))
            throw new UaConnectionException(
                CertificateProblems.Text(CertificateProblem.HostNameInvalid, options.EndpointUrl, shownAtStart, options.PkiRoot, DateTime.UtcNow) +
                $" It names {otherHosts}. Such a certificate is not accepted without asking: trust it after comparing its fingerprint, or pin it by its SHA-256.")
            {
                CertificateProblem = CertificateProblem.HostNameInvalid, ProblemCertificate = shownAtStart, CertificateHostNames = otherHosts,
            };

        var configured = new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(config));
        IUserIdentity identity = options.UserName == null
            ? new UserIdentity(new AnonymousIdentityToken())
            : new UserIdentity(options.UserName, System.Text.Encoding.UTF8.GetBytes(options.Password ?? ""));
        try
        {
            var session = await new DefaultSessionFactory().CreateAsync(config, configured, false, "AMLOpcUa",
                (uint)options.SessionTimeoutMs, identity, null, ct).ConfigureAwait(false);
            var certificate = endpoint.ServerCertificate is { Length: > 0 } shownRaw ? shownRaw
                : await SecuredCertificateAsync(config, options, ct).ConfigureAwait(false);
            return new UaClient(session, options.EndpointUrl, $"{endpoint.SecurityMode} {SecurityPolicies.GetDisplayName(endpoint.SecurityPolicyUri)}", options)
            {
                ServerCertificateSha256 = Thumbprint(certificate),
                CertificateHostNames = otherHosts,
                UserName = options.UserName,
                Secured = endpoint.SecurityMode != MessageSecurityMode.None,
                ChannelMode = endpoint.SecurityMode.ToString(),
                SecurityPolicy = SecurityPolicies.GetDisplayName(endpoint.SecurityPolicyUri) ?? "",
                Policy = AdminPolicy.Effective(options.Policy),
                Audit = new WriteAudit(options.AuditFolder ?? WriteAudit.DefaultFolder),
            };
        }
        catch (ServiceResultException ex) when (CertificateProblems.Statuses(ex) is { Count: > 0 } statuses)
        {
            var shown = endpoint.ServerCertificate is { Length: > 0 } raw ? ServerCertificate.From(raw) : null;
            // The server's certificate passes here: the status is the server's, about this computer's certificate (M10).
            if (CertificateProblems.MayBeAboutOurs(statuses) && await RefusedOursAsync(config, endpoint.ServerCertificate).ConfigureAwait(false))
                throw new UaConnectionException(
                    $"The server at '{options.EndpointUrl}' did not accept this computer's certificate " +
                    $"({string.Join(", ", statuses.Select(s => Symbol(s)))}). Its administrator has to trust it; it is in " +
                    $"'{Path.Combine(options.PkiRoot, "own", "certs")}'. Where it was refused as not valid now, check this computer's clock.", ex)
                {
                    ClientRefused = true,
                };
            // A wrong clock, a missing issuer or revocation list: trusting the certificate would not help, so it is not
            // offered; the text says what does (P2b: a CA-signed certificate was "not trusted", and once trusted the
            // failure was taken for the server refusing this computer's certificate).
            if (CertificateProblems.Of(statuses) is var problem and not CertificateProblem.None)
                throw new UaConnectionException(CertificateProblems.Text(problem, options.EndpointUrl, shown, options.PkiRoot, DateTime.UtcNow), ex)
                {
                    CertificateProblem = problem, ProblemCertificate = shown,
                };
            throw new UaConnectionException(
                $"The server certificate of '{options.EndpointUrl}' is not trusted. Trust it, or copy it into " +
                $"'{Path.Combine(options.PkiRoot, "trusted", "certs")}'." + (otherHosts == null ? "" : $" It was made for another host: it names {otherHosts}."), ex)
            {
                UntrustedCertificate = shown, CertificateHostNames = otherHosts,
            };
        }
        catch (Exception ex)
        {
            throw new UaConnectionException($"Connecting to '{options.EndpointUrl}' failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Whether a certificate status a connect failed with is the server's refusal of this computer's certificate: the
    /// server's own certificate passes this client's checks (review of P2b, M10). A PLC answers CreateSession or
    /// ActivateSession with BadCertificateUntrusted, or BadCertificateTimeInvalid for an expired client certificate, in
    /// the same words as the client's own check of the PLC's certificate gives.
    /// </summary>
    internal static async Task<bool> RefusedOursAsync(ApplicationConfiguration config, byte[]? serverCertificate)
    {
        if (serverCertificate is not { Length: > 0 }) return false;
        try
        {
            using var certificate = Utils.ParseCertificateBlob(serverCertificate);
            await config.CertificateValidator.ValidateAsync(certificate, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (ServiceResultException)
        {
            return false;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    /// <summary>The certificate a server shows on its secured endpoints, for a connection without security; null where it has none.</summary>
    private static async Task<byte[]?> SecuredCertificateAsync(ApplicationConfiguration config, UaConnectOptions options, CancellationToken ct)
    {
        try
        {
            var secured = await CoreClientUtils.SelectEndpointAsync(config, options.EndpointUrl, true, options.OperationTimeoutMs, ct).ConfigureAwait(false);
            return secured.ServerCertificate is { Length: > 0 } raw ? raw : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Trusts exactly this server certificate from now on: it is added to the
    /// client's trusted certificates, so later connections check it again.
    /// </summary>
    public static void TrustServer(ServerCertificate certificate, string? pkiRoot = null)
    {
        var folder = Path.Combine(pkiRoot ?? new UaConnectOptions { EndpointUrl = "" }.PkiRoot, "trusted", "certs");
        Directory.CreateDirectory(folder);
        var name = new string(certificate.Subject.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '.' ? c : '_').ToArray()).Trim();
        File.WriteAllBytes(Path.Combine(folder, $"{name} [{certificate.Sha256.Replace(":", "")[..16]}].der"), certificate.Raw);
        // The stack kept a copy when it refused it; trusted now, it is no refused server any more.
        // (The stack writes that copy in the background, so one may still come later; the list
        // of certificates leaves out a refused copy of a trusted certificate.)
        ClientCertificates.ForgetRefused(certificate.Raw, pkiRoot);
    }

    internal static async Task<ApplicationConfiguration> CreateConfigurationAsync(UaConnectOptions options, CancellationToken ct)
    {
        var app = new ApplicationInstance
        {
            ApplicationName = "AMLOpcUa",
            ApplicationType = ApplicationType.Client,
        };
        // A certificate kept from earlier goes on with the ApplicationUri it names, an earlier
        // build's with the computer's name included: servers may trust exactly that one.
        // The stack refuses a certificate whose ApplicationUri differs from the configured one.
        const string subject = "CN=AMLOpcUa, O=AMLOpcUa";
        var uri = OwnApplicationUris.KeptClientUri(options.PkiRoot, subject) ?? OwnApplicationUris.Client;
        var config = await app.Build(uri, "uri:hsu-aut:AMLOpcUa")
            .AsClient()
            .AddSecurityConfiguration(subject, options.PkiRoot)
            .SetAutoAcceptUntrustedCertificates(options.AcceptUntrustedServerCertificates)
            .CreateAsync(ct).ConfigureAwait(false);
        config.ClientConfiguration.DefaultSessionTimeout = options.SessionTimeoutMs;
        // The pin is the configuration's: a session the stack makes anew for a reconnect has it too.
        Pin(config, options);
        config.TransportQuotas.OperationTimeout = options.OperationTimeoutMs;
        // One that does not fit is the client's own: a new one is made, with no computer's name.
        await OwnCertificate.EnsureAsync(app, subject, options.PkiRoot, ct, OwnApplicationUris.Client).ConfigureAwait(false);
        return config;
    }

    /// <summary>
    /// The children of a node along hierarchical references (the Objects
    /// folder when <paramref name="node"/> is null).
    /// </summary>
    public Task<IReadOnlyList<UaBrowseItem>> BrowseAsync(UaNodeAddress? node = null, CancellationToken ct = default) =>
        BrowseAsync(node, null, ct);

    /// <summary>
    /// The children of a node along hierarchical references, restricted to the
    /// references of a View when <paramref name="view"/> is given.
    /// </summary>
    public Task<IReadOnlyList<UaBrowseItem>> BrowseAsync(UaNodeAddress? node, UaNodeAddress? view, CancellationToken ct = default) =>
        BrowseCoreAsync(node == null ? ObjectIds.ObjectsFolder : ToNodeId(node), BrowseDirection.Forward,
            NodeClass.Object | NodeClass.Variable | NodeClass.Method, view, ct);

    /// <summary>The Views of the server (the Views folder's children).</summary>
    public Task<IReadOnlyList<UaBrowseItem>> ViewsAsync(CancellationToken ct = default) =>
        BrowseCoreAsync(ObjectIds.ViewsFolder, BrowseDirection.Forward, NodeClass.View, null, ct);

    /// <summary>The node itself: names, NodeClass and type definition.</summary>
    public async Task<UaBrowseItem> DescribeAsync(UaNodeAddress node, CancellationToken ct = default)
    {
        var id = ToNodeId(node);
        var request = new ReadValueIdCollection(new[] { Attributes.BrowseName, Attributes.DisplayName, Attributes.NodeClass }
            .Select(a => new ReadValueId { NodeId = id, AttributeId = a }));
        var response = await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, request, ct).ConfigureAwait(false);
        if (StatusCode.IsBad(response.Results[2].StatusCode))
            throw new UaConnectionException($"The server has no node {node}.");
        var type = (await BrowseCoreAsync(id, BrowseDirection.Forward, NodeClass.Unspecified, null, ct, ReferenceTypeIds.HasTypeDefinition)
            .ConfigureAwait(false)).FirstOrDefault();
        var nodeClass = (NodeClass)(int)response.Results[2].Value;
        return new UaBrowseItem(node with { ServerUri = null }, (response.Results[0].Value as QualifiedName)?.Name ?? node.Identifier,
            (response.Results[1].Value as LocalizedText)?.Text ?? node.Identifier, nodeClass.ToString(), type?.Address, "");
    }

    /// <summary>
    /// The nodes from the Objects or Views folder down to <paramref name="node"/>,
    /// both included, along the hierarchical references a node is held by.
    /// A node that no hierarchical reference leads to is its own path.
    /// </summary>
    public async Task<IReadOnlyList<UaBrowseItem>> PathAsync(UaNodeAddress node, CancellationToken ct = default)
    {
        var self = await DescribeAsync(node, ct).ConfigureAwait(false);
        var path = new List<UaBrowseItem> { self };
        var seen = new HashSet<UaNodeAddress> { self.Address };
        var roots = new[] { FromExpanded(ObjectIds.ObjectsFolder), FromExpanded(ObjectIds.ViewsFolder) };
        var current = self;
        for (var i = 0; i < 64 && !roots.Contains(current.Address); i++)
        {
            var holders = await BrowseCoreAsync(ToNodeId(current.Address), BrowseDirection.Inverse,
                NodeClass.Object | NodeClass.Variable | NodeClass.View, null, ct).ConfigureAwait(false);
            var holder = holders.Where(h => h.ReferenceType != "HasSubtype" && !seen.Contains(h.Address))
                .OrderBy(h => Array.IndexOf(PreferredHolders, h.ReferenceType) is var p && p >= 0 ? p : PreferredHolders.Length)
                .FirstOrDefault();
            if (holder == null) break;
            // The reference that holds a node is named on the node, as a browse from its holder would name it.
            path[0] = path[0] with { ReferenceType = holder.ReferenceType };
            path.Insert(0, holder with { ReferenceType = "" });
            seen.Add(holder.Address);
            current = holder;
        }
        return path;
    }

    private static readonly string[] PreferredHolders = { "HasComponent", "HasOrderedComponent", "Organizes", "HasProperty" };

    /// <summary>A type and its subtypes.</summary>
    public async Task<IReadOnlySet<UaNodeAddress>> SubtypesAsync(UaNodeAddress type, CancellationToken ct = default)
    {
        var result = new HashSet<UaNodeAddress> { type with { ServerUri = null } };
        var frontier = new List<UaNodeAddress> { type };
        while (frontier.Count > 0)
        {
            var next = new List<UaNodeAddress>();
            foreach (var t in frontier)
            {
                var subtypes = await BrowseCoreAsync(ToNodeId(t), BrowseDirection.Forward, NodeClass.Unspecified, null, ct,
                    ReferenceTypeIds.HasSubtype).ConfigureAwait(false);
                next.AddRange(subtypes.Select(s => s.Address).Where(result.Add));
            }
            frontier = next;
        }
        return result;
    }

    /// <summary>
    /// The ObjectTypes and VariableTypes of the server, found along HasSubtype
    /// from BaseObjectType and BaseVariableType.
    /// </summary>
    public async Task<IReadOnlyList<UaBrowseItem>> TypesAsync(int maxTypes = 50000, CancellationToken ct = default)
    {
        var result = new List<UaBrowseItem>();
        // A server may, by mistake or on purpose, make HasSubtype run in a circle.
        var seen = new HashSet<UaNodeAddress>();
        foreach (var root in new[] { ObjectTypeIds.BaseObjectType, VariableTypeIds.BaseVariableType })
        {
            var frontier = new List<NodeId> { root };
            while (frontier.Count > 0 && result.Count < maxTypes)
            {
                var next = new List<NodeId>();
                foreach (var t in frontier)
                {
                    var subtypes = await BrowseCoreAsync(t, BrowseDirection.Forward, NodeClass.ObjectType | NodeClass.VariableType, null, ct,
                        ReferenceTypeIds.HasSubtype).ConfigureAwait(false);
                    foreach (var s in subtypes.Where(s => seen.Add(s.Address)))
                    {
                        result.Add(s);
                        next.Add(ToNodeId(s.Address));
                    }
                }
                frontier = next;
            }
        }
        return result;
    }

    /// <summary>
    /// Objects and variables below <paramref name="start"/> whose type is one of
    /// <paramref name="types"/>; below a match the search does not go on, the
    /// match's subtree belongs to it. The Server object is not searched.
    /// </summary>
    public async Task<IReadOnlyList<UaBrowseItem>> InstancesOfAsync(UaNodeAddress start, IReadOnlySet<UaNodeAddress> types,
        int maxNodes = 20000, CancellationToken ct = default)
    {
        var result = new List<UaBrowseItem>();
        var server = FromExpanded(ObjectIds.Server);
        var seen = new HashSet<UaNodeAddress> { start with { ServerUri = null } };
        var frontier = new List<UaNodeAddress> { start };
        while (frontier.Count > 0 && seen.Count < maxNodes)
        {
            var next = new List<UaNodeAddress>();
            foreach (var node in frontier)
            {
                if (seen.Count >= maxNodes) break;
                foreach (var child in await BrowseAsync(node, ct).ConfigureAwait(false))
                {
                    if (child.NodeClass == "Method" || child.Address == server || !seen.Add(child.Address)) continue;
                    if (child.TypeDefinition != null && types.Contains(child.TypeDefinition)) result.Add(child);
                    else next.Add(child.Address);
                }
            }
            frontier = next;
        }
        return result;
    }

    private async Task<IReadOnlyList<UaBrowseItem>> BrowseCoreAsync(NodeId start, BrowseDirection direction, NodeClass classes,
        UaNodeAddress? view, CancellationToken ct, NodeId? referenceType = null)
    {
        var browser = new BrowseDescription
        {
            NodeId = start,
            BrowseDirection = direction,
            ReferenceTypeId = referenceType ?? ReferenceTypeIds.HierarchicalReferences,
            IncludeSubtypes = true,
            NodeClassMask = (uint)classes,
            ResultMask = (uint)BrowseResultMask.All,
        };
        var viewDescription = view == null ? null : new ViewDescription { ViewId = ToNodeId(view) };
        var items = new List<UaBrowseItem>();
        var seen = new Dictionary<UaNodeAddress, int>();
        Add(await BrowseAllAsync(() => Online, viewDescription, browser, start.ToString(), ct, gate: BrowseGate).ConfigureAwait(false));
        return items;

        void Add(IEnumerable<ReferenceDescription> refs)
        {
            foreach (var r in refs)
            {
                // Another server's node, or one in a namespace the server's own table lacks.
                if (r.NodeId.ServerIndex != 0 || ExpandedNodeId.ToNodeId(r.NodeId, _session.NamespaceUris) == null) continue;
                var item = new UaBrowseItem(
                    FromExpanded(r.NodeId),
                    r.BrowseName.Name,
                    r.DisplayName.Text,
                    r.NodeClass.ToString(),
                    r.TypeDefinition != null && !NodeId.IsNull(r.TypeDefinition) ? FromExpanded(r.TypeDefinition) : null,
                    ReferenceName(r.ReferenceTypeId)) { BrowseNameIndex = r.BrowseName.NamespaceIndex };
                // A node reached by several references is one node: a notifier hierarchy
                // puts a HasNotifier beside the HasComponent that holds it, and the node
                // is listed once, by the reference that holds it.
                if (seen.TryGetValue(item.Address, out var at))
                {
                    if (EventReference(items[at].ReferenceType) && !EventReference(item.ReferenceType)) items[at] = item;
                    continue;
                }
                seen[item.Address] = items.Count;
                items.Add(item);
            }
        }
    }

    /// <summary>
    /// Every reference a Browse of one node gives, following its continuation points. A PLC keeps few of them and
    /// drops the oldest when more are asked (an S7-1500 five per session), or lets one expire: the rest of the list is
    /// then lost. The browse is made again once from the start; lost again, the list is said to be cut off rather than
    /// given short (industry round P2b). Used by the client and the server check.
    /// </summary>
    internal static async Task<IReadOnlyList<ReferenceDescription>> BrowseAllAsync(Func<ISession> session, ViewDescription? view,
        BrowseDescription browser, string what, CancellationToken ct, bool refusedIsEmpty = false, SemaphoreSlim? gate = null)
    {
        // A few browses of a session at once: each may hold a continuation point until its list is whole (review of P2b, M8).
        if (gate != null) await gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await BrowseAllUngatedAsync(session, view, browser, what, ct, refusedIsEmpty).ConfigureAwait(false); }
        finally { gate?.Release(); }
    }

    /// <summary>How many browses of one session run at once: an S7-1500 keeps five continuation points per session.</summary>
    internal const int ParallelBrowses = 3;

    /// <summary>The browses of this client: at most <see cref="ParallelBrowses"/> at once.</summary>
    internal SemaphoreSlim BrowseGate { get; } = new(ParallelBrowses, ParallelBrowses);

    private static async Task<IReadOnlyList<ReferenceDescription>> BrowseAllUngatedAsync(Func<ISession> session, ViewDescription? view,
        BrowseDescription browser, string what, CancellationToken ct, bool refusedIsEmpty)
    {
        var references = new List<ReferenceDescription>();
        var outOfPoints = false;
        for (var attempt = 1; ; attempt++)
        {
            references.Clear();
            var response = await session().BrowseAsync(null, view, 0, new BrowseDescriptionCollection { browser }, ct).ConfigureAwait(false);
            var result = response.Results[0];
            // The server has no continuation point left for this browse (another client's, or ours, still running):
            // asked again once a moment later (review of P2b, M8).
            if (result.StatusCode == StatusCodes.BadNoContinuationPoints && !outOfPoints)
            {
                outOfPoints = true;
                attempt--;
                await Task.Delay(NoContinuationPointsDelayMs, ct).ConfigureAwait(false);
                continue;
            }
            // Out of continuation points a second time is no node without children, also for the server check (final review, M4).
            if (result.StatusCode == StatusCodes.BadNoContinuationPoints)
                throw new UaConnectionException($"Browsing {what}: the server had no continuation point left, twice ({result.StatusCode}). Try again later.");
            if (StatusCode.IsBad(result.StatusCode))
                return refusedIsEmpty ? [] : throw new UaConnectionException($"Browsing {what} failed: {result.StatusCode}.");
            references.AddRange(result.References);
            var continuation = result.ContinuationPoint;
            string? lost = null;
            while (continuation != null && continuation.Length > 0)
            {
                if (references.Count > MaxReferencesPerNode)
                    throw new UaConnectionException($"Browsing {what}: the server keeps sending references (more than {MaxReferencesPerNode}).");
                var next = (await session().BrowseNextAsync(null, false, new ByteStringCollection { continuation }, ct).ConfigureAwait(false)).Results[0];
                if (StatusCode.IsBad(next.StatusCode))
                {
                    lost = Symbol(next.StatusCode);
                    break;
                }
                references.AddRange(next.References);
                continuation = next.ContinuationPoint;
            }
            if (lost == null) return references;
            if (attempt >= 2)
                throw new UaConnectionException($"Browsing {what}: the server ended the list after {references.Count} reference(s) ({lost}), twice; it would be cut off. Try again later.");
        }
    }

    /// <summary>How long a browse refused for want of continuation points waits before it is asked again.</summary>
    internal const int NoContinuationPointsDelayMs = 250;

    private static bool EventReference(string referenceType) => referenceType is "HasEventSource" or "HasNotifier";

    /// <summary>
    /// The node a text names: a path of BrowseNames from the Objects folder
    /// when it starts with a slash ("/Plant/Pump1/Motor/Temperature"),
    /// otherwise a NodeId as the server writes it. A step of a path matches a
    /// BrowseName or a DisplayName, so nobody has to know the NodeIds of a
    /// server to read one of its values; written with the namespace index of
    /// its BrowseName ("2:Pump1"), it matches that BrowseName only, for when
    /// two children share a name. The first child the server lists wins. A
    /// NodeId is never split, because both its namespace and its identifier
    /// may hold slashes.
    /// </summary>
    public async Task<UaNodeAddress> ResolveAsync(string text, CancellationToken ct = default)
    {
        if (!text.StartsWith('/')) return UaNodeAddress.Parse(text, NamespaceTable);

        UaNodeAddress? node = null;
        foreach (var step in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var children = await BrowseAsync(node, ct).ConfigureAwait(false);
            var colon = step.IndexOf(':');
            var qualified = colon > 0 && ushort.TryParse(step.AsSpan(0, colon), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index)
                ? (Index: index, Name: step[(colon + 1)..]) : ((ushort Index, string Name)?)null;
            var hit = children.FirstOrDefault(c => c.BrowseName == step || c.DisplayName == step)
                      ?? (qualified is { } q ? children.FirstOrDefault(c => c.BrowseNameIndex == q.Index && c.BrowseName == q.Name) : null);
            node = hit?.Address ?? throw new ArgumentException(
                $"'{step}' is not below {(node == null ? "the Objects folder" : node.ToString())}.", nameof(text));
        }
        return node ?? throw new ArgumentException("A node is needed.", nameof(text));
    }

    public async Task<UaReadResult> ReadAsync(UaNodeAddress address, CancellationToken ct = default) =>
        (await ReadManyAsync(new[] { address }, ct).ConfigureAwait(false))[0];

    /// <summary>
    /// The unit of a variable as its server states it: the property
    /// EngineeringUnits below it (OPC 10000-8). Null where it has none or the
    /// property holds no EUInformation.
    /// </summary>
    public async Task<EngineeringUnit?> ReadEngineeringUnitsAsync(UaNodeAddress variable, CancellationToken ct = default) =>
        (await ReadEngineeringUnitsAsync(new[] { variable }, ct).ConfigureAwait(false))[0];

    /// <summary>
    /// The units of several variables in two requests, whatever their number:
    /// the paths to their EngineeringUnits (HasProperty, OPC 10000-8), then the
    /// values. Null for a variable that has none, or a node that is gone.
    /// </summary>
    public async Task<IReadOnlyList<EngineeringUnit?>> ReadEngineeringUnitsAsync(IReadOnlyList<UaNodeAddress> variables, CancellationToken ct = default)
    {
        var units = new EngineeringUnit?[variables.Count];
        if (variables.Count == 0) return units;
        var paths = new BrowsePathCollection();
        var asked = new List<int>();
        for (var i = 0; i < variables.Count; i++)
        {
            NodeId start;
            try { start = ToNodeId(variables[i]); }
            catch (FormatException) { continue; }
            paths.Add(new BrowsePath
            {
                StartingNode = start,
                RelativePath = new RelativePath
                {
                    Elements = new RelativePathElementCollection
                    {
                        new RelativePathElement
                        {
                            ReferenceTypeId = ReferenceTypeIds.HasProperty, IsInverse = false, IncludeSubtypes = true,
                            TargetName = new QualifiedName(BrowseNames.EngineeringUnits),
                        },
                    },
                },
            });
            asked.Add(i);
        }
        if (paths.Count == 0) return units;
        var found = await Online.TranslateBrowsePathsToNodeIdsAsync(null, paths, ct).ConfigureAwait(false);
        var read = new ReadValueIdCollection();
        var of = new List<int>();
        for (var k = 0; k < found.Results.Count; k++)
        {
            var result = found.Results[k];
            if (!StatusCode.IsGood(result.StatusCode) || result.Targets.Count == 0) continue;
            read.Add(new ReadValueId { NodeId = ExpandedNodeId.ToNodeId(result.Targets[0].TargetId, _session.NamespaceUris), AttributeId = Attributes.Value });
            of.Add(asked[k]);
        }
        if (read.Count == 0) return units;
        var values = await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false);
        for (var k = 0; k < values.Results.Count; k++)
        {
            var dv = values.Results[k];
            var eu = dv.Value switch
            {
                EUInformation e => e,
                ExtensionObject { Body: EUInformation e } => e,
                _ => null,
            };
            if (StatusCode.IsGood(dv.StatusCode) && eu != null)
                units[of[k]] = EngineeringUnit.Of(eu.NamespaceUri, eu.UnitId, eu.DisplayName?.Text, eu.Description?.Text);
        }
        return units;
    }

    /// <summary>Reads the Value attribute of several variables in one request.</summary>
    public async Task<IReadOnlyList<UaReadResult>> ReadManyAsync(IReadOnlyList<UaNodeAddress> addresses, CancellationToken ct = default)
    {
        // A namespace an online change added is learnt before its nodes count as not on the server (P2b).
        await KnowNamespacesAsync(addresses, ct).ConfigureAwait(false);
        var results = new UaReadResult[addresses.Count];
        var request = new ReadValueIdCollection();
        var map = new List<int>();
        for (var i = 0; i < addresses.Count; i++)
        {
            try
            {
                request.Add(new ReadValueId { NodeId = ToNodeId(addresses[i]), AttributeId = Attributes.Value });
                map.Add(i);
            }
            catch (FormatException ex)
            {
                results[i] = new UaReadResult(addresses[i], null, null, false, ex.Message);
            }
        }
        if (request.Count > 0)
        {
            // In parts the server takes (industry round P3, review I3), with the source's time and the server's: how old a
            // value is, not when it arrived here (P1b).
            var values = (await ReadInPartsAsync(request, ct, TimestampsToReturn.Both).ConfigureAwait(false)).ToArray();
            // A structure the session cannot decode yet is read again once the server's types are loaded (P2b).
            await DecodeStructuresAsync(request, values, ct).ConfigureAwait(false);
            for (var k = 0; k < values.Length; k++)
                results[map[k]] = ResultOf(addresses[map[k]], values[k]);
        }
        return results;
    }

    /// <summary>
    /// Subscribes to value changes of the given variables. <paramref name="onChange"/>
    /// runs on a stack thread for each change; dispose the result to stop.
    /// A node the server refuses to watch (it does not have it: BadNodeIdUnknown)
    /// is reported once through <paramref name="onChange"/>, with Good false and
    /// the server's status, before this returns.
    /// </summary>
    public async Task<IAsyncDisposable> WatchAsync(IReadOnlyList<UaNodeAddress> addresses, Action<UaReadResult> onChange,
        int publishingIntervalMs = 500, CancellationToken ct = default)
    {
        var (watch, refused) = await WatchCoreAsync(addresses, onChange, publishingIntervalMs, ct).ConfigureAwait(false);
        foreach (var r in refused) onChange(r);
        return watch;
    }

    /// <summary>
    /// The node an indirect NodeId names on this server: a browse path through
    /// TranslateBrowsePathsToNodeIds, an alias through FindAlias of the Aliases
    /// object (OPC 10000-17).
    /// </summary>
    /// <exception cref="AddressingException">The server does not know the path or the alias, or it is ambiguous.</exception>
    public async Task<UaNodeAddress> ResolveAsync(IndirectNodeId id, CancellationToken ct = default)
    {
        switch (id)
        {
            case BrowsePathNodeId path:
            {
                await KnowNamespacesAsync(path.Steps.Select(s => s.TargetNamespace).Append(path.Root.NamespaceUri), ct).ConfigureAwait(false);
                var relative = new RelativePath();
                foreach (var step in path.Steps)
                {
                    var index = step.TargetNamespace == null ? (ushort)0 : (ushort)_session.NamespaceUris.GetIndex(step.TargetNamespace);
                    if (step.TargetNamespace != null && index == ushort.MaxValue)
                        throw new AddressingException($"{path}: the server does not know the namespace {step.TargetNamespace}.");
                    relative.Elements.Add(new RelativePathElement
                    {
                        ReferenceTypeId = step.ReferenceType == null ? ReferenceTypeIds.HierarchicalReferences : ToNodeId(step.ReferenceType),
                        IsInverse = step.IsInverse,
                        IncludeSubtypes = step.IncludeSubtypes,
                        TargetName = new QualifiedName(step.TargetName, index),
                    });
                }
                var request = new BrowsePathCollection { new BrowsePath { StartingNode = ToNodeId(path.Root), RelativePath = relative } };
                var response = await Online.TranslateBrowsePathsToNodeIdsAsync(null, request, ct).ConfigureAwait(false);
                var result = response.Results[0];
                if (StatusCode.IsBad(result.StatusCode) || result.Targets.Count == 0)
                    throw new AddressingException($"{path}: {StatusCode.LookupSymbolicId(result.StatusCode.Code) ?? result.StatusCode.ToString()}.");
                if (result.Targets.Count > 1)
                    throw new AddressingException($"{path}: the path leads to {result.Targets.Count} nodes.");
                return FromExpanded(result.Targets[0].TargetId);
            }
            case AliasNodeId alias:
            {
                // Aliases objects and their FindAlias methods, found by name: servers need not use the
                // base model's NodeIds, and a server may carry the base model's Aliases object without
                // implementing it next to one that works. Each is asked until one answers.
                var candidates = (await BrowseAsync(null, ct).ConfigureAwait(false)).Where(i => i.BrowseName == "Aliases").ToList();
                if (candidates.Count == 0) throw new AddressingException($"{alias}: the server has no Aliases object (OPC 10000-17).");
                string? failure = null;
                foreach (var aliases in candidates)
                {
                    var find = (await BrowseAsync(aliases.Address, ct).ConfigureAwait(false))
                        .FirstOrDefault(i => i.BrowseName == "FindAlias" && i.NodeClass == "Method");
                    if (find == null) { failure ??= "the Aliases object has no FindAlias method"; continue; }
                    var call = new CallMethodRequestCollection
                    {
                        new CallMethodRequest
                        {
                            ObjectId = ToNodeId(aliases.Address),
                            MethodId = ToNodeId(find.Address),
                            InputArguments = new VariantCollection
                            {
                                new Variant(alias.AliasName),
                                new Variant(alias.ReferenceTypeFilter == null ? NodeId.Null : ToNodeId(alias.ReferenceTypeFilter)),
                            },
                        },
                    };
                    var response = await Online.CallAsync(null, call, ct).ConfigureAwait(false);
                    var result = response.Results[0];
                    if (StatusCode.IsBad(result.StatusCode))
                    {
                        failure = StatusCode.LookupSymbolicId(result.StatusCode.Code) ?? result.StatusCode.ToString();
                        continue;
                    }
                    var found = (result.OutputArguments.Count > 0 ? result.OutputArguments[0].Value as ExtensionObject[] : null) ?? Array.Empty<ExtensionObject>();
                    var nodes = found.Select(e => e.Body).OfType<AliasNameDataType>().SelectMany(a => a.ReferencedNodes).ToList();
                    if (nodes.Count == 0) { failure = "the server knows no such alias"; continue; }
                    if (nodes.Count > 1) throw new AddressingException($"{alias}: the alias stands for {nodes.Count} nodes.");
                    return FromExpanded(nodes[0]);
                }
                throw new AddressingException($"{alias}: {failure}.");
            }
            default:
                throw new ArgumentException($"Unknown indirect NodeId {id}.", nameof(id));
        }
    }

    /// <summary>A value as the server gave it: the value, its type, its status and quality, and its two times.</summary>
    private UaReadResult ResultOf(UaNodeAddress address, DataValue dv) =>
        new(address, Portable(dv.Value, _session.NamespaceUris), dv.WrappedValue.TypeInfo?.BuiltInType.ToString(),
            StatusCode.IsGood(dv.StatusCode), StatusCode.LookupSymbolicId(dv.StatusCode.Code) ?? dv.StatusCode.ToString())
        {
            Quality = QualityOf(dv.StatusCode),
            SourceTimestamp = Utc(dv.SourceTimestamp),
            ServerTimestamp = Utc(dv.ServerTimestamp),
        };

    /// <summary>The quality of a status; UncertainInitialValue is no value yet, so Bad (see <see cref="UaReadResult.Quality"/>).</summary>
    internal static UaQuality QualityOf(StatusCode status) =>
        StatusCode.IsGood(status) ? UaQuality.Good
        : status.CodeBits == StatusCodes.UncertainInitialValue ? UaQuality.Bad
        : StatusCode.IsUncertain(status) ? UaQuality.Uncertain : UaQuality.Bad;

    private static DateTime? Utc(DateTime t) => t == DateTime.MinValue ? null : DateTime.SpecifyKind(t, DateTimeKind.Utc);

    /// <summary>
    /// The server's clock now (Server/ServerStatus/CurrentTime), UTC: what "the last ten minutes"
    /// of its history mean, whatever this computer's clock says.
    /// </summary>
    public async Task<DateTime> ServerTimeAsync(CancellationToken ct = default)
    {
        var read = new ReadValueIdCollection { new ReadValueId { NodeId = VariableIds.Server_ServerStatus_CurrentTime, AttributeId = Attributes.Value } };
        var dv = (await Online.ReadAsync(null, 0, TimestampsToReturn.Neither, read, ct).ConfigureAwait(false)).Results[0];
        if (!StatusCode.IsGood(dv.StatusCode) || dv.Value is not DateTime now)
            throw new UaConnectionException($"The server gives no time: {Symbol(dv.StatusCode)}.");
        // A clock not set (OPC UA's null time) is no time (review 2026-12-04).
        if (now == DateTime.MinValue) throw new UaConnectionException("The server's clock is not set.");
        return DateTime.SpecifyKind(now, DateTimeKind.Utc);
    }

    /// <summary>Whether the clocks of this computer and a server differ by more than a minute: worth telling.</summary>
    public static bool ClocksDiffer(TimeSpan difference) => difference.Duration() > TimeSpan.FromSeconds(60);

    internal NodeId ToNodeId(UaNodeAddress address) =>
        NodeId.Parse(address.ToNodeIdString(NamespaceTable));

    internal UaNodeAddress FromExpanded(ExpandedNodeId id) => Address(id, _session.NamespaceUris);

    /// <summary>
    /// A value as it can leave the session: a NodeId (and an array of them)
    /// with its namespace URI, since its index holds only for this session.
    /// Other values pass unchanged.
    /// </summary>
    internal static object? Portable(object? value, NamespaceTable table) => value switch
    {
        NodeId id => Address(id, table),
        ExpandedNodeId id => id.ServerIndex == 0 ? Address(id, table) : id,
        NodeId[] ids => ids.Select(i => Address(i, table)).ToArray(),
        ExpandedNodeId[] ids => ids.Select(i => i.ServerIndex == 0 ? (object)Address(i, table) : i).ToArray(),
        _ => value,
    };

    private static UaNodeAddress Address(ExpandedNodeId id, NamespaceTable table)
    {
        var nodeId = ExpandedNodeId.ToNodeId(id, table);
        var uri = table.GetString(nodeId.NamespaceIndex) ?? "";
        var (type, identifier) = nodeId.IdType switch
        {
            IdType.Numeric => (UaIdType.Numeric, Convert.ToString(nodeId.Identifier, System.Globalization.CultureInfo.InvariantCulture)!),
            IdType.Guid => (UaIdType.Guid, nodeId.Identifier.ToString()!),
            IdType.Opaque => (UaIdType.Opaque, Convert.ToBase64String((byte[])nodeId.Identifier)),
            _ => (UaIdType.String, (string)nodeId.Identifier),
        };
        return new UaNodeAddress(uri, type, identifier);
    }

    private static string ReferenceName(NodeId referenceType)
    {
        if (referenceType.NamespaceIndex == 0 && referenceType.IdType == IdType.Numeric)
            return ReferenceTypes.GetBrowseName((uint)referenceType.Identifier) ?? referenceType.ToString();
        return referenceType.ToString();
    }

    /// <summary>
    /// Ends the session; a reconnect under way stops, and none is attempted any more. A server
    /// that does not answer is not waited for: it keeps the session until its timeout.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        bool reachable;
        ReconnectHandler? handler;
        ISession session;
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            reachable = _state.Reachable;
            handler = _reconnect;
            _reconnect = null;
            // Read once disposed: a session the handler makes anew from now on is closed by it (OnReconnected).
            session = _session;
        }
        foreach (var tracked in TrackedNow()) tracked.Ended = true;
        _disposing.Cancel();
        if (_recheck != null) await _recheck.DisposeAsync().ConfigureAwait(false);
        handler?.CancelReconnect();
        handler?.Dispose();
        session.KeepAlive -= OnKeepAlive;
        if (reachable)
        {
            try { await session.CloseAsync(2000, true, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception) { /* the server may already be gone */ }
        }
        // Disposing may be asked from a handler of this client's events, on the stack's keep-alive
        // thread: the session waits for its keep-alive to end, so it is disposed on another thread.
        await Task.Run(() => DisposeQuietly(session)).ConfigureAwait(false);
        try { await _restoring.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception) { /* it ends with the session */ }
    }
}
