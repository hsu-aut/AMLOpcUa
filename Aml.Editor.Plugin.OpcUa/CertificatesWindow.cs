// Settings ▾ › Certificates… (idea 23, 2026-11-28): the certificates of this computer's OPC UA
// client. The server certificates it trusts (trusted at the question at Connect, or here) and
// those it refused, with the known servers each belongs to; its own certificate, which a
// server's administrator has to trust, to export. Trust removed, a server is asked about again
// at its next connection. An issuer kept with a refused chain is shown, never trusted here.

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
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
    // The known servers each certificate names, worked out once per reading of the folder:
    // matching may ask for this computer's names, which can take a moment.
    private Dictionary<StoredCertificate, IReadOnlyList<string>> _serversOf = new();

    /// <summary>For tests: answers "remove this?"; null asks.</summary>
    internal Func<StoredCertificate, bool>? ConfirmRemove { get; set; }

    /// <summary>For tests: where to export to; null asks, and a null answer cancels.</summary>
    internal Func<StoredCertificate, string?>? ChooseExport { get; set; }

    /// <summary>What the window lists now.</summary>
    internal IReadOnlyList<StoredCertificate> Certificates { get; private set; } = [];

    // An error is shown as runs (glyph and red text), which Text does not give back.
    internal string MessageText => string.Concat(_message.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));

    internal Button TrustButton => _trust;

    internal StoredCertificate? SelectedCertificate => DialogKit.Selected<StoredCertificate>(_list);

    /// <summary>What a screen reader says for the entry of a certificate.</summary>
    internal string EntryName(StoredCertificate certificate) =>
        _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is StoredCertificate c && c.File == certificate.File) is { } item
            ? AutomationProperties.GetName(item) : "";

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
        AutomationProperties.SetName(_list, L.T("Certificates"));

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
            L.T("The server certificates this computer trusts, trusted when Connect asked or here, and those it refused; and its own certificate, which a server's administrator has to trust. Without trust a server is asked about again at its next connection."),
            body, _message, DialogKit.Action(L.T("Close"), primary: true, cancel: true));
        Reload();
    }

    private static string GroupName(CertificatePlace place) => place switch
    {
        CertificatePlace.Trusted => L.T("Trusted servers"),
        CertificatePlace.Rejected => L.T("Refused servers"),
        _ => L.T("This computer"),
    };

    /// <summary>Reads the pki folder again; selects the file given, or the entry at the index given.</summary>
    internal void Reload(string? select = null, int? index = null)
    {
        var unreadable = new List<string>();
        Certificates = ClientCertificates.List(_pkiRoot, unreadable);
        // This computer's own certificate is no server's; a local server is said to run here.
        _serversOf = Certificates.ToDictionary(c => c, c => c.Place == CertificatePlace.Own ? [] : ClientCertificates.ServersOf(c, _servers));
        _list.Items.Clear();
        var now = DateTime.UtcNow;
        foreach (var place in new[] { CertificatePlace.Trusted, CertificatePlace.Rejected, CertificatePlace.Own })
        {
            var group = Certificates.Where(c => c.Place == place).ToList();
            var heading = new ListBoxItem
            {
                Content = new TextBlock { Text = GroupName(place), FontWeight = FontWeights.SemiBold },
                IsEnabled = false, Focusable = false, Margin = new Thickness(0, _list.Items.Count == 0 ? 0 : 6, 0, 0),
            };
            AutomationProperties.SetName(heading, GroupName(place));
            _list.Items.Add(heading);
            if (group.Count == 0)
            {
                var none = place == CertificatePlace.Own ? L.T("none yet: it is made at the first connection") : L.T("none");
                var empty = new ListBoxItem { Content = new TextBlock { Text = none, Opacity = 0.62 }, IsEnabled = false, Focusable = false };
                AutomationProperties.SetName(empty, $"{GroupName(place)}: {none}");
                _list.Items.Add(empty);
            }
            foreach (var c in group)
            {
                var servers = _serversOf[c];
                var detail = string.Join("  ·  ", new[] { c.IsAuthority ? L.T("issuer (CA)") : "", StateText(c, now), Where(c, servers) }.Where(s => s.Length > 0));
                var (glyph, brush) = ClientCertificates.State(c, now) is CertificateState.Valid
                    ? (place == CertificatePlace.Rejected ? "" : "", place == CertificatePlace.Rejected ? DialogKit.Muted : DialogKit.Verify)
                    : ("", DialogKit.Danger);
                var item = DialogKit.Entry(Name(c), detail, c, glyph, brush);
                // The group heading is not read with the entry; its name says it.
                AutomationProperties.SetName(item, $"{GroupName(place)}: {Name(c)}  {detail}");
                _list.Items.Add(item);
            }
        }
        var entries = _list.Items.OfType<ListBoxItem>().Where(i => i.Tag is StoredCertificate).ToList();
        _list.SelectedItem = select != null
            ? entries.FirstOrDefault(i => string.Equals(((StoredCertificate)i.Tag).File, select, StringComparison.OrdinalIgnoreCase))
            : index is { } at && entries.Count > 0 ? entries[Math.Clamp(at, 0, entries.Count - 1)] : null;
        ShowSelected();
        if (unreadable.Count > 0)
            DialogKit.ShowError(_message, L.T("{0} file(s) could not be read: {1}", unreadable.Count, string.Join(", ", unreadable.Select(Path.GetFileName))));
    }

    /// <summary>For tests: selects a certificate as a click does.</summary>
    internal void Select(StoredCertificate certificate) =>
        _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is StoredCertificate c && c.File == certificate.File);

    private StoredCertificate? Selected => DialogKit.Selected<StoredCertificate>(_list);

    /// <summary>
    /// The common name of a subject, "CN=Plant PLC, O=Plant" as "Plant PLC"; read by the name's own rules, so a
    /// quoted comma stays in it (cleanup 2026-12-01); the subject itself when it has none.
    /// </summary>
    internal static string NameOf(string subject)
    {
        try
        {
            var parts = new System.Security.Cryptography.X509Certificates.X500DistinguishedName(subject)
                .Decode(System.Security.Cryptography.X509Certificates.X500DistinguishedNameFlags.UseNewLines
                        | System.Security.Cryptography.X509Certificates.X500DistinguishedNameFlags.DoNotUseQuotes)
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var cn = parts.Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("CN=", StringComparison.OrdinalIgnoreCase));
            return cn != null ? cn[3..] : subject;
        }
        catch (System.Security.Cryptography.CryptographicException) { return subject; }
    }

    private static string Name(StoredCertificate c) => NameOf(c.Info.Subject);

    /// <summary>The line Valid: the range, and beside it what is not plain (expired, not yet, expires soon); the end once.</summary>
    internal static string ValidLine(DateTime notBefore, DateTime notAfter, CertificateState state) =>
        $"{Date(notBefore)} … {Date(notAfter)}" + (state == CertificateState.Valid ? "" : $"  ({StateText(state, notBefore, notAfter)})");

    private static string StateText(StoredCertificate c, DateTime now) => StateText(ClientCertificates.State(c, now), c.Info.NotBefore, c.Info.NotAfter);

    private static string StateText(CertificateState state, DateTime notBefore, DateTime notAfter) => state switch
    {
        CertificateState.Expired => L.T("expired on {0}", Date(notAfter)),
        CertificateState.NotYetValid => L.T("valid only from {0}", Date(notBefore)),
        CertificateState.ExpiresSoon => L.T("expires on {0}", Date(notAfter)),
        _ => L.T("valid until {0}", Date(notAfter)),
    };

    /// <summary>The known servers a certificate belongs to, or that it runs on this computer.</summary>
    private static string Where(StoredCertificate c, IReadOnlyList<string> servers) =>
        servers.Count > 0 ? string.Join(", ", servers)
        : c.Place != CertificatePlace.Own && ClientCertificates.RunsHere(c) ? L.T("on this computer") : "";

    private static string Date(DateTime d) => d.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A refused server certificate valid now; not an issuer, which would trust all it issued.</summary>
    private static bool Trustable(StoredCertificate c) =>
        c is { Place: CertificatePlace.Rejected, IsAuthority: false }
        && ClientCertificates.State(c, DateTime.UtcNow) is CertificateState.Valid or CertificateState.ExpiresSoon;

    private void ShowSelected()
    {
        var c = Selected;
        _trust.IsEnabled = c != null && Trustable(c);
        _remove.IsEnabled = c is { Place: not CertificatePlace.Own };
        _export.IsEnabled = c != null;
        if (c == null)
        {
            _details.Content = new TextBlock { Text = L.T("Choose a certificate to see what it says."), Foreground = DialogKit.Muted };
            return;
        }
        var i = c.Info;
        var servers = _serversOf.TryGetValue(c, out var s) ? s : [];
        var facts = new List<(string, string, bool)>
        {
            (L.T("Subject"), i.Subject, false),
            (L.T("Issued by"), i.SelfSigned ? L.T("itself (self-signed)") : i.Issuer, false),
            (L.T("Valid"), ValidLine(i.NotBefore, i.NotAfter, ClientCertificates.State(c, DateTime.UtcNow)), false),
            (L.T("Application"), i.Uris.Count > 0 ? string.Join(", ", i.Uris) : "–", false),
            (L.T("Hosts"), i.DnsNames.Concat(i.IpAddresses).Any() ? string.Join(", ", i.DnsNames.Concat(i.IpAddresses)) : "–", false),
            (L.T("Known servers"), Where(c, servers) is { Length: > 0 } where ? where
                : c.Place == CertificatePlace.Own ? "–" : L.T("none of the servers known runs on a host it names"), false),
            (L.T("Key"), $"{i.KeyType} {i.KeyBits} bit, {i.SignatureAlgorithm}", false),
            (L.T("SHA-256"), c.Sha256, true),
            (L.T("File"), string.Join(Environment.NewLine, c.Files), true),
        };
        if (c.IsAuthority)
            facts.Insert(0, (L.T("Kind"), L.T("An issuer (CA) the server sent along with its certificate. It is not trusted here: that would trust every server it issued a certificate."), false));
        _details.Content = DialogKit.Facts(facts.ToArray());
    }

    /// <summary>Trusts the refused certificate selected.</summary>
    internal void TrustSelected()
    {
        if (Selected is not { } c || !Trustable(c)) return;
        try
        {
            var trusted = ClientCertificates.Trust(c, _pkiRoot);
            Diagnostics.PluginLog.Info($"Trusted the server certificate {c.Info.Subject}, SHA-256 {c.Sha256}.");
            Reload(trusted.File);
            var text = L.T("The certificate of {0} is trusted now.", Name(c));
            // Issued by a CA: the chain has to be complete too, or the stack still refuses it.
            if (!c.Info.SelfSigned) text += " " + L.T("If its issuer {0} is not trusted as well, connecting still fails; its administrator has the issuer's certificate.", c.Info.Issuer);
            DialogKit.ShowInfo(_message, text);
            _list.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            DialogKit.ShowError(_message, L.T("Could not be trusted: {0}", ex.Message));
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
        var at = _list.Items.OfType<ListBoxItem>().Where(i => i.Tag is StoredCertificate).ToList().FindIndex(i => i.Tag == (object)c);
        try
        {
            ClientCertificates.Remove(c);
            Diagnostics.PluginLog.Info($"Removed the {c.Place.ToString().ToLowerInvariant()} server certificate {c.Info.Subject}, SHA-256 {c.Sha256}.");
            // The neighbour takes the selection: the Remove button the keyboard was on may go grey.
            Reload(index: at);
            DialogKit.ShowInfo(_message, L.T("Removed {0}.", Name(c)));
            _list.Focus();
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
