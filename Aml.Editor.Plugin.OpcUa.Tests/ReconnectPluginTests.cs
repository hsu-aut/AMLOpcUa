using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using OpcUaAml.Testing;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// A connection lost and restored by itself (2026-12-02): the server's dot turns orange
/// with the time it was lost and the attempt, the status line says it is being restored
/// and later that it is back, and watched values go on with no one connecting again.
/// Connecting to the server again meanwhile replaces the connection being restored.
/// The plant is reached through a relay that a test drops as a pulled cable does.
/// </summary>
[Trait("Speed", "Slow")]
public class ReconnectPluginTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");

    private sealed record Line(OpcUaPlugin Plugin, NodeSetServerHost Host, TcpRelay Relay, UaClient Client, string Pki, CAEXDocument Document);

    private static string PlantNodeSet()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "AMLOpcUa.sln")))
                return System.IO.Path.Combine(dir.FullName, "examples", "mps500", "MPS500.NodeSet2.xml");
        throw new DirectoryNotFoundException("AMLOpcUa.sln was not found above the test folder.");
    }

    private static UaConnectOptions Fast(string url, string pki) => new()
    {
        EndpointUrl = url, UseSecurity = false, AcceptUntrustedServerCertificates = true,
        PkiRoot = System.IO.Path.Combine(pki, "client"), OperationTimeoutMs = 1500,
        KeepAliveIntervalMs = 500, ReconnectPeriodMs = 500, MaxReconnectPeriodMs = 1000,
    };

    private static void Run(Func<Line, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-reconnect-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = System.IO.Path.Combine(pki, "client") };
                window.Content = plugin;
                NodeSetServerHost? host = null;
                TcpRelay? relay = null;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
                    plugin.DocumentLoaded(document);
                    host = await NodeSetServerHost.StartAsync(new[] { PlantNodeSet() },
                        new NodeSetServerOptions { Port = FreePort(), PkiRoot = System.IO.Path.Combine(pki, "server") });
                    relay = TcpRelay.Start(new Uri(host.EndpointUrl).Port);
                    var url = relay.Through(host.EndpointUrl);
                    var client = await UaClient.ConnectAsync(Fast(url, pki));
                    await plugin.AttachClientAsync(client, url);
                    await body(new Line(plugin, host, relay, client, pki, document));
                }
                finally
                {
                    await plugin.DisconnectAsync();
                    if (relay != null) await relay.DisposeAsync();
                    if (host != null) await host.DisposeAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static Color Dot(OpcUaPlugin plugin) => ((SolidColorBrush)plugin.ConnectionDot.Fill).Color;

    /// <summary>Writes through a connection of its own, straight to the plant.</summary>
    private static async Task WriteAsync(Line line, string value)
    {
        await using var writer = await UaClient.ConnectAsync(new UaConnectOptions
        {
            EndpointUrl = line.Host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
            PkiRoot = System.IO.Path.Combine(line.Pki, "client"),
        });
        Assert.True((await writer.WriteValueAsync(SwivelSpeed, value)).Good);
    }

    /// <summary>Watches the swivel drive's speed as the user does: selected in the tree, then Watch.</summary>
    private static async Task WatchSpeedAsync(OpcUaPlugin plugin)
    {
        var top = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
        var station = await Child(top, "ST10_Distributing");
        (await Child(await Child(await Child(station, "MD_Transfer_arm"), "DV_Swivel_drive"), "Speed")).IsSelected = true;
        await Until(() => plugin.WatchButton.IsEnabled, 5);
        Click(plugin.WatchButton);
        await Until(() => plugin.WatchRows.Count == 1, 10);
    }

    [Fact]
    public void The_dot_and_the_status_line_follow_the_state_of_a_connection()
    {
        var german = L.German;
        L.German = false;
        try { DotAndStatusLine(); }
        finally { L.German = german; }
    }

    private static void DotAndStatusLine()
    {
        var lost = new DateTime(2026, 12, 2, 10, 42, 13, DateTimeKind.Local).ToUniversalTime();
        var connected = new UaConnectionState(UaConnectionKind.Connected, DateTime.UtcNow);
        var first = new UaConnectionState(UaConnectionKind.Reconnecting, lost) { Attempt = 1, Reason = "BadSecureChannelClosed" };
        var fourth = first with { Attempt = 4 };
        var restored = new UaConnectionState(UaConnectionKind.Restored, lost.AddSeconds(37)) { Attempt = 6, Outage = TimeSpan.FromSeconds(37) };

        Assert.Equal(OpcUaPlugin.AnsweringColor, OpcUaPlugin.DotColor(connected));
        Assert.Equal(OpcUaPlugin.ReconnectingColor, OpcUaPlugin.DotColor(fourth));
        Assert.Equal(OpcUaPlugin.AnsweringColor, OpcUaPlugin.DotColor(restored));
        Assert.Null(OpcUaPlugin.ConnectionTip(connected));
        Assert.Equal("Reconnecting since 10:42:13 (attempt 4, BadSecureChannelClosed)", OpcUaPlugin.ConnectionTip(fourth));
        Assert.Equal("Reconnecting since 10:42:13 (attempt 4)", OpcUaPlugin.ConnectionTip(fourth with { Reason = null }));
        Assert.Null(OpcUaPlugin.ConnectionTip(restored));
        Assert.Equal("Connection to ST20 lost; it is being restored. Nothing has to be set up again.", OpcUaPlugin.ConnectionStateText("ST20", first));
        // The attempts between say nothing new in the status line; the dot counts them.
        Assert.Null(OpcUaPlugin.ConnectionStateText("ST20", fourth));
        Assert.Equal("Connection to ST20 restored after 37 s; values go on.", OpcUaPlugin.ConnectionStateText("ST20", restored));
        Assert.Null(OpcUaPlugin.ConnectionStateText("ST20", connected));
    }

    [Fact]
    public void A_lost_connection_turns_orange_and_green_again_and_the_watch_goes_on()
    {
        (Color Dot, string State, string Status) during = default, after = default;
        string? before = null, value = null;
        Run(async line =>
        {
            await WatchSpeedAsync(line.Plugin);
            await WriteAsync(line, "1111");
            await Until(() => line.Plugin.WatchRows[0].Value == "1111", 10);
            before = line.Plugin.WatchRows[0].Value;

            line.Relay.Drop();
            await Until(() => Dot(line.Plugin) == OpcUaPlugin.ReconnectingColor && line.Plugin.StatusText.Text.Contains("lost"), 15);
            during = (Dot(line.Plugin), line.Plugin.ServerStateText.Text, line.Plugin.StatusText.Text);

            line.Relay.Restore();
            await Until(() => line.Plugin.StatusText.Text.Contains("restored after"), 20);
            after = (Dot(line.Plugin), line.Plugin.ServerStateText.Text, line.Plugin.StatusText.Text);
            await WriteAsync(line, "2222");
            await Until(() => line.Plugin.WatchRows[0].Value == "2222", 15);
            value = line.Plugin.WatchRows[0].Value;
        });

        Assert.Equal("1111", before);
        Assert.Equal(OpcUaPlugin.ReconnectingColor, during.Dot);
        Assert.Matches(@"^Reconnecting since \d\d:\d\d:\d\d \(attempt \d+(, \w+)?\)", during.State);
        Assert.StartsWith("Connection to AMLOpcUa NodeSet server lost; it is being restored.", during.Status);
        Assert.Equal(OpcUaPlugin.AnsweringColor, after.Dot);
        Assert.StartsWith("Connected", after.State);
        Assert.Matches(@"^Connection to AMLOpcUa NodeSet server restored after \d+ s; values go on\.", after.Status);
        Assert.Equal("2222", value);
    }

    [Fact]
    public void Connecting_again_while_reconnecting_replaces_the_connection()
    {
        int count = 0, attempts = -1;
        bool replaced = false, watchMoved = false;
        string status = "", value = "";
        Color dot = default;
        Run(async line =>
        {
            await WatchSpeedAsync(line.Plugin);
            line.Relay.Drop();
            await Until(() => !line.Client.Reachable, 15);

            // The same server, straight and not through the relay: another address, the same ApplicationUri.
            var again = await UaClient.ConnectAsync(Fast(line.Host.EndpointUrl, line.Pki));
            await line.Plugin.AttachClientAsync(again, line.Host.EndpointUrl);
            count = line.Plugin.Connections.Count;
            replaced = ReferenceEquals(line.Plugin.Connections[0].Client, again);
            watchMoved = ReferenceEquals(line.Plugin.WatchRows[0].Client, again);
            status = line.Plugin.StatusText.Text;
            dot = Dot(line.Plugin);
            await WriteAsync(line, "3333");
            await Until(() => line.Plugin.WatchRows[0].Value == "3333", 15);
            value = line.Plugin.WatchRows[0].Value;

            // The old connection stopped trying: back on the line, it makes no attempt.
            line.Relay.Restore();
            await Task.Delay(2500);
            attempts = line.Relay.Connections;
        });

        Assert.Equal(1, count);
        Assert.True(replaced);
        Assert.True(watchMoved);
        Assert.Equal("The connection to AMLOpcUa NodeSet server was being restored; the new one replaces it.", status);
        Assert.Equal(OpcUaPlugin.AnsweringColor, dot);
        Assert.Equal("3333", value);
        Assert.Equal(0, attempts);
    }

    private static void Bind(CAEXDocument document, string name, UaNodeAddress address)
    {
        var element = document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!.InternalElement.Append(name);
        AnnexANodeId.Write(element, address);
        element.Attribute.Append("Value");
    }

    [Fact]
    public void A_binding_added_while_reconnecting_is_checked_once_the_connection_is_back()
    {
        int during = -1, after = -1;
        string status = "";
        Run(async line =>
        {
            Bind(line.Document, "Swivel", SwivelSpeed);
            await line.Plugin.StartBindingCheckAsync();
            await Until(() => line.Plugin.CheckRows.Count == 1, 10);

            line.Relay.Drop();
            await Until(() => !line.Client.Reachable, 15);
            Bind(line.Document, "Number", new UaNodeAddress(Mps500, UaIdType.Numeric, "1059"));
            await line.Plugin.FollowCheckBindingsAsync();
            during = line.Plugin.CheckRows.Count;
            status = line.Plugin.StatusText.Text;

            line.Relay.Restore();
            await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Restored, 20);
            await line.Plugin.FollowCheckBindingsAsync();
            await Until(() => line.Plugin.CheckRows.Count == 2, 10);
            after = line.Plugin.CheckRows.Count;
        });

        // While the server is away the check keeps its rows and says no failure; the new binding comes once it is back.
        Assert.Equal(1, during);
        Assert.DoesNotContain("failed", status);
        Assert.Equal(2, after);
    }

    [Fact]
    public void One_server_reconnecting_leaves_the_other_green()
    {
        Color[] dots = [];
        string state = "", text = "";
        Run(async line =>
        {
            var pki = System.IO.Path.Combine(line.Pki, "second");
            await using var second = await NodeSetServerHost.StartAsync(new[] { PlantNodeSet() },
                new NodeSetServerOptions { Port = FreePort(), PkiRoot = pki, Instance = "ST20" });
            var other = await UaClient.ConnectAsync(Fast(second.EndpointUrl, line.Pki));
            await line.Plugin.AttachClientAsync(other, second.EndpointUrl);

            line.Relay.Drop();
            await Until(() => line.Plugin.ServerStateText.Text.Contains("1 reconnecting"), 15);
            dots = line.Plugin.ConnectionsBar.Children.OfType<Border>()
                .Select(b => ((SolidColorBrush)((StackPanel)b.Child).Children.OfType<Ellipse>().First().Fill).Color).ToArray();
            state = line.Plugin.ServerStateText.Text;
            text = string.Join(" | ", line.Plugin.ConnectionsBar.Children.OfType<Border>()
                .Select(b => string.Join(" ", ((StackPanel)b.Child).Children.OfType<TextBlock>().Select(t => t.Text))));
            Assert.True(other.Reachable);
            await line.Plugin.DisconnectAsync(other);
        });

        Assert.Equal([OpcUaPlugin.ReconnectingColor, OpcUaPlugin.AnsweringColor], dots);
        Assert.StartsWith("Connected to 2 servers  ·  1 reconnecting", state);
        Assert.Contains("(reconnecting)", text);
    }

    // Review 2026-12-02 (C2): another server, a changed or an untrusted certificate end in red, said once, not orange for ever.
    [Fact]
    public void A_refused_connection_is_red_and_says_why()
    {
        var german = L.German;
        L.German = false;
        try
        {
            var now = DateTime.UtcNow;
            var other = new UaConnectionState(UaConnectionKind.Refused, now) { Refusal = UaRefusal.OtherServer, Reason = "urn:other:plc" };
            var changed = new UaConnectionState(UaConnectionKind.Refused, now) { Refusal = UaRefusal.CertificateChanged, Reason = "AB12" };
            var untrusted = new UaConnectionState(UaConnectionKind.Refused, now) { Refusal = UaRefusal.CertificateNotTrusted, Reason = "BadCertificateUntrusted" };

            Assert.Equal(OpcUaPlugin.RefusedColor, OpcUaPlugin.DotColor(other));
            Assert.Equal("Not restored: another server answers here (urn:other:plc)", OpcUaPlugin.ConnectionTip(other));
            Assert.Equal("Not restored: the server's certificate changed", OpcUaPlugin.ConnectionTip(changed));
            Assert.Equal("Not restored: the server's certificate is not trusted (BadCertificateUntrusted)", OpcUaPlugin.ConnectionTip(untrusted));
            Assert.Equal("Another server answers at the address of ST20 (urn:other:plc); the connection was not restored. Connect again to use it.",
                OpcUaPlugin.ConnectionStateText("ST20", other));
            Assert.Equal("The certificate of ST20 changed; the connection was not restored. Connect again to check the new one.",
                OpcUaPlugin.ConnectionStateText("ST20", changed));
            Assert.Equal("The certificate of ST20 is not trusted (BadCertificateUntrusted); the connection was not restored. Connect again to check it.",
                OpcUaPlugin.ConnectionStateText("ST20", untrusted));
            var locked = new UaConnectionState(UaConnectionKind.Refused, now) { Refusal = UaRefusal.Locked, Reason = "policy.json" };
            Assert.Equal("Not restored: connections without security are locked by your administrator", OpcUaPlugin.ConnectionTip(locked));
            Assert.Equal("The connection to ST20 was not restored: connections without security are locked by your administrator.",
                OpcUaPlugin.ConnectionStateText("ST20", locked));
        }
        finally { L.German = german; }
    }

    // Review 2026-12-02 (minor): the status line showed the core's English words while reconnecting.
    [Fact]
    public void A_command_failing_while_reconnecting_says_so_in_the_plugins_language()
    {
        var german = L.German;
        L.German = true;
        try
        {
            Assert.Equal("die Verbindung zum Server wird wiederhergestellt; versuche es erneut, sobald sie wieder steht",
                OpcUaPlugin.Why(new UaConnectionException("lost at 10:42:13") { Reconnecting = true }));
            Assert.Equal("die Verbindung zum Server wurde nicht wiederhergestellt; verbinde dich neu",
                OpcUaPlugin.Why(new UaConnectionException("another") { Refusal = UaRefusal.OtherServer }));
            Assert.Equal("BadNodeIdUnknown", OpcUaPlugin.Why(new InvalidOperationException("BadNodeIdUnknown")));
        }
        finally { L.German = german; }
    }

    // Review 2026-12-02 (minor): every two seconds of an outage logged a warning for following changed bindings.
    [Fact]
    public void Following_live_values_during_an_outage_does_not_fill_the_log()
    {
        var warned = new List<string>();
        Run(async line =>
        {
            Bind(line.Document, "Swivel", SwivelSpeed);
            var live = await LiveValues.FollowAsync(line.Document, line.Client, write => write());
            var set = new LiveSet(new Dictionary<UaClient, LiveValues> { [line.Client] = live });
            void Collect(string l) { if (l.Contains("[WARN ]")) lock (warned) warned.Add(l); }
            Aml.Editor.Plugin.OpcUa.Diagnostics.PluginLog.OnLine += Collect;
            try
            {
                for (var i = 0; i < 3; i++)
                    await set.FollowChangesAsync((_, _) => throw new UaConnectionException("lost") { Reconnecting = true });
            }
            finally { Aml.Editor.Plugin.OpcUa.Diagnostics.PluginLog.OnLine -= Collect; }
            await live.DisposeAsync();
        });

        Assert.Empty(warned);
    }
}
