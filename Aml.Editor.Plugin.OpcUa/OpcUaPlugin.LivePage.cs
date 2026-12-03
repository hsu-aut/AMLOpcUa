// Server ▾ More › Live values as a web page… (idea 26, 2026-11-29): the bound values of the open
// document as a small read-only page (OpcUaAml.Server.LivePageServer), for a tablet beside the
// plant. On this computer only unless "to the network" is ticked; the address carries a key. The
// values are read as an assistant reads them (BoundValueQuery), each time the page asks, from
// the document the editor shows. It runs until stopped or until the plugin is closed.

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    private LivePageServer? _livePage;

    /// <summary>The page served, or null.</summary>
    internal LivePageServer? LivePage => _livePage;

    /// <summary>For tests: answers the window without showing it.</summary>
    internal Func<LivePageWindow, Task>? ShowLivePage { get; set; }

    /// <summary>Port of the page unless changed (the document server has 48400, the practice plant 4840).</summary>
    internal const int LivePagePort = 48480;

    private async void LivePageButton_Click(object sender, RoutedEventArgs e) => await ShowLivePageWindowAsync();

    internal async Task ShowLivePageWindowAsync()
    {
        var window = new LivePageWindow(this) { Owner = Window.GetWindow(this) };
        await (ShowLivePage ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }

    /// <summary>
    /// Starts the page; <paramref name="port"/> 0 takes any free one. One that runs at another port
    /// keeps running until the new one has started: a port that is taken leaves it as it was
    /// (review 2026-11-29). At its own port it stops first.
    /// </summary>
    /// <summary>What the live page and the AAS server say themselves, in the plugin's language.</summary>
    private static HttpTexts ServerTexts() => new(
        L.T("The answer failed. The log of the program serving this says why."),
        L.T("Too many connections from this computer; try again in a few seconds."));

    internal async Task<LivePageServer> StartLivePageAsync(int port, bool network)
    {
        var old = _livePage;
        if (old != null && old.Port == port) await StopLivePageAsync();
        var title = _document?.CAEXFile.InstanceHierarchy.FirstOrDefault()?.Name is { Length: > 0 } name ? name : "AMLOpcUa";
        var texts = new LivePageTexts(L.German ? "de" : "en", L.T("Connecting …"), L.T("No values"), L.T("value(s), read"), L.T("from"), L.T("No answer"));
        var page = await LivePageServer.StartAsync(port, network, L.T("Live values: {0}", title), ValuesForPageAsync, texts, Policy);
        page.Log = message => PluginLog.Warn("Live values page: " + message);
        page.Texts = ServerTexts();
        if (_livePage is { } running && !ReferenceEquals(running, page)) await running.DisposeAsync();
        _livePage = page;
        PluginLog.Info($"Live values page started at {string.Join(", ", page.Urls.Select(u => u.Split('?')[0]))}{(network ? ", to the network" : "")}.");
        return page;
    }

    /// <summary>A problem line of the page in the plugin's language, as the page's other texts (whole-branch review, M8).</summary>
    internal static string PageText(string english, object?[] args) => L.T(english, args);

    internal async Task StopLivePageAsync()
    {
        if (_livePage is not { } page) return;
        _livePage = null;
        await page.DisposeAsync();
        PluginLog.Info("Live values page stopped.");
    }

    /// <summary>
    /// The values as the page gets them: read on the UI thread, where the document may be read, at
    /// background priority so the editor's input comes first; a request given up is not read at all.
    /// </summary>
    private async Task<string> ValuesForPageAsync(CancellationToken ct)
    {
        var (plan, document, refused) = await Dispatcher.InvokeAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var document = _document;
            if (_released) return (null, document, BoundValueAnswer.Refuse("off").ToJson());
            if (document == null || _connections.Count == 0) return (null, document, BoundValueAnswer.Refuse("not connected").ToJson());
            // A command changing the document between two of its steps would be read half done.
            if (_busy) return (null, document, BoundValueAnswer.Refuse("busy").ToJson());
            // What to read is taken from the document only after it changed (industry round P3).
            var plan = await _pagePlans.GetAsync(document, _connections.Select(c => (c.Client, c.Name)).ToList(), null, DocumentChanges, ct);
            return ((BoundValuePlan?)plan, document, (string?)null);
        }, System.Windows.Threading.DispatcherPriority.Background, ct).Task.Unwrap();
        if (refused != null) return refused;
        // Only the servers are asked: off the UI thread.
        var answer = await plan!.ReadAsync(1000, () => DateTimeOffset.Now, ct, PageText);
        // Another document opened while the servers were asked: the answer is of one no longer shown.
        if (!ReferenceEquals(document, _document)) return BoundValueAnswer.Refuse("busy", L.T("Another document was opened meanwhile.")).ToJson();
        return answer.ToJson();
    }
}

