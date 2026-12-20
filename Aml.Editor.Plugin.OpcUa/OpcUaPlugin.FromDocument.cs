// Several servers, from the document: the bindings of a model of a whole line name
// the servers of its stations. The plugin remembers for each server it connected
// where it was reached, whether secured, and as which user (never the password);
// the status bar offers to connect the servers the document names and are not
// connected, and Connect all does it, asking once for what it does not know.
// Bindings that name no server belong to none while several are connected; the
// window Assign bindings gives them one, chosen beforehand where only one server
// has the variable. It opens by itself once for a document, after a server was
// added; else the status bar offers it.

using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>For tests: the settings, which the plugin saves as it goes.</summary>
    internal PluginSettings Settings => _settings;

    /// <summary>For tests: answers the window of Connect all; true connects.</summary>
    internal Func<ConnectAllWindow, bool>? ShowConnectAll { get; set; }

    /// <summary>For tests: connects a server of Connect all with the options planned, in place of the trust prompt.</summary>
    internal Func<UaConnectOptions, CancellationToken, Task<UaClient>>? ConnectDocumentServer { get; set; }

    /// <summary>For tests: answers the window of Assign bindings; true writes the servers chosen.</summary>
    internal Func<AssignBindingsWindow, bool>? ShowAssignBindings { get; set; }

    /// <summary>The servers the document's bindings name and no connection serves.</summary>
    internal IReadOnlyList<NamedServer> MissingServers { get; private set; } = [];

    /// <summary>The bindings that name no server, while several servers are connected; else none.</summary>
    private IReadOnlyList<UnnamedBinding> _unnamed = [];

    /// <summary>The document Assign bindings opened by itself for already; it does so once.</summary>
    private CAEXDocument? _assignOfferedFor;

    /// <summary>The document the status line told of its servers, and how many; told again when they change.</summary>
    private (CAEXDocument? Document, int Missing) _toldServers;

    /// <summary>Remembers where a server was reached, secured or not, and as which user; the password never.</summary>
    private void RememberServer(UaClient client, string url)
    {
        if (string.IsNullOrEmpty(client.ServerUri)) return;
        // One server for each URI, and one for each address: another answering there now replaces it.
        _settings.KnownServers.RemoveAll(k => OwnApplicationUris.Same(k.ServerUri, client.ServerUri) || SameAddress(k.Url, url));
        _settings.KnownServers.Insert(0, new KnownServer { ServerUri = client.ServerUri, Url = url, Secure = client.Secured, User = client.UserName });
        if (_settings.KnownServers.Count > 64) _settings.KnownServers.RemoveRange(64, _settings.KnownServers.Count - 64);
        _settings.Save();
    }

    private static bool SameAddress(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>BPR data variables whose data source has no address: with several servers they belong to none.</summary>
    private int _unnamedDataVariables;

    /// <summary>The document the status line told of its data variables without address, and how many.</summary>
    private (CAEXDocument? Document, int Count) _toldDataVariables;

    /// <summary>
    /// What the document's bindings name that is not connected: the servers, offered to Connect all,
    /// and, with several servers, the bindings naming none, offered to Assign bindings. Asked when a
    /// server comes or goes, a document opens and bindings are given a server; not on every edit.
    /// </summary>
    internal void RefreshDocumentServers()
    {
        MissingServers = [];
        _unnamed = [];
        _unnamedDataVariables = 0;
        if (_document != null && _connections.Count > 0)
        {
            try
            {
                var found = DocumentServers.Of(_document);
                MissingServers = found.Named.Where(n => !_connections.Any(c => DocumentServers.Serves(c.Client.ServerUri, c.Url, n))).ToList();
                if (_connections.Count > 1)
                {
                    _unnamed = found.Unnamed;
                    _unnamedDataVariables = found.UnnamedDataVariables;
                }
            }
            // Called from the editor's callbacks and after connecting: a document the engine cannot read through offers nothing.
            catch (Exception ex)
            {
                PluginLog.Warn($"The servers the document names could not be listed: {ex.Message}");
            }
        }
        DocumentServersLink.Visibility = MissingServers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DocumentServersText.Text = L.T("Connect all ({0} more server(s) in the document)", MissingServers.Count);
        AssignLink.Visibility = _unnamed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AssignText.Text = L.T("Assign bindings… ({0} name no server)", _unnamed.Count);
        var told = new List<string>();
        if (MissingServers.Count > 0 && _toldServers != (_document, MissingServers.Count))
            told.Add(L.T("The document has bindings to {0} more server(s). Connect all connects them.", MissingServers.Count));
        if (_unnamedDataVariables > 0 && _toldDataVariables != (_document, _unnamedDataVariables))
        {
            told.Add(L.T("{0} data variable(s) belong to no server while several are connected: their data source has no address. Give the data source an EndpointURL.", _unnamedDataVariables));
            PluginLog.Warn($"{_unnamedDataVariables} BPR data variable(s) belong to no server: their data source has no EndpointURL.");
        }
        _toldServers = (_document, MissingServers.Count);
        _toldDataVariables = (_document, _unnamedDataVariables);
        if (told.Count > 0) SetStatus(string.Join(" ", told));
    }

    private void DocumentServersLink_Click(object sender, RoutedEventArgs e) => _ = ConnectAllAsync();

    private void AssignLink_Click(object sender, RoutedEventArgs e) => _ = AssignBindingsAsync();

    /// <summary>
    /// Connect all: connects each server the document names and no connection serves. One remembered
    /// with its address and without a user connects without asking, secured as it was before; for the
    /// others a window asks once for address, security (ticked), user and password. An address left
    /// empty skips that server.
    /// </summary>
    internal async Task ConnectAllAsync()
    {
        if (_busy || _document == null || _connections.Count == 0) return;
        RefreshDocumentServers();
        if (MissingServers.Count == 0) return;
        var plan = new List<(NamedServer Server, string? Url, bool Secure, string? User, string Password)>();
        var ask = new List<ConnectAllRow>();
        foreach (var server in MissingServers)
        {
            // A binding of the old kind names its server only by address: looked up there (review 2026-12-02).
            var known = server.ServerUri != null
                ? _settings.KnownServers.FirstOrDefault(k => OwnApplicationUris.Same(k.ServerUri, server.ServerUri))
                : server.Url != null ? _settings.KnownServers.FirstOrDefault(k => SameAddress(k.Url, server.Url)) : null;
            var url = known?.Url ?? server.Url;
            // Secured, as a fresh connection is, unless this server was connected without before: the switch of the
            // connection band is for the server typed there, not for every server of the document (review 2026-11-28).
            // Under allowInsecure: false every server is connected secured (review 2026-12-02).
            // A server the document describes brings its address and, when the description says None, Secure off.
            var secure = (known?.Secure ?? server.Secure ?? true) || !Policy.Allows(PolicyAction.Insecure);
            // A server never connected is asked for, with Secure ticked: one that offers no secured endpoint (the
            // practice plant, some PLCs) was else refused every time without a word to change it (review 2026-12-02).
            if (known != null && url != null && string.IsNullOrEmpty(known.User)) plan.Add((server, url, secure, null, ""));
            else ask.Add(new ConnectAllRow(server, url, secure, known?.User));
        }
        var skipped = 0;
        if (ask.Count > 0)
        {
            foreach (var row in ask) ApplyInsecureLock(row, Policy);
            var window = new ConnectAllWindow(ask) { Owner = Window.GetWindow(this) };
            var ok = ShowConnectAll != null ? ShowConnectAll(window) : window.ShowDialog() == true;
            if (!ok) return;
            foreach (var row in ask)
            {
                var url = row.Address.Text.Trim();
                if (url.Length == 0) { skipped++; continue; }
                plan.Add((row.Server, url, row.Secure.IsChecked == true, row.User.Text, row.Password.Password));
            }
        }

        var connected = 0;
        var failures = new List<string>();
        SetBusy(true, L.T("Connecting the servers of the document …"));
        var token = BeginCancellable();
        try
        {
            foreach (var (server, url, secure, user, password) in plan)
            {
                if (token.IsCancellationRequested || _released) break;
                SetStatus(L.T("Connecting to {0} …", url!));
                try
                {
                    var options = Options(url!, secure, user ?? "", password);
                    var client = await UntilCancelled(ConnectDocumentServer?.Invoke(options, token) ?? ConnectWithTrustPromptAsync(options, token), token,
                        c => c.DisposeAsync().AsTask());
                    if (_released) { await client.DisposeAsync(); break; }
                    // Another server may answer at a remembered address now: it is not taken for the one the document names.
                    if (server.ServerUri != null && !DocumentServers.Serves(client.ServerUri, url!, server))
                    {
                        await client.DisposeAsync();
                        var text = L.T("At {0} answers {1}, not {2}.", url!, client.ServerUri ?? "?", server.ServerUri);
                        PluginLog.Warn(text);
                        failures.Add(text);
                        continue;
                    }
                    await AttachClientAsync(client, url!);
                    if (_connections.Any(c => DocumentServers.Serves(c.Client.ServerUri, c.Url, server))) connected++;
                }
                catch (Exception) when (token.IsCancellationRequested && !_released)
                {
                    break;
                }
                catch (Exception ex)
                {
                    var (text, isError) = DescribeConnectFailure(ex, url!, Options(url!, false, "", "").PkiRoot, Policy);
                    if (isError) PluginLog.Error(text);
                    else PluginLog.Info(text);
                    failures.Add(text);
                }
            }
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
            UpdateServerState();
        }
        RefreshDocumentServers();
        var summary = L.T("{0} server(s) of the document connected, {1} skipped, {2} failed.", connected, skipped, failures.Count);
        SetStatus(failures.Count > 0 ? summary + " " + failures[0] : summary);
        if (connected > 0) await OfferAssignAsync();
    }

    /// <summary>Assign bindings, by itself once for a document: when several servers are connected and bindings name none.</summary>
    private async Task OfferAssignAsync()
    {
        RefreshDocumentServers();
        if (_unnamed.Count == 0 || _document == null || ReferenceEquals(_assignOfferedFor, _document)) return;
        _assignOfferedFor = _document;
        await AssignBindingsAsync();
    }

    /// <summary>
    /// Assign bindings: each binding that names no server is given one. Each server is asked first
    /// whether it has the variable; where exactly one has it, that one is chosen. What is left open
    /// still names no server. Written as every change of the plugin: Ctrl+Z does not undo it.
    /// </summary>
    internal async Task AssignBindingsAsync()
    {
        if (_busy || _document == null) return;
        RefreshDocumentServers();
        var document = _document;
        var bindings = _unnamed;
        if (bindings.Count == 0) return;
        // Only a server with a URI can be named; one without is asked all the same, as it may have the variable too.
        var connections = _connections.Where(c => !string.IsNullOrEmpty(c.Client.ServerUri)).ToList();
        var on = new List<IReadOnlyList<bool?>>();
        var silent = new List<string>();
        SetBusy(true, L.T("Asking each server which of {0} binding(s) it has …", bindings.Count));
        var token = BeginCancellable();
        try
        {
            foreach (var c in _connections.ToList())
            {
                IReadOnlyList<bool?> answers;
                try { answers = await DocumentServers.OnServerAsync(bindings, c.Client, token); }
                catch (OperationCanceledException) { return; }
                if (answers.Any(a => a == null)) silent.Add(c.Name);
                if (connections.Contains(c)) on.Add(answers);
            }
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
        // Closed, cancelled, or another document opened meanwhile.
        if (_released || token.IsCancellationRequested || !ReferenceEquals(document, _document)) return;
        foreach (var name in silent) PluginLog.Warn($"{name} did not answer whether it has the bindings' variables; nothing was chosen where it might have them.");

        // A server that was not asked, or did not answer, may have any of them: then nothing is chosen.
        var othersUnknown = _connections.Count > connections.Count;
        var window = new AssignBindingsWindow(bindings, connections.Select(c => c.Name).ToList(), on, othersUnknown, silent) { Owner = Window.GetWindow(this) };
        var ok = ShowAssignBindings != null ? ShowAssignBindings(window) : window.ShowDialog() == true;
        if (!ok) return;
        var named = 0;
        OpcUaAml.Import.EditorServices.WithoutUndo(document, () =>
        {
            foreach (var b in bindings)
            {
                if (window.ChoiceOf(b.Owner) is not { } choice) continue;
                // Changed meanwhile in the editor: named by hand, bound elsewhere, or deleted.
                if (!DocumentServers.StillUnnamed(b)) continue;
                try
                {
                    DocumentServers.Name(b, connections[choice].Client.ServerUri!);
                    named++;
                }
                catch (OpcUaAml.Addressing.AddressingException ex) { PluginLog.Warn($"{b.Path}: {ex.Message}"); }
            }
        });
        _boundIndexes.Clear();
        _takenIndexes.Clear();
        RefreshInDocument();
        RefreshDocumentServers();
        PluginLog.Info($"{named} binding(s) given a server; {_unnamed.Count} still name none.");
        if (named > 0) await FollowConnectionsAsync();
        SetStatus(L.T("{0} binding(s) now name their server; {1} still name none.", named, _unnamed.Count) + (named > 0 ? L.T(" Press Ctrl+S to save.") : ""));
    }
}

/// <summary>A server of the document that Connect all asks about: the address, security, user and password to connect it with.</summary>
public sealed class ConnectAllRow
{
    internal NamedServer Server { get; }
    internal string? ServerUri => Server.ServerUri;
    internal TextBox Address { get; } = new() { Width = 260, Margin = new Thickness(0, 0, 8, 0) };
    internal CheckBox Secure { get; } = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    internal TextBox User { get; } = new() { Width = 110, Margin = new Thickness(0, 0, 8, 0) };
    internal PasswordBox Password { get; } = new() { Width = 110 };

    internal ConnectAllRow(NamedServer server, string? url, bool secure, string? user)
    {
        Server = server;
        Address.Text = url ?? "";
        Secure.IsChecked = secure;
        User.Text = user ?? "";
    }
}

/// <summary>Connect all: one line for each server of the document whose address or password the plugin does not know.</summary>
public sealed class ConnectAllWindow : Window
{
    internal IReadOnlyList<ConnectAllRow> Rows { get; }

    public ConnectAllWindow(IReadOnlyList<ConnectAllRow> rows)
    {
        Rows = rows;
        Width = 760;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var grid = new Grid();
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        grid.RowDefinitions.Add(new RowDefinition());
        string[] heads = [L.T("Endpoint URL"), L.T("Secure"), L.T("User name"), L.T("Password")];
        for (var i = 0; i < heads.Length; i++)
            Place(grid, new TextBlock { Text = heads[i], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 4) }, 0, i + 1);
        var line = 1;
        foreach (var row in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            var name = row.Server.ServerUri ?? row.Server.Url ?? "";
            Place(grid, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 12, 3), MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name }, line, 0);
            Place(grid, row.Address, line, 1);
            Place(grid, row.Secure, line, 2);
            Place(grid, row.User, line, 3);
            Place(grid, row.Password, line, 4);
            foreach (var (box, label) in new (FrameworkElement, string)[] { (row.Address, L.T("Endpoint URL")), (row.Secure, L.T("Secure")), (row.User, L.T("User name")), (row.Password, L.T("Password")) })
                System.Windows.Automation.AutomationProperties.SetName(box, $"{label} {name}");
            line++;
        }
        var ok = DialogKit.Action(L.T("Connect"), primary: true);
        ok.Click += (_, _) => DialogResult = true;
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Connect the servers of the document"),
            L.T("The bindings of the document name these servers. Leave an address empty to skip a server. The password is not stored."),
            new ScrollViewer { Content = grid, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            null, ok, DialogKit.Action(L.T("Cancel"), cancel: true));
        Loaded += (_, _) => (rows.FirstOrDefault(r => r.Address.Text.Length == 0)?.Address ?? rows.FirstOrDefault()?.Password as Control)?.Focus();
    }

    private static void Place(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }
}

