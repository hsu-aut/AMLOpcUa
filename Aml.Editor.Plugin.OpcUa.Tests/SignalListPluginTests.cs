using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Binding;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Bind from signal list… and Save bindings as table… against the practice plant
/// (2026-11-27): a list binds its rows, a choice among several elements binds the
/// one chosen, columns chosen are remembered, the table is written, a file that is
/// no list says so.
/// </summary>
public class SignalListPluginTests
{
    private const string Mps500 = "http://hsu-hh.de/UA/MPS500/";
    private static UaNodeAddress Node(int id) => new(Mps500, UaIdType.Numeric, id.ToString(CultureInfo.InvariantCulture));

    private static void Run(Func<OpcUaPlugin, CAEXDocument, string, Task> body)
    {
        ProvideConverter();
        var dir = Directory.CreateTempSubdirectory("opcuaaml-signallist-").FullName;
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
                    var plant = document.CAEXFile.InstanceHierarchy.Append("Plant");
                    plant.InternalElement.Append("ST10").InternalElement.Append("Swivel").InternalElement.Append("Speed");
                    plant.InternalElement.Append("ST30").InternalElement.Append("Spindle").InternalElement.Append("Speed");
                    plugin.DocumentLoaded(document);
                    await plugin.StartPracticePlantAsync(FreePort(), Path.Combine(dir, "server"));
                    var url = plugin.PracticePlant!.EndpointUrl;
                    var client = await UaClient.ConnectAsync(new UaConnectOptions { EndpointUrl = url, UseSecurity = false, PkiRoot = Path.Combine(dir, "client") });
                    await plugin.AttachClientAsync(client, url);
                    await body(plugin, document, dir);
                }
                finally
                {
                    plugin.ForgetSignalListColumns();
                    await plugin.StopPracticePlantAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private static string List(string dir, string text)
    {
        var path = Path.Combine(dir, "list.csv");
        File.WriteAllText(path, text, new UTF8Encoding(true));
        return path;
    }

    private static InternalElementType Speed(CAEXDocument document, string station, string unit) =>
        document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement[station]!.InternalElement[unit]!.InternalElement["Speed"]!;

    [Fact]
    public void A_list_binds_its_rows_and_the_status_says_how_many()
    {
        SignalRowState[] states = [];
        UaNodeAddress? bound = null;
        string status = "";
        Run(async (plugin, document, dir) =>
        {
            plugin.ChooseSignalList = () => List(dir, $"Bezeichnung;OPC UA NodeId\r\nSwivel/Speed;\"nsu={Mps500};i=1074\"\r\nHeater;\"nsu={Mps500};i=1059\"\r\n");
            plugin.ShowSignalList = w =>
            {
                states = w.Items.Select(i => i.Row.State).ToArray();
                w.Accept();
                return Task.CompletedTask;
            };

            await plugin.BindSignalListAsync();

            bound = AnnexANodeId.Of(Speed(document, "ST10", "Swivel"));
            status = plugin.StatusText.Text;
        });

        Assert.Equal([SignalRowState.Found, SignalRowState.ElementMissing], states);
        Assert.Equal(Node(1074), bound! with { ServerUri = null });
        Assert.Equal("Bound 1 value(s) from 'list.csv'. Press Ctrl+S to save.", status);
    }

    [Fact]
    public void A_choice_among_several_elements_binds_the_one_chosen()
    {
        (UaNodeAddress? Swivel, UaNodeAddress? Spindle) after = default;
        SignalRowState before = default, chosen = default;
        Run(async (plugin, document, dir) =>
        {
            plugin.ChooseSignalList = () => List(dir, $"Element;NodeId\r\nSpeed;\"nsu={Mps500};i=1074\"\r\n");
            plugin.ShowSignalList = w =>
            {
                before = w.Items[0].Row.State;
                w.Items[0].ElementChoice = w.Items[0].ElementChoices.ToList().FindIndex(c => c.Contains("Swivel"));
                chosen = w.Items[0].Row.State;
                w.Accept();
                return Task.CompletedTask;
            };

            await plugin.BindSignalListAsync();

            after = (AnnexANodeId.Of(Speed(document, "ST10", "Swivel")), AnnexANodeId.Of(Speed(document, "ST30", "Spindle")));
        });

        Assert.Equal(SignalRowState.ElementAmbiguous, before);
        Assert.Equal(SignalRowState.Found, chosen);
        Assert.Equal(Node(1074), after.Swivel! with { ServerUri = null });
        Assert.Null(after.Spindle);
    }

    [Fact]
    public void Columns_chosen_are_proposed_anew_and_remembered_for_the_next_list()
    {
        SignalRowState guessed = default, chosen = default;
        (int Element, int Variable) next = default;
        Run(async (plugin, _, dir) =>
        {
            var text = $"1;Swivel/Speed;\"nsu={Mps500};i=1074\"\r\n";
            plugin.ChooseSignalList = () => List(dir, text);
            plugin.ShowSignalList = w =>
            {
                guessed = w.Items[0].Row.State;
                w.ElementColumn.SelectedIndex = 1;
                w.VariableColumn.SelectedIndex = 2;
                chosen = w.Items[0].Row.State;
                w.Accept();
                return Task.CompletedTask;
            };
            await plugin.BindSignalListAsync();

            plugin.ShowSignalList = w =>
            {
                next = (w.ElementColumn.SelectedIndex, w.VariableColumn.SelectedIndex);
                return Task.CompletedTask;
            };
            await plugin.BindSignalListAsync();
        });

        Assert.Equal(SignalRowState.ElementMissing, guessed);
        Assert.Equal(SignalRowState.Found, chosen);
        Assert.Equal((1, 2), next);
    }

    [Fact]
    public void Saving_the_bindings_writes_the_table()
    {
        string[] lines = [];
        string status = "";
        Run(async (plugin, document, dir) =>
        {
            // The file takes the list separator of Windows' regional format; German here, as on the
            // machines the table was written for, since the build machine runs English (US).
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var swivel = Speed(document, "ST10", "Swivel");
            AnnexANodeId.Write(swivel, Node(1074));
            swivel.Attribute.Append("Value");
            var path = Path.Combine(dir, "bindings.csv");
            plugin.ChooseBindingTable = () => path;

            await plugin.SaveBindingTableAsync();

            lines = File.ReadAllLines(path);
            status = plugin.StatusText.Text;
            System.Globalization.CultureInfo.CurrentCulture = culture;
        });

        Assert.Equal("Element;Attribute;NodeId;Server path;Data type;Unit", lines[0].TrimStart('﻿'));
        Assert.StartsWith("Plant/ST10/Swivel/Speed;Value;", lines[1]);
        Assert.StartsWith("Saved 1 binding(s) to ", status);
    }

    [Fact]
    public void A_file_that_is_no_list_says_so_and_shows_no_dialog()
    {
        var shown = false;
        string status = "";
        Run(async (plugin, _, dir) =>
        {
            var path = Path.Combine(dir, "broken.xlsx");
            File.WriteAllText(path, "no zip");
            plugin.ChooseSignalList = () => path;
            plugin.ShowSignalList = _ => { shown = true; return Task.CompletedTask; };

            await plugin.BindSignalListAsync();
            status = plugin.StatusText.Text;
        });

        Assert.False(shown);
        Assert.StartsWith("The signal list cannot be read: ", status);
    }

    // Review 2026-11-27: with an object selected the variables' paths began below it, and a full path in the list found nothing.
    [Fact]
    public void A_full_path_is_found_with_an_object_selected()
    {
        SignalRowState state = default;
        Run(async (plugin, _, dir) =>
        {
            await plugin.LoadRootAsync();
            var top = plugin.AddressTree.Items.OfType<System.Windows.Controls.TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "MPS500" });
            var station = await Child(top, "ST30_Processing");
            station.IsSelected = true;
            plugin.ChooseSignalList = () => List(dir, "Element;Variable\r\nSpindle/Speed;MPS500/ST30_Processing/MD_Drilling_unit/DV_Drill_spindle/Speed\r\n");
            plugin.ShowSignalList = w =>
            {
                state = w.Items[0].Row.State;
                return Task.CompletedTask;
            };

            await plugin.BindSignalListAsync();
        });

        Assert.Equal(SignalRowState.Found, state);
    }
}

/// <summary>What a row of the signal list says (review 2026-12-02).</summary>
public class SignalListNoteTests
{
    // An element bound to the same NodeId on another server is BoundElsewhere too since the server is compared.
    [Fact]
    public void Bound_elsewhere_names_another_server_too()
    {
        var german = L.German;
        L.German = false;
        try { Assert.Contains("server", SignalListTexts.Note(SignalRowState.BoundElsewhere)); }
        finally { L.German = german; }
    }
}
