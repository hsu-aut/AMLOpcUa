using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Industry round P2b: live values, the binding check and the limit watch watched the same nodes each with
/// monitored items of their own. Against a PLC that allows 1000 monitored items in all, 600 bound values with
/// limits were 1800 items: the check and the limits were refused. They share one item per node now.
/// </summary>
[Trait("Speed", "Slow")]
public class SharedItemsPluginTests
{
    [Fact]
    public void Live_values_check_and_limits_of_600_bound_values_fit_under_a_limit_of_1000_monitored_items()
    {
        const int stations = 6, perStation = 100;
        var document = LargePlant.Document(stations, perStation, bound: 600, limitEvery: 1);
        string status = "", checkStarted = "";
        (int Rows, int Good, string[] Refused) check = default;
        (int Rows, int Heard, string[] Refused) limits = default;
        ProvideConverter();
        var folder = Directory.CreateTempSubdirectory("opcuaaml-shared-plugin-").FullName;
        var german = L.German;
        L.German = false;
        try
        {
            OnUiThread(async () =>
            {
                var nodeSet = LargePlant.WriteNodeSet(folder, stations, perStation);
                await using var host = await NodeSetServerHost.StartAsync(new[] { nodeSet }, new NodeSetServerOptions
                {
                    Port = FreePort(), PkiRoot = Path.Combine(folder, "server"), Like = PlcProfile.S7,
                });
                var window = new Window { Width = 1000, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(folder, "client") };
                window.Content = plugin;
                try
                {
                    window.Show();
                    plugin.DocumentLoaded(document);
                    var client = await UaClient.ConnectAsync(new UaConnectOptions
                    {
                        EndpointUrl = host.EndpointUrl, UseSecurity = false, PkiRoot = Path.Combine(folder, "client"),
                    });
                    await plugin.AttachClientAsync(client, host.EndpointUrl);
                    // The limits are watched from the connection on; the check and live values are started.
                    await Until(() => plugin.AllLimitRows.Count == 600 && plugin.AllLimitRows.All(r => r.Heard), 60);
                    await plugin.StartBindingCheckAsync();
                    checkStarted = plugin.StatusText.Text;
                    await Until(() => plugin.CheckRows.Count == 600 && plugin.CheckRows.All(r => r.Status.Length > 0), 60);
                    Click(plugin.LiveButton);
                    await Until(() => plugin.LiveRunning && plugin.StatusText.Text.StartsWith("Following", StringComparison.Ordinal), 60);
                    status = plugin.StatusText.Text;
                    // A refusal comes with the first answer; the rows have had time for it.
                    await Task.Delay(1000);
                    check = (plugin.CheckRows.Count, plugin.CheckRows.Count(r => r.Status == "Good"),
                        plugin.CheckRows.Where(r => r.Status != "Good").Select(r => r.Status).Distinct().ToArray());
                    limits = (plugin.AllLimitRows.Count, plugin.AllLimitRows.Count(r => r.Heard && r.NoValidValue == null),
                        plugin.AllLimitRows.Where(r => r.NoValidValue != null).Select(r => r.NoValidValue!).Distinct().ToArray());
                    Click(plugin.LiveButton);
                    await plugin.StopBindingCheckAsync();
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            L.German = german;
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }

        Assert.StartsWith("Following 600 bound value(s) of ", status);
        Assert.DoesNotContain("not on this server", status);
        Assert.True(check.Rows == 600 && check.Good == 600, $"{check.Rows} rows, {check.Good} good; started: {checkStarted}");
        Assert.Empty(check.Refused);
        Assert.Equal((600, 600), (limits.Rows, limits.Heard));
        Assert.Empty(limits.Refused);
    }
}
