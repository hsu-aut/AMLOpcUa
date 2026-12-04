// Several servers at once: a line has a PLC for each station, a model binds values
// to all of them. The plugin holds a list of connections in the order they were made.
// Commands on a node act on the server of that node (the current connection); the
// value commands (live values, watching, checking, limits, events) run on every
// server (OpcUaPlugin.Several.cs). One connection looks as before; from the second
// on, the connection band shows a dot for each and the address space a node for each.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>A connection to a server: the client, the address it was reached at, and the name it shows by.</summary>
internal sealed class ServerConnection(UaClient client, string url, string name)
{
    public UaClient Client { get; } = client;
    public string Url { get; } = url;
    public string Name { get; } = name;
}

public partial class OpcUaPlugin
{
    /// <summary>The connections, in the order they were made; the first is the one the value commands use.</summary>
    private readonly List<ServerConnection> _connections = new();

    internal IReadOnlyList<ServerConnection> Connections => _connections;

    /// <summary>The server of the node selected in the address space, else the first: the one a command acts on.</summary>
    private UaClient? _client => CurrentConnection?.Client;

    /// <summary>For tests: the client a command acts on now.</summary>
    internal UaClient? CurrentClient => _client;

    /// <summary>The server of the parts checked to take; null with none checked.</summary>
    private ServerConnection? _checkedOn;

    /// <summary>The server Take, Preview and the kept selection act on: that of the checked parts, else the node selected.</summary>
    internal UaClient? CheckedClient => (_items.Count > 0 || _excluded.Count > 0) && _checkedOn != null ? _checkedOn.Client : _client;

    /// <summary>For tests: how many parts are checked.</summary>
    internal int CheckedParts => _items.Count;

    /// <summary>
    /// Checking on <paramref name="connection"/>: checked parts belong to one server, so those
    /// of another are let go first, and the status line says so.
    /// </summary>
    private void CheckOn(ServerConnection? connection)
    {
        if (connection == null) return;
        if (_checkedOn != null && !ReferenceEquals(_checkedOn, connection) && (_items.Count > 0 || _excluded.Count > 0))
        {
            _items.Clear();
            _excluded.Clear();
            SetStatus(L.T("The parts checked on {0} were let go: checked parts belong to one server.", _checkedOn.Name));
        }
        _checkedOn = connection;
    }

    /// <summary>Whether the checked parts are those of <paramref name="connection"/>'s server.</summary>
    private bool CheckedHere(ServerConnection? connection) =>
        _checkedOn == null || connection == null || ReferenceEquals(_checkedOn, connection);

    /// <summary>
    /// With one connection it takes the bindings that name no server, as before; with several
    /// none does, so no value is read twice or written to the wrong plant.
    /// </summary>
    private void ShareUnnamedBindings()
    {
        _bindingOwners.RemoveAll(o => !_connections.Contains(o));
        foreach (var c in _connections)
        {
            c.Client.TakesUnnamedBindings = _connections.Count == 1;
            // Of servers that call themselves the same, only the one holding the bindings takes them: the one connected
            // before any twin, or the one the user gave them to; none is promoted unasked (review of P2b, I1).
            c.Client.TakesBindingsNamingItsServer = _bindingOwners.Contains(c);
        }
        _boundIndexes.Clear();
        _takenIndexes.Clear();
    }

    /// <summary>
    /// The connections that hold the values bound to their server's ApplicationUri: one connected with no twin, and of
    /// twins the one connected first or the one the user gave them to. One the user did not give them to stays without,
    /// also once its twin has left.
    /// </summary>
    private readonly List<ServerConnection> _bindingOwners = new();

    /// <summary>The other connections whose server calls itself as <paramref name="connection"/>'s does (the same ApplicationUri).</summary>
    private List<ServerConnection> Twins(ServerConnection connection) =>
        _connections.Where(c => !ReferenceEquals(c, connection) && c.Client.ServerUri != null && connection.Client.ServerUri != null
                                && OwnApplicationUris.Same(c.Client.ServerUri, connection.Client.ServerUri)).ToList();

    /// <summary>The twin of <paramref name="connection"/> that holds the values bound to their name; null for none.</summary>
    private ServerConnection? TwinOwner(ServerConnection connection) => Twins(connection).FirstOrDefault(_bindingOwners.Contains);

