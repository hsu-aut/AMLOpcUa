// Server › More › Before and after… (idea 27, 2026-11-29): keep the state of every bound value
// before work on the plant (a JSON file), and after it compare what is read now with it: what
// changed, what is bound now and was not, what is gone, what stayed (OpcUaAml.Server.ValueComparison).
// Read as an assistant reads them (BoundValueQuery), from the servers connected.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>For tests: answers the window without showing it.</summary>
    internal Func<BeforeAfterWindow, Task>? ShowBeforeAfter { get; set; }

    private async void BeforeAfterButton_Click(object sender, RoutedEventArgs e) => await ShowBeforeAfterWindowAsync();

    internal async Task ShowBeforeAfterWindowAsync()
    {
        var window = new BeforeAfterWindow(this) { Owner = Window.GetWindow(this) };
        await (ShowBeforeAfter ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }

    /// <summary>Every bound value of the document, read now; null and why when that cannot be.</summary>
    internal async Task<(BoundValueAnswer? State, string? Why)> ReadStateAsync()
    {
        var document = _document;
        if (document == null || _connections.Count == 0) return (null, L.T("Connect to the plant first: the values are read from the servers connected."));
        if (_busy) return (null, L.T("A command is running; try again when it is done."));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var state = await BoundValueQuery.ReadAsync(document, _connections.Select(c => (c.Client, c.Name)).ToList(),
            null, 1000, () => DateTimeOffset.Now, deadline.Token);
        if (!ReferenceEquals(document, _document)) return (null, L.T("Another document was opened meanwhile."));
        return (state, null);
    }

    internal string DocumentNameForFiles =>
        string.Concat((Path.GetFileNameWithoutExtension(_documentPath ?? EditorFilePath() ?? "") is { Length: > 0 } name ? name : "document")
            .Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
}

/// <summary>Keep the state, compare with one kept before, see and save the differences.</summary>
public sealed class BeforeAfterWindow : Window
{
    private readonly OpcUaPlugin _plugin;
    private readonly TextBox _tolerance = new() { Width = 80, Text = "0", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _onlyChanges = new() { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ListView _list = new() { MinHeight = 200, MaxHeight = 420 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 6) };
    private readonly TextBlock _message = DialogKit.Message();
    private readonly Button _saveComparison = DialogKit.Action(L.T("Save comparison…"));
    private IReadOnlyList<ValueChange> _changes = [];
    private string _beforeName = "", _afterName = "";

    internal Func<string?>? ChooseStateToSave { get; set; }
    internal Func<string?>? ChooseStateToCompare { get; set; }
    internal Func<string?>? ChooseComparisonFile { get; set; }

    internal IReadOnlyList<ValueChange> Changes => _changes;
    internal string SummaryText => _summary.Text;
    internal string MessageText => string.Concat(_message.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
    internal int ShownRows => _list.Items.Count;
    internal string ToleranceText { get => _tolerance.Text; set => _tolerance.Text = value; }
    internal bool OnlyChanges { get => _onlyChanges.IsChecked == true; set => _onlyChanges.IsChecked = value; }

    public BeforeAfterWindow(OpcUaPlugin plugin)
    {
        _plugin = plugin;
        Width = 900;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        _onlyChanges.Content = L.T("Only what differs");
        _onlyChanges.Checked += (_, __) => Show();
        _onlyChanges.Unchecked += (_, __) => Show();
        System.Windows.Automation.AutomationProperties.SetName(_tolerance, L.T("Tolerance"));
        System.Windows.Automation.AutomationProperties.SetName(_list, L.T("Values before and after"));

        var grid = new GridView();
        foreach (var (header, path, width) in new[] { (L.T("Change"), nameof(Row.Change), 90.0), (L.T("Element"), nameof(Row.Path), 330.0),
                     (L.T("Before"), nameof(Row.Before), 120.0), (L.T("After"), nameof(Row.After), 120.0), (L.T("Unit"), nameof(Row.Unit), 70.0) })
            grid.Columns.Add(new GridViewColumn { Header = header, DisplayMemberBinding = new Binding(path), Width = width });
        _list.View = grid;

        var save = DialogKit.Action(L.T("Keep the state now…"));
        save.Click += async (_, __) => await SaveStateAsync();
        var compare = DialogKit.Action(L.T("Compare with a state…"), primary: true);
        compare.Click += async (_, __) => await CompareAsync();
        _saveComparison.Click += (_, __) => SaveComparison();
        _saveComparison.IsEnabled = false;

        var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        options.Children.Add(new TextBlock { Text = L.T("Numbers equal within") + " ", VerticalAlignment = VerticalAlignment.Center });
        options.Children.Add(_tolerance);
        options.Children.Add(_onlyChanges);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { save, compare, _saveComparison }) { b.Margin = new Thickness(0, 0, 6, 0); actions.Children.Add(b); }

        var body = new StackPanel();
        body.Children.Add(actions);
        body.Children.Add(options);
        body.Children.Add(_summary);
        body.Children.Add(_list);
        DialogKit.Frame(this, "", DialogKit.Verify, L.T("Before and after"),
            L.T("Keep the state of every bound value before work on the plant; afterwards compare what is read now with it: what changed, what is bound now and was not, what is gone."),
            body, _message, DialogKit.Action(L.T("Close"), cancel: true));
    }

    internal async Task SaveStateAsync()
    {
        var (state, why) = await _plugin.ReadStateAsync();
        if (state == null) { DialogKit.ShowError(_message, why!); return; }
        var path = (ChooseStateToSave ?? (() => AskSave(L.T("Keep the state"), L.T("State of bound values (*.json)|*.json"), $"state {_plugin.DocumentNameForFiles} {DateTime.Now:yyyy-MM-dd HHmm}.json")))();
        if (path == null) return;
        try
        {
            ValueComparison.Save(state, path);
            PluginLog.Info($"Kept the state of {state.Values.Count} bound value(s) in {path}.");
            DialogKit.ShowInfo(_message, L.T("Kept {0} value(s) in {1}.", state.Values.Count, Path.GetFileName(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, L.T("The state could not be kept: {0}", ex.Message));
        }
    }

    internal async Task CompareAsync()
    {
        var path = (ChooseStateToCompare ?? AskOpen)();
        if (path == null) return;
        BoundValueAnswer before;
        try { before = ValueComparison.Load(path); }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, ex is FormatException ? L.T("{0} is no state of bound values.", Path.GetFileName(path)) : ex.Message);
            return;
        }
        if (!double.TryParse(_tolerance.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var tolerance)
            && !double.TryParse(_tolerance.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out tolerance) || tolerance < 0)
        {
            DialogKit.ShowError(_message, L.T("The tolerance is a number of 0 or more."));
            return;
        }
        var (after, why) = await _plugin.ReadStateAsync();
        if (after == null) { DialogKit.ShowError(_message, why!); return; }
        _changes = ValueComparison.Compare(before, after, tolerance);
        (_beforeName, _afterName) = (When(before.ReadAt) ?? Path.GetFileName(path), When(after.ReadAt) ?? L.T("now"));
        int Count(ValueChangeKind k) => _changes.Count(c => c.Kind == k);
        _summary.Text = L.T("{0} compared with {1}: {2} changed, {3} added, {4} missing, {5} not read, {6} same.",
            _afterName, _beforeName, Count(ValueChangeKind.Changed), Count(ValueChangeKind.Added), Count(ValueChangeKind.Missing), Count(ValueChangeKind.NotRead), Count(ValueChangeKind.Same));
        _saveComparison.IsEnabled = _changes.Count > 0;
        DialogKit.ShowInfo(_message, "");
        PluginLog.Info($"Before and after: {_summary.Text}");
        Show();
    }

    private static string? When(string? readAt) =>
        DateTimeOffset.TryParse(readAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t)
            ? t.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : null;

    private void Show() =>
        _list.ItemsSource = _changes.Where(c => !OnlyChanges || c.Kind != ValueChangeKind.Same).Select(c => new Row(c)).ToList();

    internal void SaveComparison()
    {
        if (_changes.Count == 0) return;
        var path = (ChooseComparisonFile ?? (() => AskSave(L.T("Save the comparison"), L.T("CSV (semicolon) (*.csv)|*.csv"), $"before-after {_plugin.DocumentNameForFiles} {DateTime.Now:yyyy-MM-dd HHmm}.csv")))();
        if (path == null) return;
        try
        {
            File.WriteAllText(path, ValueComparison.Csv(_changes, _beforeName, _afterName), new System.Text.UTF8Encoding(true));
            DialogKit.ShowInfo(_message, L.T("Saved to {0}.", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, L.T("Saving failed: {0}", ex.Message));
        }
    }

    private string? AskSave(string title, string filter, string name)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = name };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? AskOpen()
    {
        var dialog = new OpenFileDialog { Title = L.T("Compare with a state"), Filter = L.T("State of bound values (*.json)|*.json") };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>A line of the list, in the plugin's words.</summary>
    public sealed class Row(ValueChange change)
    {
        public string Change { get; } = change.Kind switch
        {
            ValueChangeKind.Changed => L.T("changed"),
            ValueChangeKind.Added => L.T("added"),
            ValueChangeKind.Missing => L.T("missing"),
            ValueChangeKind.NotRead => L.T("not read"),
            _ => L.T("same"),
        };
        public string Path { get; } = change.Path + (change.Attribute == "Value" ? "" : "/" + change.Attribute);
        public string Before { get; } = change.Before ?? "–";
        public string After { get; } = change.After ?? (change.Kind == ValueChangeKind.NotRead ? change.Status ?? "–" : "–");
        public string Unit { get; } = change.Unit ?? "";
    }
}
