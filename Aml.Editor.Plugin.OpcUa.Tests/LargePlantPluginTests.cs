using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Industry round P3: what made large plants slow. Following bindings reads the document only when
/// something other than a value changed; a folder of thousands of nodes is shown a page at a time.
/// </summary>
public class LargePlantPluginTests
{
    private static void Run(int stations, int perStation, CAEXDocument document, Func<OpcUaPlugin, UaClient, Task> body) =>
        Run(stations, perStation, document, (plugin, client, _) => body(plugin, client));

    private static void Run(int stations, int perStation, CAEXDocument document, Func<OpcUaPlugin, UaClient, NodeSetServerHost, Task> body)
    {
        ProvideConverter();
        var folder = Directory.CreateTempSubdirectory("opcuaaml-largeplant-plugin-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var nodeSet = LargePlant.WriteNodeSet(folder, stations, perStation);
                await using var host = await NodeSetServerHost.StartAsync(new[] { nodeSet }, new NodeSetServerOptions
                {
                    Port = FreePort(), PkiRoot = Path.Combine(folder, "server"), Simulate = true,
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
                    await body(plugin, client, host);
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
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    private static InternalElementType Station(CAEXDocument document, int station) =>
        document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!.InternalElement[$"Station{station:000}"]!;

    [Fact]
    public void A_value_written_is_no_change_of_bindings_but_a_binding_its_name_or_its_value_attribute_are()
    {
        var doc = LargePlant.Document(1, 2, bound: 2, limitEvery: 0);
        var element = Station(doc, 1).InternalElement["Value001"]!;
        var value = element.Attribute["Value"]!;
        XObject? last = null;
        doc.CAEXFile.Node.Document!.Changed += (s, _) => last = s as XObject;

        value.Value = "42";
        Assert.False(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)));
        value.Unit = "mm";
        Assert.False(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)));

        AnnexANodeId.Write(element, LargePlant.Variable(1, 2, 2));
        Assert.True(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)));
        element.Name = "Renamed";
        Assert.True(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)));
        value.Remove();
        Assert.True(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)));
        element.Attribute.Append("Value");
        Assert.True(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)));
    }

    // Review 2026-12-03 (P3, I1): a DataVariable (BPR) is bound by its RefDataSource and the data source's address and
    // namespace table, all Values of attributes; an edit there counted as a value written, and following kept the old node.
    [Fact]
    public void An_edit_of_a_DataVariables_source_or_namespace_table_changes_bindings_its_own_value_does_not()
    {
        var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var line = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Line");
        var source = line.InternalElement.Append("PLC");
        source.Attribute.Append("EndpointURL").Value = "opc.tcp://plc:4840";
        var table = source.Attribute.Append("NameSpaceTable").Attribute.Append("1");
        table.Value = "urn:plc";
        var dv = line.InternalElement.Append("Motor").Attribute.Append("Speed");
        dv.Attribute.Append("NodeId").Value = "ns=1;i=1074";
        var reference = dv.Attribute.Append("RefDataSource");
        reference.Value = source.ID;
        XObject? last = null;
        doc.CAEXFile.Node.Document!.Changed += (s, _) => last = s as XObject;

        dv.Value = "1450";
        Assert.False(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)), "the DataVariable's own value");
        reference.Value = "another";
        Assert.True(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)), "RefDataSource");
        source.Attribute["EndpointURL"]!.Value = "opc.tcp://plc2:4840";
        Assert.True(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)), "EndpointURL");
        table.Value = "urn:plc2";
        Assert.True(OpcUaPlugin.ChangesBound(last!, OpcUaPlugin.BoundTargets(doc)), "NameSpaceTable");
    }

    // Whole-branch review, C1: each XML event walked the whole document for the bound attributes before looking whether it
    // wrote a value at all; creating and binding 20 elements in a 10 000-variable document took 63 s and 402 walks.
    [Fact]
    public void Creating_and_binding_elements_walks_the_document_a_few_times_at_most()
    {
        var document = LargePlant.Document(2, 20, bound: 20, limitEvery: 0);
        Run(2, 20, document, (plugin, _) =>
        {
            var walks = plugin.TargetWalks;
            var station = Station(document, 1);
            for (var i = 0; i < 20; i++)
            {
                var added = station.InternalElement.Append($"Added{i:00}");
                AnnexANodeId.Write(added, LargePlant.Variable(2, 1 + i, 20));
                added.Attribute.Append("Value").Value = "0";
                added.Attribute["Value"]!.Unit = "mm";
            }

            // The next look (live values, the check, the live page) tells the values written apart: one read for all.
            plugin.SettleChanges();
            Assert.InRange(plugin.TargetWalks - walks, 0, 2);
            return Task.CompletedTask;
        });
    }

    // Whole-branch review, M5: a lost connection listed its stale limits one by one, a change of the list for each.
    [Fact]
    public void Limits_turning_stale_are_listed_in_one_change()
    {
        var document = LargePlant.Document(2, 50, bound: 100, limitEvery: 1);
        var changes = -1;
        var listed = 0;
        Run(2, 50, document, async (plugin, client) =>
        {
            await plugin.StartLimitWatchAsync();
            await Until(() => plugin.WatchingLimits, 60);
            var before = plugin.LimitListChanges;
            plugin.ShowConnectionState(client, new UaConnectionState(UaConnectionKind.Reconnecting, DateTime.UtcNow) { Attempt = 1 });
            changes = plugin.LimitListChanges - before;
            listed = plugin.LimitRows.Count(r => r.StaleSince != null);
            await plugin.StopLimitWatchAsync();
        });

        Assert.True(listed >= 50, $"{listed} stale");
        Assert.InRange(changes, 1, 2);
    }

    // Measured 2026-12-03: with 5000 bindings, following live values read every element every two seconds on the UI thread.
    [Fact]
    public void Live_values_read_the_bindings_again_only_when_they_changed_and_follow_a_new_one()
    {
        var document = LargePlant.Document(2, 20, bound: 20, limitEvery: 0);
        Run(2, 20, document, async (plugin, _) =>
        {
            var first = Station(document, 1).InternalElement["Value001"]!;
            Click(plugin.LiveButton);
            await Until(() => plugin.LiveRunning && !string.IsNullOrEmpty(first.Attribute["Value"]?.Value), 60);
            // Values keep coming every half second; the document is read once, at the first look.
            await Task.Delay(5000);
            var looks = plugin.BindingLooks;
            Assert.True(looks <= 1, $"{looks} looks while only values came");

            var added = Station(document, 1).InternalElement.Append("Added");
            AnnexANodeId.Write(added, LargePlant.Variable(2, 5, 20));
            added.Attribute.Append("Value");
            await Until(() => !string.IsNullOrEmpty(added.Attribute["Value"]?.Value), 20);

            Assert.False(string.IsNullOrEmpty(added.Attribute["Value"]?.Value), "the new binding was not followed");
            Assert.True(plugin.BindingLooks > looks);
            Click(plugin.LiveButton);
        });
    }

    [Fact]
    public void The_binding_check_reads_the_bindings_again_only_when_they_changed()
    {
        var document = LargePlant.Document(2, 20, bound: 30, limitEvery: 0);
        Run(2, 20, document, async (plugin, _) =>
        {
            await plugin.StartBindingCheckAsync();
            await Until(() => plugin.CheckRows.Count == 30 && plugin.CheckRows.All(r => r.Status.Length > 0), 60);
            await Task.Delay(5000);
            var looks = plugin.BindingLooks;
            Assert.True(looks <= 1, $"{looks} looks while only values came");

            var added = Station(document, 2).InternalElement.Append("Added");
            AnnexANodeId.Write(added, LargePlant.Variable(2, 20, 20));
            added.Attribute.Append("Value");
            await Until(() => plugin.CheckRows.Count == 31, 20);

            Assert.Equal(31, plugin.CheckRows.Count);
            Assert.Contains(plugin.CheckRows, r => r.Variable.EndsWith("Station002_Value020", StringComparison.Ordinal));
            await plugin.StopBindingCheckAsync();
        });
    }

    // Measured 2026-12-03: a folder of 10 000 variables took the editor half a minute to show.
    [Fact]
    public void A_folder_of_many_nodes_shows_them_a_page_at_a_time()
    {
        Run(3, 400, LargePlant.Document(1, 1, 0), async (plugin, _) =>
        {
            await Until(() => plugin.AddressTree.Items.OfType<TreeViewItem>().Any(i => i.Tag is UaBrowseItem { DisplayName: "LargePlant" }), 30);
            var root = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "LargePlant" });
            var signals = await Child(root, "Signals");
            signals.IsExpanded = true;
            await Until(() => signals.Items.Count > 0 && signals.Items[0] is not string, 30);

            List<TreeViewItem> Items() => signals.Items.OfType<TreeViewItem>().ToList();
            Assert.Equal(OpcUaPlugin.TreePage, Items().Count(i => i.Tag is UaBrowseItem));
            var more = Items()[^1];
            Assert.Equal(OpcUaPlugin.MoreTag, more.Tag);
            Assert.Equal("Show 500 more of 1200 …", System.Windows.Automation.AutomationProperties.GetName(more));

            // Reached with the arrow keys, the entry has the keyboard focus; the first of the next page takes it over (review I5).
            // As the arrow keys reach it: the tree shown, the entry in view, then focused.
            plugin.Tabs.SelectedItem = plugin.ServerTab;
            await Until(() => signals.IsLoaded, 5);
            more.BringIntoView();
            await Until(() => more.IsLoaded, 5);
            more.Focus();
            Assert.True(more.IsFocused, "the entry got the focus");
            more.IsSelected = true;
            await Until(() => Items().Count(i => i.Tag is UaBrowseItem) == 1000, 10);
            Assert.True(Items()[OpcUaPlugin.TreePage].IsSelected, "the first of the next page is selected");
            await Until(() => Items()[OpcUaPlugin.TreePage].IsFocused, 5);
            var f = Items()[OpcUaPlugin.TreePage];
            Assert.True(f.IsFocused, $"focus; loaded {f.IsLoaded} visible {f.IsVisible} moreLoaded {more.IsLoaded} more {more.IsFocused} kb {System.Windows.Input.Keyboard.FocusedElement} fm {System.Windows.Input.FocusManager.GetFocusedElement(Window.GetWindow(f)!)}");
            Assert.Equal("Show 200 more of 1200 …", System.Windows.Automation.AutomationProperties.GetName(Items()[^1]));

            Items()[^1].IsSelected = true;
            await Until(() => Items().Count(i => i.Tag is UaBrowseItem) == 1200, 10);
            Assert.DoesNotContain(Items(), i => Equals(i.Tag, OpcUaPlugin.MoreTag));
        });
    }

    // Measured 2026-12-03: each read of the live page walked the whole document on the UI thread.
    [Fact]
    public void The_live_page_reads_the_document_again_only_after_it_changed()
    {
        var document = LargePlant.Document(2, 10, bound: 10, limitEvery: 0);
        Run(2, 10, document, async (plugin, _) =>
        {
            var page = await plugin.StartLivePageAsync(0, false);
            using var http = new System.Net.Http.HttpClient();
            async Task<string> Values()
            {
                // Past the second in which the page shares one read among the tablets asking.
                await Task.Delay(1200);
                return await http.GetStringAsync($"http://127.0.0.1:{page.Port}/values?t={page.Token}");
            }

            var first = await Values();
            var second = await Values();
            Assert.Equal(1, plugin.PagePlansMade);
            Assert.Contains("Station001/Value001", first);
            Assert.Contains("Station001/Value001", second);

            // A value written into the document is no reason to read it again; a binding is.
            Station(document, 1).InternalElement["Value001"]!.Attribute["Value"]!.Value = "12";
            await Values();
            Assert.Equal(1, plugin.PagePlansMade);
            var added = Station(document, 1).InternalElement.Append("Added");
            AnnexANodeId.Write(added, LargePlant.Variable(2, 9, 10));
            added.Attribute.Append("Value");
            var third = await Values();

            Assert.Equal(2, plugin.PagePlansMade);
            Assert.Contains("Station001/Added", third);
            await plugin.StopLivePageAsync();
        });
    }

    private static (InstanceHierarchyType Model, List<OpcUaAml.Binding.ServerVariable> Variables) BigModel()
    {
        var variables = new List<OpcUaAml.Binding.ServerVariable>();
        for (var s = 1; s <= 60; s++)
            for (var v = 1; v <= 100; v++)
                variables.Add(new OpcUaAml.Binding.ServerVariable(LargePlant.Variable(s, v, 100), ["LargePlant", $"Station{s:000}", LargePlant.VariableName(s, v)], "Double"));
        var model = LargePlant.Document(60, 100, bound: 3000, limitEvery: 0);
        foreach (var e in model.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!.InternalElement.SelectMany(s => s.InternalElement))
            e.Attribute[AnnexANodeId.AttributeName]?.Remove();
        return (model.CAEXFile.InstanceHierarchy["Plant"]!, variables);
    }

    // Measured 2026-12-03: the window proposed on the UI thread, 131 s for 5000 values of a plant of 10 000 variables.
    [Fact]
    public void Bind_model_proposes_off_the_UI_thread_and_gives_what_proposing_gives()
    {
        OnUiThread(async () =>
        {
            var (model, variables) = BigModel();
            var window = new ModelBindWindow([model], null, new OpcUaAml.Binding.CollectedVariables(variables, false), "the whole server")
            {
                Left = -4000, ShowInTaskbar = false,
            };
            // Constructed, the window is there at once and says it is proposing.
            Assert.True(window.Proposing);
            window.Show();
            await window.Proposed;

            Assert.False(window.Proposing);
            var expected = OpcUaAml.Binding.ModelBinder.Propose(ModelBindRows.Signals(model), variables);
            Assert.Equal(expected.Proposals.Select(p => p.ToString()), window.Plan.Proposals.Select(p => p.ToString()));
            window.Close();
        });
    }

    [Fact]
    public void Bind_model_closed_while_proposing_stops_proposing()
    {
        OnUiThread(async () =>
        {
            var (model, variables) = BigModel();
            var window = new ModelBindWindow([model], null, new OpcUaAml.Binding.CollectedVariables(variables, false), "the whole server")
            {
                Left = -4000, ShowInTaskbar = false,
            };
            window.Show();
            window.Close();
            await window.Proposed;

            Assert.Empty(window.Plan.Proposals);
        });
    }

    // Review 2026-12-03 (P3, I2): a plan with a browse path the server could not resolve was kept until the document changed,
    // so after the PLC got the node (a download, a restart) the page went on without the value.
    [Fact]
    public void A_live_page_plan_with_a_browse_path_not_resolved_is_taken_again_at_the_next_request()
    {
        var document = LargePlant.Document(1, 10, bound: 5, limitEvery: 0);
        var station = Station(document, 1);
        var later = station.InternalElement.Append("Later");
        later.Attribute.Append("Value");
        var nodeId = later.Attribute.Append(AnnexANodeId.AttributeName);
        var root = nodeId.Attribute.Append("RootNodeId");
        root.Attribute.Append("NamespaceUri").Value = LargePlant.NamespaceUri;
        root.Attribute.Append("NumericId").Value = LargePlant.Station(1).Identifier;
        var target = nodeId.Attribute.Append("BrowsePath").Attribute.Append("Elements").Attribute.Append("0").Attribute.Append("TargetName");
        target.Attribute.Append("NamespaceUri").Value = LargePlant.NamespaceUri;
        target.Attribute.Append("Name").Value = "NotThereYet";
        Run(1, 10, document, async (plugin, _) =>
        {
            var page = await plugin.StartLivePageAsync(0, false);
            using var http = new System.Net.Http.HttpClient();
            async Task Ask()
            {
                await Task.Delay(1200);
                await http.GetStringAsync($"http://127.0.0.1:{page.Port}/values?t={page.Token}");
            }

            await Ask();
            await Ask();

            Assert.Equal(2, plugin.PagePlansMade);
            await plugin.StopLivePageAsync();
        });
    }

    // Review 2026-12-03 (P3, M6): a change the XML events do not tell (a NodeId's text removed comes without its parent)
    // was never followed; following looks at the whole document now and then all the same.
    [Fact]
    public void Live_values_look_at_the_bindings_now_and_then_even_without_a_change_told()
    {
        var document = LargePlant.Document(1, 10, bound: 3, limitEvery: 0);
        Run(1, 10, document, async (plugin, _) =>
        {
            plugin.FullLook = TimeSpan.FromSeconds(3);
            var first = Station(document, 1).InternalElement["Value001"]!;
            Click(plugin.LiveButton);
            await Until(() => plugin.LiveRunning && !string.IsNullOrEmpty(first.Attribute["Value"]?.Value), 60);
            await Task.Delay(2500);
            var looks = plugin.BindingLooks;

            // The NodeId's number taken away: the text leaves without a word of where it was.
            var number = first.Attribute[AnnexANodeId.AttributeName]!.Attribute["RootNodeId"]!.Attribute["NumericId"]!.Node.Elements().First(e => e.Name.LocalName == "Value");
            number.RemoveNodes();
            await Until(() => plugin.BindingLooks > looks, 10);

            Assert.True(plugin.BindingLooks > looks, "no look at the bindings");
            Click(plugin.LiveButton);
        });
    }

    // Review 2026-12-03 (P3, M7): an exception while proposing went nowhere; the window stayed "proposing" with no rows.
    [Fact]
    public void Bind_model_says_why_proposing_failed()
    {
        OnUiThread(async () =>
        {
            var (model, variables) = BigModel();
            var window = new ModelBindWindow([model], null, new OpcUaAml.Binding.CollectedVariables(variables, false), "the whole server",
                propose: (_, _, _) => throw new InvalidOperationException("the proposer broke"))
            {
                Left = -4000, ShowInTaskbar = false,
            };
            window.Show();
            await window.Proposed;

            Assert.False(window.Proposing);
            Assert.Empty(window.Plan.Proposals);
            Assert.Contains("the proposer broke", window.SummaryText);
            window.Close();
        });
    }
    // Review 2026-12-04 (P1b, C1): each change of quality was a call of its own on the UI thread, with a search of the list,
    // a refresh of it, a log line and the status line; a gateway dropping 5000 tags froze the editor.
    [Fact]
    public void Five_thousand_values_turning_bad_are_taken_in_few_calls_with_few_log_lines()
    {
        const int stations = 10, perStation = 500, bound = stations * perStation;
        var document = LargePlant.Document(stations, perStation, bound, limitEvery: 0);
        int calls = -1, lines = -1, rows = -1, bad = -1;
        Run(stations, perStation, document, async (plugin, _, host) =>
        {
            var logged = 0;
            void Count(string l) { if (l.Contains("Live:", StringComparison.Ordinal)) Interlocked.Increment(ref logged); }
            Click(plugin.LiveButton);
            await Until(() => plugin.LiveRunning, 120);
            await Task.Delay(3000);
            Aml.Editor.Plugin.OpcUa.Diagnostics.PluginLog.OnLine += Count;
            try
            {
                var before = plugin.LiveQualityCalls;
                for (var s = 1; s <= stations; s++)
                    for (var v = 1; v <= perStation; v++)
                        host.SetStatus(LargePlant.Variable(s, v, perStation), Opc.Ua.StatusCodes.BadSensorFailure);
                await Until(() => plugin.NotCurrentRows.Count == bound, 60);
                await Task.Delay(2000);
                calls = plugin.LiveQualityCalls - before;
                lines = logged;
                rows = plugin.NotCurrentRows.Count;
                bad = plugin.NotCurrentRows.Count(r => r.State == "bad (BadSensorFailure)");
            }
            finally { Aml.Editor.Plugin.OpcUa.Diagnostics.PluginLog.OnLine -= Count; }
            Click(plugin.LiveButton);
        });

        Assert.Equal(bound, rows);
        Assert.Equal(bound, bad);
        Assert.True(calls is > 0 and <= 100, $"{calls} calls on the UI thread");
        Assert.True(lines <= 100, $"{lines} log lines");
    }
}