/// <summary>Start or stop the page, choose the port and whether other computers reach it, and see its addresses.</summary>
public sealed class LivePageWindow : Window
{
    private readonly OpcUaPlugin _plugin;
    private readonly TextBox _port = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _network = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _addresses = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _message = DialogKit.Message();
    private readonly Button _start = DialogKit.Action(L.T("Start"), primary: true);
    private readonly Button _stop = DialogKit.Action(L.T("Stop"));

    /// <summary>The port typed (tests).</summary>
    internal string PortText { get => _port.Text; set => _port.Text = value; }

    /// <summary>The addresses as text (tests).</summary>
    internal string AddressText => string.Join("\n", _addresses.Children.OfType<FrameworkElement>().Select(e => e.Tag as string).Where(s => s != null));

    public LivePageWindow(OpcUaPlugin plugin)
    {
        _plugin = plugin;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        _port.Text = (plugin.LivePage?.Port ?? OpcUaPlugin.LivePagePort).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _network.Content = L.T("To the network: tablets and other computers reach it too");
        _network.IsChecked = plugin.LivePage?.Network == true;
        // Serving to the network may be locked by the administrator (industry round P4).
        if (!plugin.Policy.Allows(PolicyAction.NetworkServe))
        {
            _network.IsEnabled = false;
            _network.IsChecked = false;
            _network.ToolTip = OpcUaPlugin.LockedReason;
            ToolTipService.SetShowOnDisabled(_network, true);
        }
        System.Windows.Automation.AutomationProperties.SetName(_port, L.T("Port"));

        var body = new StackPanel();
        body.Children.Add(DialogKit.Label(L.T("Port"), 0));
        body.Children.Add(_port);
        body.Children.Add(_network);
        body.Children.Add(new TextBlock
        {
            Text = L.T("The page only shows values; nothing can be changed from it. Its address carries a key against chance visitors, which is no password: whoever has the address sees the values. To the network, Windows may ask once whether the editor may take connections."),
            TextWrapping = TextWrapping.Wrap, Foreground = DialogKit.Muted, Margin = new Thickness(0, 8, 0, 0),
        });
        body.Children.Add(_addresses);

        _start.Click += async (_, __) => await StartAsync();
        _stop.Click += async (_, __) => await StopAsync();
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Live values as a web page"),
            L.T("The bound values of this document, as a page a browser opens, on a tablet beside the plant for instance. It asks for the values every two seconds."),
            body, _message, _start, _stop, DialogKit.Action(L.T("Close"), cancel: true));
        Show(plugin.LivePage);
    }

    internal async Task StartAsync()
    {
        if (!int.TryParse(_port.Text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            DialogKit.ShowError(_message, L.T("The port is a number from 1 to 65535."));
            return;
        }
        try
        {
            var page = await _plugin.StartLivePageAsync(port, _network.IsChecked == true);
            Show(page);
            DialogKit.ShowInfo(_message, L.T("The page runs until you stop it or close the plugin."));
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            // What runs stays shown: a taken port does not stop it.
            Show(_plugin.LivePage);
            DialogKit.ShowError(_message, L.T("The page could not start at port {0}: {1}", port, OpcUaPlugin.Why(ex))
                + (ex.SocketErrorCode is System.Net.Sockets.SocketError.AddressAlreadyInUse or System.Net.Sockets.SocketError.AccessDenied ? " " + L.T("Try another port.") : ""));
        }
    }

    internal async Task StopAsync()
    {
        await _plugin.StopLivePageAsync();
        Show(null);
        DialogKit.ShowInfo(_message, L.T("The page is stopped."));
    }

    private void Show(LivePageServer? page)
    {
        _addresses.Children.Clear();
        _start.Content = page == null ? L.T("Start") : L.T("Restart");
        _stop.IsEnabled = page != null;
        if (page == null)
        {
            _addresses.Children.Add(new TextBlock { Text = L.T("Not running."), Foreground = DialogKit.Muted });
            return;
        }
        _addresses.Children.Add(DialogKit.Label(L.T("Open in a browser"), 0));
        foreach (var url in page.Urls)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Tag = url };
            var open = DialogKit.Action(L.T("Open"));
            open.MinWidth = 0;
            open.Margin = new Thickness(6, 0, 0, 0);
            open.Click += (_, __) =>
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { DialogKit.ShowError(_message, ex.Message); }
            };
            var copy = DialogKit.Action(L.T("Copy"));
            copy.MinWidth = 0;
            copy.Margin = new Thickness(6, 0, 0, 0);
            copy.Click += (_, __) =>
            {
                try { Clipboard.SetText(url); DialogKit.ShowInfo(_message, L.T("Address copied.")); }
                catch (System.Runtime.InteropServices.ExternalException ex) { DialogKit.ShowError(_message, ex.Message); }
            };
            DockPanel.SetDock(open, Dock.Right);
            DockPanel.SetDock(copy, Dock.Right);
            row.Children.Add(open);
            row.Children.Add(copy);
            row.Children.Add(new TextBox { Text = url, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, FontFamily = new System.Windows.Media.FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center });
            _addresses.Children.Add(row);
        }
    }
}
