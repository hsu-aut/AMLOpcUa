// The "Server" tab: connect to a running OPC UA server, browse its address
// space, take its types and parts of its address space into the document, bind
// nodes to elements and read current values. All server work goes through
// OpcUaAml.Core.Server.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aml.Editor.Plugin.Contracts;
using Aml.Editor.Plugin.OpcUa.Bridge;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Aml.Engine.CAEX.Extensions;
using Microsoft.Win32;
using OpcUaAml.Addressing;
using OpcUaAml.Binding;
using OpcUaAml.Import;
using OpcUaAml.NodeSets;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin : ISupportsSelection
{
    private IAsyncDisposable? _watch;
    private LiveSet? _live;
    /// <summary>While values are kept live: looks every two seconds whether the bindings changed.</summary>
    private System.Windows.Threading.DispatcherTimer? _liveCheck;
    private bool _liveChecking;
    private AmlServerHost? _host;
    private IDisposable? _hostFollow;
    private bool _structureNoted;
    private bool _liveStarting;

    /// <summary>
    /// The live session writes while this is its token: set before the
    /// subscription exists, so the first values, which arrive while it is set
    /// up, are written too; cleared when it stops.
    /// </summary>
    private object? _liveToken;
    private readonly SemaphoreSlim _watchGate = new(1, 1);

    /// <summary>For tests: whether a watch subscription is held, and whether none is being set up.</summary>
    internal bool Watching => _watch != null;
    internal bool WatchSettled => _watchGate.CurrentCount == 1;
    private int _detailsVersion;
    private readonly System.Collections.ObjectModel.ObservableCollection<WatchRow> _watchRows = new();

    /// <summary>Every value the watch received, with its time, until Stop watching; kept past a disconnect, to save.</summary>
    private readonly WatchRecording _recording = new();

    /// <summary>A row of the live list; updated from the subscription thread through the dispatcher.</summary>
    public sealed class WatchRow : System.ComponentModel.INotifyPropertyChanged
    {
        public required UaNodeAddress Address { get; init; }
        public required string Node { get; init; }

        /// <summary>The server the value is watched on, and its name for the list.</summary>
        public UaClient? Client { get; set; }
        public string Server { get; init; } = "";
        public string Where => Address.ToString();
        public string Value { get; private set; } = "";
        public string Status { get; private set; } = L.T("waiting for the first value");
        public bool Good { get; private set; }
        public string Received { get; private set; } = "";

        /// <summary>The unit its server states (EngineeringUnits), empty for none.</summary>
        public string Unit { get; private set; } = "";

        public void SetUnit(string unit)
        {
            Unit = unit;
            PropertyChanged?.Invoke(this, new(nameof(Unit)));
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Good, Uncertain (a value, shown, to be used with care) or Bad.</summary>
        public UaQuality Quality { get; private set; } = UaQuality.Good;

        /// <summary>When the source gave the value, in this computer's time; empty where the server did not say.</summary>
        public string SourceTime { get; private set; } = "";

        /// <summary>The connection to its server is lost: the value shown is not current.</summary>
        public bool Stale { get; private set; }

        public void Update(UaReadResult r)
        {
            Value = r.Quality == UaQuality.Bad ? "" : r.ValueText ?? "";
            Status = OpcUaPlugin.QualityStatusText(r);
            Good = r.Good;
            Quality = r.Quality;
            SourceTime = r.SourceTimestamp?.ToLocalTime().ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) ?? "";
            Stale = false;
            Received = DateTime.Now.ToString("HH:mm:ss");
            PropertyChanged?.Invoke(this, new(null));
        }

        /// <summary>The connection to the value's server is lost since <paramref name="since"/>: the value stays, as not current.</summary>
        public void MarkStale(DateTime since)
        {
            if (Stale) return;
            Stale = true;
            Good = false;
            Status = StaleText(since);
            PropertyChanged?.Invoke(this, new(null));
        }

        /// <summary>What a screen reader says of the row: UI Automation names a row by it.</summary>
        public override string ToString() => Received.Length == 0 ? $"{Node}: {Status}"
            : Unit.Length == 0 ? $"{Node}: {Value}, {Status}" : $"{Node}: {Value} {Unit}, {Status}";
    }

    /// <summary>Asks the editor to select an element in its tree (after mirroring or binding).</summary>
    public event EventHandler<SelectionEventArgs>? Selected;

    /// <summary>
    /// The endpoint offered before any was used: this computer by its address.
    /// "localhost" tries ::1 first, and a server on 127.0.0.1 only then answers
    /// after about two seconds, on every connection.
    /// </summary>
    internal const string DefaultEndpoint = "opc.tcp://127.0.0.1:4840";

    /// <summary>The user answered the trust dialog with Cancel.</summary>
    internal sealed class TrustDeclinedException : Exception;

    /// <summary>The server is trusted now, and still refused: it does not accept this computer's certificate.</summary>
    internal sealed class ClientRefusedException : Exception;

    /// <summary>What to tell after connecting failed, and whether it is an error or the user's own choice.</summary>
    internal static (string Text, bool IsError) DescribeConnectFailure(Exception ex, string url, string pkiRoot, AdminPolicy? policy = null)
    {
        var own = Path.Combine(pkiRoot, "own", "certs");
        if (ex is TrustDeclinedException) return (L.T("Not connected: the certificate of {0} was not trusted.", url), false);
        // The user's No and the administrator's lock are answers, not failures (review 2026-12-02).
        if (ex is UnsecuredDeclinedException) return (L.T("Not connected to {0}: you chose not to connect without security.", url), false);
        if (ex is PolicyLockedException locked) return (LockedText(locked.Action), false);
        // Under allowInsecure:false Secure stays ticked, for a server on this computer too (editor campaign 06):
        // "switch security off" would point at a box the user cannot untick.
        if (ex is UaConnectionException { NoSecuredEndpoint: true })
            return policy != null && !policy.Allows(PolicyAction.Insecure)
                ? (L.T("Not connected to {0}: it offers no secured endpoint, and your administrator allows connections with security only (policy.json).", url), false)
                : (L.T("{0} offers no secured endpoint. To connect to it, untick Secure: you are asked before it connects.", url), true);
        // The server's status about this computer's certificate, not one of its own (review of P2b, M10).
        var refused = ex is ClientRefusedException or UaConnectionException { ClientRefused: true };
        for (var inner = ex.InnerException; inner != null && !refused; inner = inner.InnerException)
            refused = inner is Opc.Ua.ServiceResultException { StatusCode: var code } && code == Opc.Ua.StatusCodes.BadSecurityChecksFailed;
        if (refused)
            return (L.T("The server at {0} did not accept this computer's certificate. Its administrator has to trust it; it is in '{1}'.", url, own), true);
        if (ex is UaConnectionException { CertificateProblem: not CertificateProblem.None } problem)
            return (CertificateProblemText(problem.CertificateProblem, url, problem.ProblemCertificate, pkiRoot), true);
        return (ex is UaConnectionException ? Why(ex) : L.T("Connecting to {0} failed: {1}", url, Why(ex)), true);
    }

    /// <summary>
    /// What is wrong with a server's certificate when trusting it would not help, and what does (industry round P2b):
    /// the clock, the CA's certificate or revocation list, the host, a revoked certificate.
    /// </summary>
    internal static string CertificateProblemText(CertificateProblem problem, string url, ServerCertificate? certificate, string pkiRoot)
    {
        var issuer = certificate?.Issuer ?? L.T("its issuer");
        string Day(DateTime d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return problem switch
        {
            CertificateProblem.TimeInvalid => (certificate == null
                    ? L.T("The certificate of {0} is not valid now.", url)
                    : L.T("The certificate of {0} is valid from {1} to {2}, not now.", url, Day(certificate.NotBefore), Day(certificate.NotAfter)))
                + " " + L.T("Check the clock of the PLC and of this computer: a PLC whose clock was not set makes its certificate in the past or the future. If both clocks are right, the certificate has expired: make the PLC a new one. Trusting it does not help."),
            CertificateProblem.IssuerMissing => L.T("The certificate of {0} is issued by '{1}', whose certificate this computer lacks. Copy the issuer's certificate (the CA of the plant) into '{2}' and its revocation list into '{3}'. Trusting the server's certificate alone does not help.",
                url, issuer, Path.Combine(pkiRoot, "issuer", "certs"), Path.Combine(pkiRoot, "issuer", "crl")),
            CertificateProblem.RevocationListMissing => L.T("The certificate of {0} is issued by '{1}', whose revocation list (CRL) this computer lacks, so it cannot tell whether the certificate was revoked. Copy the CA's revocation list into '{2}' (into '{3}' where the CA is trusted).",
                url, issuer, Path.Combine(pkiRoot, "issuer", "crl"), Path.Combine(pkiRoot, "trusted", "crl")),
            CertificateProblem.HostNameInvalid => L.T("The certificate of {0} was made for another host than {1}. Connect by a name or address the certificate names, or make the PLC a certificate for this address.",
                url, Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url),
            CertificateProblem.Revoked => L.T("The certificate of {0} was revoked by '{1}'. Ask the plant's administrator for the PLC's new certificate.", url, issuer),
            _ => L.T("The certificate of {0} cannot be used for this connection. Check it with Check security, or make the PLC a new one.", url),
        };
    }

    /// <summary>What the address space gets when there is room enough, and what it keeps when there is little.</summary>
    internal const double AddressRoom = 170, AddressLeast = 120;

    /// <summary>
    /// What a list below needs for its column header and two rows, beside the frame around it
    /// (tab, scroll bar, the line and buttons under it), measured: the editor's theme makes all
    /// of it much taller than WPF's own (editor run 2026-11-29); and what the lists keep at least.
    /// </summary>
    private const double LiveLeast = 90;

    private void ServerGrid_SizeChanged(object sender, SizeChangedEventArgs e) => KeepAddressRoom();

    private void ServerGrid_LayoutUpdated(object? sender, EventArgs e) => KeepAddressRoom();

    /// <summary>
    /// The lists below the address space (watched values, events, bindings, limits) give way
    /// before it does: in the editor, with its taller controls, they left the address space a
    /// strip of one line, in a smaller editor window none at all (editor campaign 2026-11-29).
    /// The toolbars above wrap with the width, so the room left is worked out from what they take.
    /// </summary>
    private void KeepAddressRoom()
    {
        if (!ServerGrid.IsLoaded || ServerGrid.RowDefinitions.Count < 6) return;
        var rows = ServerGrid.RowDefinitions;
        // The address space's row and the lists' row share what the toolbars above leave; of the
        // first, its hint line and margins are no room for the tree. Both measured: the editor's
        // theme makes them taller than WPF's own.
        var around = AddressTree.IsVisible ? Math.Max(0, rows[4].ActualHeight - AddressTree.ActualHeight) : 40;
        // The lists' margin, and a little to spare so the tree is not a pixel short.
        var free = rows[4].ActualHeight + rows[5].ActualHeight - around - 10;
        var list = LiveTabs.SelectedItem == EventsTab ? EventList : LiveTabs.SelectedItem == BindingsTab ? CheckList
            : LiveTabs.SelectedItem == LimitsTab ? LimitList : WatchList;
        var frame = LiveTabs.IsVisible && list.IsVisible ? Math.Max(0, LiveTabs.ActualHeight - list.ActualHeight) : 70;
        // Column header and two rows, as high as a row of the list is (measured where one is shown:
        // the editor's rows are taller than the font says), and the scroll bar under them.
        var row = list.Items.Count > 0 && list.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 } first
            ? first.ActualHeight : list.FontSize * 1.35 + 10;
        var twoRows = frame + 3 * row + SystemParameters.HorizontalScrollBarHeight;
        var max = Math.Max(LiveLeast, Math.Max(free - AddressRoom, Math.Min(twoRows, free - AddressLeast)));
        if (double.IsNaN(max) || Math.Abs(LiveTabs.MaxHeight - max) < 2) return;
        LiveTabs.MaxHeight = max;
    }

    private void InitServerTab()
    {
        EndpointBox.ItemsSource = _settings.RecentEndpoints;
        EndpointBox.Text = _settings.LastEndpointUrl ?? DefaultEndpoint;
        // Secure as the server typed was connected before; secured for any other (industry round P4).
        FollowSecurityOfEndpoint();
        MirrorMaxNodesBox.Text = _settings.MirrorMaxNodes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        InitSelection();
        InitBindingCheck();
        InitLimitWatch();
        UpdateServerState();
    }

    private async void AddressTree_KeyDown(object sender, KeyEventArgs e)
    {
        // Space checks or unchecks the selected node, as a click on its box does.
        if (e.Key == System.Windows.Input.Key.Space && AddressTree.SelectedItem is TreeViewItem { Header: StackPanel header }
            && header.Children.OfType<CheckBox>().FirstOrDefault() is { IsEnabled: true, Visibility: Visibility.Visible } check)
        {
            e.Handled = true;
            check.IsChecked = check.IsChecked != true;
            check.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            return;
        }
        if (e.Key != System.Windows.Input.Key.F5 || _client == null) return;
        e.Handled = true;
        if (await LoadRootAsync()) SetStatus(L.T("Address space reloaded."));
    }

    private void EndpointBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter || _client != null || _busy) return;
        e.Handled = true;
        ConnectButton_Click(sender, e);
    }

    /// <summary>Keeps an endpoint at the top of the recently used ones; <paramref name="show"/> puts it into the box.</summary>
    private void RememberEndpoint(string url, bool show = true)
    {
        _settings.RecentEndpoints.RemoveAll(u => string.Equals(u, url, StringComparison.OrdinalIgnoreCase));
        _settings.RecentEndpoints.Insert(0, url);
        if (_settings.RecentEndpoints.Count > 8) _settings.RecentEndpoints.RemoveRange(8, _settings.RecentEndpoints.Count - 8);
        _settings.Save();
        EndpointBox.ItemsSource = null;
        EndpointBox.ItemsSource = _settings.RecentEndpoints;
        if (show) EndpointBox.Text = url;
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_client != null)
        {
            await DisconnectAsync();
            return;
        }

        var url = EndpointBox.Text.Trim();
        _settings.LastEndpointUrl = url;
        _settings.Save();

        SetBusy(true, L.T("Connecting to {0} …", url));
        var token = BeginCancellable();
        try
        {
            var connected = await UntilCancelled(ConnectWithTrustPromptAsync(url, token), token, c => c.DisposeAsync().AsTask());
            // Closed while connecting: the session would stay open until the editor ends.
            if (_released)
            {
                await connected.DisposeAsync();
                return;
            }
            // The password did its work; it does not stay in the box (industry round P4).
            PasswordBox.Clear();
            await AttachClientAsync(connected, url);
        }
        // The stack wraps a cancellation in its own exceptions; what counts is that the user cancelled.
        catch (Exception) when (token.IsCancellationRequested && !_released)
        {
            PluginLog.Info($"Connecting to {url} cancelled.");
            SetStatus(L.T("Connecting to {0} cancelled.", url));
        }
        catch (Exception ex)
        {
            var (text, isError) = DescribeConnectFailure(ex, url, new UaConnectOptions { EndpointUrl = url }.PkiRoot, Policy);
            if (!isError) PluginLog.Info(text);
            else if (ex is UaConnectionException or ClientRefusedException) PluginLog.Error(text);
            else PluginLog.Error($"Connecting to {url} failed", ex);
            SetStatus(text);
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
            UpdateServerState();
        }
    }

    /// <summary>Takes a connected client: follows whether it answers, remembers the endpoint, shows the address space.</summary>
    internal async Task AttachClientAsync(UaClient client, string url)
    {
        // A server connected already is not connected twice: its values would come twice.
        if (_connections.FirstOrDefault(c => SameServer(c.Client, c.Url, client, url)) is { } existing)
        {
            // One whose connection is being restored is replaced: connecting again is what the user asks for.
            if (!existing.Client.Reachable)
            {
                await ReplaceConnectionAsync(existing, client, url);
                return;
            }
            await client.DisposeAsync();
            PluginLog.Info($"Already connected to {existing.Name} at {existing.Url}; {url} not connected again.");
            SetStatus(L.T("Already connected to {0} ({1}).", existing.Name, existing.Url));
            return;
        }
        var first = _connections.Count == 0;
        var connection = new ServerConnection(client, url, NameOf(client, url));
        _connections.Add(connection);
        if (Twins(connection).Count == 0) _bindingOwners.Add(connection);
        _boundValueReads++;
        ShareUnnamedBindings();
        FollowConnection(client);
        PluginLog.Info($"Connected to {url} ({client.SecurityMode}); {client.NamespaceTable.Count} namespaces.");
        SetStatus(first ? L.T("Connected to {0}.", url) : L.T("Connected to {0} as well; {1} servers now.", url, _connections.Count));
        RememberEndpoint(url, show: first);
        RememberServer(client, url);
        RefreshConnectionsBar();
        UpdateServerState();
        await LoadRootAsync();
        // The history says which server its rows came from; it stays across connections.
        AddConnectedRow(client);
        if (!first)
        {
            // Live values, the check, the limits and the events take the new server in.
            await FollowConnectionsAsync();
            RefreshDocumentServers();
            // Said last, so no other line covers it.
            if (Twins(connection).Count > 0)
            {
                TakeTwinPlace(connection);
                _boundValueReads++;
                await FollowConnectionsAsync();
            }
            WarnOfCertificateHost(client, url);
            return;
        }
        // Hidden events are not received: their list could not be seen.
        if (_settings.ReceiveEvents && Shown(PluginFeature.Events)) await StartEventsAsync();
        // The limits the document sets are watched from now on; without any, nothing is subscribed.
        await StartLimitWatchAsync();
        // The servers the document names besides this one are offered.
        RefreshDocumentServers();
        WarnOfCertificateHost(client, url);
    }

    /// <summary>The width the endpoint URL keeps at least before user, password and Secure leave its line.</summary>
    private const double EndpointRoom = 240;

    private void ConnectionBand_SizeChanged(object sender, SizeChangedEventArgs e) => FitConnectionBand();

    /// <summary>
    /// One line for the connection when the endpoint URL keeps room in it; else
    /// user, password and Secure go to a second line below it. The state beside
    /// the URL grows when connected, so this is asked again then.
    /// </summary>
    private void FitConnectionBand()
    {
        var width = ConnectionBand.ActualWidth;
        if (width <= 0) return;
        var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
        ConnectionPill.MaxWidth = double.PositiveInfinity;
        foreach (var part in new FrameworkElement[] { ConnectionPill, Credentials, ConnectCommands }) part.Measure(unbounded);
        var oneLine = ConnectionPill.DesiredSize.Width + EndpointRoom + Credentials.DesiredSize.Width + ConnectCommands.DesiredSize.Width;
        var twoLines = oneLine > width;
        // The state grows while serving ("serving at …"); beyond what leaves the URL its
        // room it is shortened, and the whole of it is the tooltip.
        var beside = ConnectCommands.DesiredSize.Width + (twoLines ? 0 : Credentials.DesiredSize.Width);
        ConnectionPill.MaxWidth = Math.Max(80, width - beside - EndpointRoom);
        Grid.SetRow(Credentials, twoLines ? 1 : 0);
        Grid.SetColumn(Credentials, twoLines ? 0 : 1);
        Grid.SetColumnSpan(Credentials, twoLines ? 3 : 1);
        Credentials.HorizontalAlignment = twoLines ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        Credentials.Margin = twoLines ? new Thickness(-8, 4, 0, 0) : new Thickness(0);
    }

    /// <summary>
    /// What is said at every connect to a server whose trusted certificate was made for another host: the stack takes
    /// it, and another machine at that address with that certificate's key would be taken too (industry round P2b).
    /// </summary>
    internal static string HostWarningText(string url, string names) =>
        L.T("Connected to {0}, but its certificate was made for another host: it names {1}. Make sure this is the server you mean; a name the certificate names is safer to connect by.", url, names);

    /// <summary>The row Host of the trust question, for a certificate made for another host.</summary>
    internal static string HostFact(string url, string names) =>
        L.T("made for {0}, not {1}", names, Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url);

    /// <summary>Says, last, that the certificate of a server just connected was made for another host.</summary>
    private void WarnOfCertificateHost(UaClient client, string url)
    {
        if (client.CertificateHostNames is not { } names) return;
        var warning = HostWarningText(url, names);
        PluginLog.Warn(warning);
        SetStatus(warning);
    }

    /// <summary>When a certificate is valid, for the dialog that asks to trust it.</summary>
    internal static string Validity(DateTime from, DateTime to, DateTime now)
    {
        // As every date of the plugin, whatever the regional settings say.
        var validFrom = from.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var validTo = to.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return to < now ? L.T("{0} to {1}  (expired)", validFrom, validTo) : L.T("{0} to {1}", validFrom, validTo);
    }

    /// <summary>
    /// Connects; if the server's certificate is unknown, shows it and asks,
    /// instead of trusting silently. Trusted, exactly that certificate is kept,
    /// so the next connection checks it again: a different one is asked about.
    /// </summary>
    private Task<UaClient> ConnectWithTrustPromptAsync(string url, CancellationToken ct) =>
        ConnectWithTrustPromptAsync(Options(url, SecurityToggle.IsChecked == true, UserBox.Text, PasswordBox.Password), ct);

    private async Task<UaClient> ConnectWithTrustPromptAsync(UaConnectOptions options, CancellationToken ct)
    {
        var url = options.EndpointUrl;
        try
        {
            return await UaClient.ConnectAsync(options, ct);
        }
        catch (UaConnectionException ex) when (ex.UntrustedCertificate is { } certificate)
        {
            var trust = DialogKit.Confirm(Window.GetWindow(this), "\uE72E", DialogKit.Verify, L.T("Trust this server?"),
                L.T("The server at {0} presents a certificate this computer does not know. Trust it only if it is the server you mean: compare the fingerprint with the one its administrator gives you. Trusted, it is kept; a server that later shows another certificate is asked about again.", url),
                L.T("Trust this certificate"),
                DialogKit.Facts(new (string, string, bool)[]
                    {
                        (L.T("Subject"), certificate.Subject, false),
                        (L.T("Issued by"), certificate.Issuer == certificate.Subject ? L.T("itself (self-signed)") : certificate.Issuer, false),
                        (L.T("Valid"), Validity(certificate.NotBefore, certificate.NotAfter, DateTime.Now), false),
                        (L.T("SHA-256"), certificate.Sha256, true),
                    }.Concat(ex.CertificateHostNames is { } names
                        // Made for another host: the stack does not check it, the person deciding is told (industry round P2b).
                        ? new[] { (L.T("Host"), HostFact(url, names), false) } : []).ToArray()),
                risky: true);
            if (!trust) throw new TrustDeclinedException();
            UaClient.TrustServer(certificate, options.PkiRoot);
            PluginLog.Info($"Trusted the certificate of {url}: {certificate.Subject}, SHA-256 {certificate.Sha256}.");
            try
            {
                return await UaClient.ConnectAsync(options, ct);
            }
            catch (UaConnectionException again) when (again.UntrustedCertificate != null)
            {
                // Its certificate is trusted now; what is refused is ours.
                PluginLog.Error(again.Message);
                throw new ClientRefusedException();
            }
        }
    }

    /// <summary>Find servers…: an address from a discovery server into the endpoint box.</summary>
    private void FindServersButton_Click(object sender, RoutedEventArgs e)
    {
        // The host of what is in the box, to ask there first; this computer otherwise.
        var where = Uri.TryCreate(EndpointBox.Text.Trim(), UriKind.Absolute, out var uri) ? uri.Host : "";
        var window = new FindServersWindow(where) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true || window.Chosen == null) return;
        TakeFoundServer(window.Chosen, window.Secure);
    }

    /// <summary>Check server: the instances below the selected node, or of the whole server, against their types.</summary>
    private async void CheckServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var client = ClientFor(L.T("Check server"));
        if (client == null) return;
        var start = SelectedNodeOf(client) is { NodeClass: "Object" or "Variable" } node ? node : null;
        SetBusy(true, start == null ? L.T("Checking the server against its types …") : L.T("Checking {0} against its types …", start.DisplayName));
        var token = BeginCancellable();
        try
        {
            var result = await OpcUaAml.Checks.ServerChecker.CheckAsync(client, start?.Address, ct: token);
            var findings = result.Findings;
            // The Check tab shows the server now: Trust signer… was for a Descriptor checked before, the report for a security check.
            ShowCheckCommands(security: false);
            var errors = findings.Count(f => f.Severity == OpcUaAml.Checks.Severity.Error);
            FindingList.ItemsSource = findings.Select(f => new FindingRow(f)).ToList();
            CheckTab.Header = findings.Count == 0 ? L.T("Check") : L.T("Check ({0})", findings.Count);
            var summary = L.T("Server {0}, {1} node(s) checked: {2} error(s), {3} warning(s).", client.EndpointUrl, result.Checked, errors, findings.Count - errors);
            if (findings.Count > 0)
                summary += " " + L.T("Rules: ") + string.Join("; ", findings.Select(f => f.Rule).Distinct().OrderBy(r => r)
                    .Select(r => $"{r} {L.T(OpcUaAml.Checks.Rules.Descriptions[r])}"));
            if (result.Truncated) summary += " " + L.T("The check stopped after {0} nodes; select a part of the server to check the rest.", result.Checked);
            CheckSummary.Text = summary;
            Tabs.SelectedItem = CheckTab;
            PluginLog.Info($"Server check of {client.EndpointUrl}{(start != null ? " below " + start.Address : "")}: {result.Checked} node(s), {errors} error(s), {findings.Count - errors} warning(s).");
            foreach (var f in findings) PluginLog.Info("  " + f);
            SetStatus(L.T("Server check: {0} error(s), {1} warning(s).", errors, findings.Count - errors));
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Checking the server cancelled."));
        }
        catch (Exception ex)
        {
            PluginLog.Error("Checking the server failed", ex);
            SetStatus(L.T("Checking the server failed: {0}", Why(ex)));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    private async void WatchButton_Click(object sender, RoutedEventArgs e)
    {
        var node = SelectedNode;
        var client = _client;
        if (node == null || client == null || node.NodeClass != "Variable") return;
        if (_watchRows.Any(r => r.Address == node.Address && ReferenceEquals(r.Client, client))) return;
        var row = new WatchRow { Address = node.Address, Node = node.DisplayName, Client = client, Server = NameOfServer(client) };
        // Its unit, where the server states one, before the first value arrives, so the
        // recording has it from the start; read once, a unit does not move.
        try
        {
            if (await client.ReadEngineeringUnitsAsync(node.Address) is { } unit) row.SetUnit(unit.DisplayName);
        }
        catch (Exception ex) { PluginLog.Info($"No unit read for {node.Address}: {ex.Message}"); }
        if (_released || !Connected(client) || _watchRows.Any(r => r.Address == node.Address && ReferenceEquals(r.Client, client))) return;
        _watchRows.Add(row);
        LiveTabs.SelectedItem = WatchTab;
        await RestartWatchAsync();
        // Save values… and Unwatch follow the list; nothing else would tell them now.
        UpdateServerState();
    }

    private async void UnwatchButton_Click(object sender, RoutedEventArgs e)
    {
        _watchRows.Clear();
        _recording.Clear();
        await RestartWatchAsync();
        UpdateServerState();
    }

    /// <summary>
    /// A value the watch received. A row no longer in the list (Stop watching, while
    /// values were still on their way) takes it no more, nor does the recording.
    /// </summary>
    internal void RecordWatchValue(WatchRow row, UaReadResult read)
    {
        if (!_watchRows.Contains(row)) return;
        row.Update(read);
        // With several servers the recording names the server too: the same node may be on each.
        _recording.Add(DateTimeOffset.Now, _connections.Count > 1 ? $"{row.Server}: {row.Node}" : row.Node, row.Unit, read);
    }

    /// <summary>How many values the watch recorded, for Save values….</summary>
    internal int RecordedValues => _recording.Count;

    /// <summary>Save values…: what the watch received, as CSV.</summary>
    private void SaveWatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recording.Count == 0)
        {
            SetStatus(L.T("The watch has received no value yet."));
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = L.T("Save the watched values"),
            Filter = CsvFilter(System.Globalization.CultureInfo.CurrentCulture),
            FileName = $"watch-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, _recording.ToCsv(null, (format, args) => L.T(format, args)), new System.Text.UTF8Encoding(true));
            var text = L.T("Saved {0} value(s) to {1}.", _recording.Count, dialog.FileName);
            if (_recording.Dropped > 0) text += L.T(" The {0} oldest were dropped to keep the list small.", _recording.Dropped);
            PluginLog.Info(text);
            SetStatus(text);
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Saving the watched values to {dialog.FileName} failed", ex);
            SetStatus(L.T("Saving the watched values failed: {0}", Why(ex)));
        }
    }

    /// <summary>
    /// One subscription for the whole list, recreated when the list changes.
    /// Quick clicks wait for each other, so no subscription is left behind.
    /// </summary>
    private async Task RestartWatchAsync()
    {
        await _watchGate.WaitAsync();
        try
        {
            if (_watch != null) { await _watch.DisposeAsync(); _watch = null; }
            WatchList.ItemsSource = _watchRows;
            UpdateLiveTabs();
            if (_watchRows.Count == 0) return;
            // The server sends every watched value once more; the recording keeps it once.
            _recording.Restarted();
            var parts = new List<IAsyncDisposable>();
            // One subscription for each server's rows; a server failing leaves the others watched.
            foreach (var group in _watchRows.Where(r => r.Client != null).GroupBy(r => r.Client!).ToList())
            {
                var client = group.Key;
                if (!Connected(client)) continue;
                var rows = group.ToDictionary(r => r.Address);
                try
                {
                    if (BeforeWatchSubscribe is { } hook) await hook(client);
                    parts.Add(await client.WatchAsync(rows.Keys.ToList(), r =>
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (rows.TryGetValue(r.Address, out var row)) RecordWatchValue(row, r);
                        })));
                }
                catch (Exception ex) when (!_released)
                {
                    PluginLog.Error($"Watching on {client.EndpointUrl} failed", ex);
                    SetStatus(L.T("Watching on {0} failed: {1}", NameOfServer(client), Why(ex)));
                }
            }
            var watch = new Subscriptions(parts);
            // Closed while the servers answered: no one would end these subscriptions.
            if (_released)
            {
                await watch.DisposeAsync();
                return;
            }
            _watch = watch;
        }
        // The plugin closed its session meanwhile; there is no one to tell.
        catch (Exception) when (_released)
        {
        }
        catch (Exception ex)
        {
            PluginLog.Error("Watching failed", ex);
            SetStatus(L.T("Watching failed: {0}", Why(ex)));
        }
        finally
        {
            _watchGate.Release();
        }
    }

    private async void ServeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_host != null)
        {
            await StopServingAsync(null);
            return;
        }
        var document = _document;
        if (document == null) return;
        if (!NumbersValid(ServePortBox)) return;
        var port = ValueOf(ServePortBox)!.Value;
        var network = ServeNetworkBox.IsChecked == true;
        var simulate = ServeSimulateBox.IsChecked == true;
        var withTypes = ServeTypesBox.IsChecked == true;
        SetBusy(true, L.T("Starting the document server …"));
        var token = BeginCancellable();
        try
        {
            // Cancelled while starting, the server ends and frees its port.
            var started = await AmlServerHost.StartAsync(document, new AmlServerOptions
            {
                Port = port, Network = network, Simulate = simulate, WithTypes = withTypes, Policy = Policy,
                Folders = KnownNodeSetFolders(_settings.NodeSetFolders, ModelsFolder, CloudCache, OpcfFolder, ServerNodeSetsFolder, ImportedFolder).ToList(),
            }, token);
            // Closed, or another document opened, while it started (the first start
            // makes a certificate and takes seconds): it would hold the port until the
            // editor ends, or serve a closed document.
            if (_released || !ReferenceEquals(_document, document))
            {
                await started.DisposeAsync();
                return;
            }
            _host = started;
            if (_host.CertificateReplaced)
                PluginLog.Info("The document server made itself a new certificate for its address; clients that trusted the old one ask again.");
            // Values edited in the document reach the served nodes; new or removed elements need a restart.
            _structureNoted = false;
            var host = _host;
            _hostFollow = host.FollowDocument(refresh => Dispatcher.BeginInvoke(() => { if (ReferenceEquals(_host, host)) refresh(); }), changed =>
            {
                if (changed > 0) PluginLog.Debug($"Served values updated: {changed}.");
                if (!host.StructureChanged || _structureNoted) return;
                _structureNoted = true;
                NoteServedStructureChanged();
            });
            var message = (network, simulate) switch
            {
                (true, true) => L.T("Serving {0} node(s) of this document at {1}, to other computers too, to trusted clients only (Clients…), with simulated values.", _host.Nodes, _host.EndpointUrl),
                (true, false) => L.T("Serving {0} node(s) of this document at {1}, to other computers too, to trusted clients only (Clients…).", _host.Nodes, _host.EndpointUrl),
                (false, true) => L.T("Serving {0} node(s) of this document at {1}, to this computer only, with simulated values.", _host.Nodes, _host.EndpointUrl),
                _ => L.T("Serving {0} node(s) of this document at {1}, to this computer only.", _host.Nodes, _host.EndpointUrl),
            };
            if (_host.ServedTypes.Count > 0) message += L.T(" With the types of {0}.", string.Join(", ", _host.ServedTypes));
            if (_host.MissingTypes.Count > 0) message += L.T(" No NodeSet found for {0}; instances of their types are served as plain objects.", string.Join(", ", _host.MissingTypes));
            if (_host.Alarms > 0) message += L.T(" It raises {0} alarm(s) of the document.", _host.Alarms);
            // Alarm elements it does not raise are served as plain objects; the log says why.
            foreach (var skipped in _host.SkippedAlarms) PluginLog.Warn("Alarm not raised: " + skipped);
            if (_host.SkippedAlarms.Count > 0) message += L.T(" {0} alarm(s) are not raised; the log says why.", _host.SkippedAlarms.Count);
            PluginLog.Info(message);
            SetStatus(message);
            if (_client == null) EndpointBox.Text = _host.EndpointUrl;
        }
        catch (Exception) when (token.IsCancellationRequested && !_released)
        {
            SetStatus(L.T("Starting the document server cancelled."));
        }
        catch (Exception ex)
        {
            PluginLog.Error("Starting the document server failed", ex);
            SetStatus(L.T("Starting the document server failed: {0}", Why(ex)));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
            UpdateServerState();
        }
    }

    /// <summary>
    /// What keeping values live follows: the bound values of this server, those
    /// bound to another server, and those this server does not have.
    /// </summary>
    internal static string LiveStartText(int count, int skipped, int notOnServer, string endpoint, IReadOnlyDictionary<string, int>? refusals = null)
    {
        var (missing, others) = Refused(notOnServer, refusals);
        if (count == 0 && notOnServer > 0 && others.Length == 0) return L.T("None of the {0} bound value(s) is on {1} (see log).", notOnServer, endpoint);
        if (count == 0 && notOnServer == 0) return Summaries.NothingBound;
        var text = count == 0 ? L.T("No bound value of {0} is followed", endpoint) : L.T("Following {0} bound value(s) of {1}", count, endpoint);
        if (skipped > 0) text += L.T("; {0} bound to another server left out", skipped);
        if (missing > 0) text += L.T("; {0} not on this server (see log)", missing);
        return text + others + ".";
    }

    /// <summary>
    /// The bindings the server refused: how many it does not have, and the others said by why
    /// ("; 400 not followed: the server allows no more monitored items (see log)"); without the
    /// statuses all of them count as not on the server.
    /// </summary>
    private static (int Missing, string Others) Refused(int notOnServer, IReadOnlyDictionary<string, int>? refusals)
    {
        if (refusals == null) return (notOnServer, "");
        var others = refusals.Where(r => r.Key is not ("BadNodeIdUnknown" or "BadNodeIdInvalid")).OrderBy(r => r.Key, StringComparer.Ordinal).ToList();
        var text = string.Concat(others.Select(r => L.T("; {0} not followed: {1} (see log)", r.Value, RefusalText(r.Key) ?? r.Key)));
        return (notOnServer - others.Sum(r => r.Value), text);
    }

    /// <summary>
    /// Says that the served document gained or lost elements, after what the
    /// command that changed it reported, not instead of it.
    /// </summary>
    internal void NoteServedStructureChanged()
    {
        var hint = L.T("Restart serving to show added or removed elements.");
        PluginLog.Info("Elements were added or removed; restart serving to show them.");
        if (StatusText.Text.Contains(hint, StringComparison.Ordinal)) return;
        SetStatus(StatusText.Text.Length > 0 ? StatusText.Text + "  " + hint : hint);
    }

    /// <summary>Stops the document server, if it runs; <paramref name="why"/> goes into the message.</summary>
    private async Task StopServingAsync(string? why)
    {
        var host = _host;
        if (host == null) return;
        _host = null;
        _hostFollow?.Dispose();
        _hostFollow = null;
        UpdateServerState();
        try { await host.DisposeAsync(); }
        catch (Exception ex) { PluginLog.Debug($"Stopping the document server: {ex.Message}"); }
        var message = why == null ? L.T("Document server stopped.") : L.T("Document server stopped: {0}.", why);
        PluginLog.Info(message);
        SetStatus(message);
    }

    /// <summary>
    /// The clients a server offered to the network refused, to trust, and those
    /// it trusts, to keep or drop: checked means admitted.
    /// </summary>
    private void ServeClients_Click(object sender, RoutedEventArgs e) => Guard(L.T("Changing the trusted clients"), () =>
    {
        var refused = AmlServerHost.RejectedClients();
        var trusted = AmlServerHost.TrustedClients();
        if (refused.Count + trusted.Count == 0)
        {
            SetStatus(L.T("No client has tried to connect to the document server over the network yet."));
            return;
        }
        var rows = refused.Select(c => new ChecklistWindow.Row(L.T("{0}  (refused)", c.Subject), c, false, c.Thumbprint))
            .Concat(trusted.Select(c => new ChecklistWindow.Row(c.Subject, c, true, c.Thumbprint))).ToList();
        var window = new ChecklistWindow(L.T("Clients of the document server"),
            L.T("Offered to the network, the document server admits only clients whose certificate is checked here. Check a refused client only if you know it; compare its thumbprint with the one the client shows."), rows, "\uE72E")
        { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true) return;
        var admitted = window.Checked.Cast<ClientCertificate>().ToHashSet();
        foreach (var c in refused.Where(admitted.Contains)) { AmlServerHost.TrustClient(c); PluginLog.Info($"Trusted client {c.Subject} ({c.Thumbprint})."); }
        foreach (var c in trusted.Where(c => !admitted.Contains(c))) { AmlServerHost.DistrustClient(c); PluginLog.Info($"No longer trusted: {c.Subject} ({c.Thumbprint})."); }
        SetStatus(L.T("Trusted clients changed; they apply from a client's next connection."));
    });

    internal async Task DisconnectAsync()
    {
        // The commands go first: ending the subscriptions of a server that is gone
        // takes as long as the stack waits, and meanwhile nothing may use the session
        // or start a second disconnect.
        var clients = _connections.Select(c => c.Client).ToList();
        _connections.Clear();
        _lostClients.Clear();
        if (_checkedOn != null) LetCheckedGo();
        AddressTree.Items.Clear();
        RefreshConnectionsBar();
        SetBusy(true, L.T("Disconnecting …"));
        try
        {
            await StopValueCommandsAsync();
            foreach (var client in clients) await client.DisposeAsync();
        }
        finally
        {
            SetBusy(false, null);
            UpdateServerState();
        }
        RefreshDocumentServers();
        PluginLog.Info("Disconnected.");
        SetStatus(L.T("Disconnected."));
    }

    // ── address space tree ──────────────────────────────────────────────────

    private UaBrowseItem? SelectedNode => (AddressTree.SelectedItem as TreeViewItem)?.Tag as UaBrowseItem;

    private void AddressTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) => ShowNodeDetails();

    /// <summary>Fills the details of the node selected in the tree, again after it was bound or unbound.</summary>
    private async void ShowNodeDetails()
    {
        UpdateServerState();
        var version = ++_detailsVersion;
        NodeDetails.Children.Clear();
        NodeDetails.RowDefinitions.Clear();
        _shownValue = null;
        var node = SelectedNode;
        var client = _client;
        if (node == null || client == null) return;

        DetailRow(L.T("Name"), node.DisplayName, bold: true);
        DetailRow(L.T("Class"), node.NodeClass);
        DetailRow(L.T("NodeId"), node.Address.ToString(), mono: true, copy: true);
        if (node.BrowseName != node.DisplayName) DetailRow(L.T("BrowseName"), node.BrowseName);
        if (node.ReferenceType.Length > 0) DetailRow(L.T("Held by"), node.ReferenceType);
        var typeRow = node.TypeDefinition != null ? DetailRow(L.T("Type"), node.TypeDefinition.ToString(), mono: true) : null;
        var valueRow = node.NodeClass == "Variable" ? DetailRow(L.T("Value"), "…", mono: true) : null;
        if (valueRow != null) _shownValue = (node.Address, valueRow, client);
        var element = MirroredElement(node.Address);
        if (element != null) DetailRow(L.T("In document"), ElementPath(element), select: element);
        foreach (var boundElement in BoundTo(node.Address)) DetailRow(L.T("Bound to"), ElementPath(boundElement), select: boundElement);

        if (typeRow != null && node.TypeDefinition != null)
        {
            try
            {
                var type = await client.DescribeAsync(node.TypeDefinition);
                if (version != _detailsVersion) return;
                var inDocument = TypeIndex().ContainsKey(node.TypeDefinition with { ServerUri = null });
                typeRow.Text = inDocument ? type.DisplayName : L.T("{0}   (not imported)", type.DisplayName);
                typeRow.FontFamily = FontFamily;
                typeRow.ToolTip = node.TypeDefinition.ToString();
            }
            catch (Exception) { /* keep the NodeId */ }
        }
        if (valueRow != null)
        {
            try
            {
                var r = await client.ReadAsync(node.Address);
                if (version != _detailsVersion) return;
                valueRow.Text = r.Good ? $"{r.ValueText}" : r.Status;
                if (r.Good) valueRow.ClearValue(TextBlock.ForegroundProperty);
                else valueRow.Foreground = new SolidColorBrush(Color.FromRgb(0xD0, 0x40, 0x40));
                if (r.Good && r.DataType != null) DetailRow(L.T("DataType"), r.DataType);
            }
            catch (Exception ex) { valueRow.Text = Why(ex); }
            // The unit, where the server states one (EngineeringUnits, OPC 10000-8).
            try
            {
                var unit = await client.ReadEngineeringUnitsAsync(node.Address);
                if (version != _detailsVersion) return;
                if (unit != null)
                {
                    var unitRow = DetailRow(L.T("Unit"), unit.DisplayName);
                    if (unit.Description.Length > 0) unitRow.ToolTip = unit.Description;
                }
            }
            catch (Exception ex) { PluginLog.Info($"No unit read for {node.Address}: {ex.Message}"); }
            await AddHistoryRowAsync(node, client, version);
        }
    }

    /// <summary>The variable whose value the node details show, and where; null for none.</summary>
    private (UaNodeAddress Address, TextBlock Text, UaClient Client)? _shownValue;

    /// <summary>
    /// A live value of the variable the node details show: the same number as
    /// in the document, not the one read when it was selected. Live updates
    /// arrive on the UI thread.
    /// </summary>
    private void ShowLiveValue(UaClient client, LiveUpdate update)
    {
        // A node of another server than this value's shows its own.
        if (_shownValue is not { } shown || update.Address is not { } changed || !ReferenceEquals(shown.Client, client)) return;
        if (changed with { ServerUri = null } != shown.Address with { ServerUri = null }) return;
        shown.Text.Text = update.Value ?? "";
        shown.Text.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>Adds a label and a value to the node details; returns the value's text block to fill in later.</summary>
    internal TextBlock DetailRow(string label, string value, bool mono = false, bool bold = false, bool copy = false, InternalElementType? select = null)
    {
        var row = NodeDetails.RowDefinitions.Count;
        NodeDetails.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var name = new TextBlock { Text = label, Foreground = ThemePalette.Current(this).Muted, Margin = new Thickness(0, 2, 12, 2) };
        Grid.SetRow(name, row);
        NodeDetails.Children.Add(name);
        var text = new TextBlock
        {
            Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2),
            FontFamily = mono ? new FontFamily("Consolas") : FontFamily,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        };
        var cell = new DockPanel();
        if (copy)
        {
            var button = new Button
            {
                Content = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = "\uE8C8", FontSize = 11 },
                ToolTip = L.T("Copy the {0}", label), Padding = new Thickness(3, 1, 3, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            };
            System.Windows.Automation.AutomationProperties.SetName(button, L.T("Copy the {0}", label));
            button.Click += (_, __) => CopyText(value);
            DockPanel.SetDock(button, Dock.Right);
            cell.Children.Add(button);
        }
        if (select != null)
        {
            // Below the path, not beside it: in a narrow plugin (700 DIP) the path beside the button
            // wrapped character by character (editor campaign 06). The whole path in the tooltip too.
            var link = new Button
            {
                Content = L.T("Select"), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 2, 0, 2),
                HorizontalAlignment = HorizontalAlignment.Left, ToolTip = L.T("Select the element in the editor"),
            };
            link.Click += (_, __) => Selected?.Invoke(this, new SelectionEventArgs(select));
            DockPanel.SetDock(link, Dock.Bottom);
            cell.Children.Add(link);
            text.ToolTip = value;
        }
        cell.Children.Add(text);
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, 1);
        NodeDetails.Children.Add(cell);
        return text;
    }

    /// <summary>The element that mirrors a node in the hierarchy named under 'into', if any.</summary>
    private InternalElementType? MirroredElement(UaNodeAddress address) =>
        TakenIndex().TryGetValue(address with { ServerUri = null }, out var e) ? e : null;

    internal static string ElementPath(InternalElementType e)
    {
        var parts = new List<string>();
        for (CAEXBasicObject? o = e; o is CAEXObject c; o = c.CAEXParent as CAEXBasicObject)
        {
            parts.Insert(0, c.Name);
            if (c is InstanceHierarchyType) break;
        }
        return string.Join("/", parts);
    }

    // ── into the document ───────────────────────────────────────────────────

    /// <summary>Where NodeSets fetched from servers are kept, one folder per server.</summary>
    internal static string ServerNodeSetsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "server-nodesets");

    private async void ServerTypesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var client = ClientFor(L.T("Types of the server"));
        if (client == null || _busy) return;
        IReadOnlyList<ServerNamespace> namespaces;
        SetBusy(true, L.T("Reading the server's namespaces …"));
        try
        {
            namespaces = await ServerNodeSets.ListAsync(client);
        }
        catch (Exception ex)
        {
            PluginLog.Error("Reading the namespaces failed", ex);
            SetStatus(L.T("Reading the namespaces failed: {0}", Why(ex)));
            return;
        }
        finally
        {
            SetBusy(false, null);
        }

        var picker = new NamespacePickerWindow(namespaces.Where(n => n.Index > 0).ToList(), _document != null) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() != true || picker.Selected is not { } ns) return;

        var folder = Path.Combine(ServerNodeSetsFolder, SafeFileName(client.ServerUri ?? client.EndpointUrl));
        ServerNodeSetFiles files;
        SetBusy(true, L.T("Reading the NodeSet of {0} …", ns.Uri));
        // Rebuilding a large namespace by browsing takes a while; it writes files only.
        var token = BeginCancellable();
        try
        {
            Directory.CreateDirectory(ModelsFolder);
            var catalog = NodeSetCatalog.Create(KnownNodeSetFolders(_settings.NodeSetFolders, ModelsFolder, CloudCache, OpcfFolder, ServerNodeSetsFolder, ImportedFolder));
            files = await ServerNodeSets.FetchForImportAsync(client, ns.Uri, catalog, folder,
                new ServerNodeSetOptions { IncludeInstances = picker.IncludeInstances }, token);
            foreach (var set in files.NodeSets)
            {
                PluginLog.Info($"{set.ModelUri}: {set.NodeCount} node(s) from the "
                               + (set.Source == ServerNodeSetSource.NamespaceFile ? "file the server publishes." : "server's address space (rebuilt by browsing)."));
                foreach (var note in set.Notes) PluginLog.Info($"{set.ModelUri}: {note}");
            }
        }
        // Closed meanwhile: its session ended with it; there is no one to tell.
        catch (Exception) when (_released)
        {
            return;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            PluginLog.Info($"Reading the NodeSet of {ns.Uri} cancelled.");
            SetStatus(L.T("Reading the NodeSet of {0} cancelled.", ns.Uri));
            return;
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Reading the NodeSet of {ns.Uri} failed", ex);
            SetStatus(L.T("Reading the NodeSet of {0} failed: {1}", ns.Uri, Why(ex)));
            return;
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
        // Closed or disconnected while reading: the files are written, and nothing more is done with them.
        if (_released || !Connected(client)) return;

        try
        {
            switch (picker.Action)
            {
                case NamespaceAction.Import when _document is { } document:
                    await ImportFileAsync(document, files.Paths[0], new[] { folder, ModelsFolder });
                    break;
                case NamespaceAction.Modeler:
                    if (!Shown(PluginFeature.Modeler)) { GoTo(ModelerTab, PluginFeature.Modeler); return; }
                    if (!MayReplaceModel()) return;
                    Tabs.SelectedItem = ModelerTab;
                    if (!await EnsureModelerAsync()) return;
                    if (NodeSetInfo.TryRead(files.Paths[0]) is { } info) OpenInModeler(info, ModelerCatalog(folder));
                    else SetStatus(L.T("The NodeSet of {0} could not be read back from {1}.", ns.Uri, files.Paths[0]));
                    break;
                case NamespaceAction.Save:
                    var dialog = new SaveFileDialog
                    {
                        Title = L.T("Save the NodeSet of {0}", ns.Uri),
                        Filter = L.T("OPC UA NodeSet (*.xml)|*.xml"),
                        FileName = Path.GetFileName(files.Paths[0]),
                    };
                    if (dialog.ShowDialog() != true) return;
                    File.Copy(files.Paths[0], dialog.FileName, true);
                    SetStatus(L.T("Saved the NodeSet of {0} to {1}.", ns.Uri, dialog.FileName));
                    break;
            }
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Taking the NodeSet of {ns.Uri} failed", ex);
            SetStatus(L.T("Taking the NodeSet of {0} failed: {1}", ns.Uri, Why(ex)));
        }
    }

    private void BindButton_Click(object sender, RoutedEventArgs e) => Guard(L.T("Binding"), () =>
    {
        var node = SelectedNode;
        var document = _document;
        if (node == null || document == null || _client == null) return;

        // The element selected in the editor is chosen already (Drath, 2026-11-21).
        var inEditor = ElementSelectedInEditor(document);
        var picker = new ElementPickerWindow(document, L.T("Bind {0} to", node.DisplayName), inEditor) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() != true || picker.Selected is not { } element) return;
        BindTo(node, element);
    });

    /// <summary>
    /// Bind to element… and an element dropped on a node: the element gets the node's address
    /// as its NodeId attribute (after asking, when it is bound to another node) and, for a
    /// variable, a Value attribute.
    /// </summary>
    private void BindTo(UaBrowseItem node, InternalElementType element) => Guard(L.T("Binding"), () =>
    {
        var client = _client;
        if (client == null || _document == null) return;

        var bound = node.Address with { ServerUri = client.ServerUri };
        UaNodeAddress? before = null;
        try { before = AnnexANodeId.Of(element); }
        catch (AddressingException) { /* an alias or browse path; replaced below after asking */ }
        var hasNodeId = element.Attribute["NodeId"] != null;
        if (hasNodeId && before != bound
            && !DialogKit.Confirm(Window.GetWindow(this), "\uE71B", DialogKit.Relate, L.T("Replace the binding?"),
                L.T("'{0}' is bound to another node already. Binding it to {1} replaces that NodeId.", element.Name, node.DisplayName),
                L.T("Replace"),
                DialogKit.Facts((L.T("Now"), before?.ToString() ?? L.T("(a browse path or alias)"), true), (L.T("New"), bound.ToString(), true)),
                risky: true))
            return;

        // Named in the status: the other elements on the node, not this one bound again.
        var others = BoundTo(node.Address).Where(e => e.Node != element.Node).ToList();
        Bind(element, bound, node.NodeClass);
        RefreshBound();
        var message = $"Bound {node.Address} to '{element.Name}'.";
        PluginLog.Info(message + (before != null && before != bound ? $" It was bound to {before}." : ""));
        SetStatus(L.T("Bound {0} to '{1}'.", node.Address, element.Name) + L.T(" Press Ctrl+S to save."));
        Selected?.Invoke(this, new SelectionEventArgs(element));
        if (node.NodeClass == "Variable") BoundValueRead = ReportBoundValueAsync(client, node.Address, element, others);
    });

    /// <summary>The read after the last binding; done when none is under way. Tests await it.</summary>
    internal Task BoundValueRead { get; private set; } = Task.CompletedTask;

    private int _boundValueReads;

    /// <summary>
    /// Reads a variable once after binding and says what the plant has, beside what the model
    /// holds when that differs. The model's value is left as it is: the difference is the user's
    /// to see. A read overtaken by a later binding says nothing.
    /// </summary>
    private async Task ReportBoundValueAsync(UaClient client, UaNodeAddress address, InternalElementType element, IReadOnlyList<InternalElementType> others)
    {
        var read = ++_boundValueReads;
        var model = element.Attribute["Value"]?.Value;
        string text;
        try
        {
            var r = await client.ReadAsync(address);
            text = !r.Good ? L.T("'{0}' is bound; reading its value failed: {1}", element.Name, r.Status)
                : !string.IsNullOrEmpty(model) && model != r.ValueText
                    ? L.T("'{0}' is bound. The plant shows {1}, the model holds {2}.", element.Name, PlantValue(r.ValueText), Shorten(model))
                    : L.T("'{0}' is bound. The plant shows {1}.", element.Name, PlantValue(r.ValueText));
        }
        catch (Exception ex)
        {
            PluginLog.Info($"Reading {address} after binding failed: {ex.Message}");
            text = L.T("'{0}' is bound; reading its value failed: {1}", element.Name, Why(ex));
        }
        if (read != _boundValueReads) return;
        if (others.Count > 0) text += L.T(" The variable is bound to {0} as well.", string.Join(", ", others.Select(ElementPath)));
        SetStatus(text + L.T(" Press Ctrl+S to save."));
    }

    /// <summary>The plant's value in a sentence: "no value" for none, not a gap (cleanup 2026-12-01).</summary>
    internal static string PlantValue(string? text) => string.IsNullOrEmpty(text) ? L.T("no value") : Shorten(text);

    /// <summary>A value for the status line: at most 60 characters, cut with "…".</summary>
    internal static string Shorten(string? text) =>
        text == null ? "" : text.Length <= 60 ? text : text[..59] + "…";

    /// <summary>
    /// Unbinds <paramref name="only"/>, or every element bound to the node when null: their
    /// NodeId attribute goes, the Value stays as the model's. Binding again is a drag away,
    /// so there is no asking first. Values kept live drop them within two seconds.
    /// </summary>
    internal void Unbind(UaNodeAddress address, InternalElementType? only, UaClient? client = null) => Guard(L.T("Unbinding"), () =>
    {
        var elements = only != null ? [only] : BoundTo(address, client).ToList();
        if (elements.Count == 0) return;
        // A read after binding that ends now would say "is bound" (cleanup 2026-12-01).
        _boundValueReads++;
        foreach (var e in elements) e.Attribute["NodeId"]?.Remove();
        RefreshBound();
        PluginLog.Info($"Unbound {string.Join(", ", elements.Select(ElementPath))} from {address}.");
        var message = elements.Count == 1
            ? L.T("Unbound '{0}' from {1}.", elements[0].Name, address)
            : L.T("Unbound {0} element(s) from {1}.", elements.Count, address);
        SetStatus(message + L.T(" The value stays in the model.") + L.T(" Press Ctrl+S to save."));
    });

    /// <summary>Write value…: the selected variable's type and value now, a new value typed and checked, then written.</summary>
    private async void WriteButton_Click(object sender, RoutedEventArgs e)
    {
        var node = SelectedNode;
        var client = _client;
        if (node is not { NodeClass: "Variable" } || client == null || _busy) return;
        if (LockedNow(PolicyAction.Write)) return;
        UaVariableInfo info;
        UaReadResult now;
        var range = UaValueRange.None;
        var rangesUnknown = false;
        string? modelUnit = null;
        IReadOnlyList<Limit> limits = [];
        // Busy while it reads, so no other command starts meanwhile and has its busy state cleared.
        SetBusy(true, L.T("Reading '{0}' …", node.DisplayName));
        try
        {
            info = await client.DescribeVariableAsync(node.Address);
            now = await client.ReadAsync(node.Address);
            // The unit and the ranges the dialog shows and checks; a server that cannot say has none.
            try { range = (await client.ReadRangesAsync([node.Address]))[0]; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Said in the dialog too (review 2026-12-02): the value is not checked against them.
                rangesUnknown = true;
                PluginLog.Warn($"The ranges of {node.Address} could not be read: {ex.Message}");
            }
            if (_document is { } document)
            {
                try { limits = (await LimitWatch.LimitsAsync(document, client)).Where(l => l.Address == node.Address).ToList(); }
                catch (Exception ex) when (ex is not OperationCanceledException) { PluginLog.Info($"No limits of the model read for {node.Address}: {ex.Message}"); }
                try { modelUnit = (await ModelValues.ModelUnitsAsync(document, client, node.Address)).FirstOrDefault(); }
                catch (Exception ex) when (ex is not OperationCanceledException) { PluginLog.Info($"No unit of the model read for {node.Address}: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Reading {node.Address} before writing failed", ex);
            SetStatus(L.T("Reading '{0}' failed: {1}", node.DisplayName, Why(ex)));
            return;
        }
        finally { SetBusy(false, null); }
        if (_released || !Connected(client)) return;
        if (!info.Writable)
        {
            SetStatus(L.T("The server lets '{0}' only be read.", node.DisplayName));
            return;
        }
        var window = new WriteValueWindow(node.DisplayName, node.Address.ToString(), info,
            now.Good ? ValueEntry.ToText(info.BuiltInType, info.ValueRank, now.Value) : "", range, limits, modelUnit, rangesUnknown) { Owner = Window.GetWindow(this) };
        if ((ShowWriteValue != null ? ShowWriteValue(window) : window.ShowDialog()) != true)
        {
            // Cancelled: the status line said "Reading …" until something else wrote it.
            if (!_released) SetStatus(L.T("Nothing written into '{0}'.", node.DisplayName));
            return;
        }
        var text = window.Input.Text;
        SetBusy(true, L.T("Writing '{0}' …", node.DisplayName));
        try
        {
            var result = await client.WriteValueAsync(node.Address, text);
            PluginLog.Info($"Write {text} to {node.Address}: {result.Status}.");
            SetStatus(result.Good ? L.T("Wrote {0} into '{1}'.", text, node.DisplayName) : L.T("The server did not write '{0}': {1}", node.DisplayName, result.Status));
            if (result.Good && _shownValue is { } shown && shown.Address == node.Address)
            {
                var back = await client.ReadAsync(node.Address);
                if (back.Good) shown.Text.Text = back.ValueText ?? "";
            }
        }
        catch (ValueEntryException ex) { SetStatus(ValueTexts.Describe(ex)); }
        catch (WriteOutcomeUnknownException ex)
        {
            // It may be on the plant: read back once, where the server answers again.
            PluginLog.Warn($"Write {text} to {node.Address}: no answer ({ex.Status}); it may have reached the plant.");
            string? back = null;
            try { if (await client.ReadAsync(node.Address) is { Good: true } read) back = read.ValueText; }
            catch (Exception readEx) { PluginLog.Info($"Reading {node.Address} back failed: {readEx.Message}"); }
            SetStatus(WriteUnknownText(node.DisplayName, ex.Status, back));
        }
        catch (WriteAuditException ex)
        {
            PluginLog.Error(ex.Message);
            SetStatus(WriteLogUnavailableText(ex));
        }
        catch (PolicyLockedException ex) { SetStatus(LockedText(ex.Action)); }
        catch (Exception ex)
        {
            PluginLog.Error($"Writing {node.Address} failed", ex);
            SetStatus(L.T("Writing '{0}' failed: {1}", node.DisplayName, Why(ex)));
        }
        finally { SetBusy(false, null); }
    }

    /// <summary>Call method…: the selected method on the object above it in the address space, with typed arguments.</summary>
    private async void CallButton_Click(object sender, RoutedEventArgs e)
    {
        var item = AddressTree.SelectedItem as TreeViewItem;
        var client = _client;
        if (item?.Tag is not UaBrowseItem { NodeClass: "Method" } method || client == null || _busy) return;
        if (LockedNow(PolicyAction.Call)) return;
        if ((item.Parent as TreeViewItem)?.Tag is not UaBrowseItem target)
        {
            SetStatus(L.T("'{0}' has no object above it in the address space to be called on.", method.DisplayName));
            return;
        }
        UaMethodInfo info;
        SetBusy(true, L.T("Reading '{0}' …", method.DisplayName));
        try { info = await client.DescribeMethodAsync(method.Address); }
        catch (Exception ex)
        {
            PluginLog.Error($"Reading the arguments of {method.Address} failed", ex);
            SetStatus(L.T("Reading the arguments of '{0}' failed: {1}", method.DisplayName, Why(ex)));
            return;
        }
        finally { SetBusy(false, null); }
        if (_released || !Connected(client)) return;
        // The status line says what the last call in the dialog came to, not
        // "Reading …" (editor round of 2026-12-11).
        string? last = null;
        var window = new CallMethodWindow(method.DisplayName, target.DisplayName, info, async inputs =>
        {
            UaCallResult answer;
            try { answer = await client.CallAsync(target.Address, method.Address, inputs); }
            catch (WriteOutcomeUnknownException ex)
            {
                PluginLog.Warn($"Call {method.Address} on {target.Address}: no answer ({ex.Status}); it may have run.");
                last = CallUnknownText(method.DisplayName, ex.Status);
                SetStatus(last);
                throw;
            }
            catch (Exception ex) when (ex is not ValueEntryException)
            {
                last = L.T("Calling '{0}' failed: {1}", method.DisplayName, Why(ex));
                throw;
            }
            PluginLog.Info($"Call {method.Address} on {target.Address} ({string.Join(", ", inputs)}): {answer.Status}"
                           + string.Concat(answer.Outputs.Select(o => $"; {o.Name} = {o.Value}")));
            last = L.T("Called '{0}': {1}", method.DisplayName, answer.Status);
            return answer;
        }) { Owner = Window.GetWindow(this) };
        await (ShowCallMethod ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
        if (!_released) SetStatus(last ?? L.T("'{0}' was not called.", method.DisplayName));
    }

    /// <summary>Shows the dialog of Call method…; tests replace it.</summary>
    internal Func<CallMethodWindow, Task>? ShowCallMethod { get; set; }

    /// <summary>Shows the dialog of Write value…; tests replace it.</summary>
    internal Func<WriteValueWindow, bool?>? ShowWriteValue { get; set; }

    /// <summary>
    /// Bind model…: the variables below the selected object (the whole server
    /// without one) are read, a variable is proposed for each value of a model
    /// of the user's own, and what is ticked in the dialog is bound.
    /// </summary>
    private async void BindModelButton_Click(object sender, RoutedEventArgs e)
    {
        var document = _document;
        if (document == null || _busy) return;
        var client = ClientFor(L.T("Bind model"));
        if (client == null) return;
        var models = ModelBindRows.Models(document).ToList();
        // An element of one's own selected in the editor, of this document, is the model first offered.
        if (_editorSelection is InternalElementType selected && ReferenceEquals(selected.CAEXDocument, document)
            && ModelBindRows.IsOwn(selected) && selected.InternalElement.Any())
            models.Insert(0, selected);
        if (models.Count == 0)
        {
            SetStatus(L.T("The document has no model of your own to bind: an InstanceHierarchy with an element for each value."));
            return;
        }
        var start = SelectedNodeOf(client) is { NodeClass: "Object" } node ? node : null;
        SetBusy(true, start == null ? L.T("Reading the server's variables …") : L.T("Reading the variables below {0} …", start.DisplayName));
        var token = BeginCancellable();
        CollectedVariables found;
        IReadOnlyDictionary<System.Xml.Linq.XElement, UaNodeAddress> resolved;
        try
        {
            found = await ServerVariables.CollectAsync(client, start?.Address, ct: token);
            // Values bound by a browse path or an alias: the server says which variables they take.
            resolved = await ModelBinder.ResolveIndirectAsync(document, client, token);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Reading the server's variables cancelled."));
            return;
        }
        catch (Exception ex)
        {
            PluginLog.Error("Reading the server's variables failed", ex);
            SetStatus(L.T("Reading the server's variables failed: {0}", Why(ex)));
            return;
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
        // Another document opened, the plugin closed or the server left while reading:
        // the models are those of a document no longer open.
        if (_released || !ReferenceEquals(_document, document) || !Connected(client)) return;
        if (found.Variables.Count == 0)
        {
            SetStatus(start == null ? L.T("The server has no variables to bind.") : L.T("The server has no variables below {0}.", start.DisplayName));
            return;
        }
        if (found.Unbrowsed > 0)
        {
            PluginLog.Warn($"Bind model: {found.Unbrowsed} node(s) could not be browsed.");
            SetStatus(L.T("{0} node(s) of the server could not be browsed; the proposals may lack what is below them.", found.Unbrowsed));
        }

        var window = new ModelBindWindow(models, models[0], found, start?.DisplayName ?? WholeServer(client), resolved, client.Serves) { Owner = Window.GetWindow(this) };
        if (window.ShowDialog() != true) return;
        int bound;
        try { bound = ModelBinder.Apply(window.Kept, client.ServerUri); }
        catch (Exception ex)
        {
            PluginLog.Error("Binding the model failed", ex);
            SetStatus(L.T("Binding the model failed: {0}", Why(ex)));
            return;
        }
        foreach (var p in window.Kept) PluginLog.Info($"Bound {p.Variable!.Address} to '{p.Signal.PathText}'.");
        SetStatus(L.T("Bound {0} value(s) of '{1}' to the server.", bound, window.ModelName) + L.T(" Press Ctrl+S to save."));
        UpdateServerState();
    }

    /// <summary>
    /// Gives <paramref name="element"/> the node's address as its NodeId attribute
    /// (Annex A), and for a variable a Value attribute: reading and keeping values
    /// live take only elements that have one, so a variable bound without it was
    /// never read.
    /// </summary>
    internal static void Bind(InternalElementType element, UaNodeAddress bound, string nodeClass)
    {
        AnnexANodeId.Write(element, bound);
        if (nodeClass == "Variable" && element.Attribute["Value"] == null) element.Attribute.Append("Value");
    }

    /// <summary>
    /// The element selected in the editor, when it is one of <paramref name="document"/>. The editor
    /// passes on what its attribute pane selects too (showing an element there selects one of its
    /// attributes), so an attribute stands for the element that holds it.
    /// </summary>
    internal InternalElementType? ElementSelectedInEditor(CAEXDocument document)
    {
        for (var o = _editorSelection; o != null; o = o.CAEXParent as CAEXBasicObject)
        {
            if (o is InternalElementType element) return ReferenceEquals(element.CAEXDocument, document) ? element : null;
            if (o is not AttributeType) return null;
        }
        return null;
    }

    // ── binding by dragging an element of the editor onto a node ────────────

    /// <summary>The node of the address space marked as the target of a drag.</summary>
    private TreeViewItem? _dropTarget;

    /// <summary>
    /// What a drag from the editor's tree may do over <paramref name="item"/> of the address
    /// space: Move (the only effect the editor allows) over an object or a variable, when an
    /// InternalElement of the open document is dragged and a server is connected; else None.
    /// </summary>
    internal DragDropEffects DragEffect(TreeViewItem? item, IDataObject data) =>
        item?.Tag is UaBrowseItem { NodeClass: not "Method" } && _client != null && !_busy
        && EditorDrag.ElementOf(data, _document) != null
            ? DragDropEffects.Move
            : DragDropEffects.None;

    /// <summary>
    /// A drop on <paramref name="item"/>: selects the node and returns the binding, to be run once
    /// the drag has ended (it may ask before replacing a binding); null when nothing is to be bound.
    /// </summary>
    internal Action? DropOn(TreeViewItem? item, IDataObject data)
    {
        if (DragEffect(item, data) != DragDropEffects.Move || EditorDrag.ElementOf(data, _document) is not { } element) return null;
        var node = (UaBrowseItem)item!.Tag;
        item.IsSelected = true;
        return () => BindTo(node, element);
    }

    /// <summary>The item of the address space under a drag, or null outside the address space.</summary>
    private TreeViewItem? AddressItemAt(object? source)
    {
        TreeViewItem? item = null;
        for (var d = source as DependencyObject; d != null;
             d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (item == null && d is TreeViewItem found) item = found;
            if (ReferenceEquals(d, AddressTree)) return item;
        }
        return null;
    }

    /// <summary>Marks the node a drop would bind to; null takes the mark away.</summary>
    private void MarkDropTarget(TreeViewItem? item)
    {
        if (ReferenceEquals(item, _dropTarget)) return;
        _dropTarget?.ClearValue(Control.BackgroundProperty);
        _dropTarget = item;
        _dropTarget?.SetResourceReference(Control.BackgroundProperty, "Ua.CardHover");
    }

    private void EditorDragOver(DragEventArgs e)
    {
        var item = AddressItemAt(e.OriginalSource);
        e.Effects = DragEffect(item, e.Data);
        MarkDropTarget(e.Effects == DragDropEffects.Move ? item : null);
        e.Handled = true;
    }

    private void EditorDrop(DragEventArgs e)
    {
        MarkDropTarget(null);
        var bind = DropOn(AddressItemAt(e.OriginalSource), e.Data);
        e.Effects = bind != null ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        // Bound after the drag: the editor's drag loop still runs while Drop is handled.
        if (bind != null) Dispatcher.BeginInvoke(bind);
    }

    private async void SnapshotButton_Click(object sender, RoutedEventArgs e)
    {
        var document = _document;
        if (document == null || _connections.Count == 0) return;
        SetBusy(true, L.T("Reading current values …"));
        var token = BeginCancellable();
        try
        {
            // All values are read before any is written: cancelled while reading, the document is as it was.
            // Server by server; each binding is read from the server it names.
            var results = new List<SnapshotResult>();
            foreach (var client in _connections.Select(c => c.Client).ToList()) results.Add(await ValueSnapshot.ApplyAsync(document, client, token));
            var n = results.Count;
            var read = results.Sum(r => r.Read);
            var failed = results.Sum(r => r.Failed);
            // Each server skips what the others read: n - 1 times every value read, n times one left out.
            var skipped = Math.Max(0, (results.Sum(r => r.Skipped) - (n - 1) * (read + failed)) / Math.Max(1, n));
            var result = new SnapshotResult(read, failed, skipped, results.SelectMany(r => r.Problems).ToList());
            foreach (var p in result.Problems) PluginLog.Warn(p);
            PluginLog.Info($"Snapshot from {Servers()}: {result}.");
            SetStatus(Summaries.Snapshot(result, Servers()));
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Reading current values cancelled."));
        }
        catch (Exception ex)
        {
            PluginLog.Error("Snapshot failed", ex);
            SetStatus(L.T("Snapshot failed: {0}", Why(ex)));
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
    }

    /// <summary>Shows the dialog of Write model values to the plant…; tests answer it without a window.</summary>
    internal Func<ModelValuesWindow, Task>? ShowModelValues { get; set; }

    private async void WriteModelButton_Click(object sender, RoutedEventArgs e) => await WriteModelValuesAsync();

    /// <summary>
    /// Write model values to the plant…: the values bound below the element selected in
    /// the editor (all without one) beside the plant's, and the ticked ones written.
    /// </summary>
    internal async Task WriteModelValuesAsync()
    {
        var document = _document;
        if (document == null || _busy) return;
        if (LockedNow(PolicyAction.Write)) return;
        var client = ClientFor(L.T("Write model values to the plant"));
        if (client == null) return;
        // A twin not chosen takes no bound value: written there, they would reach another machine (review of P2b, I1).
        if (TwinNotChosen(client))
        {
            var alone = _connections.FirstOrDefault(c => ReferenceEquals(c.Client, client)) is { } connection && Twins(connection).Count == 0;
            SetStatus(TwinNotChosenText(NameOfServer(client), client.ServerUri ?? "", alone));
            return;
        }
        var under = ElementSelectedInEditor(document);
        SetBusy(true, L.T("Comparing the model's values with the plant …"));
        var token = BeginCancellable();
        IReadOnlyList<ModelValueRow> rows;
        try { rows = await ModelValues.CompareAsync(document, client, under, token); }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Comparing the values cancelled."));
            return;
        }
        catch (Exception ex)
        {
            PluginLog.Error("Comparing the model's values with the plant failed", ex);
            SetStatus(L.T("Comparing the values failed: {0}", Why(ex)));
            return;
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
        if (_released || !ReferenceEquals(_document, document) || !Connected(client)) return;
        if (rows.Count == 0)
        {
            SetStatus(under == null ? NothingBoundTo(client) : _connections.Count > 1
                ? L.T("No value below '{0}' is bound to {1}.", under.Name, NameOfServer(client))
                : L.T("No value below '{0}' is bound to this server.", under.Name));
            return;
        }
        // What the comparison found, while the window is open; not "Comparing …" any more.
        // Conflicts and texts that are no value said too, which the window lists (review 2026-12-02).
        var found = L.T("{0} of {1} bound value(s) differ from the plant.", rows.Count(r => r.State == ModelValueState.Differs), rows.Count);
        var conflicts = rows.Count(r => r.State == ModelValueState.Conflict);
        var invalid = rows.Count(r => r.State == ModelValueState.NotAValue);
        if (conflicts > 0) found += " " + L.T("{0} in conflict: elements bound to one variable hold different values.", conflicts);
        if (invalid > 0) found += " " + L.T("{0} hold no value of the variable's type.", invalid);
        SetStatus(found);
        var scope = under == null ? L.T("all bound values") : L.T("below '{0}'", ElementPath(under));
        var window = new ModelValuesWindow(rows, NameOfServer(client), client.EndpointUrl, scope, async (chosen, stopAtRefusal, each, stop) =>
        {
            // One after another, the stop looked at between two values (industry round P4).
            var report = await ModelValues.WriteEachAsync(client, chosen, stopAtRefusal, each, stop);
            var results = report.Results;
            foreach (var (row, result) in results) PluginLog.Info($"Write {row.ModelText} of {row.What} to {row.Address}: {result.Status}.");
            if (report.Stopped != ModelValueStop.None)
                PluginLog.Warn($"Writing model values stopped ({report.Stopped}{(report.Problem != null ? ": " + report.Problem : "")}); {report.NotAttempted.Count} not attempted.");
            // Written is written: comparing again failing (the server gone, say) keeps the rows as they were.
            IReadOnlyList<ModelValueRow> again;
            var readAgain = true;
            try { again = await ModelValues.CompareAsync(document, client, under); }
            catch (Exception ex)
            {
                PluginLog.Warn($"Comparing again after writing failed: {ex.Message}");
                again = rows;
                readAgain = false;
            }
            return new ModelValuesWritten(again, results, report.NotAttempted, report.Stopped, report.Problem) { ReadAgain = readAgain };
        }) { Owner = Window.GetWindow(this) };
        await (ShowModelValues ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
        // Closed, or another document opened, while the window was open: what it says is not of this one (review 2026-12-02).
        if (_released || !ReferenceEquals(_document, document)) return;
        SetStatus(window.Unanswered + window.NotSent > 0
            // The connection lost: what got no answer may have reached the plant (whole-branch review, I1).
            ? L.T("Wrote {0} value(s) into the plant, {1} refused, {2} without an answer (they may have reached the plant), {3} not sent.",
                window.Written, window.Refused, window.Unanswered, window.NotSent + window.NotAttempted)
            : window.NotAttempted > 0
            ? L.T("Wrote {0} value(s) into the plant, {1} refused, {2} not attempted.", window.Written, window.Refused, window.NotAttempted)
            : window.Written + window.Refused > 0
            ? L.T("Wrote {0} value(s) into the plant, {1} refused.", window.Written, window.Refused)
            : L.T("Nothing was written into the plant."));
    }

    private async void LiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_live != null)
        {
            await StopLiveAsync();
            SetStatus(L.T("Live values stopped. Press Ctrl+S to save the last values."));
            return;
        }
        await StartLiveAsync(quiet: false);
    }

    /// <summary>
    /// Keeps the document's bound values live, each from the server it is bound to, on every
    /// server connected. <paramref name="quiet"/>: started anew after a server came or went;
    /// the status line says so only when nothing is followed any more.
    /// </summary>
    private async Task StartLiveAsync(bool quiet)
    {
        var document = _document;
        if (document == null || _connections.Count == 0 || _liveStarting) return;
        // A second click while the subscription is set up would start a second one.
        _liveStarting = true;
        UpdateServerState();
        var lives = new Dictionary<UaClient, LiveValues>();
        Exception? failed = null;
        try
        {
            // Writes run on the UI thread, and only while the same document is open.
            var token = new object();
            _liveToken = token;
            PluginLog.Info($"Live values start, update interval {_settings.LiveIntervalMs} ms.");
            foreach (var client in _connections.Select(c => c.Client).ToList())
            {
                try
                {
                    lives[client] = await LiveValues.FollowAsync(document, client,
                        write => Dispatcher.BeginInvoke(() => { if (ReferenceEquals(_document, document) && ReferenceEquals(_liveToken, token)) write(); }),
                        update =>
                        {
                            ShowLiveValue(client, update);
                            if (!_statusLine.MayShowLive(DateTime.Now)) return;
                            ShowStatus(L.T("Live: {0} = {1}  ·  {2} value(s) written.", update.What, update.Value, _live?.Updates ?? update.Updates));
                        },
                        quality: q => { if (ReferenceEquals(_liveToken, token)) TakeLiveQualities(client, q); },
                        publishingIntervalMs: _settings.LiveIntervalMs);
                }
                catch (Exception ex) when (!_released)
                {
                    // One server failing (or disconnected meanwhile) leaves the others live.
                    PluginLog.Error($"Live values of {client.EndpointUrl} failed", ex);
                    failed = ex;
                }
                if (DuringLiveStart is { } during)
                {
                    DuringLiveStart = null;
                    await during();
                }
            }
            // No server live at all: why, as with one server before.
            if (lives.Count == 0 && failed != null) throw failed;
            var live = new LiveSet(lives);
            // Closed or another document opened meanwhile: the subscriptions would stay with nothing to stop them.
            if (_released || !ReferenceEquals(_document, document) || !ReferenceEquals(_liveToken, token))
            {
                await live.DisposeAsync();
                return;
            }
            // A server disconnected meanwhile: its live values go.
            foreach (var gone in lives.Keys.Where(c => !Connected(c)).ToList())
            {
                await lives[gone].DisposeAsync();
                lives.Remove(gone);
            }
            _live = live = new LiveSet(lives);
            // Values written from now on are no change of bindings (whole-branch review, C1).
            KeepTargets(live);
            // Rows of a server no longer kept live (disconnected, replaced) leave Not current (whole-branch review, I3).
            PruneNotCurrent();
            foreach (var p in live.Problems) PluginLog.Warn(p);
            var message = LiveStartText(live.Count, live.Skipped, live.NotOnServer, Servers(), live.Refusals);
            PluginLog.Info(message);
            if (!quiet || live.Count == 0) SetStatus(message);
            if (live.Count == 0) await StopLiveAsync();
            else StartLiveCheck();
        }
        catch (Exception ex)
        {
            foreach (var l in lives.Values) await l.DisposeAsync();
            PluginLog.Error("Live values failed", ex);
            SetStatus(L.T("Live values failed: {0}", Why(ex)));
            await StopLiveAsync();
        }
        finally
        {
            _liveStarting = false;
            // Also when it ended early (another document opened meanwhile): the command is offered again.
            UpdateServerState();
        }
        if (_liveRestartPending)
        {
            _liveRestartPending = false;
            if (_live != null) await RestartLiveAsync();
        }
    }

    /// <summary>The server for status lines: its address, or how many there are.</summary>
    private string Servers() => _connections.Count == 1 ? _connections[0].Client.EndpointUrl : L.T("{0} servers", _connections.Count);

    /// <summary>
    /// An element bound, copied or deleted while values are live is followed or
    /// dropped within two seconds; the editor tells a plugin of no change, so the
    /// plugin looks. Looking is reading the document, cheap; only a change subscribes anew.
    /// </summary>
    private void StartLiveCheck()
    {
        _liveCheck?.Stop();
        _liveCheck = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _liveCheck.Tick += LiveCheck_Tick;
        _liveSeen = -1;
        _liveCheck.Start();
    }

    private async void LiveCheck_Tick(object? sender, EventArgs e)
    {
        var live = _live;
        if (live == null || _liveStarting || _liveChecking || _busy || _document == null) return;
        // Nothing but values written since the last look: no element to read (industry round P3).
        if (!BindingsMayHaveChanged(_liveSeen, ref _liveLookedAt, out var seen)) return;
        _liveChecking = true;
        try
        {
            var change = await live.FollowChangesAsync();
            _liveSeen = seen;
            if (change is not { } c)
            {
                if (ReferenceEquals(_live, live)) KeepTargets(live);
                return;
            }
            if (!ReferenceEquals(_live, live))
            {
                // Stopped meanwhile: the new subscriptions have no one to stop them.
                foreach (var fresh in c.Fresh) await fresh.DisposeAsync();
                return;
            }
            _live = c.Set;
            KeepTargets(_live);
            PruneNotCurrent();
            foreach (var p in _live.Problems) PluginLog.Warn(p);
            var text = LiveChangeText(c.Added, c.Removed, _live.Count, _live.NotOnServer, _live.Refusals);
            PluginLog.Info(text);
            var followed = _live;
            if (_live.Count == 0) await StopLiveAsync();
            // What the user's last command said is read first: the result of
            // Take into document was gone after 1.7 s (editor probe all11c).
            await _statusLine.WaitTillReadAsync(() => DateTime.Now, Task.Delay);
            if (followed.Count == 0)
            {
                if (_live == null) SetStatus(Summaries.NothingBound);
                UpdateServerState();
            }
            else if (ReferenceEquals(_live, followed)) SetStatus(text);
        }
        catch (Exception ex)
        {
            PluginLog.Error("Following changed bindings failed", ex);
        }
        finally
        {
            _liveChecking = false;
        }
    }

    /// <summary>What the status line says when keeping values live takes up changed bindings.</summary>
    internal static string LiveChangeText(IReadOnlyList<string> added, IReadOnlyList<string> removed, int count, int notOnServer = 0,
        IReadOnlyDictionary<string, int>? refusals = null)
    {
        var moved = added.Intersect(removed).ToList();
        string Names(IReadOnlyList<string> names) => names.Count <= 3 ? string.Join(", ", names) : L.T("{0} element(s)", names.Count);
        var parts = new List<string>();
        var newOnes = added.Except(moved).ToList();
        var gone = removed.Except(moved).ToList();
        if (newOnes.Count > 0) parts.Add(L.T("now also {0}", Names(newOnes)));
        if (gone.Count > 0) parts.Add(L.T("no longer {0}", Names(gone)));
        if (moved.Count > 0) parts.Add(L.T("{0} at another node", Names(moved)));
        // A bound element whose node the server lacks is named in the log, and counted here as at the start.
        var (missing, others) = Refused(notOnServer, refusals);
        var lacking = (missing > 0 ? L.T("; {0} not on this server (see log)", missing) : "") + others;
        return L.T("Live: {0}  ·  {1} value(s) followed{2}.", string.Join("; ", parts), count, lacking);
    }

    private async Task StopLiveAsync()
    {
        _liveCheck?.Stop();
        _liveCheck = null;
        var live = _live;
        _live = null;
        _liveToken = null;
        ClearNotCurrent();
        if (live != null)
        {
            PluginLog.Info($"Live values stopped after {live.Updates} value(s).");
            await live.DisposeAsync();
        }
        UpdateServerState();
    }

    /// <summary>"SignAndEncrypt Basic256Sha256" as "signed and encrypted, Basic256Sha256"; "None None" as "not secured".</summary>
    private static string SecurityText(string mode)
    {
        var parts = mode.Split(' ', 2);
        return parts[0] switch
        {
            "None" => L.T("not secured"),
            "Sign" => parts.Length > 1 ? L.T("signed, {0}", parts[1]) : L.T("signed"),
            "SignAndEncrypt" => parts.Length > 1 ? L.T("signed and encrypted, {0}", parts[1]) : L.T("signed and encrypted"),
            _ => mode,
        };
    }

    private void UpdateServerState()
    {
        var connected = _client != null;
        AddressTreeEmpty.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        // Not while connecting or while an operation uses the connection.
        ConnectButton.IsEnabled = !_busy;
        ConnectText.Text = connected ? L.T("Disconnect") : L.T("Connect");
        ConnectGlyph.Text = connected ? "\uE711" : "\uE703";
        EndpointBox.IsEnabled = !connected;
        FindServersButton.IsEnabled = !connected && !_busy;
        SecurityToggle.IsEnabled = !connected;
        UserBox.IsEnabled = !connected;
        PasswordBox.IsEnabled = !connected;
        ServerTypesButton.IsEnabled = connected && !_busy;
        // A method is shown to be called; binding, counting and taking are for objects and variables.
        var hasNode = connected && SelectedNode is { NodeClass: not "Method" } && _document != null && !_busy;
        MirrorButton.IsEnabled = connected && _document != null && !_busy
                                 && (_items.Count > 0 || SelectedNode is { NodeClass: not "Method" });
        InstancesOfButton.IsEnabled = connected && !_busy;
        LoadSelectionButton.IsEnabled = connected && _document != null && !_busy;
        PreviewButton.IsEnabled = connected && !_busy && (_items.Count > 0 || SelectedNode is { NodeClass: not "Method" });
        CheckServerButton.IsEnabled = connected && !_busy;
        // Without a connection too: it asks the address typed for its endpoints.
        CheckSecurityButton.IsEnabled = !_busy;
        NamespacesButton.IsEnabled = connected && !_busy;
        RemoveSelectionButton.IsEnabled = SelectionList.SelectedItem != null;
        ClearSelectionButton.IsEnabled = _items.Count > 0 || _excluded.Count > 0;
        BindButton.IsEnabled = hasNode;
        BindModelButton.IsEnabled = connected && _document != null && !_busy;
        BindListButton.IsEnabled = connected && _document != null && !_busy;
        SaveBindingsButton.IsEnabled = connected && _document != null && !_busy;
        SnapshotButton.IsEnabled = connected && _document != null && !_busy;
        WriteModelButton.IsEnabled = connected && _document != null && !_busy;
        CheckBindingsButton.IsEnabled = connected && _document != null && !_busy;
        LiveButton.IsEnabled = !_liveStarting && (_live != null || (connected && _document != null && !_busy));
        LiveText.Text = _live != null ? L.T("Stop keeping values live") : L.T("Keep document values live");
        LiveGlyph.Text = _live != null ? "\uE71A" : "\uE9D9";
        WatchButton.IsEnabled = connected && SelectedNode?.NodeClass == "Variable";
        AddServerButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        AddServerButton.IsEnabled = !_busy;
        ConnectionsBar.IsEnabled = !_busy;
        WriteButton.IsEnabled = connected && !_busy && SelectedNode?.NodeClass == "Variable";
        CallButton.IsEnabled = connected && !_busy && SelectedNode?.NodeClass == "Method";
        UnwatchButton.IsEnabled = connected && _watchRows.Count > 0;
        SaveWatchButton.IsEnabled = _watchRows.Count > 0 || _recording.Count > 0;
        UpdateEventCommands(connected);
        ServeText.Text = _host != null ? L.T("Stop serving") : L.T("Serve");
        ServeGlyph.Text = _host != null ? "\uE71A" : "\uE768";
        ServeGlyph.Foreground = _host != null ? new SolidColorBrush(Color.FromRgb(0xC0, 0x30, 0x30)) : (Brush)FindResource("Create");
        ServeButton.IsEnabled = (_host != null || _document != null) && !_busy;
        ServePortBox.IsEnabled = _host == null;
        ServeNetworkBox.IsEnabled = _host == null;
        ServeSimulateBox.IsEnabled = _host == null;
        ServeTypesBox.IsEnabled = _host == null;
        UpdatePracticePlantButton();
        // One look at each connection: its state may change while this runs.
        var states = _connections.Select(c => c.Client.ConnectionState).ToList();
        var reconnecting = states.Count(s => s.Kind == UaConnectionKind.Reconnecting);
        var refused = states.Count(s => s.Kind == UaConnectionKind.Refused);
        var lost = connected && reconnecting + refused > 0;
        var state = !connected ? L.T("Not connected")
            : _connections.Count > 1
                ? reconnecting > 0 ? L.T("Connected to {0} servers  ·  {1} reconnecting", _connections.Count, reconnecting)
                : refused > 0 ? L.T("Connected to {0} servers  ·  {1} not restored", _connections.Count, refused)
                : L.T("Connected to {0} servers", _connections.Count)
            // While disconnecting the list may be empty already, the tree not yet.
            : (states.Count > 0 ? ConnectionTip(states[0]) : null) ?? L.T("Connected  ·  {0}", SecurityText(_client!.SecurityMode));
        ServerStateText.Text = state + (_host != null ? L.T("  ·  serving at {0}", _host.EndpointUrl) : "");
        ConnectionDot.Fill = new SolidColorBrush(!connected ? Color.FromRgb(0x9A, 0xA0, 0xA6)
            : refused > 0 && reconnecting == 0 ? RefusedColor : lost ? ReconnectingColor : AnsweringColor);
        var palette = ThemePalette.Current(this);
        ConnectionPill.Background = connected ? palette.PillOn : palette.PillIdle;
        ConnectionPill.ToolTip = connected
            ? string.Join("\n", _connections.Select(c => ConnectionTip(c.Client.ConnectionState) is { } tip ? $"{c.Url}  ·  {tip}" : c.Url))
            : null;
        ApplyPolicy();
    }

    /// <summary>What the status line says when the write log cannot take the row before a write: nothing was written.</summary>
    internal static string WriteLogUnavailableText(WriteAuditException ex) =>
        L.T("Nothing was written: the write log cannot be written ({0}). Close it where it is open, or ask your administrator.", ex.Message);

    /// <summary>
    /// Saves a copy of the open document without the addresses of its servers,
    /// to pass it on; the open document stays as it is.
    /// </summary>
    /// <summary>"plant.amlx" gives "plant-without-addresses.amlx", in the same folder and of the same kind.</summary>
    internal static string CopyWithoutAddressesName(string documentPath) =>
        Path.Combine(Path.GetDirectoryName(documentPath) ?? "",
            Path.GetFileNameWithoutExtension(documentPath) + "-without-addresses" + Path.GetExtension(documentPath));

    /// <summary>
    /// Writes <paramref name="xml"/> (a copy of the document) without server addresses to
    /// <paramref name="target"/>; into a copy of the container when both are .amlx.
    /// </summary>
    internal static StripReport SaveCopyWithoutAddresses(System.Xml.Linq.XDocument xml, string? documentPath, string target)
    {
        var report = ServerAddresses.Strip(xml);
        if (documentPath != null && AmlContainers.IsContainerPath(documentPath) && AmlContainers.IsContainerPath(target) && File.Exists(documentPath))
            AmlContainers.CopyWithRoot(documentPath, xml, target);
        else
            xml.Save(target);
        return report;
    }

    private void StripAddressesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_document is not { } document)
        {
            SetStatus(L.T("Open a document first."));
            return;
        }
        var suggested = CopyWithoutAddressesName(_documentPath ?? "Document.aml");
        var container = AmlContainers.IsContainerPath(suggested);
        var dialog = new SaveFileDialog
        {
            Title = L.T("Save a copy without server addresses"),
            // A container is passed on as one, with its libraries and geometry.
            Filter = container ? L.T("AutomationML container (*.amlx)|*.amlx") : L.T("AutomationML (*.aml)|*.aml"),
            FileName = Path.GetFileName(suggested),
            InitialDirectory = _documentPath != null ? Path.GetDirectoryName(_documentPath) : null,
        };
        if (dialog.ShowDialog() != true) return;
        var documentPath = _documentPath;
        Guard(L.T("Saving the copy without server addresses"), () =>
        {
            var report = SaveCopyWithoutAddresses(new System.Xml.Linq.XDocument(document.CAEXFile.Node.Document!), documentPath, dialog.FileName);
            PluginLog.Info($"Copy without server addresses: {dialog.FileName}: {report}");
            foreach (var place in report.Remaining) PluginLog.Warn($"A host name still appears in the copy: {place}");
            SetStatus(L.T("Saved {0}: {1}.", Path.GetFileName(dialog.FileName), report)
                + (report.Remaining.Count > 0 ? L.T(" The log names each place.") : ""));
        });
    }
}
