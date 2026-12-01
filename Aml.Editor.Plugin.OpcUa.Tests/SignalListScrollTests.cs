using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Binding;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Cleanup 2026-12-01 (signal-list, deferred): choosing among several in a row far down built the table anew and
/// it jumped to the top; the rows stay where they were.
/// </summary>
public class SignalListScrollTests
{
    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Find<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    [Fact]
    public void A_choice_far_down_keeps_the_table_where_it_was()
    {
        (double Before, double After) offset = default;
        OnUiThread(async () =>
        {
            var doc = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var plant = doc.CAEXFile.InstanceHierarchy.Append("Plant");
            var a = plant.InternalElement.Append("A").InternalElement.Append("Speed");
            var b = plant.InternalElement.Append("B").InternalElement.Append("Speed");
            var variable = new ServerVariable(new UaNodeAddress("urn:x", UaIdType.Numeric, "1"), ["Plant", "Speed"], "Double");
            var rows = Enumerable.Range(0, 200).Select(i => i == 150
                ? new SignalRow(i + 2, "Speed", "ns=1;i=1", [a, b], [variable]) { State = SignalRowState.ElementAmbiguous }
                : new SignalRow(i + 2, "Missing" + i, "ns=1;i=1", [], [variable]) { State = SignalRowState.ElementMissing }).ToList();
            var book = new SignalWorkbook([new SignalTable("Sheet", [["Element", "Variable"]])]);
            var window = new SignalListWindow(book, "list.csv", "opc.tcp://localhost:4840", "all", (_, _) => rows,
                judge: r => r) { Left = -4000, ShowInTaskbar = false, Height = 600 };
            window.Show();
            window.UpdateLayout();
            var scroll = Find<ScrollViewer>(window)!;
            scroll.ScrollToVerticalOffset(2000);
            window.UpdateLayout();
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            offset.Before = scroll.VerticalOffset;
            window.Items[150].ElementChoice = 1;
            window.UpdateLayout();
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            offset.After = Find<ScrollViewer>(window)!.VerticalOffset;
            window.Close();
        });

        Assert.True(offset.Before > 0, $"not scrolled: {offset.Before}");
        Assert.Equal(offset.Before, offset.After, 1);
    }
}
