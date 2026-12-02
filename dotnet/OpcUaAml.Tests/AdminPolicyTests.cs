using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>
/// The administrator lock (industry round, P4): a machine-wide policy.json that switches
/// writing, method calls, acknowledging, connections without security and serving to the
/// network off for every user. A file that cannot be read locks everything it may lock:
/// whoever put it there wanted restrictions.
/// </summary>
public class AdminPolicyTests
{
    private static AdminPolicy Of(string json)
    {
        var folder = Directory.CreateTempSubdirectory("amlopcua-policy-").FullName;
        var path = Path.Combine(folder, "policy.json");
        File.WriteAllText(path, json);
        return AdminPolicy.Load(path);
    }

    private static PolicyAction[] Locked(AdminPolicy p) => Enum.GetValues<PolicyAction>().Where(a => !p.Allows(a)).ToArray();

    [Fact]
    public void Without_a_file_everything_is_allowed()
    {
        var policy = AdminPolicy.Load(Path.Combine(Path.GetTempPath(), "amlopcua-no-such-folder-" + Guid.NewGuid().ToString("N"), "policy.json"));

        Assert.Empty(Locked(policy));
        Assert.Null(policy.Problem);
        Assert.False(policy.Present);
    }

    [Fact]
    public void A_key_set_to_false_locks_that_action_only()
    {
        var policy = Of("""{ "allowWrite": false, "allowCall": true }""");

        Assert.Equal([PolicyAction.Write], Locked(policy));
        Assert.True(policy.Present);
        Assert.Null(policy.Problem);
    }

    [Fact]
    public void Every_key_the_administrator_may_set_is_read()
    {
        var policy = Of("""
            {
              // what the operators of this line may not do
              "allowWrite": false, "allowCall": false, "allowAcknowledge": false,
              "allowInsecure": false, "allowNetworkServe": false,
            }
            """);

        Assert.Equal(Enum.GetValues<PolicyAction>(), Locked(policy));
        Assert.Null(policy.Problem);
    }

    [Fact]
    public void A_file_that_is_no_JSON_locks_everything_and_says_why()
    {
        var policy = Of("""{ "allowWrite": fals """);

        Assert.Equal(Enum.GetValues<PolicyAction>(), Locked(policy));
        Assert.Contains("policy.json", policy.Problem);
    }

    [Fact]
    public void An_empty_file_locks_everything()
    {
        var policy = Of("");

        Assert.Equal(Enum.GetValues<PolicyAction>(), Locked(policy));
        Assert.NotNull(policy.Problem);
    }

    [Fact]
    public void A_key_whose_value_is_no_boolean_locks_that_action_and_says_so()
    {
        var policy = Of("""{ "allowWrite": "no", "allowCall": 0 }""");

        Assert.Equal([PolicyAction.Write, PolicyAction.Call], Locked(policy));
        Assert.Contains("allowWrite", policy.Problem);
        Assert.Contains("allowCall", policy.Problem);
    }

    [Fact]
    public void An_unknown_key_locks_everything_and_is_named()
    {
        // Review 2026-12-02 (I4): "allowWrites" was meant as a lock; read as nothing, it opened everything.
        var policy = Of("""{ "allowWrites": false }""");

        Assert.Equal(Enum.GetValues<PolicyAction>(), Locked(policy));
        Assert.Equal((PolicyProblem.UnknownKey, "allowWrites"), (policy.ProblemKind, policy.ProblemKey));
        Assert.Contains("allowWrites", policy.Problem);
    }

    [Fact]
    public void A_file_that_cannot_be_opened_locks_everything_though_it_seems_absent()
    {
        // Review 2026-12-02 (I3): File.Exists says false when the folder may not be listed; that read as "no policy".
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("amlopcua-policy-denied-").FullName;
        var path = Path.Combine(folder, "policy.json");
        File.WriteAllText(path, """{ "allowWrite": false }""");
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var fileRule = new System.Security.AccessControl.FileSystemAccessRule(user,
            System.Security.AccessControl.FileSystemRights.ReadData | System.Security.AccessControl.FileSystemRights.ReadAttributes,
            System.Security.AccessControl.AccessControlType.Deny);
        var folderRule = new System.Security.AccessControl.FileSystemAccessRule(user,
            System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var file = new FileInfo(path);
        var dir = new DirectoryInfo(folder);
        var fileAcl = file.GetAccessControl();
        fileAcl.AddAccessRule(fileRule);
        file.SetAccessControl(fileAcl);
        var dirAcl = dir.GetAccessControl();
        dirAcl.AddAccessRule(folderRule);
        dir.SetAccessControl(dirAcl);
        try
        {
            var policy = AdminPolicy.Load(path);

            Assert.Equal(Enum.GetValues<PolicyAction>(), Locked(policy));
            Assert.Equal(PolicyProblem.Unreadable, policy.ProblemKind);
        }
        finally
        {
            dirAcl.RemoveAccessRule(folderRule);
            dir.SetAccessControl(dirAcl);
            fileAcl.RemoveAccessRule(fileRule);
            file.SetAccessControl(fileAcl);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_policy_given_in_code_only_adds_locks_to_the_machines()
    {
        // Review 2026-12-02 (M5): options could pass AdminPolicy.Open and so loosen the machine's lock.
        var machine = Of("""{ "allowWrite": false }""");
        var options = Of("""{ "allowCall": false }""");

        Assert.Equal([PolicyAction.Write, PolicyAction.Call], Locked(machine.And(options)));
        Assert.Equal([PolicyAction.Write], Locked(machine.And(AdminPolicy.Open)));
        Assert.Equal(machine.Path, machine.And(AdminPolicy.Open).Path);
    }

    [Fact]
    public void The_client_takes_the_machine_policy_whatever_its_options_say()
    {
        var before = AdminPolicy.MachineForTests;
        AdminPolicy.MachineForTests = Of("""{ "allowWrite": false }""");
        try { Assert.False(AdminPolicy.Effective(AdminPolicy.Open).Allows(PolicyAction.Write)); }
        finally { AdminPolicy.MachineForTests = before; }
    }

    [Fact]
    public void Keys_are_read_regardless_of_case()
    {
        Assert.Equal([PolicyAction.Write], Locked(Of("""{ "AllowWrite": false }""")));
    }

    [Fact]
    public void A_locked_action_is_refused_with_the_reason()
    {
        var policy = Of("""{ "allowWrite": false }""");

        var error = Assert.Throws<PolicyLockedException>(() => policy.Demand(PolicyAction.Write));
        policy.Demand(PolicyAction.Call);

        Assert.Equal(PolicyAction.Write, error.Action);
        Assert.Contains("Locked by your administrator (policy.json)", error.Message);
    }

    [Theory]
    [InlineData("opc.tcp://localhost:4840", true)]
    [InlineData("opc.tcp://127.0.0.1:4840/AMLOpcUa", true)]
    [InlineData("opc.tcp://[::1]:4840", true)]
    [InlineData("opc.tcp://plc-st30:4840", false)]
    [InlineData("opc.tcp://192.168.0.10:4840", false)]
    [InlineData("not a url", false)]
    public void Without_security_only_this_computer_is_reached_when_insecure_is_locked(string url, bool allowed)
    {
        var policy = Of("""{ "allowInsecure": false }""");

        Assert.Equal(allowed, policy.AllowsUnsecured(url));
        Assert.True(AdminPolicy.Open.AllowsUnsecured(url));
    }

    [Fact]
    public void The_machine_policy_lies_under_ProgramData()
    {
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AMLOpcUa", "policy.json"),
            AdminPolicy.MachinePath);
    }
}
