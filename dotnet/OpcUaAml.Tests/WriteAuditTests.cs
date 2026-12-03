using System.Runtime.CompilerServices;
using OpcUaAml.Addressing;
using OpcUaAml.Server;

namespace OpcUaAml.Tests;

/// <summary>Every client the tests connect keeps its write log in a folder of the tests, never in the user's.</summary>
internal static class TestAuditFolder
{
    [ModuleInitializer]
    internal static void Redirect() =>
        WriteAudit.DefaultFolder = Directory.CreateTempSubdirectory("amlopcua-test-audit-").FullName;
}

/// <summary>
/// The write log (industry round, P4): a row before each write, call and acknowledgement goes
/// to the plant and a row with the server's answer after it, in a CSV per month that the
/// plugin never rolls away. A write whose row cannot be written is not sent.
/// </summary>
public class WriteAuditTests
{
    private static string Folder() => Directory.CreateTempSubdirectory("amlopcua-audit-").FullName;

    private static AuditTarget Target => new("opc.tcp://plc-st30:4840", "urn:plc:st30", "SignAndEncrypt", "Basic256Sha256", "operator");

    private static string[] Lines(string folder, DateTime at) =>
        File.ReadAllLines(Path.Combine(folder, $"writes-{at:yyyy-MM}.csv"));

