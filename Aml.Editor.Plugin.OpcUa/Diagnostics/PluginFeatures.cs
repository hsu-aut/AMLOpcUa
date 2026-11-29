// The plugin's features by task, which a user shows or hides (2026-11-26):
// the controls each one stands for, by their x:Name, and the presets Simple and
// All. The settings keep the hidden ones, so a feature a later version brings
// is shown until it is hidden.

namespace Aml.Editor.Plugin.OpcUa.Diagnostics;

/// <summary>A group of commands for one task; connecting, the address space, the practice plant and binding are always there.</summary>
public enum PluginFeature
{
    LiveValues,
    Watch,
    Events,
    BindModel,
    WriteModel,
    WriteCall,
    Namespaces,
    TakeNodes,
    Alarms,
    Vdi3682,
    Check,
    Descriptor,
    Diagram,
    Modeler,
    Serve,
}

public enum FeaturePreset { Simple, All, Custom }

public static class PluginFeatures
{
    public static readonly IReadOnlyList<PluginFeature> All = Enum.GetValues<PluginFeature>();

    /// <summary>Reading values and watching them, beside what is always there.</summary>
    public static readonly IReadOnlySet<PluginFeature> Simple = new HashSet<PluginFeature> { PluginFeature.LiveValues, PluginFeature.Watch };

    /// <summary>The controls of each feature by x:Name; a control inside one of them goes with it.</summary>
    public static readonly IReadOnlyDictionary<PluginFeature, string[]> Controls = new Dictionary<PluginFeature, string[]>
    {
        [PluginFeature.LiveValues] = ["LiveButton", "SnapshotButton"],
        [PluginFeature.Watch] = ["WatchButton", "UnwatchButton", "SaveWatchButton", "LivePageButton", "BeforeAfterButton", "StationProfileButton", "AasButton", "CheckBindingsButton", "WatchTab"],
        [PluginFeature.Events] = ["ReceiveEventsItem", "ReceiveEventsToggle", "EventsTab"],
        [PluginFeature.BindModel] = ["BindModelButton", "BindListButton", "SaveBindingsButton"],
        [PluginFeature.WriteModel] = ["WriteModelButton"],
        [PluginFeature.WriteCall] = ["WriteButton", "CallButton"],
        [PluginFeature.Namespaces] = ["ImportButton", "ExportButton", "InstanceButton", "CloudButton", "OpcfButton", "NamespaceArea", "LogSplitter"],
        [PluginFeature.TakeNodes] = ["ServerTypesButton", "MirrorButton", "PreviewButton", "TakeBand", "SelectionPane", "SelectionSplitter"],
        [PluginFeature.Alarms] = ["AlarmButton"],
        [PluginFeature.Vdi3682] = ["LinkButton"],
        [PluginFeature.Check] = ["CheckButton", "CheckServerButton", "CheckSecurityButton", "CheckTab"],
        [PluginFeature.Descriptor] = ["SaveDescriptorItem", "CheckDescriptorItem"],
        [PluginFeature.Diagram] = ["DiagramTab"],
        [PluginFeature.Modeler] = ["ModelerTab"],
        [PluginFeature.Serve] = ["ServeBand"],
    };

    /// <summary>The feature a control of <see cref="Controls"/> belongs to.</summary>
    public static PluginFeature? Of(string name)
    {
        foreach (var (feature, names) in Controls)
            if (names.Contains(name)) return feature;
        return null;
    }

    /// <summary>What is shown when the named features are hidden; names of no feature (of an older version) are left out.</summary>
    public static IReadOnlySet<PluginFeature> Shown(IEnumerable<string>? hidden)
    {
        var shown = All.ToHashSet();
        foreach (var name in hidden ?? [])
            if (Enum.TryParse<PluginFeature>(name, out var feature) && Enum.IsDefined(feature)) shown.Remove(feature);
        return shown;
    }

    /// <summary>The names to keep in the settings for what is shown.</summary>
    public static List<string> Hidden(IReadOnlySet<PluginFeature> shown) =>
        All.Where(f => !shown.Contains(f)).Select(f => f.ToString()).ToList();

    public static FeaturePreset Preset(IReadOnlySet<PluginFeature> shown) =>
        shown.SetEquals(All) ? FeaturePreset.All : shown.SetEquals(Simple) ? FeaturePreset.Simple : FeaturePreset.Custom;
}
