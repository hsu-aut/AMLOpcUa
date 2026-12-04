using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Opc.Ua;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using OpcUaAml.Testing;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Honest values in the plugin (industry round P1b, 2026-12-03): the watched values show their
/// quality and the source's time and turn stale while their server's connection is lost; the
/// values kept live name the elements whose value is Bad or Uncertain, in a list, the status
/// line and the log; a limit with a Bad value has no valid value, an Uncertain one is marked.
/// </summary>
[Trait("Speed", "Slow")]
public class HonestValuesPluginTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static readonly UaNodeAddress SwivelSpeed = new(Mps500, UaIdType.Numeric, "1074");

    private sealed record Line(OpcUaPlugin Plugin, NodeSetServerHost Host, TcpRelay Relay, UaClient Client, CAEXDocument Document);

    private static string PlantNodeSet()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "AMLOpcUa.sln")))
                return System.IO.Path.Combine(dir.FullName, "examples", "mps500", "MPS500.NodeSet2.xml");
        throw new DirectoryNotFoundException("AMLOpcUa.sln was not found above the test folder.");
    }

    private static void Run(Func<Line, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-honest-pki-").FullName;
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
                    var client = await UaClient.ConnectAsync(new UaConnectOptions
                    {
                        EndpointUrl = url, UseSecurity = false, AcceptUntrustedServerCertificates = true,
                        PkiRoot = System.IO.Path.Combine(pki, "client"), OperationTimeoutMs = 1500,
                        KeepAliveIntervalMs = 500, ReconnectPeriodMs = 500, MaxReconnectPeriodMs = 1000,
                        AuditFolder = System.IO.Path.Combine(pki, "audit"),
                    });
                    await plugin.AttachClientAsync(client, url);
                    await body(new Line(plugin, host, relay, client, document));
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

    private static async Task WatchSpeedAsync(OpcUaPlugin plugin)
    {
        var top = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
        var station = await Child(top, "ST10_Distributing");
        (await Child(await Child(await Child(station, "MD_Transfer_arm"), "DV_Swivel_drive"), "Speed")).IsSelected = true;
        await Until(() => plugin.WatchButton.IsEnabled, 5);
        Click(plugin.WatchButton);
        await Until(() => plugin.WatchRows.Count == 1 && plugin.WatchRows[0].Received.Length > 0, 10);
    }

    [Fact]
    public void A_watched_value_shows_its_quality_and_source_time_and_turns_stale_while_the_connection_is_lost()
    {
        (UaQuality Quality, string Status, string Source) uncertain = default;
        (bool Stale, string Status) lost = default, back = default;
        Run(async line =>
        {
            await WatchSpeedAsync(line.Plugin);
            line.Host.SetStatus(SwivelSpeed, StatusCodes.UncertainLastUsableValue);
            await Until(() => line.Plugin.WatchRows[0].Quality == UaQuality.Uncertain, 10);
            var row = line.Plugin.WatchRows[0];
            uncertain = (row.Quality, row.Status, row.SourceTime);

            line.Relay.Drop();
            await Until(() => line.Plugin.WatchRows[0].Stale, 15);
            lost = (row.Stale, row.Status);

            line.Relay.Restore();
            await Until(() => !line.Plugin.WatchRows[0].Stale, 20);
            back = (row.Stale, row.Status);
        });

        Assert.Equal((UaQuality.Uncertain, "uncertain (UncertainLastUsableValue)"), (uncertain.Quality, uncertain.Status));
        Assert.Matches(@"^\d\d:\d\d:\d\d", uncertain.Source);
        Assert.True(lost.Stale);
        Assert.Matches(@"^stale since \d\d:\d\d:\d\d$", lost.Status);
        Assert.False(back.Stale);
    }

    [Fact]
    public void Live_values_name_the_elements_whose_value_is_bad_and_those_of_a_lost_connection()
    {
        string[] bad = [], stale = [];
        int afterGood = -1, afterRestore = -1;
        string status = "";
        bool logged = false;
        Run(async line =>
        {
            var element = line.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!.InternalElement.Append("Swivel");
            AnnexANodeId.Write(element, SwivelSpeed);
            element.Attribute.Append("Value");
            void Collect(string l) { if (l.Contains("Swivel", StringComparison.Ordinal) && l.Contains("BadSensorFailure", StringComparison.Ordinal)) logged = true; }
            Aml.Editor.Plugin.OpcUa.Diagnostics.PluginLog.OnLine += Collect;
            try
            {
                Click(line.Plugin.LiveButton);
                await Until(() => line.Plugin.LiveRunning, 15);

                line.Host.SetStatus(SwivelSpeed, StatusCodes.BadSensorFailure);
                await Until(() => line.Plugin.NotCurrentRows.Any(r => r.Element == "Swivel"), 15);
                bad = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.State}").ToArray();
                status = line.Plugin.StatusText.Text;
                line.Host.SetStatus(SwivelSpeed, StatusCodes.Good);
                await Until(() => line.Plugin.NotCurrentRows.Count == 0, 15);
                afterGood = line.Plugin.NotCurrentRows.Count;

                line.Relay.Drop();
                await Until(() => line.Plugin.NotCurrentRows.Count > 0, 15);
                stale = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.State}").ToArray();
                line.Relay.Restore();
                await Until(() => line.Plugin.NotCurrentRows.Count == 0, 20);
                afterRestore = line.Plugin.NotCurrentRows.Count;
            }
            finally { Aml.Editor.Plugin.OpcUa.Diagnostics.PluginLog.OnLine -= Collect; }
        });

        Assert.Equal(["Swivel: bad (BadSensorFailure)"], bad);
        Assert.Contains("Swivel", status);
        Assert.True(logged, "the log does not name the element and its status");
        Assert.Equal(0, afterGood);
        Assert.Single(stale);
        Assert.Matches(@"^Swivel: stale since \d\d:\d\d:\d\d$", stale[0]);
        Assert.Equal(0, afterRestore);
    }

    [Fact]
    public void A_limit_without_a_valid_value_says_so_and_an_uncertain_one_is_marked()
    {
        var german = L.German;
        L.German = false;
        try
        {
            var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var owner = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Tank");
            var limit = new Limit(owner, "Plant/Tank", SwivelSpeed, LimitKind.Range) { Min = 0, Max = 100 };
            UaReadResult Read(object? v, UaQuality q, string s) => new(SwivelSpeed, v, "Double", q == UaQuality.Good, s) { Quality = q };

            var uncertain = new LimitRow(limit);
            uncertain.Take(Read(120.0, UaQuality.Uncertain, "UncertainEngineeringUnitsExceeded"), DateTime.Now);
            var bad = new LimitRow(limit);
            bad.Take(Read(120.0, UaQuality.Good, "Good"), DateTime.Now);
            bad.Take(Read(null, UaQuality.Bad, "BadSensorFailure"), DateTime.Now);
            var stale = new LimitRow(limit);
            stale.Take(Read(120.0, UaQuality.Good, "Good"), DateTime.Now);
            stale.MarkStale(new DateTime(2026, 12, 3, 10, 42, 13));

            Assert.Equal("out (uncertain)", new LimitListItem(uncertain).State);
            Assert.Equal("no valid value (BadSensorFailure)", new LimitListItem(bad).State);
            Assert.Equal("stale since 10:42:13", new LimitListItem(stale).State);
        }
        finally { L.German = german; }
    }

    [Fact]
    public void The_history_counts_with_the_servers_clock_and_says_when_the_clocks_differ()
    {
        var german = L.German;
        L.German = false;
        try
        {
            Assert.Null(OpcUaPlugin.ClockNote(TimeSpan.FromSeconds(30)));
            Assert.Equal("The server's clock is 2 min 5 s ahead of this computer's; the times are the server's.", OpcUaPlugin.ClockNote(TimeSpan.FromSeconds(125)));
            Assert.Equal("The server's clock is 1 h 0 min behind this computer's; the times are the server's.", OpcUaPlugin.ClockNote(TimeSpan.FromHours(-1)));
        }
        finally { L.German = german; }
    }
    // Review 2026-12-04 (P1b, C1): every attempt to restore a connection made all its values stale again, a walk over all lists.
    [Fact]
    public void Values_turn_stale_once_per_loss_not_at_every_attempt_to_restore()
    {
        int afterAttempts = -1, afterSecondLoss = -1;
        Run(async line =>
        {
            await WatchSpeedAsync(line.Plugin);
            var lost = DateTime.UtcNow;
            var before = line.Plugin.StaleMarks;
            for (var attempt = 1; attempt <= 5; attempt++)
                line.Plugin.ShowConnectionState(line.Client, new UaConnectionState(UaConnectionKind.Reconnecting, lost) { Attempt = attempt });
            afterAttempts = line.Plugin.StaleMarks - before;
            line.Plugin.ShowConnectionState(line.Client, new UaConnectionState(UaConnectionKind.Restored, DateTime.UtcNow) { Attempt = 5 });
            line.Plugin.ShowConnectionState(line.Client, new UaConnectionState(UaConnectionKind.Reconnecting, DateTime.UtcNow) { Attempt = 1 });
            afterSecondLoss = line.Plugin.StaleMarks - before;
        });

        Assert.Equal(1, afterAttempts);
        Assert.Equal(2, afterSecondLoss);
    }
    // Whole-branch review, I3: Not current kept the rows of a server disconnected or replaced while its values were stale,
    // and the plugin kept that server among the lost ones for good.
    [Fact]
    public void Not_current_lets_go_of_a_server_connected_anew_in_place_of_one_being_restored()
    {
        var spindle = new UaNodeAddress(Mps500, UaIdType.Numeric, "1167");
        string[] stale = [], after = [];
        var lostAfter = -1;
        Run(async line =>
        {
            var station = line.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!;
            var element = station.InternalElement.Append("Spindle");
            OpcUaAml.Addressing.AnnexANodeId.Write(element, spindle with { ServerUri = line.Client.ServerUri });
            element.Attribute.Append("Value");
            Click(line.Plugin.LiveButton);
            await Until(() => line.Plugin.LiveRunning && !string.IsNullOrEmpty(element.Attribute["Value"]?.Value), 20);

            // Lost: the values of the server are stale.
            line.Relay.Drop();
            await Until(() => line.Plugin.NotCurrentRows.Any(r => r.Stale), 15);
            stale = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.Stale}").ToArray();

            // Connected again by hand, past the line cut, while it is being restored: the new connection replaces the old one.
            var again = await UaClient.ConnectAsync(new UaConnectOptions
            {
                EndpointUrl = line.Host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true,
                PkiRoot = line.Plugin.ClientPkiRoot!, AuditFolder = System.IO.Path.Combine(line.Plugin.ClientPkiRoot!, "audit"),
            });
            await line.Plugin.AttachClientAsync(again, line.Host.EndpointUrl);
            await Until(() => line.Plugin.NotCurrentRows.Count == 0, 20);
            after = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.Stale} ({r.Client.EndpointUrl})").ToArray();
            lostAfter = line.Plugin.LostClients;
        });

        Assert.Contains("Spindle: True", stale);
        Assert.Empty(after);
        Assert.Equal(0, lostAfter);
    }
    // Review 2026-12-04 (P1b, I2): the list kept the rows of elements bound anew, unbound or deleted while kept live.
    [Fact]
    public void Not_current_follows_elements_bound_anew_and_deleted_while_kept_live()
    {
        var spindle = new UaNodeAddress(Mps500, UaIdType.Numeric, "1167");
        string[] rebound = [], deleted = [];
        Run(async line =>
        {
            var station = line.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!;
            var swivel = station.InternalElement.Append("Swivel");
            AnnexANodeId.Write(swivel, SwivelSpeed);
            swivel.Attribute.Append("Value");
            var other = station.InternalElement.Append("Other");
            AnnexANodeId.Write(other, spindle);
            other.Attribute.Append("Value");
            Click(line.Plugin.LiveButton);
            await Until(() => line.Plugin.LiveRunning, 15);
            line.Host.SetStatus(SwivelSpeed, StatusCodes.BadSensorFailure);
            line.Host.SetStatus(spindle, StatusCodes.BadSensorFailure);
            await Until(() => line.Plugin.NotCurrentRows.Count == 2, 15);

            // Bound to a variable that is Good: its row goes.
            AnnexANodeId.Write(swivel, new UaNodeAddress(Mps500, UaIdType.Numeric, "1076"));
            await Until(() => line.Plugin.NotCurrentRows.Count == 1, 15);
            rebound = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.State}").ToArray();

            other.Remove();
            await Until(() => line.Plugin.NotCurrentRows.Count == 0, 15);
            deleted = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.State}").ToArray();
        });

        Assert.Equal(["Other: bad (BadSensorFailure)"], rebound);
        Assert.Empty(deleted);
    }
    // Review 2026-12-04 (P1b, I3): after a reconnect the rows of Bad values were gone: stale overwrote them, the
    // restore removed every stale row, and the value sent again was the same, so it was not told.
    [Fact]
    public void A_bad_value_is_still_named_after_the_connection_is_back()
    {
        string[] lost = [], back = [];
        Run(async line =>
        {
            var element = line.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!.InternalElement.Append("Swivel");
            AnnexANodeId.Write(element, SwivelSpeed);
            element.Attribute.Append("Value");
            Click(line.Plugin.LiveButton);
            await Until(() => line.Plugin.LiveRunning, 15);
            line.Host.SetStatus(SwivelSpeed, StatusCodes.BadSensorFailure);
            await Until(() => line.Plugin.NotCurrentRows.Any(r => r.Element == "Swivel"), 15);

            line.Relay.Drop();
            await Until(() => line.Plugin.NotCurrentRows.Any(r => r.Stale), 15);
            lost = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.State}").ToArray();
            line.Relay.Restore();
            await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Restored && !line.Plugin.NotCurrentRows.Any(r => r.Stale), 20);
            await Task.Delay(2000);
            back = line.Plugin.NotCurrentRows.Select(r => $"{r.Element}: {r.State}").ToArray();
        });

        Assert.Single(lost);
        Assert.Matches(@"^Swivel: stale since \d\d:\d\d:\d\d$", lost[0]);
        Assert.Equal(["Swivel: bad (BadSensorFailure)"], back);
    }
    // Review 2026-12-04 (P1b, I4): the limit watch listed a row only when it went out; a value within its limits that
    // turned Bad, or went stale with its connection, was in no list, and the summary said "none out so far".
    [Fact]
    public void The_limit_watch_lists_and_counts_values_without_a_valid_value_and_stale_ones()
    {
        var german = L.German;
        L.German = false;
        (string[] Rows, string Summary) bad = default, stale = default;
        try
        {
            Run(async line =>
            {
                var element = line.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!.InternalElement.Append("Speed");
                AnnexANodeId.Write(element, SwivelSpeed);
                var value = element.Attribute.Append("Value");
                value.AttributeDataType = "xs:double";
                var range = value.Constraint.Append();
                range.Name = "Range";
                var ordinal = range.New_OrdinalType();
                ordinal.RequiredMinValue = "-1000000";
                ordinal.RequiredMaxValue = "1000000";
                await line.Plugin.StartLimitWatchAsync();
                await Until(() => line.Plugin.LimitSummaryText.Contains("1 limit", StringComparison.Ordinal), 10);

                line.Host.SetStatus(SwivelSpeed, StatusCodes.BadSensorFailure);
                await Until(() => line.Plugin.LimitRows.Count == 1, 15);
                bad = (line.Plugin.LimitRows.Select(r => $"{r.Limit.Element}: {r.NoValidValue}").ToArray(), line.Plugin.LimitSummaryText);

                line.Host.SetStatus(SwivelSpeed, StatusCodes.Good);
                await Until(() => line.Plugin.LimitRows.All(r => r.NoValidValue == null), 15);
                line.Relay.Drop();
                await Until(() => line.Plugin.LimitRows.Any(r => r.StaleSince != null), 15);
                stale = (line.Plugin.LimitRows.Select(r => r.Limit.Element).ToArray(), line.Plugin.LimitSummaryText);
                line.Relay.Restore();
                await line.Plugin.StopLimitWatchAsync();
            });
        }
        finally { L.German = german; }

        Assert.Equal(["Plant/Station/Speed: BadSensorFailure"], bad.Rows);
        Assert.Equal("1 limit(s) watched, 0 out now, 1 without a valid value, 0 stale.", bad.Summary);
        Assert.Equal(["Plant/Station/Speed"], stale.Rows);
        Assert.Equal("1 limit(s) watched, 0 out now, 0 without a valid value, 1 stale.", stale.Summary);
    }
    // Review 2026-12-04 (P1b, minor): the check list told Uncertain and stale only by colour.
    [Fact]
    public void The_check_list_says_the_quality_in_words()
    {
        var german = L.German;
        L.German = false;
        try
        {
            BindingCheckRow Row(UaReadResult? read, DateTime? stale = null)
            {
                var row = new BindingCheckRow(null, "Station/Swivel", SwivelSpeed, "ST/Swivel/Speed");
                if (read != null) row.Take(read, DateTime.Now);
                if (stale is { } since) row.MarkStale(since);
                return row;
            }
            var good = new UaReadResult(SwivelSpeed, 12.5, "Double", true, "Good");

            Assert.Equal("12.5", OpcUaPlugin.CheckValueText(Row(good)));
            Assert.Equal("12.5 (uncertain)", OpcUaPlugin.CheckValueText(Row(new UaReadResult(SwivelSpeed, 12.5, "Double", false, "UncertainLastUsableValue"))));
            Assert.Equal("bad (BadSensorFailure)", OpcUaPlugin.CheckValueText(Row(new UaReadResult(SwivelSpeed, null, null, false, "BadSensorFailure"))));
            Assert.Equal("12.5 (stale since 10:42:13)", OpcUaPlugin.CheckValueText(Row(good, new DateTime(2026, 12, 4, 10, 42, 13))));
        }
        finally { L.German = german; }
    }
    // Editor campaign 06 (2026-12-04): Watched said "Good" and "BadSensorFailure", Not current "gut" and
    // "schlecht (BadSensorFailure)". Both say the quality in words now, the status code beside it.
    [Theory]
    [InlineData(false, true, "Good", "good")]
    [InlineData(false, true, "GoodLocalOverride", "good (GoodLocalOverride)")]
    [InlineData(false, false, "UncertainLastUsableValue", "uncertain (UncertainLastUsableValue)")]
    [InlineData(false, false, "BadSensorFailure", "bad (BadSensorFailure)")]
    [InlineData(true, true, "Good", "gut")]
    [InlineData(true, false, "UncertainLastUsableValue", "unsicher (UncertainLastUsableValue)")]
    [InlineData(true, false, "BadSensorFailure", "schlecht (BadSensorFailure)")]
    public void The_watched_list_says_the_quality_as_Not_current_does(bool inGerman, bool good, string status, string expected)
    {
        var german = L.German;
        L.German = inGerman;
        try
        {
            var row = new OpcUaPlugin.WatchRow { Address = SwivelSpeed, Node = "Speed" };
            row.Update(new UaReadResult(SwivelSpeed, good || status.StartsWith("Uncertain") ? 12.5 : null, "Double", good, status));

            Assert.Equal(expected, row.Status);
        }
        finally { L.German = german; }
    }

    [Fact]
    public void A_node_the_server_refuses_to_watch_is_still_said_with_why()
    {
        var german = L.German;
        L.German = false;
        try
        {
            var row = new OpcUaPlugin.WatchRow { Address = SwivelSpeed, Node = "Speed" };
            row.Update(new UaReadResult(SwivelSpeed, null, null, false, "BadNodeIdUnknown"));

            Assert.Equal("not watched: not on this server (BadNodeIdUnknown)", row.Status);
        }
        finally { L.German = german; }
    }
    // Review 2026-12-04 (P1b, minor): with Keep document values live hidden under Features, its list Not current still showed.
    [Fact]
    public void Not_current_hides_with_the_live_values_feature()
    {
        (Visibility Shown, Visibility Hidden) tab = default;
        Run(async line =>
        {
            var element = line.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!.InternalElement.Append("Swivel");
            AnnexANodeId.Write(element, SwivelSpeed);
            element.Attribute.Append("Value");
            Click(line.Plugin.LiveButton);
            await Until(() => line.Plugin.LiveRunning, 15);
            line.Host.SetStatus(SwivelSpeed, StatusCodes.BadSensorFailure);
            await Until(() => line.Plugin.NotCurrentRows.Count == 1, 15);
            try
            {
                tab.Shown = line.Plugin.NotCurrentTab.Visibility;
                line.Plugin.SetFeatures(new HashSet<Aml.Editor.Plugin.OpcUa.Diagnostics.PluginFeature> { Aml.Editor.Plugin.OpcUa.Diagnostics.PluginFeature.Watch });
                tab.Hidden = line.Plugin.NotCurrentTab.Visibility;
            }
            finally { line.Plugin.SetFeatures(Aml.Editor.Plugin.OpcUa.Diagnostics.PluginFeatures.All.ToHashSet()); }
        });

        Assert.Equal(Visibility.Visible, tab.Shown);
        Assert.Equal(Visibility.Collapsed, tab.Hidden);
    }
    // Review 2026-12-04 (P1b, minor): a node the server refused stayed "stale" in the check after the connection was
    // back: it gets no value, and it was told refused only once, before the outage.
    [Fact]
    public void A_refused_node_is_not_stale_once_the_connection_is_back()
    {
        (bool Stale, string Status) lost = default, back = default, swivel = default;
        Run(async line =>
        {
            var station = line.Document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!;
            var known = station.InternalElement.Append("Swivel");
            AnnexANodeId.Write(known, SwivelSpeed);
            known.Attribute.Append("Value");
            var unknown = station.InternalElement.Append("Gone");
            AnnexANodeId.Write(unknown, new UaNodeAddress(Mps500, UaIdType.Numeric, "999999"));
            unknown.Attribute.Append("Value");
            await line.Plugin.StartBindingCheckAsync();
            BindingCheckRow Row(string name) => line.Plugin.CheckRows.First(r => r.Element.Contains(name, StringComparison.Ordinal));
            await Until(() => line.Plugin.CheckRows.Count == 2 && Row("Gone").Status.StartsWith("Bad", StringComparison.Ordinal)
                && Row("Swivel").Status.Length > 0, 15);

            line.Relay.Drop();
            await Until(() => line.Plugin.CheckRows.All(r => r.Stale), 15);
            lost = (Row("Gone").Stale, Row("Gone").Status);
            line.Relay.Restore();
            await Until(() => line.Client.ConnectionState.Kind == UaConnectionKind.Restored && !Row("Swivel").Stale, 20);
            await Task.Delay(1500);
            back = (Row("Gone").Stale, Row("Gone").Status);
            swivel = (Row("Swivel").Stale, Row("Swivel").Status);
            await line.Plugin.StopBindingCheckAsync();
        });

        Assert.True(lost.Stale);
        Assert.Equal((false, "Good"), swivel);
        Assert.Equal((false, "BadNodeIdUnknown"), back);
    }
}
