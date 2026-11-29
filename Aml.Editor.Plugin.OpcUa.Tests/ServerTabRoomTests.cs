using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Engine.CAEX;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Editor campaign 2026-11-29: in the editor, connected to the practice plant with its events
/// listed below, the address space of the Server tab was a strip of one line, in the user's
/// smaller editor window none at all. It is what the tab is for; it keeps room.
/// </summary>
public class ServerTabRoomTests
{
    [Theory]
    [InlineData(560, 120, 40, 0, 0)]   // the editor maximized at 150 %: the address space was 18 high
    [InlineData(500, 100, 0, 0, 0)]    // the user's editor window: it was 0; the address space comes first
    // The editor's theme makes tabs, headers, rows and buttons much taller; a larger font does too.
    [InlineData(860, 120, 70, 20, 0)]
    // Rows taller than the font says, as the editor's are: two of them and the header still show.
    [InlineData(640, 120, 120, 0, 40)]
    public void The_address_space_keeps_room_beside_the_events_in_a_small_pane(int height, int least, int rows, int font, int row)
    {
        double tree = 0, live = 0, list = 0;
        var settings = PluginSettings.Load(out _);
        var receive = settings.ReceiveEvents;
        settings.ReceiveEvents = true;
        settings.Save();
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-room-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 1000, Height = height, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(pki, "client") };
                if (font > 0) plugin.FontSize = font;
                if (row > 0)
                    plugin.EventList.ItemContainerStyle = new Style(typeof(System.Windows.Controls.ListViewItem))
                        { Setters = { new Setter(FrameworkElement.MinHeightProperty, (double)row) } };
                window.Content = plugin;
                try
                {
                    window.Show();
                    plugin.DocumentLoaded(CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0));
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(client, url);
                    plugin.Tabs.SelectedItem = plugin.ServerTab;
                    for (var i = 0; i < 100 && (plugin.LiveTabs.Visibility != Visibility.Visible || plugin.EventList.Items.Count == 0); i++) await Task.Delay(100);
                    // As in the editor after a few minutes: several alarms of the plant, one selected.
                    plugin.DeliverEvents(Enumerable.Range(1, 8).Select(i => new UaEvent(BitConverter.GetBytes(i), null, null, "Drill", DateTime.UtcNow,
                        "Spindle overloaded", 800, new OpcUaAml.Addressing.UaNodeAddress("urn:plant", OpcUaAml.Addressing.UaIdType.String, $"Alarm{i}"),
                        "SpindleHigh", true, false, true, null, null)));
                    await Task.Delay(300);
                    plugin.EventList.SelectedIndex = 1;
                    await Task.Delay(300);
                    window.UpdateLayout();
                    (tree, live, list) = (plugin.AddressTree.ActualHeight, plugin.LiveTabs.ActualHeight, plugin.EventList.ActualHeight);
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            settings.ReceiveEvents = receive;
            settings.Save();
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }

        Assert.True(live > 0, "the events are not shown, so the test shows nothing");
        Assert.True(tree >= least, $"the address space got {tree:0}, the events {live:0}");
        // Editor run 2026-11-29: the address space kept its room, the list of events none.
        Assert.True(list >= rows, $"the list of events got {list:0} (the address space {tree:0})");
    }
}
