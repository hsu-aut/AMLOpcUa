// Server › More › Before and after… (idea 27, 2026-11-29): keep the state of every bound value
// before work on the plant (a JSON file naming the document), and after it compare what is read
// now with it: what changed, what is bound now and was not, what is gone, what stayed
// (OpcUaAml.Server.ValueComparison). Read as an assistant reads them (BoundValueQuery), from the
// servers connected, every value (no limit). What makes a comparison doubtful is said beside it.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>For tests: answers the window without showing it.</summary>
    internal Func<BeforeAfterWindow, Task>? ShowBeforeAfter { get; set; }

    /// <summary>The document the plugin works with (tests).</summary>
    internal CAEXDocument? Document => _document;

    private async void BeforeAfterButton_Click(object sender, RoutedEventArgs e) => await ShowBeforeAfterWindowAsync();

    internal async Task ShowBeforeAfterWindowAsync()
    {
        var window = new BeforeAfterWindow(this) { Owner = Window.GetWindow(this) };
        await (ShowBeforeAfter ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }

    /// <summary>Why values cannot be read now; null when they can.</summary>
    internal string? WhyNoState() =>
        _document == null || _connections.Count == 0 ? L.T("Connect to the plant first: the values are read from the servers connected.")
        : _busy ? L.T("A command is running; try again when it is done.") : null;

    /// <summary>Every bound value of the document, read now (all of them, no limit); null and why when that cannot be.</summary>
    internal async Task<(BoundValueAnswer? State, string? Why)> ReadStateAsync(CancellationToken ct, InternalElementType? under = null)
    {
        if (WhyNoState() is { } why) return (null, why);
        var document = _document!;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var state = await BoundValueQuery.ReadAsync(document, _connections.Select(c => (c.Client, c.Name)).ToList(),
            under == null ? null : new BoundValueElement(under.ID, StationProfile.PathOf(under)), int.MaxValue, () => DateTimeOffset.Now, deadline.Token);
        ct.ThrowIfCancellationRequested();
        if (!ReferenceEquals(document, _document)) return (null, L.T("Another document was opened meanwhile."));
        if (state.Refused != null) return (null, L.T("The values could not be read: {0}", string.Join(" ", state.Problems)));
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
    private readonly ListView _list = new() { MinHeight = 200, Height = 360 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 2) };
    private readonly TextBlock _doubts = new() { TextWrapping = TextWrapping.Wrap, Foreground = DialogKit.Danger, Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _message = DialogKit.Message();
    private readonly Button _keep = DialogKit.Action(L.T("Keep the state now…"));
    private readonly Button _compare = DialogKit.Action(L.T("Compare with a state…"), primary: true);
    private readonly Button _saveComparison = DialogKit.Action(L.T("Save comparison…"));
    private readonly Button _cancel = DialogKit.Action(L.T("Cancel"));
    private IReadOnlyList<ValueChange> _changes = [];
    private string _beforeName = "", _afterName = "";
    private CancellationTokenSource? _reading;
    private bool _closed;

    internal Func<string?>? ChooseStateToSave { get; set; }
    internal Func<string?>? ChooseStateToCompare { get; set; }
    internal Func<string?>? ChooseComparisonFile { get; set; }

    internal IReadOnlyList<ValueChange> Changes => _changes;
    internal string SummaryText => _summary.Text;
    internal string DoubtsText => _doubts.Text;
    internal string MessageText => string.Concat(_message.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
    internal int ShownRows => _list.Items.Count;
    internal IReadOnlyList<string> Lines => _list.Items.OfType<Row>().Select(r => r.ToString()).ToList();
    internal string ToleranceText { get => _tolerance.Text; set => _tolerance.Text = value; }
    internal bool OnlyChanges { get => _onlyChanges.IsChecked == true; set => _onlyChanges.IsChecked = value; }

    public BeforeAfterWindow(OpcUaPlugin plugin)
    {
        _plugin = plugin;
        Width = 1000;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        Closed += (_, __) => { _closed = true; _reading?.Cancel(); };
        _onlyChanges.Content = L.T("Only what differs");
        _onlyChanges.Checked += (_, __) => Show();
        _onlyChanges.Unchecked += (_, __) => Show();
        System.Windows.Automation.AutomationProperties.SetName(_tolerance, L.T("Tolerance"));
        System.Windows.Automation.AutomationProperties.SetName(_list, L.T("Values before and after"));

        var grid = new GridView();
        foreach (var (header, path, width) in new[] { (L.T("Change"), nameof(Row.Change), 90.0), (L.T("Element"), nameof(Row.Path), 300.0),
                     (L.T("Before"), nameof(Row.Before), 110.0), (L.T("After"), nameof(Row.After), 110.0), (L.T("Unit"), nameof(Row.Unit), 60.0),
                     (L.T("Status"), nameof(Row.Status), 120.0), ("NodeId", nameof(Row.Node), 260.0) })
            grid.Columns.Add(new GridViewColumn { Header = header, DisplayMemberBinding = new Binding(path), Width = width });
        _list.View = grid;
        // Long paths and nodes are cut in their columns; the whole line is the tooltip.
        _list.ItemContainerStyle = new Style(typeof(ListViewItem)) { Setters = { new Setter(ToolTipProperty, new Binding()) } };

        _keep.Click += async (_, __) => await SaveStateAsync();
        _compare.Click += async (_, __) => await CompareAsync();
        _saveComparison.Click += (_, __) => SaveComparison();
        _cancel.Click += (_, __) => _reading?.Cancel();
        _saveComparison.IsEnabled = false;
        _cancel.Visibility = Visibility.Collapsed;

        var options = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        options.Children.Add(new TextBlock { Text = L.T("Numbers equal within") + " ", VerticalAlignment = VerticalAlignment.Center });
        options.Children.Add(_tolerance);
        options.Children.Add(_onlyChanges);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _keep, _compare, _saveComparison, _cancel }) { b.Margin = new Thickness(0, 0, 6, 0); actions.Children.Add(b); }

        var body = new StackPanel();
        body.Children.Add(actions);
        body.Children.Add(options);
        body.Children.Add(_summary);
        body.Children.Add(_doubts);
        body.Children.Add(_list);
        DialogKit.Frame(this, "", DialogKit.Verify, L.T("Before and after"),
            L.T("Keep the state of every bound value before work on the plant; afterwards compare what is read now with it: what changed, what is bound now and was not, what is gone."),
            body, _message, DialogKit.Action(L.T("Close"), cancel: true));
    }

    /// <summary>Reads the values with the window's actions held and Cancel shown; null when it could not, or was cancelled.</summary>
    private async Task<BoundValueAnswer?> ReadAsync()
    {
        using var reading = _reading = new CancellationTokenSource();
        foreach (var b in new[] { _keep, _compare, _saveComparison }) b.IsEnabled = false;
        _cancel.Visibility = Visibility.Visible;
        DialogKit.ShowInfo(_message, L.T("Reading the values …"));
        try
        {
            var (state, why) = await _plugin.ReadStateAsync(reading.Token);
            if (state == null) DialogKit.ShowError(_message, why!);
            return _closed ? null : state;
        }
        catch (OperationCanceledException)
        {
            if (!_closed) DialogKit.ShowInfo(_message, L.T("Reading cancelled."));
            return null;
        }
        finally
        {
            _reading = null;
            _keep.IsEnabled = _compare.IsEnabled = true;
            _saveComparison.IsEnabled = _changes.Count > 0;
            _cancel.Visibility = Visibility.Collapsed;
        }
    }

    internal async Task SaveStateAsync()
    {
        if (_reading != null) return;
        if (_plugin.WhyNoState() is { } why) { DialogKit.ShowError(_message, why); return; }
        var state = await ReadAsync();
        if (state == null) return;
        // A server that did not answer leaves holes the comparison would call added later.
        if (state.Problems.Count > 0)
        {
            DialogKit.ShowError(_message, L.T("Not kept: {0}", string.Join(" ", state.Problems)));
            return;
        }
        var path = (ChooseStateToSave ?? (() => AskSave(L.T("Keep the state"), L.T("State of bound values (*.json)|*.json"), $"state {_plugin.DocumentNameForFiles} {DateTime.Now:yyyy-MM-dd HHmm}.json")))();
        if (path == null) return;
        try
        {
            ValueComparison.Save(state, path, _plugin.DocumentNameForFiles);
            PluginLog.Info($"Kept the state of {state.Values.Count} bound value(s) in {path}.");
            var text = L.T("Kept {0} value(s) in {1}.", state.Values.Count, Path.GetFileName(path));
            if (state.NotRead > 0) text += " " + L.T("{0} binding(s) were read by no server connected and are not in it.", state.NotRead);
            DialogKit.ShowInfo(_message, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, L.T("The state could not be kept: {0}", OpcUaPlugin.Why(ex)));
        }
    }

    internal async Task CompareAsync()
    {
        if (_reading != null) return;
        if (_plugin.WhyNoState() is { } why) { DialogKit.ShowError(_message, why); return; }
        if (!TryTolerance(out var tolerance)) { DialogKit.ShowError(_message, L.T("The tolerance is a number of 0 or more.")); return; }
        var path = (ChooseStateToCompare ?? AskOpen)();
        if (path == null) return;
        BoundValueAnswer before;
        string? beforeDocument;
        try { (before, beforeDocument) = ValueComparison.LoadWithDocument(path); }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, ex is FormatException ? L.T("{0} is no state of bound values.", Path.GetFileName(path)) : OpcUaPlugin.Why(ex));
            PluginLog.Info($"Before and after: {ex.Message}");
            return;
        }
        var after = await ReadAsync();
        if (after == null) return;
        _changes = ValueComparison.Compare(before, after, tolerance);
        (_beforeName, _afterName) = (When(before.ReadAt) ?? Path.GetFileName(path), When(after.ReadAt) ?? L.T("now"));
        int Count(ValueChangeKind k) => _changes.Count(c => c.Kind == k);
        _summary.Text = L.T("{0} compared with {1}: {2} changed, {3} added, {4} missing, {5} not read, {6} same.",
            _afterName, _beforeName, Count(ValueChangeKind.Changed), Count(ValueChangeKind.Added), Count(ValueChangeKind.Missing), Count(ValueChangeKind.NotRead), Count(ValueChangeKind.Same));
        var doubts = ValueComparison.Doubts(before, after, beforeDocument, _plugin.DocumentNameForFiles);
        _doubts.Text = string.Join("\n", doubts.Select(d => L.T(d.Format, d.Args.Cast<object?>().ToArray())));
        _saveComparison.IsEnabled = _changes.Count > 0;
        DialogKit.ShowInfo(_message, "");
        PluginLog.Info($"Before and after: {_summary.Text}");
        foreach (var d in doubts) PluginLog.Info("  " + d.Text);
        Show();
    }

    private bool TryTolerance(out double tolerance)
    {
        // The user's notation first: "1,5" in German, and "1.000" is a thousand there, not one.
        var ok = double.TryParse(_tolerance.Text, System.Globalization.NumberStyles.Float | System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.CurrentCulture, out tolerance)
                 || double.TryParse(_tolerance.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tolerance);
        return ok && double.IsFinite(tolerance) && tolerance >= 0;
    }

    private static string? When(string? readAt) =>
        DateTimeOffset.TryParse(readAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t)
            ? t.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : null;

    private void Show() =>
        _list.ItemsSource = _changes.Where(c => !OnlyChanges || c.Kind != ValueChangeKind.Same).Select(c => new Row(c)).ToList();

    internal void SaveComparison()
    {
        if (_changes.Count == 0) return;
        var path = (ChooseComparisonFile ?? (() => AskSave(L.T("Save the comparison"), L.T("CSV (*.csv)|*.csv"), $"before-after {_plugin.DocumentNameForFiles} {DateTime.Now:yyyy-MM-dd HHmm}.csv")))();
        if (path == null) return;
        try
        {
            File.WriteAllText(path, ValueComparison.Csv(_changes, _beforeName, _afterName, null, (format, args) => L.T(format, args)), new System.Text.UTF8Encoding(true));
            DialogKit.ShowInfo(_message, L.T("Saved to {0}.", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogKit.ShowError(_message, L.T("Saving failed: {0}", OpcUaPlugin.Why(ex)));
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

    /// <summary>A line of the list, in the plugin's words; as text it is what a screen reader says.</summary>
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
        public string Path { get; } = change.Path + (change.Attribute == "Value" ? "" : " (" + change.Attribute + ")");
        public string Before { get; } = change.Before ?? "–";
        public string After { get; } = change.After ?? "–";
        public string Unit { get; } = change.Unit ?? "";
        public string Status { get; } = change.Kind == ValueChangeKind.NotRead
            ? string.Join(" → ", new[] { change.StatusBefore, change.StatusAfter }.Where(s => s != null))
            : change.StatusAfter is { } now && !now.StartsWith("Good", StringComparison.Ordinal) ? now : "";
        public string Node { get; } = change.Node;

        public override string ToString() =>
            $"{Change}: {Path}, {Before} → {After}{(Unit.Length > 0 ? " " + Unit : "")}{(Status.Length > 0 ? ", " + Status : "")}, {Node}";
    }
}
