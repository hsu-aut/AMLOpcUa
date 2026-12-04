using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Writing to the plant, safely (industry round, P4), in the dialogs: the unit and the ranges
/// shown before writing, a value outside asked about a second time, rows outside their range not
/// ticked, one question before writing model values, a stop between values.
/// </summary>
public class SafeWritingDialogTests
{
    private static readonly EngineeringUnit Rpm = EngineeringUnit.Of(EngineeringUnit.UneceNamespace, 4405556, "1/min", "reciprocal minute");
    private static readonly UaValueRange Setpoint = new(new UaRange(0, 3000), new UaRange(-100, 3500), Rpm);
    private static readonly UaVariableInfo Double = new("Double", "Double", -1, true);

    private static UaNodeAddress Node(int id) => new("urn:x", UaIdType.Numeric, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static ModelValueRow Row(string what, int id, ModelValueState state = ModelValueState.Differs, params RangeViolation[] outside) =>
        new(null, what, Node(id), "Machine/" + what, "1", "2", state, null, null) { Outside = outside };

    private static string Facts(Window window) =>
        string.Join("\n", FindAll<TextBox>(window).Where(t => t.IsReadOnly).Select(t => System.Windows.Automation.AutomationProperties.GetName(t) + ": " + t.Text));

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T t) yield return t;
            foreach (var inner in FindAll<T>(child)) yield return inner;
        }
    }

    [Fact]
    public void The_write_dialog_shows_the_unit_and_the_ranges()
    {
        var facts = "";
        OnUiThread(() =>
        {
            facts = Facts(new WriteValueWindow("Setpoint", "nsu=urn:x;i=1", Double, "1200", Setpoint, []));
            return Task.CompletedTask;
        });

        Assert.Contains("Unit: 1/min (reciprocal minute)", facts);
        Assert.Contains("EURange: 0 to 3000 1/min", facts);
        Assert.Contains("InstrumentRange: -100 to 3500 1/min", facts);
    }

    [Fact]
    public void A_value_outside_the_range_is_asked_about_a_second_time_naming_range_and_unit()
    {
        string? asked = null;
        bool outside = true, inside = false;
        int questions = 0;
        OnUiThread(() =>
        {
            var window = new WriteValueWindow("Setpoint", "nsu=urn:x;i=1", Double, "1200", Setpoint, [])
            {
                ConfirmOutside = text => { asked = text; questions++; return false; },
            };
            window.Input.Text = "5000";
            outside = window.TryWrite();
            window.Input.Text = "2500";
            inside = window.TryWrite();
            return Task.CompletedTask;
        });

        Assert.False(outside);
        Assert.True(inside);
        Assert.Equal(1, questions);
        Assert.Contains("5000 1/min", asked);
        Assert.Contains("EURange 0 to 3000 1/min", asked);
        Assert.Contains("InstrumentRange -100 to 3500 1/min", asked);
    }

    [Fact]
    public void A_limit_of_the_model_is_shown_and_asked_about_as_well()
    {
        string? asked = null;
        var facts = "";
        OnUiThread(() =>
        {
            var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var owner = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Spindle");
            var limit = new Limit(owner, "Plant/Spindle", Node(1), LimitKind.Range) { Max = 2000, Name = "Allowed speed", Unit = "1/min" };
            var window = new WriteValueWindow("Setpoint", "nsu=urn:x;i=1", Double, "1200", Setpoint, [limit]) { ConfirmOutside = text => { asked = text; return true; } };
            facts = Facts(window);
            window.Input.Text = "2500";
            window.TryWrite();
            return Task.CompletedTask;
        });

        Assert.Contains("Allowed speed: at most 2000", facts);
        Assert.Contains("Allowed speed: at most 2000 1/min", asked);
    }

    [Fact]
    public void A_row_outside_its_range_is_marked_and_not_ticked()
    {
        (bool Write, bool CanWrite, string Note)[] rows = [];
        OnUiThread(() =>
        {
            var window = new ModelValuesWindow([
                Row("Speed", 1),
                Row("Setpoint", 2, ModelValueState.Differs, new RangeViolation(RangeSource.EURange, "EURange", 0, 3000, [], "1/min")),
            ], "Plant", "opc.tcp://plc:4840", "all bound values", (_, _, _, _) => throw new InvalidOperationException());
            rows = window.Items.Select(i => (i.Write, i.CanWrite, i.Note)).ToArray();
            return Task.CompletedTask;
        });

        Assert.Equal((true, true), (rows[0].Write, rows[0].CanWrite));
        Assert.Equal((false, true), (rows[1].Write, rows[1].CanWrite));
        Assert.Equal("outside the EURange 0 to 3000 1/min", rows[1].Note);
    }

    [Fact]
    public void Writing_model_values_asks_once_naming_the_count_and_the_server()
    {
        string? asked = null;
        var written = false;
        OnUiThread(async () =>
        {
            var window = new ModelValuesWindow([Row("Speed", 1), Row("Count", 2)], "Plant ST30", "opc.tcp://plc:4840", "all bound values",
                (_, _, _, _) => { written = true; return Task.FromResult(new ModelValuesWritten([], [], [], ModelValueStop.None)); })
            {
                ConfirmWrite = text => { asked = text; return false; },
            };
            await window.WriteAsync();
        });

        Assert.Equal("Write 2 value(s) to Plant ST30 (opc.tcp://plc:4840)?", asked);
        Assert.False(written);
    }

    [Fact]
    public void Stop_at_the_first_refusal_is_on_by_default_and_is_passed_on()
    {
        bool? passed = null, shownOn = null;
        OnUiThread(async () =>
        {
            var window = new ModelValuesWindow([Row("Speed", 1)], "Plant", "opc.tcp://plc:4840", "all bound values",
                (rows, stop, _, _) => { passed = stop; return Task.FromResult(new ModelValuesWritten(rows, [], [], ModelValueStop.None)); })
            {
                ConfirmWrite = _ => true,
            };
            shownOn = window.StopAtRefusal.IsChecked;
            await window.WriteAsync();
        });

        Assert.True(shownOn);
        Assert.True(passed);
    }

    [Fact]
    public void Stop_ends_writing_between_two_values_and_the_window_says_what_was_not_attempted()
    {
        string summary = "", closeWhileWriting = "";
        bool stopEnabled = false;
        string[] notes = [];
        OnUiThread(async () =>
        {
            ModelValuesWindow window = null!;
            var rows = new[] { Row("Speed", 1), Row("Count", 2), Row("Label", 3) };
            window = new ModelValuesWindow(rows, "Plant", "opc.tcp://plc:4840", "all bound values", async (chosen, _, each, stop) =>
            {
                closeWhileWriting = (string)window.CloseButton.Content;
                stopEnabled = window.CloseButton.IsEnabled;
                Click(window.CloseButton);
                await Task.Yield();
                var result = new UaWriteResult(true, "Good");
                each(chosen[0], result);
                Assert.True(stop.IsCancellationRequested);
                return new ModelValuesWritten(rows, [(chosen[0], result)], chosen.Skip(1).ToList(), ModelValueStop.Cancelled);
            })
            {
                ConfirmWrite = _ => true,
            };
            await window.WriteAsync();
            summary = window.Summary.Text;
            notes = window.Items.Select(i => i.Note).ToArray();
        });

        Assert.Equal("Stop", closeWhileWriting);
        Assert.True(stopEnabled);
        Assert.Equal("Stopped: wrote 1 value(s) into the plant, 0 refused, 2 not attempted.", summary);
        Assert.Equal(["written", "not attempted", "not attempted"], notes);
    }

    // Review 2026-12-02 (I5): the unit of the plant beside the value, and a model in another unit not ticked.
    [Fact]
    public void A_row_whose_unit_differs_from_the_plants_is_marked_and_not_ticked()
    {
        (bool Write, string Note, string Unit)[] rows = [];
        OnUiThread(() =>
        {
            var mm = Row("Stroke", 1) with { ModelUnit = "mm", PlantUnit = EngineeringUnit.From("m") };
            var same = Row("Speed", 2) with { ModelUnit = "1/min", PlantUnit = Rpm };
            var window = new ModelValuesWindow([mm, same], "Plant", "opc.tcp://plc:4840", "all bound values", (_, _, _, _) => throw new InvalidOperationException());
            rows = window.Items.Select(i => (i.Write, i.Note, i.Unit)).ToArray();
            return Task.CompletedTask;
        });

        Assert.Equal((false, "unit differs: model mm, plant m", "m"), rows[0]);
        Assert.Equal((true, "", "1/min"), rows[1]);
    }

    [Fact]
    public void The_write_dialog_says_when_the_models_unit_differs_and_gives_limits_in_their_own_unit()
    {
        var facts = "";
        OnUiThread(() =>
        {
            var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var owner = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Spindle");
            var limit = new Limit(owner, "Plant/Spindle", Node(1), LimitKind.Range) { Max = 50, Name = "Allowed speed", Unit = "1/s" };
            facts = Facts(new WriteValueWindow("Setpoint", "nsu=urn:x;i=1", Double, "1200", Setpoint, [limit], modelUnit: "1/s"));
            return Task.CompletedTask;
        });

        Assert.Contains("Allowed speed: at most 50 1/s", facts);
        Assert.Contains("Unit in the model: 1/s, not the plant's 1/min", facts);
    }

    // Review 2026-12-02 (M3): ranges that could not be read were not told; the value went unchecked silently.
    [Fact]
    public void Ranges_that_could_not_be_read_are_said_in_both_windows()
    {
        string write = "", model = "";
        OnUiThread(() =>
        {
            write = new WriteValueWindow("Setpoint", "nsu=urn:x;i=1", Double, "1200", UaValueRange.None, [], rangesUnknown: true).RangesNote.Text;
            model = new ModelValuesWindow([Row("Speed", 1) with { RangesUnknown = true }], "Plant", "opc.tcp://plc:4840", "all bound values",
                (_, _, _, _) => throw new InvalidOperationException()).RangesNote.Text;
            return Task.CompletedTask;
        });

        Assert.Equal("The ranges could not be read from the server: the value is not checked against them.", write);
        Assert.Equal("The ranges could not be read from the server: the values are not checked against them.", model);
    }

    // Review 2026-12-02 (I1): a value without answer may be on the plant; the row and the footer say so.
    [Fact]
    public void A_value_without_answer_is_told_as_maybe_written()
    {
        string note = "", summary = "";
        OnUiThread(async () =>
        {
            var speed = Row("Speed", 1);
            var window = new ModelValuesWindow([speed], "Plant", "opc.tcp://plc:4840", "all bound values", (rows, _, _, _) =>
                Task.FromResult(new ModelValuesWritten(rows, [(speed, new UaWriteResult(false, "Unknown (BadRequestTimeout): may have reached the plant") { Unknown = true })])))
            {
                ConfirmWrite = _ => true,
            };
            await window.WriteAsync();
            note = window.Items[0].Note;
            summary = window.Summary.Text;
        });

        Assert.Equal("no answer (BadRequestTimeout): may have reached the plant", note);
        // Without an answer is not refused (whole-branch review, I1).
        Assert.Equal("Wrote 0 value(s) into the plant, 0 refused. 1 without an answer may have reached the plant: the table shows what it holds now.", summary);
    }

    // Review 2026-12-02 (M8): the question names how many values each part of the plant gets.
    [Fact]
    public void The_question_counts_the_values_of_each_element()
    {
        string? asked = null;
        OnUiThread(async () =>
        {
            var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var plant = doc.CAEXFile.InstanceHierarchy.Append("Plant");
            var st30 = plant.InternalElement.Append("ST30");
            var st40 = plant.InternalElement.Append("ST40");
            ModelValueRow On(InternalElementType parent, string name, int id) =>
                new(parent.InternalElement.Append(name), name, Node(id), name, "1", "2", ModelValueState.Differs, null, null);
            var window = new ModelValuesWindow([On(st30, "Speed", 1), On(st30, "Feed", 2), On(st40, "Speed", 3)], "Plant", "opc.tcp://plc:4840", "all bound values",
                (_, _, _, _) => throw new InvalidOperationException())
            {
                ConfirmWrite = text => { asked = text; return false; },
            };
            await window.WriteAsync();
        });

        Assert.Equal("Write 3 value(s) to Plant (opc.tcp://plc:4840)?\nPlant/ST30: 2\nPlant/ST40: 1", asked!.Replace("\r\n", "\n"));
    }
}