/// <summary>
/// Assign bindings: the bindings that name no server, in the tree of the model, each with a choice of
/// server; a part of the model chooses for everything below it at once. The first entry leaves a
/// binding open.
/// </summary>
public sealed class AssignBindingsWindow : Window
{
    private readonly Dictionary<System.Xml.Linq.XElement, ComboBox> _rows = new();
    private readonly Dictionary<string, ComboBox> _parts = new(StringComparer.Ordinal);

    /// <summary>The server chosen for the binding of <paramref name="owner"/>, by its place in the list; null when left open.</summary>
    internal int? ChoiceOf(InternalElementType owner) =>
        _rows.TryGetValue(owner.Node, out var box) && box.SelectedIndex > 0 ? box.SelectedIndex - 1 : null;

    /// <summary>The choice for a part of the model, "Hierarchy/Element/…": open, then the servers.</summary>
    internal ComboBox PartBox(string path) => _parts[path];

    public AssignBindingsWindow(IReadOnlyList<UnnamedBinding> bindings, IReadOnlyList<string> servers, IReadOnlyList<IReadOnlyList<bool?>> on,
        bool othersUnknown = false, IReadOnlyList<string>? silent = null)
    {
        Width = 720;
        Height = 560;
        var tree = new TreeView();
        var items = new Dictionary<string, TreeViewItem>(StringComparer.Ordinal);
        var below = new Dictionary<string, List<ComboBox>>(StringComparer.Ordinal);
        var open = 0;
        for (var i = 0; i < bindings.Count; i++)
        {
            var b = bindings[i];
            var names = b.Path.Split('/');
            ItemsControl parent = tree;
            for (var k = 1; k < names.Length; k++)
            {
                var path = string.Join("/", names.Take(k));
                if (!items.TryGetValue(path, out var item))
                {
                    var partBox = Choices(servers, L.T("(open)"));
                    partBox.SelectedIndex = -1;
                    System.Windows.Automation.AutomationProperties.SetName(partBox, L.T("Server for everything below {0}", names[k - 1]));
                    _parts[path] = partBox;
                    below[path] = new List<ComboBox>();
                    var thisPath = path;
                    partBox.SelectionChanged += (_, _) =>
                    {
                        if (partBox.SelectedIndex < 0) return;
                        foreach (var box in below[thisPath]) box.SelectedIndex = partBox.SelectedIndex;
                    };
                    item = new TreeViewItem { Header = Row(names[k - 1], "", partBox, bold: true), IsExpanded = true };
                    items[path] = item;
                    parent.Items.Add(item);
                }
                parent = item;
            }
            var having = Enumerable.Range(0, servers.Count).Where(s => on[s][i] == true).ToList();
            var unknown = othersUnknown || Enumerable.Range(0, servers.Count).Any(s => on[s][i] == null);
            var rowBox = Choices(servers, L.T("(open)"));
            // Chosen only where one server has it and every other said it has not.
            var chosen = having.Count == 1 && !unknown;
            rowBox.SelectedIndex = chosen ? having[0] + 1 : 0;
            if (!chosen) open++;
            System.Windows.Automation.AutomationProperties.SetName(rowBox, L.T("Server for {0}", names[^1]));
            _rows[b.Owner.Node] = rowBox;
            for (var k = 1; k < names.Length; k++) below[string.Join("/", names.Take(k))].Add(rowBox);
            var where = unknown ? L.T("not known: a server did not answer")
                : having.Count switch
                {
                    0 => L.T("on no server"),
                    1 => L.T("only on {0}", servers[having[0]]),
                    _ => L.T("on {0} servers", having.Count),
                };
            var node = b.Address?.ToString() ?? b.Indirect?.ToString() ?? "";
            parent.Items.Add(new TreeViewItem { Header = Row(names[^1], $"{node} · {where}", rowBox, bold: false) });
        }
        var ok = DialogKit.Action(L.T("Assign"), primary: true);
        ok.Click += (_, _) => DialogResult = true;
        var said = L.T("{0} binding(s), {1} left open: no server or several have the variable.", bindings.Count, open);
        if (silent is { Count: > 0 }) said += " " + L.T("Did not answer: {0}; nothing was chosen where it might have the variable.", string.Join(", ", silent));
        var footer = new TextBlock { Text = said, Foreground = DialogKit.Muted, TextWrapping = TextWrapping.Wrap };
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Assign bindings to servers"),
            L.T("These bindings name no server. With several servers connected they belong to none until you choose one. The plugin asked each server whether it has the variable. Ctrl+Z in the editor does not undo this."),
            tree, footer, ok, DialogKit.Action(L.T("Cancel"), cancel: true));
    }

    private static ComboBox Choices(IReadOnlyList<string> servers, string none)
    {
        var box = new ComboBox { Width = 190, Margin = new Thickness(10, 1, 0, 1) };
        box.Items.Add(none);
        foreach (var s in servers) box.Items.Add(s);
        return box;
    }

    private static StackPanel Row(string name, string detail, ComboBox box, bool bold)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = name, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, MinWidth = 140 });
        row.Children.Add(box);
        if (detail.Length > 0)
            row.Children.Add(new TextBlock { Text = detail, Foreground = DialogKit.Muted, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