    /// <summary>Whether <paramref name="client"/> was not chosen to take the values bound to its name, as a twin of another.</summary>
    private bool TwinNotChosen(UaClient client) =>
        client.ServerUri != null && _connections.FirstOrDefault(c => ReferenceEquals(c.Client, client)) is { } c && !_bindingOwners.Contains(c);

    /// <summary>
    /// A server calling itself as others do joins: with no twin it holds the values bound to its name; with a twin
    /// holding them, it does not and the plugin says so; with twins none of which holds them, the user is asked.
    /// </summary>
    private void TakeTwinPlace(ServerConnection connection)
    {
        var twins = Twins(connection);
        if (twins.Count == 0)
        {
            _bindingOwners.Add(connection);
            return;
        }
        if (TwinOwner(connection) is { } owner)
        {
            var warning = TwinText(owner.Name, connection.Name, connection.Client.ServerUri ?? "");
            PluginLog.Warn(warning);
            SetStatus(warning);
            return;
        }
        OfferTwinBindings(connection, null);
    }

    /// <summary>
    /// The server holding the values bound to a name left (or none held them): the next twin is offered them, and takes
    /// them only when the user says so; else they go to no server, and the status line says so.
    /// </summary>
    private void OfferTwinBindings(ServerConnection candidate, string? left)
    {
        var uri = candidate.Client.ServerUri ?? "";
        var question = left != null
            ? L.T("{0} held the values bound to {1}. {2} calls itself {1} as well, but is another machine. Read and write the values bound to {1} from {2} now?", left, uri, candidate.Name)
            : L.T("{0} calls itself {1}, as another server connected does, and no server holds the values bound to {1}. Read and write them from {0}?", candidate.Name, uri);
        var yes = AskTwinOwner != null ? AskTwinOwner(question) : DialogKit.Confirm(Window.GetWindow(this), "", DialogKit.Danger,
            L.T("Give the bound values to {0}?", candidate.Name), question, L.T("Give them to {0}", candidate.Name), risky: true);
        if (yes)
        {
            _bindingOwners.Add(candidate);
            ShareUnnamedBindings();
            PluginLog.Info($"Values bound to {uri} now go to {candidate.Name} ({candidate.Url}), as the user chose.");
            SetStatus(L.T("Values bound to {0} now go to {1}.", uri, candidate.Name));
            return;
        }
        ShareUnnamedBindings();
        PluginLog.Warn($"Values bound to {uri} go to no server: {candidate.Name} ({candidate.Url}) calls itself so too and was not chosen.");
        SetStatus(L.T("Values bound to {0} go to no server now: {1} calls itself so too and was not chosen. Disconnect it and connect again to choose.", uri, candidate.Name));
    }

    /// <summary>
    /// The text when writing the model's values to a twin not chosen to take them: beside another server of that name, or
    /// alone once the one that held them left and they were not given to it (final review, M6).
    /// </summary>
    internal static string TwinNotChosenText(string server, string uri, bool alone) => alone
        ? L.T("{0} does not take the values bound to {1}: they were not given to it when the server that held them was disconnected. Disconnect it and connect again to give them to it. Nothing was written.", server, uri)
        : L.T("{0} is not chosen to take the values bound to {1}, as another server calls itself so too. Disconnect it and connect again to choose. Nothing was written.", server, uri);

    /// <summary>
    /// What is said when a server calls itself as an earlier one does: two PLCs of a series from one TIA Portal
    /// project have the same ApplicationUri, and the bindings, which name a server by it, cannot tell them apart.
    /// </summary>
    internal static string TwinText(string first, string second, string uri) =>
        L.T("{0} and {1} both call themselves {2}. Bindings name a server by this ApplicationUri and cannot tell the two apart: values bound to it are read from {0} only and written there only. Give the PLCs different application names (in TIA Portal, the name of the OPC UA server of each CPU), then connect again.",
            first, second, uri);

    private ServerConnection? CurrentConnection => ConnectionOf(AddressTree?.SelectedItem as DependencyObject);

