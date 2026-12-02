// The administrator lock: a machine-wide %ProgramData%\AMLOpcUa\policy.json that
// switches writing, method calls, acknowledging, connections without security and
// serving to the network off for every user of the computer. Read once when the
// plugin or uaaml starts. No file: everything allowed, as before. A file that
// cannot be read (no JSON, no access) locks everything it may lock, since whoever
// put it there wanted restrictions and a typing error must not open them silently;
// a key whose value is no boolean locks its action. The client and the servers of
// this library check it themselves, so no path around the plugin's greyed commands
// writes anyway.

using System.Text.Json;

namespace OpcUaAml.Server;

/// <summary>What the administrator may lock.</summary>
public enum PolicyAction
{
    /// <summary>Writing a value into a server (Write value, Write model values).</summary>
    Write,
    /// <summary>Calling a method of a server.</summary>
    Call,
    /// <summary>Acknowledging an alarm.</summary>
    Acknowledge,
    /// <summary>Connecting to another computer without security (MessageSecurityMode None).</summary>
    Insecure,
    /// <summary>Serving to the network: the document server, the NodeSet server, the live page, the AAS server.</summary>
    NetworkServe,
}

/// <summary>An action the administrator locked.</summary>
public sealed class PolicyLockedException(PolicyAction action, string message) : InvalidOperationException(message)
{
    public PolicyAction Action { get; } = action;
}

public sealed class AdminPolicy
{
    /// <summary>The key of each action in policy.json.</summary>
    public static readonly IReadOnlyDictionary<PolicyAction, string> Keys = new Dictionary<PolicyAction, string>
    {
        [PolicyAction.Write] = "allowWrite",
        [PolicyAction.Call] = "allowCall",
        [PolicyAction.Acknowledge] = "allowAcknowledge",
        [PolicyAction.Insecure] = "allowInsecure",
        [PolicyAction.NetworkServe] = "allowNetworkServe",
    };

    /// <summary>The words for each action in an English sentence.</summary>
    private static readonly IReadOnlyDictionary<PolicyAction, string> What = new Dictionary<PolicyAction, string>
    {
        [PolicyAction.Write] = "writing values",
        [PolicyAction.Call] = "calling methods",
        [PolicyAction.Acknowledge] = "acknowledging alarms",
        [PolicyAction.Insecure] = "connections without security",
        [PolicyAction.NetworkServe] = "serving to the network",
    };

    /// <summary>What every locked command says, in English; the plugin has it in the user's language.</summary>
    public const string Reason = "Locked by your administrator (policy.json)";

    private readonly HashSet<PolicyAction> _locked;

    private AdminPolicy(HashSet<PolicyAction> locked, string? path, string? problem)
    {
        _locked = locked;
        Path = path;
        Problem = problem;
    }

    /// <summary>Everything allowed: no policy.</summary>
    public static AdminPolicy Open { get; } = new([], null, null);

    /// <summary>Where the administrator puts the policy: %ProgramData%\AMLOpcUa\policy.json.</summary>
    public static string MachinePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AMLOpcUa", "policy.json");

    private static readonly Lazy<AdminPolicy> MachinePolicy = new(() => Load(MachinePath));

    /// <summary>The policy of this computer, read once per process.</summary>
    public static AdminPolicy Machine => MachinePolicy.Value;

    /// <summary>The file the policy was read from; null when there is none.</summary>
    public string? Path { get; }

    /// <summary>Whether a policy file exists.</summary>
    public bool Present => Path != null;

    /// <summary>What was wrong with the file, in English, for the log; null when nothing was.</summary>
    public string? Problem { get; }

    public bool Allows(PolicyAction action) => !_locked.Contains(action);

    /// <summary>The actions locked, in the order of <see cref="PolicyAction"/>.</summary>
    public IReadOnlyList<PolicyAction> Locked => Enum.GetValues<PolicyAction>().Where(_locked.Contains).ToList();

    /// <summary>Throws <see cref="PolicyLockedException"/> when <paramref name="action"/> is locked.</summary>
    public void Demand(PolicyAction action)
    {
        if (Allows(action)) return;
        throw new PolicyLockedException(action, $"{Reason}: {What[action]}.");
    }

    /// <summary>
    /// Whether a connection without security to <paramref name="endpointUrl"/> is allowed: always,
    /// unless connections without security are locked; then only to this computer (localhost,
    /// 127.0.0.0/8, ::1), whose traffic never reaches a network.
    /// </summary>
    public bool AllowsUnsecured(string endpointUrl)
    {
        if (Allows(PolicyAction.Insecure)) return true;
        if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri)) return false;
        if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return System.Net.IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address);
    }

    /// <summary>
    /// The policy in <paramref name="path"/>: everything allowed when there is no such file; everything
    /// locked when it cannot be read or is no JSON object; a key that is no boolean locks its action.
    /// </summary>
    public static AdminPolicy Load(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path)) return Open;
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return All(path, $"The policy file {path} cannot be read ({ex.Message}); everything it may lock is locked.");
        }
        JsonDocument json;
        try
        {
            json = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            return All(path, $"The policy file {path} is no JSON ({ex.Message}); everything it may lock is locked.");
        }
        using (json)
        {
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return All(path, $"The policy file {path} holds no JSON object; everything it may lock is locked.");
            var locked = new HashSet<PolicyAction>();
            var problems = new List<string>();
            foreach (var property in json.RootElement.EnumerateObject())
            {
                var action = Keys.FirstOrDefault(k => string.Equals(k.Value, property.Name, StringComparison.OrdinalIgnoreCase));
                if (action.Value == null)
                {
                    problems.Add($"'{property.Name}' is no key of the policy (known: {string.Join(", ", Keys.Values)})");
                    continue;
                }
                switch (property.Value.ValueKind)
                {
                    case JsonValueKind.True:
                        break;
                    case JsonValueKind.False:
                        locked.Add(action.Key);
                        break;
                    default:
                        // Neither true nor false: the stricter reading.
                        locked.Add(action.Key);
                        problems.Add($"'{property.Name}' is no boolean (true or false), so it is locked");
                        break;
                }
            }
            return new AdminPolicy(locked, path, problems.Count == 0 ? null : $"The policy file {path}: {string.Join("; ", problems)}.");
        }
    }

    private static AdminPolicy All(string path, string problem) => new(Enum.GetValues<PolicyAction>().ToHashSet(), path, problem);

    public override string ToString() => !Present ? "no policy"
        : _locked.Count == 0 ? $"{Path}: nothing locked"
        : $"{Path}: locked {string.Join(", ", Locked.Select(a => Keys[a]))}";
}
