// Settings ▾ › Certificates… (idea 23, 2026-11-28): the certificates of this computer's OPC UA
// client. The server certificates it trusts (each trusted after the question at Connect) and
// those it refused, with the known servers each belongs to; its own certificate, which a
// server's administrator has to trust, to export. Trust removed, a server is asked about again
// at its next connection; a refused one trusted, the next connection passes.

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Localization;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public sealed class CertificatesWindow : Window
{
    private readonly string _pkiRoot;
    private readonly IReadOnlyList<string> _servers;
    private readonly ListBox _list = new() { MinHeight = 160 };
    private readonly ContentControl _details = new();
    private readonly TextBlock _message = DialogKit.Message();
    private readonly Button _trust = DialogKit.Action(L.T("Trust"));
    private readonly Button _remove = DialogKit.Action(L.T("Remove…"));
    private readonly Button _export = DialogKit.Action(L.T("Export…"));

    /// <summary>For tests: answers "remove this?"; null asks.</summary>
    internal Func<StoredCertificate, bool>? ConfirmRemove { get; set; }

    /// <summary>For tests: where to export to; null asks, and a null answer cancels.</summary>
    internal Func<StoredCertificate, string?>? ChooseExport { get; set; }

    /// <summary>What the window lists now.</summary>
    internal IReadOnlyList<StoredCertificate> Certificates { get; private set; } = [];

    internal string MessageText => _message.Text;

    /// <param name="pkiRoot">The client's pki folder.</param>
    /// <param name="servers">The addresses of the servers known: recent, connected, the practice plant.</param>
    public CertificatesWindow(string pkiRoot, IReadOnlyList<string> servers)
    {
        _pkiRoot = pkiRoot;
        _servers = servers;
        Width = 760;
        Height = 600;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        _trust.Click += (_, __) => TrustSelected();
        _remove.Click += (_, __) => RemoveSelected();
        _export.Click += (_, __) => ExportSelected();
        _list.SelectionChanged += (_, __) => ShowSelected();
        System.Windows.Automation.AutomationProperties.SetName(_list, L.T("Certificates"));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var b in new[] { _trust, _remove, _export }) { b.Margin = new Thickness(0, 0, 6, 0); actions.Children.Add(b); }
        var folder = DialogKit.Action(L.T("Open folder"));
        folder.Click += (_, __) => OpenFolder();
        actions.Children.Add(folder);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 120 });
        body.Children.Add(_list);
        Grid.SetRow(actions, 1);
        body.Children.Add(actions);
        var details = new ScrollViewer { Content = _details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 10, 0, 0) };
        Grid.SetRow(details, 2);
        body.Children.Add(details);

        DialogKit.Frame(this, "", DialogKit.Verify, L.T("Certificates"),
            L.T("The server certificates this computer trusts, each trusted at a first connection, and those it refused; and its own certificate, which a server's administrator has to trust. Without trust a server is asked about again at its next connection."),
            body, _message, DialogKit.Action(L.T("Close"), primary: true, cancel: true));
        Reload();
    }

    /// <summary>Reads the pki folder again; keeps the selection where it can.</summary>
    internal void Reload(string? select = null)
    {
        Certificates = ClientCertificates.List(_pkiRoot);
        _list.Items.Clear();
        var now = DateTime.UtcNow;
        foreach (var (place, heading) in new[]
        {
            (CertificatePlace.Trusted, L.T("Trusted servers")),
            (CertificatePlace.Rejected, L.T("Refused servers")),
            (CertificatePlace.Own, L.T("This computer")),
        })
        {
            var group = Certificates.Where(c => c.Place == place).ToList();
            _list.Items.Add(new ListBoxItem
            {
                Content = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold },
                IsEnabled = false, Focusable = false, Margin = new Thickness(0, _list.Items.Count == 0 ? 0 : 6, 0, 0),
            });
            if (group.Count == 0)
                _list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = place == CertificatePlace.Own ? L.T("none yet: it is made at the first connection") : L.T("none"), Opacity = 0.62 }, IsEnabled = false, Focusable = false });
            foreach (var c in group)
            {
                var servers = ClientCertificates.ServersOf(c, _servers);
                var detail = string.Join("  ·  ", new[] { StateText(c, now), servers.Count > 0 ? string.Join(", ", servers) : "" }.Where(s => s.Length > 0));
                var (glyph, brush) = ClientCertificates.State(c, now) is CertificateState.Valid
                    ? (place == CertificatePlace.Rejected ? "" : "", place == CertificatePlace.Rejected ? DialogKit.Muted : DialogKit.Verify)
                    : ("", DialogKit.Danger);
                var item = DialogKit.Entry(Name(c), detail, c, glyph, brush);
                _list.Items.Add(item);
                if (select != null && string.Equals(c.File, select, StringComparison.OrdinalIgnoreCase)) _list.SelectedItem = item;
            }
        }
        ShowSelected();
    }

    /// <summary>For tests: selects a certificate as a click does.</summary>
    internal void Select(StoredCertificate certificate) =>
        _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is StoredCertificate c && c.File == certificate.File);

    private StoredCertificate? Selected => DialogKit.Selected<StoredCertificate>(_list);

    private static string Name(StoredCertificate c)
    {
        // "CN=Plant PLC, O=Plant" reads as "Plant PLC".
        var cn = c.Info.Subject.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("CN=", StringComparison.OrdinalIgnoreCase));
        return cn != null ? cn[3..] : c.Info.Subject;
    }

    private static string StateText(StoredCertificate c, DateTime now) => ClientCertificates.State(c, now) switch
    {
        CertificateState.Expired => L.T("expired on {0}", Date(c.Info.NotAfter)),
        CertificateState.NotYetValid => L.T("valid only from {0}", Date(c.Info.NotBefore)),
        CertificateState.ExpiresSoon => L.T("expires on {0}", Date(c.Info.NotAfter)),
        _ => L.T("valid until {0}", Date(c.Info.NotAfter)),
    };

    private static string Date(DateTime d) => d.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private void ShowSelected()
    {
        var c = Selected;
        _trust.IsEnabled = c?.Place == CertificatePlace.Rejected;
        _remove.IsEnabled = c is { Place: not CertificatePlace.Own };
        _export.IsEnabled = c != null;
        if (c == null)
        {
            _details.Content = new TextBlock { Text = L.T("Choose a certificate to see what it says."), Foreground = DialogKit.Muted };
            return;
        }
        var i = c.Info;
        var servers = ClientCertificates.ServersOf(c, _servers);
        _details.Content = DialogKit.Facts(
            (L.T("Subject"), i.Subject, false),
            (L.T("Issued by"), i.SelfSigned ? L.T("itself (self-signed)") : i.Issuer, false),
            (L.T("Valid"), $"{Date(i.NotBefore)} … {Date(i.NotAfter)}  ({StateText(c, DateTime.UtcNow)})", false),
            (L.T("Application"), i.Uris.Count > 0 ? string.Join(", ", i.Uris) : "–", false),
            (L.T("Hosts"), i.DnsNames.Concat(i.IpAddresses).Any() ? string.Join(", ", i.DnsNames.Concat(i.IpAddresses)) : "–", false),
            (L.T("Known servers"), servers.Count > 0 ? string.Join(", ", servers) : L.T("none of the servers known names this host"), false),
            (L.T("Key"), $"{i.KeyType} {i.KeyBits} bit, {i.SignatureAlgorithm}", false),
            (L.T("SHA-256"), c.Sha256, true),
            (L.T("File"), c.File, true));
    }

    /// <summary>Trusts the refused certificate selected.</summary>
    internal void TrustSelected()
    {
        if (Selected is not { Place: CertificatePlace.Rejected } c) return;
        try
        {
            var trusted = ClientCertificates.Trust(c, _pkiRoot);
            Diagnostics.PluginLog.Info($"Trusted the server certificate {c.Info.Subject}, SHA-256 {c.Sha256}.");
            Reload(trusted.File);
            DialogKit.ShowInfo(_message, L.T("Trusted {0}; the next connection to it passes.", Name(c)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, L.T("Trusting failed: {0}", ex.Message));
        }
    }

    /// <summary>Removes the trusted or refused certificate selected, after asking.</summary>
    internal void RemoveSelected()
    {
        if (Selected is not { Place: not CertificatePlace.Own } c) return;
        var ask = ConfirmRemove ?? (x => DialogKit.Confirm(this, "", DialogKit.Danger, L.T("Remove this certificate?"),
            x.Place == CertificatePlace.Trusted
                ? L.T("{0} is no longer trusted: at its next connection the server is asked about again, with its fingerprint.", Name(x))
                : L.T("The refused certificate of {0} is removed; if the server shows it again, it is refused again.", Name(x)),
            L.T("Remove"), risky: true));
        if (!ask(c)) return;
        try
        {
            ClientCertificates.Remove(c);
            Diagnostics.PluginLog.Info($"Removed the {c.Place.ToString().ToLowerInvariant()} server certificate {c.Info.Subject}, SHA-256 {c.Sha256}.");
            Reload();
            DialogKit.ShowInfo(_message, L.T("Removed {0}.", Name(c)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, L.T("Removing failed: {0}", ex.Message));
        }
    }

    /// <summary>Writes the certificate selected to a file, for the administrator of a server.</summary>
    internal void ExportSelected()
    {
        if (Selected is not { } c) return;
        var path = (ChooseExport ?? Ask)(c);
        if (path == null) return;
        try
        {
            ClientCertificates.Export(c, path);
            DialogKit.ShowInfo(_message, c.Place == CertificatePlace.Own
                ? L.T("Saved to {0}. Give this file to the administrator of a server that refuses this computer.", path)
                : L.T("Saved to {0}.", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            DialogKit.ShowError(_message, L.T("Saving failed: {0}", ex.Message));
        }

        string? Ask(StoredCertificate x)
        {
            var name = string.Concat(Name(x).Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            var dialog = new SaveFileDialog { Title = L.T("Export the certificate"), Filter = L.T("Certificate (*.der)|*.der"), FileName = $"{name}.der" };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }
    }

    private void OpenFolder()
    {
        var folder = Selected is { } c ? Path.GetDirectoryName(c.File)! : _pkiRoot;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            DialogKit.ShowError(_message, L.T("Opening the folder failed: {0}", ex.Message));
        }
    }
}
