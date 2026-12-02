using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using OpcUaAml.NodeSets;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>
/// The dialogs no other test opens (P6, 2026-12-02): each is built as the plugin builds it, without a
/// network and without being shown, has buttons, and speaks German where the plugin does.
/// </summary>
public class WindowSmokeTests
{
    public static IEnumerable<object[]> Windows() => new[] { "CloudLibrary", "CloudUpload", "Export", "FolderList", "Instances", "Link", "MirrorAgain", "OpcFoundation" }
        .Select(n => new object[] { n });

    private static Window Make(string name, string folder) => name switch
    {
        "CloudLibrary" => new CloudLibraryWindow(null),
        "CloudUpload" => new CloudUploadWindow("http://example.org/Machine/", "1.0.0", null),
        "Export" => new ExportWindow(Document().CAEXFile.Node),
        "FolderList" => new FolderListWindow([folder]),
        "Instances" => new InstancesWindow(["Drill", "Press"], "OpcUaServer", null),
        "Link" => new LinkWindow(Document()),
        "MirrorAgain" => new MirrorAgainWindow("OpcUaServer", VanishedNodes.Report),
        "OpcFoundation" => new OpcFoundationWindow(new OpcFoundationNodeSets(new HttpClient(), folder)),
        _ => throw new ArgumentException(name),
    };

    private static CAEXDocument Document()
    {
        var document = CAEXDocument.New_CAEXDocument(CAEXDocument.CAEXSchema.CAEX3_0);
        document.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append("Drill");
        return document;
    }

    /// <summary>The texts a window shows: its title, text blocks, and the strings of labels, buttons, check boxes and menu items.</summary>
    private static List<string> Texts(DependencyObject root)
    {
        var texts = new List<string>();
        void Walk(object node)
        {
            switch (node)
            {
                case Window w when !string.IsNullOrEmpty(w.Title): texts.Add(w.Title); break;
                case TextBlock t when !string.IsNullOrWhiteSpace(t.Text): texts.Add(t.Text); break;
                case HeaderedItemsControl h when h.Header is string s: texts.Add(s); break;
                case ContentControl c when c.Content is string s: texts.Add(s); break;
            }
            if (node is DependencyObject d)
                foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child);
        }
        Walk(root);
        return texts;
    }

    private static List<Button> Buttons(DependencyObject root)
    {
        var buttons = new List<Button>();
        void Walk(object node)
        {
            if (node is Button b) buttons.Add(b);
            if (node is DependencyObject d)
                foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child);
        }
        Walk(root);
        return buttons;
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void The_dialog_is_built_with_buttons_and_speaks_German(string name)
    {
        var folder = Directory.CreateTempSubdirectory("opcuaaml-smoke-").FullName;
        List<string> english = [], german = [];
        var buttons = 0;
        try
        {
            OnUiThread(() =>
            {
                var window = Make(name, folder);
                english = Texts(window);
                buttons = Buttons(window).Count;
                window.Close();
                L.German = true;
                var deutsch = Make(name, folder);
                german = Texts(deutsch);
                deutsch.Close();
                return Task.CompletedTask;
            });
        }
        finally { Directory.Delete(folder, recursive: true); }

        Assert.True(buttons > 0, $"{name} has no button");
        Assert.NotEmpty(english);
        Assert.NotEqual(english, german);
        var untranslated = german.Where(t => De.Texts.TryGetValue(t, out var g) && g != t).ToList();
        Assert.True(untranslated.Count == 0, $"{name} shows English in German: {string.Join(" | ", untranslated)}");
    }
}