    [Fact]
    public void The_tests_do_not_touch_the_users_write_log()
    {
        var users = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "audit");
        Assert.NotEqual(users, WriteAudit.DefaultFolder);
    }

    [Fact]
    public void A_write_leaves_a_row_before_and_a_row_with_the_answer_after()
    {
        var folder = Folder();
        var audit = new WriteAudit(folder);
        var at = DateTime.UtcNow;

        var entry = audit.Before(Target, "Write", "nsu=urn:x;i=7", "Speed", "1.5", "7.5");
        audit.After(entry, "Good");

        var lines = Lines(folder, at);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("TimeUtc,Id,Phase,Action,WindowsUser,OpcUaUser,Endpoint,ServerUri,SecurityMode,SecurityPolicy,NodeId,Object,DisplayName,OldValue,NewValue,Status", lines[0].TrimStart('\uFEFF'));
        var before = lines[1].Split(',');
        var after = lines[2].Split(',');
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", before[0]);
        Assert.Equal(before[1], after[1]);
        Assert.Equal(("before", "after"), (before[2], after[2]));
        Assert.Equal("Write", before[3]);
        Assert.Equal($@"{Environment.UserDomainName}\{Environment.UserName}", before[4]);
        Assert.Equal(["operator", "opc.tcp://plc-st30:4840", "urn:plc:st30", "SignAndEncrypt", "Basic256Sha256", "nsu=urn:x;i=7", "", "Speed", "1.5", "7.5"], before[5..15]);
        Assert.Equal("", before[15]);
        Assert.Equal("Good", after[15]);
    }

    [Fact]
    public void An_anonymous_session_is_said_and_texts_with_commas_quotes_or_formulas_stay_whole()
    {
        var folder = Folder();
        var audit = new WriteAudit(folder);
        var at = DateTime.UtcNow;

        audit.After(audit.Before(Target with { User = null }, "Write", "nsu=urn:x;s=a,b", "Label \"1\"", "=1+1", "a,b\nc"), "Good");

        var text = File.ReadAllText(Path.Combine(folder, $"writes-{at:yyyy-MM}.csv"));
        Assert.Contains(",anonymous,", text);
        Assert.Contains("\"nsu=urn:x;s=a,b\"", text);
        Assert.Contains("\"Label \"\"1\"\"\"", text);
        Assert.Contains(",'=1+1,", text);
        Assert.Contains("\"a,b\nc\"", text.Replace("\r\n", "\n"));
    }

    // Industry round P3: a row each, each flushed to the disk, made 2000 values take 20 seconds.
    [Fact]
    public void The_rows_of_writes_sent_together_are_written_together_each_with_its_own_id()
    {
        var folder = Folder();
        var audit = new WriteAudit(folder);
        var at = DateTime.UtcNow;

        var entries = audit.BeforeMany(Target, "Write", [("nsu=urn:x;i=1", "A", "1", "2"), ("nsu=urn:x;i=2", "B", null, "3")]);
        audit.AfterMany(entries, ["Good", "BadOutOfRange"]);

        var rows = Lines(folder, at).Skip(1).Select(l => l.Split(',')).ToArray();
        Assert.Equal(["before", "before", "after", "after"], rows.Select(r => r[2]));
        Assert.Equal([entries[0].Id, entries[1].Id, entries[0].Id, entries[1].Id], rows.Select(r => r[1]));
        Assert.Equal(["A", "B", "A", "B"], rows.Select(r => r[12]));
        Assert.Equal(["", "", "Good", "BadOutOfRange"], rows.Select(r => r[15]));
        Assert.NotEqual(entries[0].Id, entries[1].Id);
        Assert.All(entries, e => Assert.NotNull(e.File));
    }

    [Fact]
    public void Writes_sent_together_without_a_log_throw_before_anything_is_sent()
    {
        var blocked = Path.Combine(Folder(), "blocked");
        File.WriteAllText(blocked, "a file where the folder should be");

        Assert.Throws<WriteAuditException>(() => new WriteAudit(blocked).BeforeMany(Target, "Write", [("nsu=urn:x;i=1", "A", "1", "2")]));
    }

    [Fact]
    public void Rows_are_added_to_the_months_file_never_replaced()
    {
        var folder = Folder();
        var at = DateTime.UtcNow;
        new WriteAudit(folder).After(new WriteAudit(folder).Before(Target, "Write", "nsu=urn:x;i=1", "A", "1", "2"), "Good");
        new WriteAudit(folder).After(new WriteAudit(folder).Before(Target, "Call", "nsu=urn:x;i=2", "B", "", "x=1"), "BadUserAccessDenied");

        var lines = Lines(folder, at);
        Assert.Equal(5, lines.Length);
        Assert.Single(lines, l => l.TrimStart('\uFEFF').StartsWith("TimeUtc", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_held_by_another_program_is_continued_in_a_second_one()
    {
        // Excel holds a CSV it shows against writing; the write is still logged, in the next file.
        var folder = Folder();
        var audit = new WriteAudit(folder);
        var at = DateTime.UtcNow;
        audit.After(audit.Before(Target, "Write", "nsu=urn:x;i=1", "A", "1", "2"), "Good");
        var main = Path.Combine(folder, $"writes-{at:yyyy-MM}.csv");

        using (new FileStream(main, FileMode.Open, FileAccess.Read, FileShare.Read))
            audit.After(audit.Before(Target, "Write", "nsu=urn:x;i=1", "A", "2", "3"), "Good");

        var second = Path.Combine(folder, $"writes-{at:yyyy-MM}.2.csv");
        Assert.Equal(3, File.ReadAllLines(main).Length);
        Assert.Equal(3, File.ReadAllLines(second).Length);
    }

    [Fact]
    public void A_log_that_cannot_be_written_at_all_refuses_the_write()
    {
        var blocked = Path.Combine(Folder(), "audit");
        File.WriteAllText(blocked, "a file where the folder should be");

        var error = Assert.Throws<WriteAuditException>(() => new WriteAudit(blocked).Before(Target, "Write", "nsu=urn:x;i=1", "A", "1", "2"));
        Assert.Contains(blocked, error.Message);
    }

    // Review 2026-12-02 (M1): an unexpected exception (a path the system cannot take) escaped Before as itself and After at all.
    [Fact]
    public void Before_turns_any_failure_into_a_write_log_failure_and_after_never_throws()
    {
        var audit = new WriteAudit(Path.Combine(Path.GetTempPath(), "bad\0name"));
        var heard = new List<string>();
        void Hear(string text) => heard.Add(text);
        WriteAudit.Trouble += Hear;
        try
        {
            Assert.Throws<WriteAuditException>(() => audit.Before(Target, "Write", "nsu=urn:x;i=1", "A", "1", "2"));
            audit.After(new AuditEntry("x", Target, "Write", "nsu=urn:x;i=1", "A", "1", "2", null), "Good");
        }
        finally { WriteAudit.Trouble -= Hear; }

        Assert.NotEmpty(heard);
    }

    // Review 2026-12-02 (M2): the row after went to the month's first file though the row before had gone to the second.
    [Fact]
    public void The_row_after_goes_into_the_file_of_the_row_before()
    {
        var folder = Folder();
        var audit = new WriteAudit(folder);
        audit.After(audit.Before(Target, "Write", "nsu=urn:x;i=1", "A", "1", "2"), "Good");
        var main = Directory.GetFiles(folder).Single();
        AuditEntry entry;
        using (new FileStream(main, FileMode.Open, FileAccess.Read, FileShare.Read))
            entry = audit.Before(Target, "Write", "nsu=urn:x;i=1", "A", "2", "3");

        audit.After(entry, "Good");

        var second = main[..^4] + ".2.csv";
        Assert.Equal(3, File.ReadAllLines(second).Length);
        Assert.Equal(3, File.ReadAllLines(main).Length);
        Assert.Equal(second, entry.File);
    }

    // Review 2026-12-02 (M2): two editors (or the editor and uaaml) append to one file; a named mutex keeps rows whole.
    [Fact]
    public async Task Appending_waits_for_another_process_that_holds_the_logs_mutex()
    {
        var folder = Folder();
        var audit = new WriteAudit(folder);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var mutex = new Mutex(false, WriteAudit.MutexName(folder));
            mutex.WaitOne();
            held.Set();
            release.Wait();
            mutex.ReleaseMutex();
        });
        holder.Start();
        held.Wait();

        var writing = Task.Run(() => audit.Before(Target, "Write", "nsu=urn:x;i=1", "A", "1", "2"));
        await Task.Delay(400);
        var waited = !writing.IsCompleted;
        release.Set();
        await writing;
        holder.Join();

        Assert.True(waited);
        Assert.StartsWith(@"Local\AMLOpcUa.WriteAudit.", WriteAudit.MutexName(folder));
    }

    [Fact]
    public void The_users_log_lies_under_LocalAppData()
    {
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "audit"),
            WriteAudit.UserFolder);
    }
}

