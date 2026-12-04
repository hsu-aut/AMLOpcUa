using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;

namespace PluginTests;

/// <summary>
/// Editor campaign 06 (2026-12-04): at about 700 DIP the path under "Bound to" in the node details wrapped
/// character by character ("Proc essin gStat ion"), squeezed beside the Select button.
/// </summary>
public class NodeDetailsTests
{
    private static void OnUiThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    [Fact]
    public void The_path_of_a_bound_element_takes_the_whole_width_with_Select_below_it()
    {
        (double Width, object? ToolTip, Dock Select) seen = default;
        OnUiThread(() =>
        {
            var plugin = new OpcUaPlugin();
            var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
            var drill = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("ProcessingStation")
                .InternalElement.Append("Drill");

            var text = plugin.DetailRow("Bound to", OpcUaPlugin.ElementPath(drill), select: drill);
            var cell = (DockPanel)text.Parent;
            // The value column of the details at about 700 DIP.
            cell.Measure(new Size(120, double.PositiveInfinity));
            cell.Arrange(new Rect(0, 0, 120, cell.DesiredSize.Height));
            var select = cell.Children.OfType<Button>().Single();
            seen = (text.RenderSize.Width, text.ToolTip, DockPanel.GetDock(select));
        });

        Assert.True(seen.Width >= 110, $"The path got {seen.Width} of 120.");
        Assert.Equal(Dock.Bottom, seen.Select);
        Assert.Equal("Plant/ProcessingStation/Drill", seen.ToolTip);
    }
}
