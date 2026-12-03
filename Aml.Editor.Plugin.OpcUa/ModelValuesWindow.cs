// Write model values to the plant…: each bound value of the model beside the
// plant's (OpcUaAml.Server.ModelValues), the ones that differ and that the
// plant takes ticked, the others with why not. The window is the question
// before writing; afterwards it stays open and shows each row's result.

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>What writing gave: the rows compared again, the server's answer for each row written, the rows not attempted and why.</summary>
public sealed record ModelValuesWritten(IReadOnlyList<ModelValueRow> Rows, IReadOnlyList<(ModelValueRow Row, UaWriteResult Result)> Results,
    IReadOnlyList<ModelValueRow>? NotAttempted = null, ModelValueStop Stopped = ModelValueStop.None, string? Problem = null)
{
    /// <summary>The plant's values were read again after writing; false keeps those from before (whole-branch review, I2).</summary>
    public bool ReadAgain { get; init; } = true;
}

/// <summary>A row of the table: a value of the model, whether it is written, and what to say about it.</summary>
public sealed class ModelValueItem : INotifyPropertyChanged
{
    private bool _write;

    public ModelValueItem(ModelValueRow row, string? note = null)
    {
        Row = row;
        // A plant value that could not be read is no difference seen: it can be ticked, it is not ticked.
        // Nor is a value outside its range (industry round P4): written only when the user ticks it.
        // Nor one in another unit than the plant's (review 2026-12-02): 25 mm are not 25 m.
        _write = row.State == ModelValueState.Differs && row.PlantText != null && row.Outside.Count == 0 && !row.UnitDiffers;
        Note = note ?? ModelValueTexts.Note(row);
    }

    public ModelValueRow Row { get; }
    public string ElementPath => Row.Element != null ? OpcUaPlugin.ElementPath(Row.Element) : Row.What;
    public string VariablePath => Row.VariablePath ?? Row.Address.ToString();
    public string ModelText => Row.ModelText ?? "";
    public string PlantText => Row.PlantText ?? "";
    /// <summary>The unit the plant states for the variable.</summary>
    public string Unit => Row.PlantUnit?.DisplayName ?? "";
    public string Note { get; }
    public bool CanWrite => Row.Writable;

    public bool Write
    {
        get => _write && CanWrite;
        set
        {
            if (value == _write) return;
            _write = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Write)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{ElementPath}: {ModelText} / {PlantText}, {Note}";
}

/// <summary>What the table says about a row, in the user's language.</summary>
public static class ModelValueTexts
{
    public static string Note(ModelValueRow row)
    {
        if (!row.Writable || row.Outside.Count == 0 && !row.UnitDiffers) return StateNote(row);
        var notes = new List<string>();
        if (row.UnitDiffers) notes.Add(L.T("unit differs: model {0}, plant {1}", row.ModelUnit!, row.PlantUnit!.DisplayName));
        if (row.Outside.Count > 0) notes.Add(L.T("outside {0}", string.Join("; ", row.Outside.Select(WriteRangeTexts.Describe))));
        return string.Join("; ", notes);
    }

    private static string StateNote(ModelValueRow row) => row.State switch
    {
        ModelValueState.Same => L.T("same"),
        ModelValueState.ReadOnly => L.T("read only"),
        ModelValueState.NoModelValue => L.T("no value in the model"),
        ModelValueState.NotAValue => row.Problem != null ? ValueTexts.Describe(row.Problem) : L.T("no value of the variable's type"),
        ModelValueState.Unreadable => L.T("the variable cannot be read: {0}", row.Status ?? ""),
        // A text in conflict that is no value either says both (review 2026-12-02).
        ModelValueState.Conflict => row.Problem != null
            ? L.T("another element bound to it holds another value") + "; " + ValueTexts.Describe(row.Problem)
            : L.T("another element bound to it holds another value"),
        _ when row.Status != null => L.T("the plant's value cannot be read: {0}", row.Status),
        _ => "",
    };

    /// <summary>The server's answer to a write, in everyday words where there are some.</summary>
    public static string Result(UaWriteResult result) =>
        result.Good ? L.T("written")
        // No answer: written perhaps (review 2026-12-02); the plant's column, read again, says what it holds.
        : result.Unknown ? L.T("no answer ({0}): may have reached the plant", UnknownCode(result.Status))
        // Not sent: the connection was lost first (whole-branch review, I1).
        : result.NotSent ? L.T("not sent: the connection to the server was lost")
        : L.T("refused: {0}", result.Status switch
        {
            "BadNotWritable" or "BadUserAccessDenied" => L.T("the server does not let it be written"),
            "BadTypeMismatch" => L.T("the server does not take a value of this type"),
            "BadOutOfRange" => L.T("the value is out of the range the server takes"),
            var other => other,
        });