/// <summary>The write log with a real server: what the client writes, calls and acknowledges is logged by the client itself.</summary>
[Trait("Speed", "Slow")]
public class ClientWriteAuditTests : IAsyncLifetime
{
    private const string Ns = "http://example.org/WriteCall/";
    private NodeSetServerHost _host = null!;
    private string _pki = null!;
    private readonly string _audit = Directory.CreateTempSubdirectory("amlopcua-client-audit-").FullName;

    private static UaNodeAddress Node(uint id) => new(Ns, UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public async Task InitializeAsync()
    {
        _pki = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);
        _host = await NodeSetServerHost.StartAsync(new[] { Fixtures.Path("writecall", "WriteCall.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_pki, "server") });
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<UaClient> Connect(string? audit = null, AdminPolicy? policy = null) => UaClient.ConnectAsync(new UaConnectOptions
    {
        EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
        PkiRoot = Path.Combine(_pki, "client"), AuditFolder = audit ?? _audit, Policy = policy ?? AdminPolicy.Open,
    });

    private string[][] Rows() =>
        File.ReadAllLines(Path.Combine(_audit, $"writes-{DateTime.UtcNow:yyyy-MM}.csv")).Skip(1).Select(l => l.Split(',')).ToArray();

    [Fact]
    public async Task A_written_value_is_logged_with_the_value_before_and_the_servers_answer()
    {
        await using var client = await Connect();

        var result = await client.WriteValueAsync(Node(1003), "7.25");

        Assert.True(result.Good, result.Status);
        var rows = Rows();
        Assert.Equal(2, rows.Length);
        Assert.Equal(["before", "Write", "anonymous", _host.EndpointUrl, client.ServerUri!, "None", "None", $"nsu={Ns};i=1003", "", "Speed", "1.5", "7.25", ""],
            [rows[0][2], rows[0][3], rows[0][5], rows[0][6], rows[0][7], rows[0][8], rows[0][9], rows[0][10], rows[0][11], rows[0][12], rows[0][13], rows[0][14], rows[0][15]]);
        Assert.Equal(("after", "Good"), (rows[1][2], rows[1][15]));
    }

    [Fact]
    public async Task A_called_method_is_logged_with_its_arguments_and_the_object()
    {
        await using var client = await Connect();

        var result = await client.CallAsync(Node(1000), Node(2001), ["2"]);

        var rows = Rows();
        Assert.Equal(2, rows.Length);
        Assert.Equal(["Call", $"nsu={Ns};i=2001", $"nsu={Ns};i=1000", "Scale", "", "Factor=2"],
            [rows[0][3], rows[0][10], rows[0][11], rows[0][12], rows[0][13], rows[0][14]]);
        Assert.Equal(result.Status, rows[1][15]);
    }

    [Fact]
    public async Task A_text_that_is_no_value_is_not_logged_since_nothing_was_sent()
    {
        await using var client = await Connect();

        await Assert.ThrowsAsync<ValueEntryException>(() => client.WriteValueAsync(Node(1002), "many"));

        Assert.False(File.Exists(Path.Combine(_audit, $"writes-{DateTime.UtcNow:yyyy-MM}.csv")));
    }

    [Fact]
    public async Task Without_a_log_nothing_is_written()
    {
        var blocked = Path.Combine(_audit, "blocked");
        File.WriteAllText(blocked, "a file where the folder should be");
        await using var client = await Connect(audit: blocked);

        await Assert.ThrowsAsync<WriteAuditException>(() => client.WriteValueAsync(Node(1003), "9"));

        Assert.Equal(1.5, (await client.ReadAsync(Node(1003))).Value);
    }

    [Fact]
    public async Task Model_values_written_one_after_another_each_leave_their_rows()
    {
        await using var client = await Connect();
        var rows = new[]
        {
            new ModelValueRow(null, "Speed", Node(1003), "Machine/Speed", "4", "1.5", ModelValueState.Differs, null, null),
            new ModelValueRow(null, "Count", Node(1002), "Machine/Count", "3", "0", ModelValueState.Differs, null, null),
        };

        await ModelValues.WriteAsync(client, rows);

        Assert.Equal(["Speed", "Speed", "Count", "Count"], Rows().Select(r => r[12]));
    }

    // Review 2026-12-02 (M5): a client given AdminPolicy.Open wrote although the machine's policy locked writing.
    [Fact]
    public async Task Options_cannot_loosen_the_machines_lock()
    {
        var folder = Directory.CreateTempSubdirectory("amlopcua-policy-").FullName;
        File.WriteAllText(Path.Combine(folder, "policy.json"), """{ "allowWrite": false, "allowNetworkServe": false }""");
        var before = AdminPolicy.MachineForTests;
        AdminPolicy.MachineForTests = AdminPolicy.Load(Path.Combine(folder, "policy.json"));
        try
        {
            await using var client = await Connect(policy: AdminPolicy.Open);

            await Assert.ThrowsAsync<PolicyLockedException>(() => client.WriteValueAsync(Node(1003), "9"));
            await Assert.ThrowsAsync<PolicyLockedException>(() => NodeSetServerHost.StartAsync([Fixtures.Path("writecall", "WriteCall.NodeSet2.xml")],
                new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(_pki, "s2"), Network = true, Policy = AdminPolicy.Open }));
        }
        finally { AdminPolicy.MachineForTests = before; }
    }

    [Fact]
    public async Task A_write_the_administrator_locked_is_not_sent()
    {
        var folder = Directory.CreateTempSubdirectory("amlopcua-policy-").FullName;
        File.WriteAllText(Path.Combine(folder, "policy.json"), """{ "allowWrite": false, "allowCall": false }""");
        var policy = AdminPolicy.Load(Path.Combine(folder, "policy.json"));
        await using var client = await Connect(policy: policy);

        var write = await Assert.ThrowsAsync<PolicyLockedException>(() => client.WriteValueAsync(Node(1003), "9"));
        var call = await Assert.ThrowsAsync<PolicyLockedException>(() => client.CallAsync(Node(1000), Node(2001), ["2"]));

        Assert.Equal((PolicyAction.Write, PolicyAction.Call), (write.Action, call.Action));
        Assert.Equal(1.5, (await client.ReadAsync(Node(1003))).Value);
    }
}

/// <summary>
/// Review 2026-12-02 (I1): a write whose answer did not come may have reached the plant; the log and the
/// caller say so, and a write that was never sent is not called unknown.
/// </summary>
[Trait("Speed", "Slow")]
public class LostAnswerAuditTests : IAsyncLifetime
{
    private NodeSetServerHost _host = null!;
    private UaClient _client = null!;
    private readonly string _audit = Directory.CreateTempSubdirectory("amlopcua-lost-audit-").FullName;

    public async Task InitializeAsync()
    {
        var pki = Path.Combine(Path.GetTempPath(), "amlopcua-test-pki-" + Guid.NewGuid().ToString("N")[..8]);
        _host = await NodeSetServerHost.StartAsync(new[] { Fixtures.Path("writecall", "WriteCall.NodeSet2.xml") },
            new NodeSetServerOptions { Port = NodeSetServerFixture.FreePort(), PkiRoot = Path.Combine(pki, "server") });
        _client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = _host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(pki, "client"), AuditFolder = _audit, Policy = AdminPolicy.Open,
        });
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _host.DisposeAsync();
    }

    private string[] Statuses() =>
        File.Exists(Path.Combine(_audit, $"writes-{DateTime.UtcNow:yyyy-MM}.csv"))
            ? File.ReadAllLines(Path.Combine(_audit, $"writes-{DateTime.UtcNow:yyyy-MM}.csv")).Skip(1).Select(l => l.Split(',')[15]).ToArray()
            : [];

    private Task<UaWriteResult> Send(Func<Task<UaWriteResult>> send, CancellationToken ct = default) =>
        _client.LoggedAsync("Write", "nsu=urn:x;i=1", "Speed", "1", "2", null, send, r => r.Status, ct);

    [Theory]
    [InlineData(Opc.Ua.StatusCodes.BadRequestTimeout, "BadRequestTimeout")]
    [InlineData(Opc.Ua.StatusCodes.BadSecureChannelClosed, "BadSecureChannelClosed")]
    [InlineData(Opc.Ua.StatusCodes.BadConnectionClosed, "BadConnectionClosed")]
    [InlineData(Opc.Ua.StatusCodes.BadServerNotConnected, "BadServerNotConnected")]
    public async Task A_lost_answer_is_logged_and_told_as_maybe_on_the_plant(uint code, string name)
    {
        var error = await Assert.ThrowsAsync<WriteOutcomeUnknownException>(() => Send(() => throw new Opc.Ua.ServiceResultException(code)));

        Assert.Equal(name, error.Status);
        Assert.Equal(["", $"Unknown ({name}): may have reached the plant"], Statuses());
    }

    [Fact]
    public async Task A_timeout_while_waiting_is_a_lost_answer()
    {
        var error = await Assert.ThrowsAsync<WriteOutcomeUnknownException>(() => Send(() => throw new TimeoutException("no answer")));

        Assert.Equal("Timeout", error.Status);
        Assert.Equal("Unknown (Timeout): may have reached the plant", Statuses()[1]);
    }

    [Fact]
    public async Task A_lost_answer_the_server_reports_as_status_is_logged_as_unknown_too()
    {
        // Acknowledge turns the stack's exception into a status of its own.
        await Send(() => Task.FromResult(new UaWriteResult(false, "BadConnectionClosed")));

        Assert.Equal("Unknown (BadConnectionClosed): may have reached the plant", Statuses()[1]);
    }

    [Fact]
    public async Task A_refusal_the_server_gave_keeps_its_code()
    {
        await Assert.ThrowsAsync<Opc.Ua.ServiceResultException>(() => Send(() => throw new Opc.Ua.ServiceResultException(Opc.Ua.StatusCodes.BadNodeIdUnknown)));

        Assert.Equal("BadNodeIdUnknown", Statuses()[1]);
    }

    [Fact]
    public async Task A_session_closed_before_sending_is_not_sent_not_unknown()
    {
        await Assert.ThrowsAsync<ObjectDisposedException>(() => Send(() => throw new ObjectDisposedException("session")));

        Assert.StartsWith("Not sent", Statuses()[1]);
    }

    [Fact]
    public async Task Cancelled_before_sending_leaves_no_row()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var sent = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Send(() => { sent = true; return Task.FromResult(new UaWriteResult(true, "Good")); }, cancelled.Token));

