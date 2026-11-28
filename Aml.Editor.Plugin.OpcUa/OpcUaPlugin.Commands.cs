// Several servers, the commands that act on one whole server: Bind model, Bind from
// signal list, Write model values, Save bindings as table, Check server and Types of
// the server. Each takes the server of the node selected in the address space; with
// several servers and none selected, a small window asks which one, so no command
// acts on a server silently. With one server nothing is asked, as before.

using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>For tests: answers which server a command acts on, by its place among the names offered; null cancels.</summary>
    internal Func<IReadOnlyList<string>, int?>? ChooseServer { get; set; }

    /// <summary>
    /// The server <paramref name="command"/> acts on: the only one; that of the node selected in the
    /// address space; else the one chosen in a small window. Null with none connected or when cancelled.
    /// </summary>
    private UaClient? ClientFor(string command)
    {
        if (_connections.Count < 2) return _connections.FirstOrDefault()?.Client;
        if (AddressTree.SelectedItem is DependencyObject item && ConnectionOf(item) is { } selected && Connected(selected.Client))
            return selected.Client;
        var connections = _connections.ToList();
        // A name made unique by its address already says it.
        var names = connections.Select(c => c.Name.EndsWith(')') ? c.Name : $"{c.Name}  ({c.Url})").ToList();
        int? chosen;
        if (ChooseServer != null) chosen = ChooseServer(names);
        else
        {
            var window = new ChooseServerWindow(command, names) { Owner = Window.GetWindow(this) };
            chosen = window.ShowDialog() == true ? window.Chosen : null;
        }
        return chosen is { } i && i >= 0 && i < connections.Count && Connected(connections[i].Client) ? connections[i].Client : null;
    }

    /// <summary>The node selected in the address space, when it is one of <paramref name="client"/>'s server.</summary>
    private UaBrowseItem? SelectedNodeOf(UaClient client) => ReferenceEquals(CurrentConnection?.Client, client) ? SelectedNode : null;

    /// <summary>"this server" with one server, its name with several: what a message says the command acted on.</summary>
    private string NothingBoundTo(UaClient client) =>
        _connections.Count > 1 ? L.T("No value of the document is bound to {0}.", NameOfServer(client)) : L.T("No value of the document is bound to this server.");

    /// <summary>What a command without a start node reads: the whole server, named when there are several.</summary>
    private string WholeServer(UaClient client) =>
        _connections.Count > 1 ? L.T("the whole of {0}", NameOfServer(client)) : L.T("the whole server");
}

/// <summary>Which server a command acts on, when several are connected and no node is selected.</summary>
public sealed class ChooseServerWindow : Window
{
    private readonly ListBox _list = new() { MinHeight = 120, MaxHeight = 320 };

    /// <summary>The server chosen, by its place in the list.</summary>
    internal int? Chosen => _list.SelectedIndex >= 0 ? _list.SelectedIndex : null;

    public ChooseServerWindow(string command, IReadOnlyList<string> servers)
    {
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        foreach (var s in servers) _list.Items.Add(new ListBoxItem { Content = s });
        System.Windows.Automation.AutomationProperties.SetName(_list, L.T("Servers"));
        var ok = DialogKit.Action(L.T("OK"), primary: true);
        ok.IsEnabled = false;
        _list.SelectionChanged += (_, _) => ok.IsEnabled = _list.SelectedIndex >= 0;
        // A double click on an entry, not on the scroll bar or beside the entries.
        _list.MouseDoubleClick += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) is ListBoxItem) DialogResult = true;
        };
        ok.Click += (_, _) => DialogResult = true;
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Which server?"),
            L.T("'{0}' acts on one server. Several are connected and no node of one is selected; choose the server.", command),
            _list, null, ok, DialogKit.Action(L.T("Cancel"), cancel: true));
        Loaded += (_, _) => _list.Focus();
    }
}