    /// <summary>The first connection: the check and the limits keep it as the sign that they run.</summary>
    private UaClient? Primary => _connections.Count > 0 ? _connections[0].Client : null;

    /// <summary>Whether <paramref name="client"/> is still one of the connections.</summary>
    private bool Connected(UaClient? client) => client != null && _connections.Any(c => ReferenceEquals(c.Client, client));

    /// <summary>For tests: where the plugin's client keeps its certificates; the usual place when null.</summary>
    internal string? ClientPkiRoot { get; set; }

    /// <summary>For tests: answers the window of Add server; true connects.</summary>
    internal Func<AddServerWindow, bool>? ShowAddServer { get; set; }

    /// <summary>The connection a tree item belongs to: the server node above it, else the first connection.</summary>
    private ServerConnection? ConnectionOf(DependencyObject? item)
    {
        for (var o = item; o != null; o = (o as FrameworkElement)?.Parent)
            if (o is TreeViewItem { Tag: ServerConnection c }) return c;
        return _connections.FirstOrDefault();
    }

    /// <summary>
    /// Whether two clients are connected to the same server: the same address, or the same ApplicationUri with the
    /// same certificate (one server reached by two names). Two machines of a series may share their ApplicationUri;
    /// their certificates differ, and they are two servers (industry round P2b).
    /// </summary>
    private static bool SameServer(UaClient a, string urlA, UaClient b, string urlB) =>
        SameServer(urlA, a.ServerUri, a.ServerCertificateSha256, urlB, b.ServerUri, b.ServerCertificateSha256);

