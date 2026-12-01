using System.Globalization;
using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Check bindings against the practice plant (2026-11-27): a value that changes lights
/// its row and puts it first, the person ticks, a row selects its element, starting
/// again counts from zero, and a binding changed meanwhile is followed.
/// </summary>
public class BindingCheckTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));
    private static readonly UaNodeAddress SwivelSpeed = Node(1074), StationNumber = Node(1059);

    private static void Run(Func<OpcUaPlugin, CAEXDocument, UaClient, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-bindingcheck-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin();
                window.Content = plugin;
                try
                {
                    window.Show();
                    var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
                    document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station");
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
                    await plugin.AttachClientAsync(client, url);
                    // The speed holds still once a client wrote it.
                    Assert.True((await client.WriteValueAsync(SwivelSpeed, "1000")).Good);
                    await body(plugin, document, client);
                }
                finally
                {
                    plugin.SetFeatures(PluginFeatures.All.ToHashSet());
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static InternalElementType Station(CAEXDocument document) => document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Station"]!;

    private static InternalElementType Bound(InternalElementType parent, string name, UaNodeAddress address)
    {
        var element = parent.InternalElement.Append(name);
        AnnexANodeId.Write(element, address);
        element.Attribute.Append("Value");
        return element;
    }

    private static async Task Started(OpcUaPlugin plugin)
    {
        await plugin.StartBindingCheckAsync();
        await Until(() => plugin.CheckRows.Count > 0 && plugin.CheckRows.All(r => r.Status.Length > 0));
    }

    [Fact]
    public void A_triggered_signal_lights_its_row_and_comes_first()
    {
        string[] order = [];
        bool lit = false;
        int[] changes = [];
        string header = "", summary = "";
        Run(async (plugin, document, client) =>
        {
            Bound(Station(document), "Number", StationNumber);
            Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            header = plugin.BindingsTab.Header?.ToString() ?? "";

            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.CheckRows.Any(r => r.Changes == 1));

            order = plugin.CheckRows.Select(r => r.Element).ToArray();
            lit = plugin.CheckRows[0].Lit;
            changes = plugin.CheckRows.Select(r => r.Changes).ToArray();
            summary = plugin.BindingsSummary.Text;
        });

        Assert.Equal("Bindings (2)", header);
        Assert.Equal(["Plant/Station/Swivel", "Plant/Station/Number"], order);
        Assert.True(lit);
        Assert.Equal([1, 0], changes);
        Assert.Equal("0 of 2 checked", summary);
    }

    [Fact]
    public void The_person_ticks_and_a_row_selects_its_element()
    {
        string summary = "";
        int shownUnchecked = 0;
        object? selected = null;
        InternalElementType? number = null;
        Run(async (plugin, document, _) =>
        {
            number = Bound(Station(document), "Number", StationNumber);
            Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            plugin.Selected += (_, e) => selected = e.SelectedElement;

            plugin.CheckRows.First(r => r.Element.EndsWith("Number")).Checked = true;
            plugin.UncheckedOnlyBox.IsChecked = true;
            summary = plugin.BindingsSummary.Text;
            shownUnchecked = plugin.CheckList.Items.Count;
            plugin.CheckList.SelectedItem = plugin.CheckRows.First(r => r.Element.EndsWith("Swivel"));
        });

        Assert.Equal("1 of 2 checked", summary);
        Assert.Equal(1, shownUnchecked);
        Assert.Equal("Swivel", Assert.IsAssignableFrom<InternalElementType>(selected).Name);
    }

    [Fact]
    public void Starting_again_counts_from_zero_and_keeps_the_ticks()
    {
        (int Changes, bool Checked, DateTime? Last) after = default;
        Run(async (plugin, document, client) =>
        {
            Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.CheckRows[0].Changes == 1);
            plugin.CheckRows[0].Checked = true;

            await plugin.RestartBindingCheckAsync();
            await Until(() => plugin.CheckRows.Count == 1 && plugin.CheckRows[0].Status.Length > 0);

            var row = plugin.CheckRows[0];
            after = (row.Changes, row.Checked, row.Last);
        });

        Assert.Equal((0, true, (DateTime?)null), after);
    }

    // Cleanup 2026-12-01 (binding-check, deferred): a binding added while checking built the list anew: the row that had
    // come first went back to its place, the selection went. Rows that stay keep their place, new ones come last.
    [Fact]
    public void A_binding_added_while_checking_keeps_the_order_and_the_selection()
    {
        string[] order = [];
        object? selected = null;
        BindingCheckRow? swivelRow = null;
        Run(async (plugin, document, client) =>
        {
            Bound(Station(document), "Number", StationNumber);
            Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.CheckRows.Count == 2 && plugin.CheckRows[0].Changes == 1);
            swivelRow = plugin.CheckRows[0];
            plugin.CheckList.SelectedItem = swivelRow;

            Bound(Station(document), "Count", Node(1080));
            plugin.RefreshBound();
            await Until(() => plugin.CheckRows.Count == 3 && plugin.CheckRows.All(r => r.Status.Length > 0));

            order = plugin.CheckRows.Select(r => r.Element).ToArray();
            selected = plugin.CheckList.SelectedItem;
        });

        Assert.Equal(["Plant/Station/Swivel", "Plant/Station/Number", "Plant/Station/Count"], order);
        Assert.Same(swivelRow, selected);
    }

    // Review 2026-12-01 (R1): started again, the list is in document order again, not in the order of the signals seen.
    [Fact]
    public void Starting_again_puts_the_rows_back_in_document_order()
    {
        string[] order = [];
        Run(async (plugin, document, client) =>
        {
            Bound(Station(document), "Number", StationNumber);
            Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => plugin.CheckRows.Count == 2 && plugin.CheckRows[0].Changes == 1);

            await plugin.RestartBindingCheckAsync();
            await Until(() => plugin.CheckRows.Count == 2 && plugin.CheckRows.All(r => r.Status.Length > 0));
            order = plugin.CheckRows.Select(r => r.Element).ToArray();
        });

        Assert.Equal(["Plant/Station/Number", "Plant/Station/Swivel"], order);
    }

    [Fact]
    public void A_binding_changed_meanwhile_is_followed_and_loses_its_tick()
    {
        UaNodeAddress? address = null;
        bool ticked = true;
        Run(async (plugin, document, _) =>
        {
            var swivel = Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            plugin.CheckRows[0].Checked = true;

            AnnexANodeId.Write(swivel, StationNumber);
            plugin.RefreshBound();
            await Until(() => plugin.CheckRows.Count == 1 && plugin.CheckRows[0].Address == StationNumber && plugin.CheckRows[0].Status.Length > 0);

            address = plugin.CheckRows[0].Address;
            ticked = plugin.CheckRows[0].Checked;
        });

        Assert.Equal(StationNumber, address);
        Assert.False(ticked);
    }

    [Fact]
    public void Below_the_selected_element_only_and_stopped_it_is_gone()
    {
        string[] rows = [];
        Visibility tab = Visibility.Visible;
        Run(async (plugin, document, _) =>
        {
            Bound(Station(document), "Swivel", SwivelSpeed);
            var other = document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement.Append("Other");
            Bound(other, "Number", StationNumber);
            plugin.ChangeSelectedObject(other);
            await Started(plugin);
            rows = plugin.CheckRows.Select(r => r.Element).ToArray();

            await plugin.StopBindingCheckAsync();
            tab = plugin.BindingsTab.Visibility;
        });

        Assert.Equal(["Plant/Other/Number"], rows);
        Assert.Equal(Visibility.Collapsed, tab);
    }

    [Fact]
    public void Without_a_bound_value_the_status_line_says_so_and_without_watching_the_entry_is_hidden()
    {
        string status = "";
        Visibility entry = Visibility.Visible;
        int rows = -1;
        Run(async (plugin, _, _) =>
        {
            await plugin.StartBindingCheckAsync();
            status = plugin.StatusText.Text;
            rows = plugin.CheckRows.Count;

            plugin.SetFeatures(new HashSet<PluginFeature> { PluginFeature.LiveValues });
            entry = plugin.CheckBindingsButton.Visibility;
        });

        Assert.Equal("No value of the document is bound to this server.", status);
        Assert.Equal(0, rows);
        Assert.Equal(Visibility.Collapsed, entry);
    }

    // Review 2026-11-27: reading the bindings again took the values away until it was done.
    [Fact]
    public void A_value_changing_while_the_bindings_are_read_again_still_lights_its_row()
    {
        var heard = false;
        Run(async (plugin, document, client) =>
        {
            Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            var swivel = plugin.CheckRows[0];
            plugin.BeforeCheckRowsRead = async () =>
            {
                plugin.BeforeCheckRowsRead = null;
                Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
                await Until(() => swivel.Changes == 1, 10);
                heard = swivel.Changes == 1;
            };

            Bound(Station(document), "Number", StationNumber);
            await plugin.FollowCheckBindingsAsync();
        });

        Assert.True(heard);
    }

    [Fact]
    public void A_first_start_that_fails_ends_the_check()
    {
        (bool Checking, int Rows, Visibility Tab, string Status) after = default;
        Run(async (plugin, document, _) =>
        {
            Bound(Station(document), "Swivel", SwivelSpeed);
            plugin.BeforeCheckRowsRead = () => throw new InvalidOperationException("server gone");

            await plugin.StartBindingCheckAsync();

            after = (plugin.Checking, plugin.CheckRows.Count, plugin.BindingsTab.Visibility, plugin.StatusText.Text);
        });

        Assert.Equal((false, 0, Visibility.Collapsed, "Checking the bindings failed: server gone"), after);
    }

    [Fact]
    public void Reading_the_bindings_again_failing_keeps_watching_and_does_not_try_every_two_seconds()
    {
        var tries = 0;
        var heard = false;
        Run(async (plugin, document, client) =>
        {
            Bound(Station(document), "Swivel", SwivelSpeed);
            await Started(plugin);
            var swivel = plugin.CheckRows[0];
            plugin.BeforeCheckRowsRead = () => { tries++; throw new InvalidOperationException("server gone"); };

            Bound(Station(document), "Number", StationNumber);
            await plugin.FollowCheckBindingsAsync();
            await plugin.FollowCheckBindingsAsync();
            plugin.BeforeCheckRowsRead = null;
            Assert.True((await client.WriteValueAsync(SwivelSpeed, "1500")).Good);
            await Until(() => swivel.Changes == 1, 10);
            heard = swivel.Changes == 1;
        });

        Assert.Equal(1, tries);
        Assert.True(heard);
    }
}
