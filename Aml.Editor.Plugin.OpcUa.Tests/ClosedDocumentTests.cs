using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// Rainer Drath, 2026-11-23: the editor crashed when he opened a file. It unloads
/// the document before it tells the plugin, and the engine drops the content then
/// (CAEXFile is null); a selection reported in between reached the Create alarm…
/// button, which read the CAEX version of that document.
/// </summary>
public class ClosedDocumentTests
{
    private static CAEXDocument Plant(out InternalElementType lamp)
    {
        var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        lamp = document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Lampe");
        lamp.Attribute.Append("Value").AttributeDataType = "xs:boolean";
        return document;
    }

    [Fact]
    public void A_selection_after_the_editor_unloaded_the_document_does_not_crash_the_editor()
    {
        Exception? thrown = null;
        bool alarm = true;
        var document = Plant(out var lamp);
        OnUiThread(() =>
        {
            var plugin = new OpcUaPlugin();
            plugin.DocumentLoaded(document);
            document.Unload();
            thrown = Record.Exception(() => plugin.ChangeSelectedObject(lamp));
            alarm = plugin.AlarmButton.IsEnabled;
            return Task.CompletedTask;
        });

        Assert.Null(thrown);
        Assert.False(alarm);
    }
}