    internal static bool SameServer(string urlA, string? uriA, string? shaA, string urlB, string? uriB, string? shaB) =>
        string.Equals(urlA.TrimEnd('/'), urlB.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        || (uriA != null && uriB != null && OwnApplicationUris.Same(uriA, uriB)
            // A certificate not known on one side is no sign of one server: two addresses then are two servers (review of P2b, I1).
            && shaA != null && shaA == shaB);

    /// <summary>For tests: answers whether a server that calls itself as another takes the values bound to that name; true gives them.</summary>
    internal Func<string, bool>? AskTwinOwner { get; set; }

    /// <summary>The name of a new connection: the server's own, with its address where another connection has it already.</summary>
    private string NameOf(UaClient client, string url)
    {
        var name = client.ServerName;
        if (_connections.All(c => c.Name != name)) return name;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{name} ({uri.Host}:{uri.Port})" : $"{name} ({url})";
    }

    private void AddServerButton_Click(object sender, RoutedEventArgs e) => _ = AddServerAsync();

    /// <summary>Add server…: connects one more server, with the address, security and user its window gives.</summary>
    internal async Task AddServerAsync()
    {
        if (_busy) return;
        // Secured, whatever another server was connected with (industry round P4).
        var window = new AddServerWindow(_settings.RecentEndpoints, true) { Owner = Window.GetWindow(this) };
        window.Secure.IsEnabled = Policy.Allows(PolicyAction.Insecure);
        var ok = ShowAddServer != null ? ShowAddServer(window) : window.ShowDialog() == true;
        var url = window.Address.Text.Trim();
        if (!ok || url.Length == 0) return;
        var before = _connections.Count;
        SetBusy(true, L.T("Connecting to {0} …", url));
        var token = BeginCancellable();
        try
        {
            var options = Options(url, window.Secure.IsChecked == true, window.User.Text, window.Password.Password);
            var connected = await UntilCancelled(ConnectWithTrustPromptAsync(options, token), token, c => c.DisposeAsync().AsTask());
            if (_released)
            {
                await connected.DisposeAsync();
                return;
            }
            await AttachClientAsync(connected, url);
        }
        catch (Exception) when (token.IsCancellationRequested && !_released)
        {
            PluginLog.Info($"Connecting to {url} cancelled.");
            SetStatus(L.T("Connecting to {0} cancelled.", url));
        }
        catch (Exception ex)
        {
            var (text, isError) = DescribeConnectFailure(ex, url, Options(url, false, "", "").PkiRoot, Policy);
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
        // Bindings that name no server belong to none now: they are given one, once for a document.
        if (_connections.Count > before) await OfferAssignAsync();
    }

    /// <summary>How to connect to <paramref name="url"/>: secured or not, as a user or anonymous.</summary>
    private UaConnectOptions Options(string url, bool secure, string user, string password)
    {
        var options = new UaConnectOptions
        {
            EndpointUrl = url,
            UseSecurity = secure,
            UserName = string.IsNullOrWhiteSpace(user) ? null : user.Trim(),
            Password = password,
            Policy = Policy, ConfirmUnsecured = ConfirmUnsecuredAsync,
        };
        return ClientPkiRoot == null ? options : new UaConnectOptions
        {
            EndpointUrl = url, UseSecurity = secure, UserName = options.UserName, Password = password, PkiRoot = ClientPkiRoot,
            Policy = Policy, ConfirmUnsecured = ConfirmUnsecuredAsync,
        };
    }

    /// <summary>
    /// Ends the connection to one server; the others stay. Ending the first ends what the
    /// value commands do with it (live values, watching, checking, limits, events).
    /// </summary>
    internal async Task DisconnectAsync(UaClient client)
    {
        var connection = _connections.FirstOrDefault(c => ReferenceEquals(c.Client, client));
        // Not while a command uses a connection: it may be this one.
        if (connection == null || _busy) return;
        if (_connections.Count == 1)
        {
            await DisconnectAsync();
            return;
        }
        var held = _bindingOwners.Remove(connection);
        _connections.Remove(connection);
        _boundValueReads++;
        ShareUnnamedBindings();
        if (ReferenceEquals(_checkedOn, connection)) LetCheckedGo();
        _lostClients.Remove(client);
        SetBusy(true, L.T("Disconnecting …"));
        try
        {
            await LeaveValuesOfAsync(client);
            await client.DisposeAsync();
        }
        finally
        {
            SetBusy(false, null);
        }
        RefreshConnectionsBar();
        await LoadRootAsync();
        UpdateServerState();
        await FollowConnectionsAsync();
        RefreshDocumentServers();
        PluginLog.Info($"Disconnected from {connection.Name} ({connection.Url}).");
        SetStatus(L.T("Disconnected from {0}; {1} server(s) still connected.", connection.Name, _connections.Count));
        // The values bound to its name go to a twin only when the user says so (review of P2b, I1).
        if (held && _connections.FirstOrDefault(c => c.Client.ServerUri != null && connection.Client.ServerUri != null
                && OwnApplicationUris.Same(c.Client.ServerUri, connection.Client.ServerUri)) is { } twin)
        {
            OfferTwinBindings(twin, connection.Name);
            _boundValueReads++;
            await FollowConnectionsAsync();
        }
    }

    /// <summary>The checked parts of a server no longer connected are let go.</summary>
    private void LetCheckedGo()
    {
        _checkedOn = null;
        _items.Clear();
        _excluded.Clear();
        RefreshSelection();
    }

    /// <summary>Ends what the value commands do with the first server.</summary>
    private async Task StopValueCommandsAsync()
    {
        await StopLiveAsync();
        await StopEventsAsync();
        if (_watch != null) { await _watch.DisposeAsync(); _watch = null; }
        _watchRows.Clear();
        await StopBindingCheckAsync();
        await StopLimitWatchAsync();
        UpdateLiveTabs();
    }

    /// <summary>The dots of the connections, from the second on: name, address, whether it answers, and a cross to end it.</summary>
    private void RefreshConnectionsBar()
    {
        RefreshServerColumns();
        ConnectionsBar.Children.Clear();
        ConnectionsBar.Visibility = _connections.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_connections.Count < 2) return;
        var palette = ThemePalette.Current(this);
        foreach (var c in _connections)
        {
            var state = c.Client.ConnectionState;
            var reachable = state.Reachable;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Ellipse
            {
                Width = 8, Height = 8, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(DotColor(state)), ToolTip = ConnectionTip(state),
            });
            row.Children.Add(new TextBlock { Text = c.Name, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock
            {
                Text = reachable ? c.Url : state.Kind == UaConnectionKind.Refused ? L.T("{0} (not restored)", c.Url) : L.T("{0} (reconnecting)", c.Url),
                FontSize = 11, Margin = new Thickness(6, 0, 0, 0),
                Foreground = DialogKit.Muted, VerticalAlignment = VerticalAlignment.Center,
            });
            var close = new Button
            {
                Content = new TextBlock { Style = (Style)FindResource("IconText"), Text = "", FontSize = 9, Margin = new Thickness(0) },
                Padding = new Thickness(3, 1, 3, 1), Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Disconnect from {0}", c.Name),
            };
            System.Windows.Automation.AutomationProperties.SetName(close, L.T("Disconnect from {0}", c.Name));
            var client = c.Client;
            close.Click += async (_, _) => await DisconnectAsync(client);
            row.Children.Add(close);
            var chip = new Border
            {
                Child = row, CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 2, 4, 2), Margin = new Thickness(0, 4, 6, 0),
                Background = palette.PillOn,
                ToolTip = $"{c.Name}\n{c.Url}\n{c.Client.ServerUri}\n{SecurityText(c.Client.SecurityMode)}" + (ConnectionTip(state) is { } tip ? "\n" + tip : ""),
            };
            System.Windows.Automation.AutomationProperties.SetName(chip, c.Name);
            // A click on the dot selects the server in the address space.
            chip.MouseLeftButtonUp += (_, _) =>
            {
                if (AddressTree.Items.OfType<TreeViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, c)) is { } item) item.IsSelected = true;
            };
            ConnectionsBar.Children.Add(chip);
        }
    }

    /// <summary>The dot of a server that answers.</summary>
    internal static readonly Color AnsweringColor = Color.FromRgb(0x2E, 0x9E, 0x4F);

    /// <summary>The dot of a server whose connection is lost and being restored.</summary>
    internal static readonly Color ReconnectingColor = Color.FromRgb(0xE0, 0x8A, 0x00);

    /// <summary>The dot of a server whose connection was not restored: another server answers, or its certificate changed.</summary>
    internal static readonly Color RefusedColor = Color.FromRgb(0xD1, 0x34, 0x38);

    internal static Color DotColor(UaConnectionState state) => state.Kind switch
    {
        UaConnectionKind.Reconnecting => ReconnectingColor,
        UaConnectionKind.Refused => RefusedColor,
        _ => AnsweringColor,
    };

    /// <summary>What the dot of a connection being restored, or refused, says; null while it answers.</summary>
    internal static string? ConnectionTip(UaConnectionState state)
    {
        var since = state.SinceUtc.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return state.Kind switch
        {
            UaConnectionKind.Reconnecting when state.Reason is { Length: > 0 } reason =>
                L.T("Reconnecting since {0} (attempt {1}, {2})", since, Math.Max(1, state.Attempt), reason),
            UaConnectionKind.Reconnecting => L.T("Reconnecting since {0} (attempt {1})", since, Math.Max(1, state.Attempt)),
            UaConnectionKind.Refused => state.Refusal switch
            {
                UaRefusal.OtherServer => L.T("Not restored: another server answers here ({0})", state.Reason ?? ""),
                UaRefusal.CertificateChanged => L.T("Not restored: the server's certificate changed"),
                UaRefusal.Locked => L.T("Not restored: connections without security are locked by your administrator"),
                UaRefusal.CertificateNotTrusted when state.CertificateProblem != CertificateProblem.None =>
                    L.T("Not restored: the server's certificate {0} ({1})", ProblemShort(state.CertificateProblem), state.Reason ?? ""),
                _ => L.T("Not restored: the server's certificate is not trusted ({0})", state.Reason ?? ""),
            },
            _ => null,
        };
    }

    /// <summary>What is wrong with a certificate, in a few words for the dot of a connection not restored.</summary>
    private static string ProblemShort(CertificateProblem problem) => problem switch
    {
        CertificateProblem.TimeInvalid => L.T("is not valid now"),
        CertificateProblem.IssuerMissing => L.T("is issued by a CA this computer does not know"),
        CertificateProblem.RevocationListMissing => L.T("has no revocation list here"),
        CertificateProblem.HostNameInvalid => L.T("was made for another host"),
        CertificateProblem.Revoked => L.T("was revoked"),
        _ => L.T("cannot be used"),
    };

    /// <summary>What the status line says when a connection is lost, back, or refused; null for the attempts between.</summary>
    internal static string? ConnectionStateText(string server, UaConnectionState state, string? pkiRoot = null) => state.Kind switch
    {
        UaConnectionKind.Reconnecting when state.Attempt <= 1 =>
            L.T("Connection to {0} lost; it is being restored. Nothing has to be set up again.", server),
        UaConnectionKind.Restored =>
            L.T("Connection to {0} restored after {1} s; values go on.", server, Math.Max(1, (int)Math.Round(state.Outage.TotalSeconds))),
        UaConnectionKind.Refused => state.Refusal switch
        {
            UaRefusal.OtherServer => L.T("Another server answers at the address of {0} ({1}); the connection was not restored. Connect again to use it.", server, state.Reason ?? ""),
            UaRefusal.CertificateChanged => L.T("The certificate of {0} changed; the connection was not restored. Connect again to check the new one.", server),
            UaRefusal.Locked => L.T("The connection to {0} was not restored: connections without security are locked by your administrator.", server),
            UaRefusal.CertificateNotTrusted when state.CertificateProblem != CertificateProblem.None =>
                CertificateProblemText(state.CertificateProblem, server, state.ProblemCertificate, pkiRoot ?? new UaConnectOptions { EndpointUrl = "" }.PkiRoot)
                + " " + L.T("The connection was not restored; connect again once that is done."),
            _ => L.T("The certificate of {0} is not trusted ({1}); the connection was not restored. Connect again to check it.", server, state.Reason ?? ""),
        },
        _ => null,
    };

    /// <summary>
    /// What the status line says of a failure: that the connection is being restored, or was not,
    /// in the plugin's language where the core says so; else the exception's own words.
    /// </summary>
    internal static string Why(Exception ex) => ex switch
    {
        UaConnectionException { Reconnecting: true } => L.T("the connection to the server is being restored; try again once it is back"),
        UaConnectionException { Refusal: not UaRefusal.None } => L.T("the connection to the server was not restored; connect again"),
        _ => ex.Message,
    };

    /// <summary>Whether a connection is being restored: changed bindings are followed once it is back.</summary>
    private bool AnyReconnecting => _connections.Any(c => !c.Client.Reachable);

    /// <summary>
    /// Follows a client's connection: when it is lost and when it is back, the dots, the status
    /// line and the log say so. Live values, watching, the check, the limits and events go on by
    /// themselves; the client restores its subscriptions.
    /// </summary>
    private void FollowConnection(UaClient client)
    {
        client.Diagnostic += message => PluginLog.Info(message);
        client.ConnectionStateChanged += state => Dispatcher.BeginInvoke(() => ShowConnectionState(client, state));
    }

    internal void ShowConnectionState(UaClient client, UaConnectionState state)
    {
        if (!Connected(client)) return;
        var name = NameOfServer(client);
        if (ConnectionStateText(name, state, ClientPkiRoot) is { } text)
        {
            if (state.Kind == UaConnectionKind.Refused)
                PluginLog.Warn($"Connection to {name} ({client.EndpointUrl}) not restored: {state.Refusal} ({state.Reason}).");
            else if (state.Kind == UaConnectionKind.Restored)
                PluginLog.Info($"Connection to {name} ({client.EndpointUrl}) restored after {state.Outage.TotalSeconds:0} s, " +
                               $"{(state.NewSession ? "with a new session" : "the session kept")}, {state.Attempt} attempt(s); values go on.");
            else PluginLog.Warn($"Connection to {name} ({client.EndpointUrl}) lost ({state.Reason}); reconnecting.");
            SetStatus(text);
        }
        // The values shown from this server are not current while it is away; once back, they come anew.
        if (!state.Reachable) MarkStale(client, state.SinceUtc.ToLocalTime());
        else if (state.Kind == UaConnectionKind.Restored) ClearStale(client);
        RefreshConnectionsBar();
        RefreshServerDots();
        UpdateServerState();
    }

    /// <summary>The dots of the servers' nodes in the address space, as their connections are now.</summary>
    private void RefreshServerDots()
    {
        foreach (var item in AddressTree.Items.OfType<TreeViewItem>())
            if (item is { Tag: ServerConnection c, Header: StackPanel header } && header.Children.OfType<Ellipse>().FirstOrDefault() is { } dot)
            {
                dot.Fill = new SolidColorBrush(DotColor(c.Client.ConnectionState));
                dot.ToolTip = ConnectionTip(c.Client.ConnectionState);
            }
    }

    /// <summary>
    /// Connecting again to a server whose connection is being restored: the new connection takes
    /// the old one's place, its watched values and its share of live values, check, limits and
    /// events; the old one ends and stops trying.
    /// </summary>
    private async Task ReplaceConnectionAsync(ServerConnection existing, UaClient client, string url)
    {
        var old = existing.Client;
        var index = _connections.IndexOf(existing);
        var replacement = new ServerConnection(client, url, existing.Name);
        _connections[index] = replacement;
        if (_bindingOwners.Remove(existing)) _bindingOwners.Add(replacement);
        _boundValueReads++;
        ShareUnnamedBindings();
        if (ReferenceEquals(_checkedOn, existing)) LetCheckedGo();
        FollowConnection(client);
        foreach (var row in _watchRows.Where(r => ReferenceEquals(r.Client, old))) row.Client = client;
        // The old connection is no lost server any more: it ended (whole-branch review, I3).
        _lostClients.Remove(old);
        await StopEventsAsync(old);
        await old.DisposeAsync();
        PluginLog.Info($"Connected to {url} ({client.SecurityMode}) in place of the connection to {existing.Name} that was being restored.");
        SetStatus(L.T("The connection to {0} was being restored; the new one replaces it.", existing.Name));
        RememberEndpoint(url, show: index == 0);
        RememberServer(client, url);
        RefreshConnectionsBar();
        UpdateServerState();
        await LoadRootAsync();
        AddConnectedRow(client);
        await RestartWatchAsync();
        await FollowConnectionsAsync();
        RefreshDocumentServers();
    }

    /// <summary>The node of a server in the address space, from the second connection on.</summary>
    private TreeViewItem ServerItem(ServerConnection c)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new Ellipse
        {
            Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(DotColor(c.Client.ConnectionState)), ToolTip = ConnectionTip(c.Client.ConnectionState),
        });
        header.Children.Add(new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new TextBlock { Text = c.Url, Foreground = DialogKit.Muted, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var item = new TreeViewItem { Header = header, Tag = c, IsExpanded = true, ToolTip = $"{c.Url}\n{c.Client.ServerUri}" };
        System.Windows.Automation.AutomationProperties.SetName(item, c.Name);
        return item;
    }
}

