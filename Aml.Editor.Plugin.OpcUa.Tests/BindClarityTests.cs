using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Bridge;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Binding says what it did (2026-11-26): the plant's value after binding, a
/// chain on bound nodes, unbinding by right click, and Create alarm… for an
/// attribute selected in the editor.
/// </summary>
public class BindClarityTests
{
    // ── Create alarm… with an attribute selected ────────────────────────────

    // The editor's attribute pane passes on the attribute it shows ("Value"), not the element.
    [Fact]
    public void An_attribute_selected_in_the_editor_enables_Create_alarm()
    {
        bool enabled = false;
        string? target = null;
        OnUiThread(() =>
        {
            var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var temperature = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drill").InternalElement.Append("Temperature");
            var value = temperature.Attribute.Append("Value");
            value.AttributeDataType = "xs:double";
            value.Value = "21.5";
            var plugin = new OpcUaPlugin();
            plugin.DocumentLoaded(doc);
            plugin.ChangeSelectedObject(value);
            enabled = plugin.AlarmButton.IsEnabled;
            target = plugin.AlarmTargetElement?.Name;
            return Task.CompletedTask;
        });

        Assert.True(enabled);
        Assert.Equal("Temperature", target);
    }

    // ── with the practice plant (harness as in DragBindTests) ───────────────

    private sealed class FakeNodeViewModel
    {
        public XElement? CAEXNode { get; init; }
    }

    private static IDataObject Dragged(InternalElementType element) =>
        new DataObject(EditorDrag.NodeFormat, new FakeNodeViewModel { CAEXNode = element.Node });

    /// <summary>Plant/Station/PartsProduced and Process/Drill/Count, both for PartsProduced of the plant.</summary>
    private static CAEXDocument TwoModels(out InternalElementType parts, out InternalElementType count)
    {
        var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        parts = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station").InternalElement.Append("PartsProduced");
        count = document.CAEXFile.InstanceHierarchy.Append("Process").InternalElement.Append("Drill").InternalElement.Append("Count");
        return document;
    }

