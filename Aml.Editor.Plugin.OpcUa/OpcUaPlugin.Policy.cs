// Writing to the plant, safely (industry round, P4): the administrator's lock
// (%ProgramData%\AMLOpcUa\policy.json) greys what it locks and says why; the write
// log opens from the Settings menu; Secure is remembered for each server, never as a
// default for others; a connection without security is asked for once.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    private AdminPolicy _policy = AdminPolicy.Open;

    /// <summary>
    /// What the administrator allows: the policy of this computer, read once, with the locks tests add
    /// (they cannot take one of the machine's away).
    /// </summary>
    internal AdminPolicy Policy
    {
        get => AdminPolicy.Effective(_policy);
        set
        {
            _policy = value;
            UpdateServerState();
            if (PolicyProblemText(Policy) is { } problem) SetStatus(problem);
        }
    }

    /// <summary>What a locked command says, in the user's language.</summary>
    internal static string LockedReason => L.T("Locked by your administrator (policy.json)");

    /// <summary>
    /// What is wrong with the policy file, in the user's language, where it locks more than it says
    /// (review 2026-12-02): shown on the greyed commands and in the status line, not only in the log.
    /// </summary>
    internal static string? PolicyProblemText(AdminPolicy policy) => policy.ProblemKind switch
    {
        PolicyProblem.UnknownKey => L.T("Locked: policy.json has an unknown key '{0}'. Ask your administrator.", policy.ProblemKey ?? ""),
        PolicyProblem.NotBoolean => L.T("Locked: '{0}' in policy.json is neither true nor false. Ask your administrator.", policy.ProblemKey ?? ""),
        PolicyProblem.Unreadable or PolicyProblem.NotJson or PolicyProblem.NotObject => L.T("Locked: policy.json cannot be read. Ask your administrator."),
        _ => null,
    };

    /// <summary>The tooltip of a locked command: what is wrong with the file, else that the administrator locked it.</summary>
    private string LockedTooltip => PolicyProblemText(Policy) ?? LockedReason;

    /// <summary>Under allowInsecure: false a row of Connect all stays secured, its box greyed.</summary>
    internal static void ApplyInsecureLock(ConnectAllRow row, AdminPolicy policy)
    {
        if (policy.Allows(PolicyAction.Insecure)) return;
        row.Secure.IsChecked = true;
        row.Secure.IsEnabled = false;
        row.Secure.ToolTip = LockedReason;
        ToolTipService.SetShowOnDisabled(row.Secure, true);
    }

    /// <summary>
    /// A write that got no answer (review 2026-12-02): it may be on the plant. With the value read back
    /// where that worked.
    /// </summary>
    internal static string WriteUnknownText(string node, string status, string? readBack) => readBack != null
        ? L.T("No answer from the server for '{0}' ({1}): the value may have reached the plant. It reads {2} now.", node, status, readBack)
        : L.T("No answer from the server for '{0}' ({1}): the value may have reached the plant. Read it back once the server answers.", node, status);

    /// <summary>The tooltips the commands have when nothing locks them, kept while a lock shows its reason.</summary>
    private readonly Dictionary<FrameworkElement, object?> _ownToolTips = new();

    /// <summary>What the log says of the policy at start: what it locks, and what was wrong with the file; null without one.</summary>
    internal static string? PolicyNote(AdminPolicy policy)
    {
        if (!policy.Present) return null;
        var locked = policy.Locked.Count == 0 ? "nothing locked" : "locked: " + string.Join(", ", policy.Locked.Select(a => AdminPolicy.Keys[a]));
        return $"Administrator policy {policy.Path}: {locked}." + (policy.Problem != null ? " " + policy.Problem : "");
    }

    private static int _writeLogHeard;

    /// <summary>At start: what the administrator's policy locks (a broken file as a warning), and where the write log is.</summary>
    private void LogPolicyAndWriteLog()
    {
        if (PolicyNote(Policy) is { } note)
        {
            if (Policy.Problem != null) PluginLog.Warn(note);
            else PluginLog.Info(note);
        }
        PluginLog.Info($"Write log: {WriteAudit.DefaultFolder}");
        // A row after a write that could not be written: the row before stays, the log says why.
        if (Interlocked.Exchange(ref _writeLogHeard, 1) == 0)
        {
            WriteAudit.Trouble += text => PluginLog.Warn(text);
            ModelValues.RangesUnreadable += text => PluginLog.Warn(text);
        }
        if (PolicyProblemText(Policy) is { } problem) SetStatus(problem);
    }

    /// <summary>Greys <paramref name="element"/> when <paramref name="action"/> is locked, its tooltip then the reason.</summary>
    private void ApplyLock(FrameworkElement element, PolicyAction action)
    {
        if (Policy.Allows(action))
        {
            if (_ownToolTips.Remove(element, out var own)) element.ToolTip = own;
            return;
        }
        if (!_ownToolTips.ContainsKey(element)) _ownToolTips[element] = element.ToolTip;
        element.IsEnabled = false;
        element.ToolTip = LockedTooltip;
        ToolTipService.SetShowOnDisabled(element, true);
    }

    /// <summary>The commands the policy locks, after UpdateServerState set what the connection allows.</summary>
    private void ApplyPolicy()
    {
        ApplyLock(WriteButton, PolicyAction.Write);
        ApplyLock(WriteModelButton, PolicyAction.Write);
        ApplyLock(CallButton, PolicyAction.Call);
        ApplyLock(AcknowledgeButton, PolicyAction.Acknowledge);
        ApplyLock(ServeNetworkBox, PolicyAction.NetworkServe);
        if (!Policy.Allows(PolicyAction.NetworkServe)) ServeNetworkBox.IsChecked = false;
        if (!Policy.Allows(PolicyAction.Insecure)) SecurityToggle.IsChecked = true;
        ApplyLock(SecurityToggle, PolicyAction.Insecure);
    }

    /// <summary>True, with the reason in the status line, when the administrator locked <paramref name="action"/>.</summary>
    private bool LockedNow(PolicyAction action)
    {
        if (Policy.Allows(action)) return false;
        SetStatus(LockedText(action));
        return true;
    }

    internal static string LockedText(PolicyAction action) => LockedReason + ": " + action switch
    {
        PolicyAction.Write => L.T("writing values."),
        PolicyAction.Call => L.T("calling methods."),
        PolicyAction.Acknowledge => L.T("acknowledging alarms."),
        PolicyAction.Insecure => L.T("connections without security."),
        _ => L.T("serving to the network."),
    };

    /// <summary>A method call that got no answer: it may have run.</summary>
    internal static string CallUnknownText(string method, string status) =>
        L.T("No answer from the server for '{0}' ({1}): the method may have run. Check the plant.", method, status);

    /// <summary>For tests: opens a folder; Explorer otherwise.</summary>
    internal Action<string>? OpenFolder { get; set; }

    /// <summary>Settings › Open write log: the folder of the monthly files, made if none was written yet.</summary>
    private void WriteLogButton_Click(object sender, RoutedEventArgs e)
    {
        var folder = WriteAudit.DefaultFolder;
        try
        {
            Directory.CreateDirectory(folder);
            if (OpenFolder != null) OpenFolder(folder);
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            PluginLog.Warn($"The write log folder {folder} could not be opened: {ex.Message}");
            SetStatus(L.T("The write log is in {0}; the folder could not be opened: {1}", folder, ex.Message));
        }
    }

    /// <summary>For tests: answers the question before a connection without security; true connects.</summary>
    internal Func<string, bool>? AskUnsecured { get; set; }

    /// <summary>For the tests as a whole: the answer when a plugin has no <see cref="AskUnsecured"/> of its own.</summary>
    internal static Func<string, bool>? UnsecuredAnswer { get; set; }

    /// <summary>Asked by the client, on a thread of its own, before a session without security: once per connection.</summary>
    private Task<bool> ConfirmUnsecuredAsync(string url) => Dispatcher.InvokeAsync(() =>
    {
        var answer = AskUnsecured ?? UnsecuredAnswer;
        var yes = answer != null ? answer(url) : DialogKit.Confirm(Window.GetWindow(this), "", DialogKit.Danger,
            L.T("Connect without security?"),
            L.T("This connection to {0} is not signed or encrypted: whoever can listen on the network between this computer and the server reads the values, and could change what is written. Connect only in a network where that is acceptable.", url),
            L.T("Connect without security"), risky: true);
        PluginLog.Info(yes ? $"Connecting to {url} without security, as the user confirmed." : $"Connecting to {url} without security declined.");
        return yes;
    }).Task;

    /// <summary>Whether to connect to <paramref name="url"/> secured: as it was connected before, else secured.</summary>
    private bool SecureFor(string url)
    {
        if (!Policy.Allows(PolicyAction.Insecure)) return true;
        var known = _settings.KnownServers.FirstOrDefault(k => SameAddress(k.Url, url));
        return known?.Secure ?? true;
    }

    /// <summary>
    /// Secure follows an address chosen (the last one at start, one picked from the list): off only for a
    /// server connected without security before. Not while typing (review 2026-12-02): each keystroke
    /// would tick and untick it.
    /// </summary>
    private void FollowSecurityOfEndpoint()
    {
        SecurityToggle.IsChecked = SecureFor(EndpointBox.Text.Trim());
        EndpointBox.SelectionChanged += (_, _) =>
        {
            if (_client == null && EndpointBox.SelectedItem is string url) SecurityToggle.IsChecked = SecureFor(url);
        };
    }

    /// <summary>
    /// An endpoint taken from Find servers: into the endpoint box. A secured one ticks Secure; an unsecured
    /// one leaves it as it is and says so, never unticking it behind the user's back.
    /// </summary>
    internal void TakeFoundServer(string url, bool? secure)
    {
        EndpointBox.Text = url;
        // Chosen: what was remembered for this server holds, the discovery data never unticks it.
        var remembered = SecureFor(url);
        SecurityToggle.IsChecked = secure == true || remembered;
        if (SecurityToggle.IsChecked != true)
            SetStatus(L.T("Took {0} from the discovery server. You connected this server without security before, so Secure is unticked; you are asked before it connects.", url));
        else if (secure == false)
            SetStatus(L.T("Took {0} from the discovery server. That endpoint is not secured; Secure stays ticked, so Connect takes a secured endpoint of the server if it offers one. To use this one, untick Secure: you are asked before it connects.", url));
        else
            SetStatus(L.T("Took {0} from the discovery server; Connect connects to it.", url));
    }
}