/// <summary>Add server…: the address, security and user of one more server to connect.</summary>
public sealed class AddServerWindow : Window
{
    internal ComboBox Address { get; } = new() { IsEditable = true, Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
    internal CheckBox Secure { get; } = new() { Margin = new Thickness(0, 10, 0, 0) };
    internal TextBox User { get; } = new() { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
    internal PasswordBox Password { get; } = new() { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };

    public AddServerWindow(IEnumerable<string> recent, bool secure)
    {
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        foreach (var url in recent) Address.Items.Add(url);
        Secure.Content = L.T("Secure");
        Secure.IsChecked = secure;
        System.Windows.Automation.AutomationProperties.SetName(Address, L.T("Endpoint URL"));
        System.Windows.Automation.AutomationProperties.SetName(User, L.T("User name"));
        System.Windows.Automation.AutomationProperties.SetName(Password, L.T("Password"));

        var body = new StackPanel();
        body.Children.Add(DialogKit.Label(L.T("Endpoint URL"), 0));
        body.Children.Add(Address);
        body.Children.Add(Secure);
        body.Children.Add(DialogKit.Label(L.T("User name (empty for anonymous)")));
        body.Children.Add(User);
        body.Children.Add(DialogKit.Label(L.T("Password")));
        body.Children.Add(Password);

        var ok = DialogKit.Action(L.T("Connect"), primary: true);
        ok.Click += (_, _) => DialogResult = true;
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Connect one more server"),
            L.T("The servers connected already stay; the new one gets a node of its own in the address space."),
            body, null, ok, DialogKit.Action(L.T("Cancel"), cancel: true));
        Loaded += (_, _) => Address.Focus();
    }
}