    private static async Task<(OpcUaPlugin Plugin, UaClient Client)> Connected(Window window, CAEXDocument document, string pki)
    {
        var plugin = new OpcUaPlugin();
        window.Content = plugin;
        window.Show();
        plugin.DocumentLoaded(document);
        await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(pki, "server"));
        var url = plugin.PracticePlant!.EndpointUrl;
        var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(pki, "client") });
        await plugin.AttachClientAsync(client, url);
        await plugin.LoadRootAsync();
        return (plugin, client);
    }

    private static async Task<TreeViewItem> PartsProduced(OpcUaPlugin plugin)
    {
        var mps = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
        return await Child(await Child(await Child(mps, "ST30_Processing"), "ParameterSet"), "PartsProduced");
    }

    private static void Run(Func<Window, string, Task> body)
    {
        ProvideConverter();
        var pki = Directory.CreateTempSubdirectory("opcuaaml-bindclarity-pki-").FullName;
        try
        {
            OnUiThread(async () =>
            {
                var window = new Window { Width = 900, Height = 800, ShowInTaskbar = false, Left = -4000 };
                try { await body(window, pki); }
                finally
                {
                    if (window.Content is OpcUaPlugin plugin) await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(pki, recursive: true); } catch (IOException) { }
        }
    }

    private static UaNodeAddress AddressOf(TreeViewItem item) => ((UaBrowseItem)item.Tag).Address;

    /// <summary>The chain in a node's header: its text and tooltip, or null while hidden.</summary>
    private static (string Text, string ToolTip)? Chain(TreeViewItem item)
    {
        var blocks = ((StackPanel)item.Header).Children.OfType<TextBlock>().ToList();
        var at = blocks.FindIndex(t => t.Text == OpcUaPlugin.ChainGlyph);
        if (at < 0 || blocks[at].Visibility != Visibility.Visible) return null;
        // The count stands beside the chain, in the text font.
        var count = at + 1 < blocks.Count && blocks[at + 1].Visibility == Visibility.Visible ? blocks[at + 1].Text : "";
        return (blocks[at].Text + count, blocks[at].ToolTip as string ?? "");
    }

    // ── the chain ────────────────────────────────────────────────────────────

    [Fact]
    public void Two_elements_bound_to_one_variable_show_a_chain_with_two()
    {
        int bound = 0;
        (string Text, string ToolTip)? before = ("x", ""), chain = null;
        var document = TwoModels(out var parts, out var count);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            before = Chain(variable);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.DropOn(variable, Dragged(count))?.Invoke();
            bound = plugin.BoundTo(AddressOf(variable)).Count;
            chain = Chain(variable);
        });

        Assert.Null(before);
        Assert.Equal(2, bound);
        Assert.NotNull(chain);
        Assert.Contains("2", chain!.Value.Text);
        Assert.Contains("Plant/Station/PartsProduced", chain.Value.ToolTip);
        Assert.Contains("Process/Drill/Count", chain.Value.ToolTip);
    }

    [Fact]
    public void An_element_bound_on_another_server_is_not_bound_here()
    {
        int bound = -1;
        (string Text, string ToolTip)? chain = ("x", "");
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            OpcUaPlugin.Bind(parts, AddressOf(variable) with { ServerUri = "urn:another:server" }, "Variable");
            plugin.RefreshBound();
            bound = plugin.BoundTo(AddressOf(variable)).Count;
            chain = Chain(variable);
        });

        Assert.Equal(0, bound);
        Assert.Null(chain);
    }

    [Fact]
    public void A_malformed_NodeId_is_skipped()
    {
        int bound = -1;
        Exception? thrown = null;
        var document = TwoModels(out var parts, out var count);
        var broken = count.Attribute.Append("NodeId");
        broken.Value = "not a node";
        broken.Attribute.Append("NamespaceURI").Value = "";
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            thrown = Record.Exception(() => plugin.RefreshBound());
            bound = plugin.BoundTo(AddressOf(variable)).Count;
        });

        Assert.Null(thrown);
        Assert.Equal(1, bound);
    }

    [Fact]
    public void The_details_name_each_bound_element()
    {
        List<string> rows = [];
        var document = TwoModels(out var parts, out var count);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.DropOn(variable, Dragged(count))?.Invoke();
            variable.IsSelected = false;
            variable.IsSelected = true;
            var texts = plugin.NodeDetails.Children.OfType<TextBlock>().ToList();
            for (var i = 0; i + 1 < texts.Count; i++)
                if (texts[i].Text == "Bound to") rows.Add(texts[i + 1].Text);
            // A row with a link holds its text in a cell of its own.
            rows.AddRange(plugin.NodeDetails.Children.OfType<FrameworkElement>()
                .Where(c => Grid.GetColumn(c) == 1 && LabelOf(plugin, Grid.GetRow(c)) == "Bound to")
                .SelectMany(c => c is Panel p ? p.Children.OfType<TextBlock>() : c is TextBlock t ? [t] : [])
                .Select(t => t.Text));
        });

        Assert.Contains("Plant/Station/PartsProduced", rows);
        Assert.Contains("Process/Drill/Count", rows);
    }

    private static string? LabelOf(OpcUaPlugin plugin, int row) =>
        plugin.NodeDetails.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetRow(t) == row && Grid.GetColumn(t) == 0)?.Text;

    // ── unbinding ────────────────────────────────────────────────────────────

    private static List<string> MenuTexts(ItemCollection items) =>
        items.OfType<MenuItem>().Select(m => m.Header as string ?? (m.Header as TextBlock)?.Text ?? "").ToList();

    [Fact]
    public void Unbinding_removes_the_NodeId_and_keeps_the_value()
    {
        bool hasNodeId = true;
        string? value = null, status = null;
        (string Text, string ToolTip)? chain = ("x", "");
        var document = TwoModels(out var parts, out _);
        parts.Attribute.Append("Value").Value = "1200";
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.Unbind(AddressOf(variable), parts);
            hasNodeId = parts.Attribute["NodeId"] != null;
            value = parts.Attribute["Value"]?.Value;
            chain = Chain(variable);
            status = plugin.StatusText.Text;
        });

        Assert.False(hasNodeId);
        Assert.Equal("1200", value);
        Assert.Null(chain);
        Assert.Contains("Unbound 'PartsProduced'", status);
        Assert.Contains("The value stays in the model.", status);
    }

    [Fact]
    public void Unbind_all_unbinds_every_element_of_the_node()
    {
        bool partsBound = true, countBound = true;
        string? status = null;
        var document = TwoModels(out var parts, out var count);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.DropOn(variable, Dragged(count))?.Invoke();
            plugin.Unbind(AddressOf(variable), null);
            partsBound = parts.Attribute["NodeId"] != null;
            countBound = count.Attribute["NodeId"] != null;
            status = plugin.StatusText.Text;
        });

        Assert.False(partsBound);
        Assert.False(countBound);
        Assert.Contains("Unbound 2 element(s)", status);
    }

    [Fact]
    public void The_menu_offers_unbinding_only_on_bound_nodes()
    {
        List<string> none = [], one = [], two = [], sub = [];
        var document = TwoModels(out var parts, out var count);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            var menu = variable.ContextMenu!;
            plugin.FillBindMenu(menu, AddressOf(variable));
            none = MenuTexts(menu.Items);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.FillBindMenu(menu, AddressOf(variable));
            one = MenuTexts(menu.Items);
            plugin.DropOn(variable, Dragged(count))?.Invoke();
            plugin.FillBindMenu(menu, AddressOf(variable));
            two = MenuTexts(menu.Items);
            var unbind = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "Unbind");
            if (unbind != null)
            {
                sub = MenuTexts(unbind.Items);
                if (unbind.Items.OfType<Separator>().Any()) sub.Add("---");
            }
        });

        Assert.DoesNotContain(none, t => t.StartsWith("Unbind", StringComparison.Ordinal));
        Assert.Single(one, t => t.StartsWith("Unbind", StringComparison.Ordinal));
        Assert.Contains("Unbind from 'Plant/Station/PartsProduced'", one);
        // Filled again on each opening: the entries are not added twice.
        Assert.Single(two, t => t.StartsWith("Unbind", StringComparison.Ordinal));
        Assert.Contains("Unbind", two);
        Assert.Equal(["Plant/Station/PartsProduced", "Process/Drill/Count", "Unbind all", "---"], sub);
    }

    // ── the value after binding ──────────────────────────────────────────────

    [Fact]
    public void After_binding_the_status_shows_the_plants_value_and_the_models()
    {
        string status = "";
        var document = TwoModels(out var parts, out _);
        parts.Attribute.Append("Value").Value = "-1";
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            await plugin.BoundValueRead;
            status = plugin.StatusText.Text;
        });

        Assert.Contains("'PartsProduced' is bound. The plant shows ", status);
        Assert.Contains(", the model holds -1.", status);
        Assert.Contains("Press Ctrl+S to save.", status);
        // The model's value is not overwritten.
        Assert.Equal("-1", parts.Attribute["Value"]?.Value);
    }

    [Fact]
    public void Without_a_value_in_the_model_only_the_plants_is_shown()
    {
        string status = "";
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            await plugin.BoundValueRead;
            status = plugin.StatusText.Text;
        });

        Assert.Contains("'PartsProduced' is bound. The plant shows ", status);
        Assert.DoesNotContain("the model holds", status);
    }

    [Fact]
    public void A_second_element_on_the_variable_is_named()
    {
        string status = "";
        var document = TwoModels(out var parts, out var count);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            await plugin.BoundValueRead;
            plugin.DropOn(variable, Dragged(count))?.Invoke();
            await plugin.BoundValueRead;
            status = plugin.StatusText.Text;
        });

        Assert.Contains("'Count' is bound.", status);
        Assert.Contains(" The variable is bound to Plant/Station/PartsProduced as well.", status);
    }

    [Fact]
    public void A_read_that_fails_says_so()
    {
        string status = "";
        bool chained = false;
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            // A node the plant does not have: the read answers with a bad status.
            var missing = new UaBrowseItem(new UaNodeAddress("http://hsu-hh.de/UA/MPS500/", UaIdType.Numeric, "999999"), "Gone", "Gone", "Variable", null, "HasComponent");
            var item = new TreeViewItem { Tag = missing };
            plugin.DropOn(item, Dragged(parts))?.Invoke();
            await plugin.BoundValueRead;
            status = plugin.StatusText.Text;
            chained = plugin.BoundTo(missing.Address).Count == 1;
        });

        Assert.Contains("'PartsProduced' is bound; reading its value failed: ", status);
        Assert.True(chained);
    }

    [Fact]
    public void A_read_overtaken_by_a_disconnect_does_not_throw()
    {
        Exception? thrown = null;
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            var read = plugin.BoundValueRead;
            await plugin.DisconnectAsync();
            thrown = await Record.ExceptionAsync(() => read);
        });

        Assert.Null(thrown);
    }

    [Fact]
    public void A_long_value_is_cut()
    {
        var shown = OpcUaPlugin.Shorten(new string('7', 200));

        Assert.Equal(60, shown.Length);
        Assert.EndsWith("…", shown);
        Assert.Equal("1183", OpcUaPlugin.Shorten("1183"));
        Assert.Equal("", OpcUaPlugin.Shorten(null));
    }

    // ── found in review ──────────────────────────────────────────────────────

    // A MenuItem takes "_" in a text header for an access key: "Motor_1" would show as "Motor1".
    [Fact]
    public void An_underscore_in_a_name_shows_in_the_menu()
    {
        string? type = null, text = null;
        var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var speed = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Motor_1").InternalElement.Append("Speed");
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(speed))?.Invoke();
            plugin.FillBindMenu(variable.ContextMenu!, AddressOf(variable));
            var header = variable.ContextMenu!.Items.OfType<MenuItem>().Last().Header;
            type = header?.GetType().Name;
            text = (header as TextBlock)?.Text;
        });

        Assert.Equal(nameof(TextBlock), type);
        Assert.Equal("Unbind from 'Plant/Motor_1/Speed'", text);
    }

    [Fact]
    public void The_chains_go_when_another_document_is_opened_or_it_is_closed()
    {
        (string Text, string ToolTip)? afterOpen = ("x", ""), afterClose = ("x", "");
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.DocumentLoaded(CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0));
            afterOpen = Chain(variable);
            plugin.DocumentLoaded(document);
            plugin.DocumentUnLoaded();
            afterClose = Chain(variable);
        });

        Assert.Null(afterOpen);
        Assert.Null(afterClose);
    }

    // Live values write a Value about once a second; that must not count the bindings anew.
    [Fact]
    public void A_value_written_keeps_the_bindings_counted()
    {
        int first = 0, afterValue = 0, afterUnbind = 0;
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.BoundTo(AddressOf(variable));
            first = plugin.BoundIndexBuilds;
            parts.Attribute["Value"]!.Value = "5";
            parts.Attribute["Value"]!.Value = "6";
            plugin.BoundTo(AddressOf(variable));
            afterValue = plugin.BoundIndexBuilds;
            parts.Attribute["NodeId"]!.Remove();
            plugin.BoundTo(AddressOf(variable));
            afterUnbind = plugin.BoundIndexBuilds;
        });

        Assert.True(first == afterValue && afterUnbind == first + 1, $"{first} {afterValue} {afterUnbind}");
    }

    [Fact]
    public void The_details_follow_binding_and_unbinding()
    {
        List<string> afterBind = [], afterUnbind = [];
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            afterBind = BoundRows(plugin);
            plugin.Unbind(AddressOf(variable), parts);
            afterUnbind = BoundRows(plugin);
        });

        Assert.Equal(["Plant/Station/PartsProduced"], afterBind);
        Assert.Empty(afterUnbind);
    }

    private static List<string> BoundRows(OpcUaPlugin plugin) =>
        plugin.NodeDetails.Children.OfType<FrameworkElement>()
            .Where(c => Grid.GetColumn(c) == 1 && LabelOf(plugin, Grid.GetRow(c)) == "Bound to")
            .SelectMany(c => c is Panel p ? p.Children.OfType<TextBlock>() : c is TextBlock t ? [t] : [])
            .Select(t => t.Text).Distinct().ToList();

    [Fact]
    public void Unbinding_while_values_are_live_lets_go_of_the_element()
    {
        Exception? thrown = null;
        string? changing = null, held = null, later = null;
        var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        var cycle = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Station").InternalElement.Append("Cycle");
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var mps = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
            var cycleTime = await Child(await Child(await Child(mps, "ST30_Processing"), "ParameterSet"), "CycleTime");
            plugin.DropOn(cycleTime, Dragged(cycle))?.Invoke();
            Click(plugin.LiveButton);
            await Until(() => plugin.StatusText.Text.StartsWith("Live", StringComparison.Ordinal), 30);
            var first = cycle.Attribute["Value"]?.Value;
            await Until(() => cycle.Attribute["Value"]?.Value != first, 15);
            changing = cycle.Attribute["Value"]?.Value;
            thrown = Record.Exception(() => plugin.Unbind(AddressOf(cycleTime), cycle));
            await Task.Delay(3500);
            held = cycle.Attribute["Value"]?.Value;
            await Task.Delay(2500);
            later = cycle.Attribute["Value"]?.Value;
            Click(plugin.LiveButton);
        });

        Assert.Null(thrown);
        Assert.NotNull(changing);
        Assert.Equal(held, later);
    }

    // Cleanup 2026-12-01 (bind-clarity, deferred): a read finished after unbinding does not say the element is bound.
    [Fact]
    public void Unbound_before_its_value_is_read_the_status_keeps_the_unbinding()
    {
        string status = "";
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.Unbind(AddressOf(variable), parts);
            await plugin.BoundValueRead;
            status = plugin.StatusText.Text;
        });

        Assert.Contains("Unbound 'PartsProduced'", status);
        Assert.DoesNotContain("is bound", status);
    }

    // Cleanup 2026-12-01 (bind-clarity, deferred): a plant value without text is named, not left as a gap.
    [Fact]
    public void A_plant_value_without_text_is_said_to_be_none()
    {
        string none = "", empty = "", some = "";
        OnUiThread(() => { (none, empty, some) = (OpcUaPlugin.PlantValue(null), OpcUaPlugin.PlantValue(""), OpcUaPlugin.PlantValue("12")); return Task.CompletedTask; });

        Assert.Equal(("no value", "no value", "12"), (none, empty, some));
    }

    // Cleanup 2026-12-01 (bind-clarity, deferred): while a command runs, unbinding is not offered; review R7: also the
    // submenu of a node bound to several elements.
    [Fact]
    public void While_a_command_runs_unbinding_of_several_is_grey()
    {
        bool submenu = true;
        var document = TwoModels(out var parts, out var count);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            plugin.DropOn(variable, Dragged(count))?.Invoke();
            await plugin.BoundValueRead;
            plugin.SetBusy(true, null);
            var menu = variable.ContextMenu!;
            plugin.FillBindMenu(menu, AddressOf(variable));
            submenu = menu.Items.OfType<MenuItem>().First(m => m.Header as string == "Unbind").IsEnabled;
            plugin.SetBusy(false, null);
        });

        Assert.False(submenu);
    }

    [Fact]
    public void While_a_command_runs_unbinding_is_grey()
    {
        List<bool> enabled = [];
        var document = TwoModels(out var parts, out _);
        Run(async (window, pki) =>
        {
            var (plugin, _) = await Connected(window, document, pki);
            var variable = await PartsProduced(plugin);
            plugin.DropOn(variable, Dragged(parts))?.Invoke();
            await plugin.BoundValueRead;
            plugin.SetBusy(true, null);
            var menu = variable.ContextMenu!;
            plugin.FillBindMenu(menu, AddressOf(variable));
            enabled = menu.Items.OfType<MenuItem>().Where(m => (m.Header as TextBlock)?.Text.StartsWith("Unbind", StringComparison.Ordinal) == true).Select(m => m.IsEnabled).ToList();
            plugin.SetBusy(false, null);
        });

        Assert.Equal([false], enabled);
    }
}
