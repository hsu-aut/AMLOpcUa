// Server › More ▾ › Check security (idea 22, 2026-11-28): how a server is secured, from the
// endpoints it lists (OpcUaAml.Checks.SecurityChecker). Works on the server connected (with
// several, the one chosen as for the other commands) or, without a connection, at the address
// typed: GetEndpoints needs no session, so a server can be checked before it is trusted. The
// findings go to the Check tab; Save security report… writes the Markdown report.

using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Microsoft.Win32;
using OpcUaAml.Checks;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    private SecurityCheckResult? _securityResult;

    /// <summary>For tests: where the report goes; null cancels.</summary>
    internal Func<string?>? ChooseSecurityReport { get; set; }

    private async void CheckSecurityButton_Click(object sender, RoutedEventArgs e) => await CheckSecurityAsync();

    internal async Task CheckSecurityAsync()
    {
        if (_busy) return;
        string? url;
        if (_connections.Count == 0)
        {
            var typed = EndpointBox.Text?.Trim();
            // "plc1" or "plc1:4840" as Find servers takes it: opc.tcp://, the discovery port when none is given.
            url = string.IsNullOrWhiteSpace(typed) ? null : OpcUaAml.Server.UaDiscovery.DiscoveryUrl(typed);
        }
        else if (ClientFor(L.T("Check security")) is { } client) url = client.EndpointUrl;
        else return;
        if (string.IsNullOrWhiteSpace(url))
        {
            SetStatus(L.T("Type the address of a server, or connect to one, to check its security."));
            return;
        }
        SetBusy(true, L.T("Asking {0} how it is secured …", url));
        var token = BeginCancellable();
        try
        {
            // A host that does not answer keeps the stack waiting for its own timeout; Cancel ends the wait at once.
            var result = await UntilCancelled(SecurityChecker.CheckAsync(url, ClientPkiRoot, token), token, _ => Task.CompletedTask);
            _securityResult = result;
            var findings = result.Findings;
            var errors = findings.Count(f => f.Severity == Severity.Error);
            ShowCheckCommands(security: true);
            FindingList.ItemsSource = findings.Select(f => new FindingRow(f)).ToList();
            CheckTab.Header = findings.Count == 0 ? L.T("Check") : L.T("Check ({0})", findings.Count);
            var summary = L.T("Security of {0}: {1} error(s), {2} warning(s).", url, errors, findings.Count - errors) + " "
                + L.T("{0} endpoint(s): {1}.", result.Endpoints.Count, string.Join(", ", result.Endpoints.Select(p => $"{p.SecurityMode} {p.SecurityPolicy}").Distinct()));
            if (result.IsDiscoveryServer) summary += " " + L.T("This is a discovery server: these are its own endpoints, not those of the servers it knows.");
            if (result.Certificate is { } c)
                summary += " " + (c.SelfSigned
                    ? L.T("Certificate valid until {0}, self-signed: every client has to trust it on its own.", c.NotAfter.ToString("yyyy-MM-dd"))
                    : L.T("Certificate valid until {0}, issued by {1}.", c.NotAfter.ToString("yyyy-MM-dd"), c.Issuer));
            if (findings.Count > 0)
                summary += " " + L.T("Rules: ") + string.Join("; ", findings.Select(f => f.Rule).Distinct().OrderBy(r => r)
                    .Select(r => $"{r} {L.T(Rules.Descriptions[r])}"));
            CheckSummary.Text = summary;
            Tabs.SelectedItem = CheckTab;
            PluginLog.Info($"Security check of {url}: {result.Endpoints.Count} endpoint(s), {errors} error(s), {findings.Count - errors} warning(s).");
            foreach (var f in findings) PluginLog.Info("  " + f);
            SetStatus(L.T("Security check: {0} error(s), {1} warning(s).", errors, findings.Count - errors));
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Checking the security cancelled."));
        }
        catch (Exception ex)
        {
            PluginLog.Error("Checking the security failed", ex);
            SetStatus(L.T("Checking the security failed: {0}", ex.Message));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    /// <summary>
    /// The Check tab's buttons for what it shows: after a security check only the report (Check
    /// again checks the instances, and in a narrow pane three rows of buttons hid the findings);
    /// otherwise Check again and Add missing Mandatory children. Trust signer is the Descriptor's.
    /// </summary>
    private void ShowCheckCommands(bool security, bool signer = false)
    {
        CheckAgainButton.Visibility = UpgradeButton.Visibility = security ? Visibility.Collapsed : Visibility.Visible;
        SaveSecurityReportButton.Visibility = security ? Visibility.Visible : Visibility.Collapsed;
        TrustSignerButton.Visibility = signer ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveSecurityReportButton_Click(object sender, RoutedEventArgs e) => SaveSecurityReport();

    internal void SaveSecurityReport()
    {
        if (_securityResult is not { } result) return;
        string? path;
        if (ChooseSecurityReport != null) path = ChooseSecurityReport();
        else
        {
            var host = Uri.TryCreate(result.Url, UriKind.Absolute, out var u) ? u.Host : "server";
            // [fe80::1] is no file name.
            host = string.Concat(host.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch is '[' or ']' or ':' ? '_' : ch));
            var dialog = new SaveFileDialog
            {
                Title = L.T("Save the security report"),
                Filter = L.T("Markdown (*.md)|*.md"),
                FileName = $"security-{host}-{DateTime.Now:yyyyMMdd}.md",
            };
            path = dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }
        if (path == null) return;
        try
        {
            File.WriteAllText(path, SecurityChecker.Report(result, (format, args) => L.T(format, args)), new System.Text.UTF8Encoding(false));
            var text = L.T("Saved the security report to {0}.", path);
            PluginLog.Info(text);
            SetStatus(text);
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Saving the security report to {path} failed", ex);
            SetStatus(L.T("Saving the security report failed: {0}", ex.Message));
        }
    }
}
