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
}