    /// <summary>"BadRequestTimeout" of "Unknown (BadRequestTimeout): may have reached the plant".</summary>
    internal static string UnknownCode(string status) =>
        System.Text.RegularExpressions.Regex.Match(status, @"^Unknown \((.+?)\)") is { Success: true } m ? m.Groups[1].Value : status;
}

/// <summary>The dialog of Write model values to the plant….</summary>
public sealed class ModelValuesWindow : Window
{
    private readonly Func<IReadOnlyList<ModelValueRow>, bool, Action<ModelValueRow, UaWriteResult>, CancellationToken, Task<ModelValuesWritten>> _write;
    private readonly string _serverName;
    private readonly string _endpoint;
    private CancellationTokenSource? _stop;
    private readonly ListView _table = new();
    private List<ModelValueItem> _items = [];
    private string? _done;
    private bool _writing;

    internal TextBlock Summary { get; } = DialogKit.Message();
    /// <summary>Says when the server's ranges could not be read, so the values were not checked against them.</summary>
    internal TextBlock RangesNote { get; } = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    internal Button WriteButton { get; } = DialogKit.Action(L.T("Write"), primary: true);
    internal Button CloseButton { get; } = DialogKit.Action(L.T("Cancel"), cancel: true);

    /// <summary>Stop at the first value the server refuses; on by default.</summary>
    internal CheckBox StopAtRefusal { get; } = new() { IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };

    /// <summary>For tests: answers the question before writing; true writes.</summary>
    internal Func<string, bool>? ConfirmWrite { get; set; }
    internal IReadOnlyList<ModelValueItem> Items => _items;

    /// <summary>The server's answers once written, for the status line.</summary>
    public int Written { get; private set; }
    public int Refused { get; private set; }
    public int NotAttempted { get; private set; }
    public int Unanswered { get; private set; }

    /// <summary>Values not sent: the connection was lost first.</summary>
    public int NotSent { get; private set; }

    /// <summary>The window of earlier tests: the endpoint stands for the server's name, writing goes on after a refusal.</summary>
    public ModelValuesWindow(IReadOnlyList<ModelValueRow> rows, string server, string scope,
        Func<IReadOnlyList<ModelValueRow>, Task<ModelValuesWritten>> write)
        : this(rows, server, server, scope, (chosen, _, _, _) => write(chosen))
    {
    }

