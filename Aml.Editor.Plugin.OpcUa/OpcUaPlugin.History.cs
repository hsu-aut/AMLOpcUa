// History… of a variable: in its right click menu and in the node details,
// while watching is shown (Features). The details ask the server first and
// grey the button out with the reason; the menu cannot wait for the server,
// so it asks when clicked.

using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>What a node's History… entry is tagged with.</summary>
    private const string HistoryTag = "history";

    /// <summary>Shows the History window; tests answer it without a window.</summary>
    internal Func<HistoryWindow, Task>? ShowHistory { get; set; }

    /// <summary>The History… button of the node details, for tests.</summary>
    internal Button? HistoryDetailsButton { get; private set; }

    /// <summary>Opens the history of <paramref name="node"/>, or says why there is none.</summary>
    internal async Task OpenHistoryAsync(UaBrowseItem node, UaClient? client = null)
    {
        client ??= _client;
        if (client == null) return;
        bool keeps;
        string path;
        try
        {
            keeps = await client.KeepsHistoryAsync(node.Address);
            path = string.Join("/", (await client.PathAsync(node.Address)).Skip(1).Select(p => p.DisplayName));
        }
        catch (Exception ex)
        {
            PluginLog.Warn($"Asking {node.Address} for its history failed: {ex.Message}");
            SetStatus(L.T("Reading the history failed: {0}", Why(ex)));
            return;
        }
        if (_released || !Connected(client)) return;
        if (!keeps)
        {
            SetStatus(L.T("The server keeps no history for '{0}'.", node.DisplayName));
            return;
        }
        // "The last ten minutes" are the server's: its clock may differ from this computer's.
        var serverAhead = TimeSpan.Zero;
        // Not longer than a few seconds: the window opens all the same, with this computer's clock (review 2026-12-04).
        using (var asking = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            try { serverAhead = await client.ServerTimeAsync(asking.Token) - DateTime.UtcNow; }
            catch (Exception ex) { PluginLog.Info($"{client.EndpointUrl} gives no time; the history counts with this computer's clock: {ex.Message}"); }
        }
        if (ClockNote(serverAhead) is { } note) PluginLog.Warn($"History of {node.Address}: {note}");
        var window = new HistoryWindow(path.Length > 0 ? path : node.DisplayName, client.EndpointUrl,
            (from, to, ct) => client.ReadHistoryAsync(node.Address, from, to, ct: ct), () => DateTime.UtcNow + serverAhead)
        {
            Owner = Window.GetWindow(this), ClockNote = ClockNote(serverAhead),
        };
        await (ShowHistory ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }

    /// <summary>A row History in the node details of a variable, its button greyed out with the reason when the server keeps none.</summary>
    private async Task AddHistoryRowAsync(UaBrowseItem node, UaClient client, int version)
    {
        HistoryDetailsButton = null;
        if (node.NodeClass != "Variable" || !Shown(PluginFeature.Watch)) return;
        bool keeps;
        try { keeps = await client.KeepsHistoryAsync(node.Address); }
        catch (Exception) { keeps = false; }
        if (version != _detailsVersion) return;
        var button = new Button
        {
            Content = L.T("History…"), Padding = new Thickness(6, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = keeps,
            ToolTip = keeps ? L.T("The values the server kept of this variable") : L.T("The server keeps no history for this variable."),
        };
        ToolTipService.SetShowOnDisabled(button, true);
        button.Click += async (_, _) => await OpenHistoryAsync(node);
        var row = NodeDetails.RowDefinitions.Count;
        NodeDetails.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = L.T("History"), Foreground = ThemePalette.Current(this).Muted, Margin = new Thickness(0, 2, 12, 2) };
        Grid.SetRow(label, row);
        Grid.SetRow(button, row);
        Grid.SetColumn(button, 1);
        button.Margin = new Thickness(0, 2, 0, 2);
        NodeDetails.Children.Add(label);
        NodeDetails.Children.Add(button);
        HistoryDetailsButton = button;
    }
}