        Assert.False(sent);
        Assert.Empty(Statuses());
    }
}

/// <summary>Acknowledging an alarm is logged as well, and locked with allowAcknowledge.</summary>
[Trait("Speed", "Slow")]
public class AcknowledgeAuditTests(SlowAlarmPlantFixture plant) : IClassFixture<SlowAlarmPlantFixture>
{
    private static async Task<bool> Until(Func<bool> condition, int seconds)
    {
        for (var i = 0; i < seconds * 10 && !condition(); i++) await Task.Delay(100);
        return condition();
    }

    [Fact]
    public async Task An_acknowledgement_is_logged_with_its_comment()
    {
        var audit = Directory.CreateTempSubdirectory("amlopcua-ack-audit-").FullName;
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = plant.Host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(plant.PkiRoot, "client"), AuditFolder = audit, Policy = AdminPolicy.Open,
        });
        var events = new List<UaEvent>();
        await using var subscription = await client.SubscribeEventsAsync(e => { lock (events) events.Add(e); });
        Assert.True(await Until(() => { lock (events) return events.Any(e => e.ConditionId != null); }, 40));
        UaEvent alarm;
        lock (events) alarm = events.Last(e => e.ConditionId != null);

        var result = await client.AcknowledgeAsync(alarm.ConditionId!, alarm.EventId, "checked", alarm.ConditionName);

        var rows = File.ReadAllLines(Path.Combine(audit, $"writes-{DateTime.UtcNow:yyyy-MM}.csv")).Skip(1).Select(l => l.Split(',')).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(["Acknowledge", alarm.ConditionId!.ToString(), alarm.ConditionName ?? "", "comment: checked"],
            [rows[0][3], rows[0][10], rows[0][12], rows[0][14]]);
        Assert.Equal(result.Status, rows[1][15]);
    }

    [Fact]
    public async Task An_acknowledgement_the_administrator_locked_is_not_sent()
    {
        var folder = Directory.CreateTempSubdirectory("amlopcua-policy-").FullName;
        File.WriteAllText(Path.Combine(folder, "policy.json"), """{ "allowAcknowledge": false }""");
        await using var client = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = plant.Host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = Path.Combine(plant.PkiRoot, "client"), Policy = AdminPolicy.Load(Path.Combine(folder, "policy.json")),
        });

        var error = await Assert.ThrowsAsync<PolicyLockedException>(() =>
            client.AcknowledgeAsync(new UaNodeAddress("urn:x", UaIdType.Numeric, "1"), [1, 2, 3], "no"));

        Assert.Equal(PolicyAction.Acknowledge, error.Action);
    }
}