/// <summary>The administrator lock, the write log and the security of each server, in the plugin with the practice plant.</summary>
public class SafeWritingPluginTests
{
    private static AdminPolicy Locked(string json)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-policy-").FullName;
        File.WriteAllText(Path.Combine(folder, "policy.json"), json);
        return AdminPolicy.Load(Path.Combine(folder, "policy.json"));
    }

    private static void Run(Func<Window, string, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-safe-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                try { await body(window, pki); }
                finally
                {
                    if (window.Content is OpcUaPlugin plugin)
                    {
                        await plugin.StopPracticePlantAsync();
                        if (plugin.CurrentClient != null) await plugin.DisconnectAsync(plugin.CurrentClient);
                    }
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task<OpcUaPlugin> Connected(Window window, string pki, AdminPolicy policy)
    {
        var plugin = new OpcUaPlugin { Policy = policy, ClientPkiRoot = Path.Combine(pki, "client") };
        window.Content = plugin;
        window.Show();
        plugin.DocumentLoaded(CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0));
        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
        var url = plugin.PracticePlant!.EndpointUrl;
        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client"), Policy = policy });
        await plugin.AttachClientAsync(client, url);
        await plugin.LoadRootAsync();
        var mps = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
        (await Child(await Child(await Child(await Child(mps, "ST30_Processing"), "MD_Drilling_unit"), "DV_Drill_spindle"), "Speed")).IsSelected = true;
        await Until(() => plugin.WriteButton.IsEnabled || !policy.Allows(PolicyAction.Write), 10);
        await Task.Delay(200);
        return plugin;
    }

    [Fact]
    public void Commands_the_administrator_locked_are_greyed_with_the_reason()
    {
        bool write = true, model = true, secure = true, secureTicked = false, network = true;
        object? reason = null;
        bool showOnDisabled = false;
        Run(async (window, pki) =>
        {
            var plugin = await Connected(window, pki, Locked("""{ "allowWrite": false, "allowCall": false, "allowInsecure": false, "allowNetworkServe": false }"""));
            write = plugin.WriteButton.IsEnabled;
            model = plugin.WriteModelButton.IsEnabled;
            reason = plugin.WriteButton.ToolTip;
            showOnDisabled = ToolTipService.GetShowOnDisabled(plugin.WriteButton);
            secure = plugin.SecurityToggle.IsEnabled;
            secureTicked = plugin.SecurityToggle.IsChecked == true;
            network = plugin.ServeNetworkBox.IsEnabled;
        });

        Assert.False(write);
        Assert.False(model);
        Assert.Equal("Locked by your administrator (policy.json)", reason);
        Assert.True(showOnDisabled);
        Assert.True(secureTicked);
        Assert.False(network);
        _ = secure;
    }

    [Fact]
    public void Without_a_policy_the_commands_are_there()
    {
        bool write = false, model = false, network = false;
        Run(async (window, pki) =>
        {
            var plugin = await Connected(window, pki, AdminPolicy.Open);
            (write, model, network) = (plugin.WriteButton.IsEnabled, plugin.WriteModelButton.IsEnabled, plugin.ServeNetworkBox.IsEnabled);
        });

        Assert.True(write);
        Assert.True(model);
        Assert.True(network);
    }

    [Fact]
    public void Write_model_values_locked_says_so_and_compares_nothing()
    {
        var shown = false;
        var status = "";
        Run(async (window, pki) =>
        {
            var plugin = await Connected(window, pki, Locked("""{ "allowWrite": false }"""));
            plugin.ShowModelValues = _ => { shown = true; return Task.CompletedTask; };
            await plugin.WriteModelValuesAsync();
            status = plugin.StatusText.Text;
        });

        Assert.False(shown);
        Assert.StartsWith("Locked by your administrator (policy.json)", status);
    }

    [Fact]
    public void A_policy_file_that_cannot_be_read_is_told_in_the_log()
    {
        var note = OpcUaPlugin.PolicyNote(Locked("{ not json"));

        Assert.Contains("policy.json", note);
        Assert.Contains("locked", note);
        Assert.Null(OpcUaPlugin.PolicyNote(AdminPolicy.Open));
    }

    [Fact]
    public void Settings_open_the_write_log_folder()
    {
        string? opened = null;
        Run((window, _) =>
        {
            var plugin = new OpcUaPlugin { OpenFolder = folder => opened = folder };
            Click(plugin.WriteLogButton);
            return Task.CompletedTask;
        });

        Assert.Equal(WriteAudit.DefaultFolder, opened);
        Assert.True(Directory.Exists(opened));
    }

    [Fact]
    public void Connecting_unsecured_asks_once_and_declining_does_not_connect()
    {
        var asked = new List<string>();
        bool connectedAfterNo = true, connectedAfterYes = false;
        string statusNo = "", password = "x";
        Run(async (window, pki) =>
        {
            var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client"), Policy = AdminPolicy.Open };
            window.Content = plugin;
            window.Show();
            await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
            plugin.EndpointBox.Text = plugin.PracticePlant!.EndpointUrl;
            plugin.SecurityToggle.IsChecked = false;
            plugin.AskUnsecured = url => { asked.Add(url); return false; };
            Click(plugin.ConnectButton);
            await Until(() => plugin.Busy.Visibility != Visibility.Visible && asked.Count > 0, 30);
            await Until(() => plugin.Busy.Visibility != Visibility.Visible, 30);
            connectedAfterNo = plugin.CurrentClient != null;
            statusNo = plugin.StatusText.Text;

            plugin.AskUnsecured = url => { asked.Add(url); return true; };
            plugin.PasswordBox.Password = "secret";
            Click(plugin.ConnectButton);
            await Until(() => plugin.CurrentClient != null, 30);
            await Until(() => plugin.Busy.Visibility != Visibility.Visible, 30);
            connectedAfterYes = plugin.CurrentClient != null;
            password = plugin.PasswordBox.Password;
        });

        Assert.Equal(2, asked.Count);
        Assert.False(connectedAfterNo);
        Assert.Contains("without security", statusNo);
        Assert.True(connectedAfterYes);
        Assert.Equal("", password);
    }

    // Review 2026-12-02 (M7): Secure followed every keystroke; it follows an address chosen, not one being typed.
    [Fact]
    public void Secure_follows_the_server_chosen_and_stays_while_typing()
    {
        bool known = true, typed = true, picked = true, other = false;
        Run((window, _) =>
        {
            var settings = new PluginSettings
            {
                LastEndpointUrl = "opc.tcp://plc-st30:4840",
                RecentEndpoints = ["opc.tcp://plc-st30:4840", "opc.tcp://plc-st40:4840"],
                KnownServers = [new KnownServer { ServerUri = "urn:plc:st30", Url = "opc.tcp://plc-st30:4840", Secure = false }],
            };
            settings.Save();
            var plugin = new OpcUaPlugin();
            known = plugin.SecurityToggle.IsChecked == true;
            // Unticked by hand, then typed on: the user's tick stays.
            plugin.SecurityToggle.IsChecked = false;
            // Half typed, then another address: nothing is chosen yet. (The full address of a server in the
            // list selects it, as a pick does.)
            plugin.EndpointBox.Text = "opc.tcp://plc-st30:484";
            plugin.EndpointBox.Text = "opc.tcp://plc-st99:4840";
            typed = plugin.SecurityToggle.IsChecked == true;
            plugin.EndpointBox.SelectedItem = "opc.tcp://plc-st40:4840";
            other = plugin.SecurityToggle.IsChecked == true;
            plugin.EndpointBox.SelectedItem = "opc.tcp://plc-st30:4840";
            picked = plugin.SecurityToggle.IsChecked == true;
            new PluginSettings().Save();
            return Task.CompletedTask;
        });

        Assert.False(known);
        Assert.False(typed);
        Assert.True(other);
        Assert.False(picked);
    }

    [Fact]
    public void An_unsecured_endpoint_found_does_not_untick_Secure_and_the_status_line_says_so()
    {
        bool secure = false;
        string status = "", endpoint = "";
        Run((window, _) =>
        {
            var plugin = new OpcUaPlugin();
            plugin.SecurityToggle.IsChecked = true;
            plugin.TakeFoundServer("opc.tcp://plc-st60:4840", secure: false);
            secure = plugin.SecurityToggle.IsChecked == true;
            status = plugin.StatusText.Text;
            endpoint = plugin.EndpointBox.Text;
            return Task.CompletedTask;
        });

        Assert.True(secure);
        Assert.Equal("opc.tcp://plc-st60:4840", endpoint);
        Assert.Contains("not secured", status);
        Assert.Contains("untick Secure", status);
    }

    [Fact]
    public void Assistants_are_off_for_a_new_installation_and_an_earlier_choice_is_kept()
    {
        Assert.False(new PluginSettings().AssistantsReadValues);
        var folder = PluginSettings.Folder;
        File.WriteAllText(Path.Combine(folder, "settings.json"), """{ "AssistantsReadValues": true }""");
        Assert.True(PluginSettings.Load(out _).AssistantsReadValues);
        File.WriteAllText(Path.Combine(folder, "settings.json"), """{ "ReceiveEvents": true }""");
        Assert.False(PluginSettings.Load(out _).AssistantsReadValues);
        File.Delete(Path.Combine(folder, "settings.json"));
    }

    [Fact]
    public void The_diagnostics_leave_the_write_log_out()
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-diag-audit-").FullName;
        var audit = new WriteAudit(WriteAudit.DefaultFolder);
        audit.After(audit.Before(new AuditTarget("opc.tcp://plc:4840", null, "None", "None", null), "Write", "nsu=urn:x;i=1", "Speed", "1", "2"), "Good");
        var zip = Path.Combine(folder, "diagnostics.zip");

        DiagnosticsPackage.Write(zip, DiagnosticsPackage.Gather([]), PluginLog.LogDirectory, PluginSettings.FilePath);

        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        Assert.DoesNotContain(archive.Entries, e => e.FullName.Contains("writes-", StringComparison.Ordinal));
    }

    // Review 2026-12-02 (I4): an unknown key locks everything, and says so where the user looks, not only in the log.
    [Fact]
    public void An_unknown_key_in_the_policy_is_shown_on_the_greyed_commands_and_in_the_status_line()
    {
        object? tooltip = null;
        var status = "";
        Run((window, _) =>
        {
            var plugin = new OpcUaPlugin { Policy = Locked("""{ "allowWrites": false }""") };
            tooltip = plugin.WriteButton.ToolTip;
            status = plugin.StatusText.Text;
            return Task.CompletedTask;
        });

        Assert.Equal("Locked: policy.json has an unknown key 'allowWrites'. Ask your administrator.", tooltip);
        Assert.Equal("Locked: policy.json has an unknown key 'allowWrites'. Ask your administrator.", status);
    }

    // Review 2026-12-02 (M6): "No" to a connection without security was told as an error, in English.
    [Fact]
    public void Declining_a_connection_without_security_or_a_lock_is_told_plainly()
    {
        (string, bool) declined = default, locked = default;
        OnUiThread(() =>
        {
            declined = OpcUaPlugin.DescribeConnectFailure(new UnsecuredDeclinedException("opc.tcp://plc:4840"), "opc.tcp://plc:4840", "pki");
            locked = OpcUaPlugin.DescribeConnectFailure(new PolicyLockedException(PolicyAction.Insecure, "x"), "opc.tcp://plc:4840", "pki");
            return Task.CompletedTask;
        });
        var (declinedText, declinedError) = declined;
        var (lockedText, lockedError) = locked;

        Assert.Equal(("Not connected to opc.tcp://plc:4840: you chose not to connect without security.", false), (declinedText, declinedError));
        Assert.Equal(("Locked by your administrator (policy.json): connections without security.", false), (lockedText, lockedError));
    }

    // Editor campaign 06 (2026-12-04): under allowInsecure:false Secure stays ticked and greyed, for a server on this
    // computer too; one that offers no secured endpoint was told "Switch security off", which the user cannot.
    [Fact]
    public void A_server_without_secured_endpoints_says_what_to_do_with_and_without_the_lock()
    {
        const string url = "opc.tcp://127.0.0.1:4840";
        var refused = new UaConnectionException($"'{url}' offers no secured endpoint. Switch security off to connect unsecured.") { NoSecuredEndpoint = true };
        (string, bool) locked = default, open = default;
        OnUiThread(() =>
        {
            locked = OpcUaPlugin.DescribeConnectFailure(refused, url, "pki", Locked("""{ "allowInsecure": false }"""));
            open = OpcUaPlugin.DescribeConnectFailure(refused, url, "pki", AdminPolicy.Open);
            return Task.CompletedTask;
        });

        Assert.Equal(("Not connected to opc.tcp://127.0.0.1:4840: it offers no secured endpoint, and your administrator allows connections with security only (policy.json).", false), locked);
        Assert.Equal(("opc.tcp://127.0.0.1:4840 offers no secured endpoint. To connect to it, untick Secure: you are asked before it connects.", true), open);
    }

    [Fact]
    public void Connect_all_keeps_Secure_ticked_and_greyed_when_the_administrator_locked_unsecured_connections()
    {
        bool? ticked = null, enabled = null;
        Run((window, _) =>
        {
            var row = new ConnectAllRow(new NamedServer("urn:plc:st30", "opc.tcp://plc:4840", 1), "opc.tcp://plc:4840", false, null);
            OpcUaPlugin.ApplyInsecureLock(row, Locked("""{ "allowInsecure": false }"""));
            (ticked, enabled) = (row.Secure.IsChecked, row.Secure.IsEnabled);
            return Task.CompletedTask;
        });

        Assert.Equal((true, false), (ticked, enabled));
    }

    // Review 2026-12-02 (I1): a write without answer was told as failed; it may be on the plant.
    [Fact]
    public void A_write_without_answer_is_told_as_maybe_written_with_the_value_read_back()
    {
        string read = "", none = "";
        OnUiThread(() =>
        {
            read = OpcUaPlugin.WriteUnknownText("Speed", "BadRequestTimeout", "1500");
            none = OpcUaPlugin.WriteUnknownText("Speed", "BadConnectionClosed", null);
            return Task.CompletedTask;
        });
        Assert.Equal("No answer from the server for 'Speed' (BadRequestTimeout): the value may have reached the plant. It reads 1500 now.",
            read);
        Assert.Equal("No answer from the server for 'Speed' (BadConnectionClosed): the value may have reached the plant. Read it back once the server answers.",
            none);
    }
}
