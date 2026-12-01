// Choose features…: which groups of commands the plugin shows, by task, with
// the presets Simple and All. A tick takes effect at once; the window only
// closes.

using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;

namespace Aml.Editor.Plugin.OpcUa;

public sealed class FeaturesWindow : Window
{
    private readonly Action<IReadOnlySet<PluginFeature>> _apply;
    private readonly Dictionary<PluginFeature, CheckBox> _boxes = new();
    private bool _setting;

    internal IReadOnlyDictionary<PluginFeature, CheckBox> Boxes => _boxes;
    internal RadioButton SimpleButton { get; } = new() { Content = L.T("Simple"), Margin = new Thickness(0, 0, 16, 0) };
    internal RadioButton AllButton { get; } = new() { Content = L.T("All"), Margin = new Thickness(0, 0, 16, 0) };
    internal RadioButton CustomButton { get; } = new() { Content = L.T("Custom") };

    /// <summary>What the ticks give now.</summary>
    internal FeaturePreset Preset => PluginFeatures.Preset(Ticked());

    public FeaturesWindow(IReadOnlySet<PluginFeature> shown, Action<IReadOnlySet<PluginFeature>> apply)
    {
        _apply = apply;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel();
        var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        presets.Children.Add(new TextBlock { Text = L.T("Preset") + ":", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        foreach (var b in new[] { SimpleButton, AllButton, CustomButton }) presets.Children.Add(b);
        SimpleButton.Checked += (_, _) => { if (!_setting) Choose(FeaturePreset.Simple); };
        AllButton.Checked += (_, _) => { if (!_setting) Choose(FeaturePreset.All); };
        // Custom names what the ticks give; chosen while they give a preset, the preset stays (cleanup 2026-12-01).
        CustomButton.Checked += (_, _) => { if (!_setting) ShowPreset(); };
        body.Children.Add(presets);
        body.Children.Add(new TextBlock
        {
            Text = L.T("Always there: connecting, the address space, the practice plant and Bind to element."),
            Foreground = DialogKit.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4),
        });

        foreach (var (title, features) in FeatureTexts.Groups())
        {
            body.Children.Add(DialogKit.Label(title));
            foreach (var feature in features)
            {
                var box = new CheckBox { Content = FeatureTexts.Name(feature), IsChecked = shown.Contains(feature), Margin = new Thickness(12, 2, 0, 2) };
                box.Checked += (_, _) => Changed();
                box.Unchecked += (_, _) => Changed();
                _boxes[feature] = box;
                body.Children.Add(box);
            }
        }
        body.Children.Add(new TextBlock
        {
            Text = L.T("Hidden is not stopped: values kept live and a document served go on."),
            Foreground = DialogKit.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });

        DialogKit.Frame(this, "", DialogKit.Plain, L.T("Choose features"),
            L.T("Which commands the plugin shows. A tick takes effect at once."),
            body, null, DialogKit.Action(L.T("Close"), primary: true, cancel: true));
        ShowPreset();
    }

    /// <summary>Ticks the preset's features (Custom keeps the ticks) and applies them.</summary>
    internal void Choose(FeaturePreset preset)
    {
        if (preset != FeaturePreset.Custom)
        {
            _setting = true;
            var shown = preset == FeaturePreset.Simple ? PluginFeatures.Simple : PluginFeatures.All.ToHashSet();
            foreach (var (feature, box) in _boxes) box.IsChecked = shown.Contains(feature);
            _setting = false;
        }
        Changed();
    }

    private void Changed()
    {
        if (_setting) return;
        ShowPreset();
        _apply(Ticked());
    }

    private IReadOnlySet<PluginFeature> Ticked() => _boxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key).ToHashSet();

    private void ShowPreset()
    {
        _setting = true;
        var preset = Preset;
        SimpleButton.IsChecked = preset == FeaturePreset.Simple;
        AllButton.IsChecked = preset == FeaturePreset.All;
        CustomButton.IsChecked = preset == FeaturePreset.Custom;
        _setting = false;
    }
}