    /// <param name="write">
    /// Writes the rows given one after another: whether to stop at the first refusal, what to tell of each
    /// answer, and the token the Stop button cancels between two values.
    /// </param>
    public ModelValuesWindow(IReadOnlyList<ModelValueRow> rows, string serverName, string endpoint, string scope,
        Func<IReadOnlyList<ModelValueRow>, bool, Action<ModelValueRow, UaWriteResult>, CancellationToken, Task<ModelValuesWritten>> write)
    {
        _write = write;
        _serverName = serverName;
        _endpoint = endpoint;
        var server = serverName == endpoint ? endpoint : $"{serverName} ({endpoint})";
        Width = 1000;
        Height = 560;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var top = new TextBlock
        {
            Text = L.T("Server") + ": " + server + "    " + L.T("Values") + ": " + scope,
            Foreground = DialogKit.Muted, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap,
        };
        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = L.T("Write"), Width = 60, CellTemplate = Check() });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Element"), Width = 260, DisplayMemberBinding = new Binding(nameof(ModelValueItem.ElementPath)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Variable"), Width = 250, DisplayMemberBinding = new Binding(nameof(ModelValueItem.VariablePath)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("In the model"), Width = 100, DisplayMemberBinding = new Binding(nameof(ModelValueItem.ModelText)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("In the plant"), Width = 100, DisplayMemberBinding = new Binding(nameof(ModelValueItem.PlantText)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Unit"), Width = 60, DisplayMemberBinding = new Binding(nameof(ModelValueItem.Unit)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Note"), Width = 200, DisplayMemberBinding = new Binding(nameof(ModelValueItem.Note)) });
        _table.View = grid;
        AutomationProperties.SetName(_table, L.T("Values of the model and of the plant"));

        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        // Ranges the server could not say: the values went unchecked, which the user should know (review 2026-12-02).
        if (rows.Any(r => r.RangesUnknown))
        {
            RangesNote.Text = L.T("The ranges could not be read from the server: the values are not checked against them.");
            RangesNote.Foreground = DialogKit.Danger;
            RangesNote.Visibility = Visibility.Visible;
        }
        DockPanel.SetDock(RangesNote, Dock.Top);
        body.Children.Add(RangesNote);
        StopAtRefusal.Content = L.T("Stop at the first refusal");
        StopAtRefusal.ToolTip = L.T("The values after one the server refuses are not written; off, each is tried.");
        DockPanel.SetDock(StopAtRefusal, Dock.Bottom);
        body.Children.Add(StopAtRefusal);
        body.Children.Add(_table);

        WriteButton.Click += async (_, _) => await WriteAsync();
        // While writing, Cancel stops between two values; the value being written gets its answer.
        CloseButton.Click += (_, e) =>
        {
            if (!_writing) return;
            e.Handled = true;
            _stop?.Cancel();
            CloseButton.IsEnabled = false;
        };
        // Closed while writing, the plant's answers would be lost (cleanup 2026-12-01): the window waits for them.
        Closing += (_, e) => { if (_writing) e.Cancel = true; };
        DialogKit.Frame(this, "", DialogKit.Exchange, L.T("Write model values to the plant"),
            L.T("Each bound value of the model beside the plant's. Ticked rows are written into the plant; the values that differ and that the plant takes are ticked."),
            body, Summary, WriteButton, CloseButton);
        Show(rows.Select(r => new ModelValueItem(r)));
    }

    /// <summary>Writes the ticked rows, then shows the rows compared again with each one's result.</summary>
    internal async Task WriteAsync()
    {
        var chosen = _items.Where(i => i.Write).Select(i => i.Row).ToList();
        if (chosen.Count == 0) return;
        // One question for all, naming how many and where (industry round P4).
        var question = L.T("Write {0} value(s) to {1} ({2})?", chosen.Count, _serverName, _endpoint);
        // Ticked by the user although outside their range: said once more.
        var outside = chosen.Count(r => r.Outside.Count > 0 || r.UnitDiffers);
        if (outside > 0) question += " " + L.T("{0} of them outside their range or in another unit.", outside);
        question += Groups(chosen);
        if (!(ConfirmWrite ?? Ask)(question)) return;
        WriteButton.IsEnabled = false;
        StopAtRefusal.IsEnabled = false;
        CloseButton.Content = L.T("Stop");
        CloseButton.IsEnabled = true;
        ModelValuesWritten written;
        _writing = true;
        using var stop = new CancellationTokenSource();
        _stop = stop;
        var done = 0;
        try
        {
            written = await _write(chosen, StopAtRefusal.IsChecked == true, (_, _) =>
            {
                done++;
                Summary.Text = L.T("Writing {0} of {1} …", done, chosen.Count);
            }, stop.Token);
        }
        catch (Exception ex)
        {
            DialogKit.ShowError(Summary, L.T("Writing failed: {0}", OpcUaPlugin.Why(ex)));
            CloseButton.Content = L.T("Close");
            CloseButton.IsEnabled = true;
            WriteButton.IsEnabled = true;
            StopAtRefusal.IsEnabled = true;
            return;
        }
        finally
        {
            _writing = false;
            _stop = null;
        }
        Written = written.Results.Count(r => r.Result.Good);
        // Refused by the server: not what got no answer or was not sent (whole-branch review, I1).
        Refused = written.Results.Count(r => !r.Result.Good && !r.Result.Unknown && !r.Result.NotSent);
        Unanswered = written.Results.Count(r => r.Result.Unknown);
        NotSent = written.Results.Count(r => r.Result.NotSent);
        var notAttempted = written.NotAttempted ?? [];
        NotAttempted = notAttempted.Count;
        // One element may hold two bindings to one variable (a NodeId and a BPR DataVariable): both rows, one key.
        var results = written.Results.GroupBy(r => Key(r.Row)).ToDictionary(g => g.Key, g => g.First().Result);
        var skipped = notAttempted.Select(Key).ToHashSet();
        _done = Done(written.Stopped, Written, Refused, NotAttempted + NotSent, written.Problem, Unanswered)
            + (Unanswered == 0 ? ""
                : written.ReadAgain ? " " + L.T("{0} without an answer may have reached the plant: the table shows what it holds now.", Unanswered)
                // The plant could not be read again: the table shows what it held before (whole-branch review, I2).
                : " " + L.T("{0} without an answer may have reached the plant; the plant could not be read again: read it back once the server answers.", Unanswered));
        Show(written.Rows.Select(r => results.TryGetValue(Key(r), out var result)
            ? new ModelValueItem(r, ModelValueTexts.Result(result)) { Write = false }
            : skipped.Contains(Key(r)) ? new ModelValueItem(r, L.T("not attempted")) { Write = false }
            : new ModelValueItem(r) { Write = false }));
        CloseButton.Content = L.T("Close");
        CloseButton.IsEnabled = true;
        StopAtRefusal.IsEnabled = true;
        DialogKit.Announce(Summary);
    }

    /// <summary>How many values each element gets, the element that holds the bound ones; at most eight lines.</summary>
    private static string Groups(IReadOnlyList<ModelValueRow> rows)
    {
        var groups = rows.Where(r => r.Element != null)
            .GroupBy(r => r.Element!.CAEXParent is Aml.Engine.CAEX.InternalElementType parent ? OpcUaPlugin.ElementPath(parent) : OpcUaPlugin.ElementPath(r.Element!))
            .Select(g => (Path: g.Key, Count: g.Count())).ToList();
        if (groups.Count == 0) return "";
        var lines = groups.Take(8).Select(g => $"{g.Path}: {g.Count}").ToList();
        if (groups.Count > 8) lines.Add(L.T("and {0} more", groups.Count - 8));
        return Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    /// <summary>What the footer says once written: how many written, refused and not attempted, and why it stopped.</summary>
    internal static string Done(ModelValueStop stopped, int written, int refused, int notAttempted, string? problem = null, int unanswered = 0) => stopped switch
    {
        ModelValueStop.ConnectionLost when problem == ModelValues.NoAnswer =>
            L.T("Stopped: the server gave no answer. Wrote {0} value(s) into the plant, {1} refused, {2} without an answer, {3} not sent.",
                written, refused, unanswered, notAttempted),
        ModelValueStop.ConnectionLost => L.T("Stopped: the connection to the server was lost. Wrote {0} value(s) into the plant, {1} refused, {2} without an answer, {3} not sent.",
            written, refused, unanswered, notAttempted),
        ModelValueStop.None when notAttempted == 0 => L.T("Wrote {0} value(s) into the plant, {1} refused.", written, refused),
        ModelValueStop.Refused => L.T("Stopped at the first refusal: wrote {0} value(s) into the plant, {1} refused, {2} not attempted.", written, refused, notAttempted),
        ModelValueStop.LogUnavailable => L.T("Stopped: the write log cannot be written ({3}). Wrote {0} value(s) into the plant, {1} refused, {2} not attempted.", written, refused, notAttempted, problem ?? ""),
        ModelValueStop.Locked => L.T("Stopped: writing is locked by your administrator (policy.json). Wrote {0} value(s) into the plant, {1} refused, {2} not attempted.", written, refused, notAttempted),
        _ => L.T("Stopped: wrote {0} value(s) into the plant, {1} refused, {2} not attempted.", written, refused, notAttempted),
    };

    private bool Ask(string question) =>
        DialogKit.Confirm(this, "", DialogKit.Danger, L.T("Write into the plant"), question + " " + L.T("A PLC may act on each value at once."),
            L.T("Write"), risky: true);

    private static (object, OpcUaAml.Addressing.UaNodeAddress) Key(ModelValueRow row) => ((object?)row.Element?.Node ?? row.What, row.Address);

    private void Show(IEnumerable<ModelValueItem> items)
    {
        foreach (var i in _items) i.PropertyChanged -= ItemChanged;
        _items = items.ToList();
        foreach (var i in _items) i.PropertyChanged += ItemChanged;
        _table.ItemsSource = _items;
        Summarize();
    }

    // Ticked again after writing: a new round, counted anew (cleanup 2026-12-01); the rows keep their results.
    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        _done = null;
        Summarize();
    }

    private void Summarize()
    {
        var ticked = _items.Count(i => i.Write);
        Summary.Text = _done ?? L.T("{0} of {1} will be written. A PLC may act on it at once.", ticked, _items.Count);
        WriteButton.Content = L.T("Write {0} value(s)", ticked);
        WriteButton.IsEnabled = ticked > 0;
    }

    private static DataTemplate Check()
    {
        var box = new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(ModelValueItem.Write)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        box.SetBinding(IsEnabledProperty, new Binding(nameof(ModelValueItem.CanWrite)));
        box.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(ModelValueItem.ElementPath)));
        return new DataTemplate { VisualTree = box };
    }
}
