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

/// <summary>What writing gave: the rows compared again, and the server's answer for each row written.</summary>
public sealed record ModelValuesWritten(IReadOnlyList<ModelValueRow> Rows, IReadOnlyList<(ModelValueRow Row, UaWriteResult Result)> Results);

/// <summary>A row of the table: a value of the model, whether it is written, and what to say about it.</summary>
public sealed class ModelValueItem : INotifyPropertyChanged
{
    private bool _write;

    public ModelValueItem(ModelValueRow row, string? note = null)
    {
        Row = row;
        // A plant value that could not be read is no difference seen: it can be ticked, it is not ticked.
        _write = row.State == ModelValueState.Differs && row.PlantText != null;
        Note = note ?? ModelValueTexts.Note(row);
    }

    public ModelValueRow Row { get; }
    public string ElementPath => Row.Element != null ? OpcUaPlugin.ElementPath(Row.Element) : Row.What;
    public string VariablePath => Row.VariablePath ?? Row.Address.ToString();
    public string ModelText => Row.ModelText ?? "";
    public string PlantText => Row.PlantText ?? "";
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
    public static string Note(ModelValueRow row) => row.State switch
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
        result.Good ? L.T("written") : L.T("refused: {0}", result.Status switch
        {
            "BadNotWritable" or "BadUserAccessDenied" => L.T("the server does not let it be written"),
            "BadTypeMismatch" => L.T("the server does not take a value of this type"),
            "BadOutOfRange" => L.T("the value is out of the range the server takes"),
            var other => other,
        });
}

/// <summary>The dialog of Write model values to the plant….</summary>
public sealed class ModelValuesWindow : Window
{
    private readonly Func<IReadOnlyList<ModelValueRow>, Task<ModelValuesWritten>> _write;
    private readonly ListView _table = new();
    private List<ModelValueItem> _items = [];
    private string? _done;
    private bool _writing;

    internal TextBlock Summary { get; } = DialogKit.Message();
    internal Button WriteButton { get; } = DialogKit.Action(L.T("Write"), primary: true);
    internal Button CloseButton { get; } = DialogKit.Action(L.T("Cancel"), cancel: true);
    internal IReadOnlyList<ModelValueItem> Items => _items;

    /// <summary>The server's answers once written, for the status line.</summary>
    public int Written { get; private set; }
    public int Refused { get; private set; }

    public ModelValuesWindow(IReadOnlyList<ModelValueRow> rows, string server, string scope,
        Func<IReadOnlyList<ModelValueRow>, Task<ModelValuesWritten>> write)
    {
        _write = write;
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
        grid.Columns.Add(new GridViewColumn { Header = L.T("Note"), Width = 200, DisplayMemberBinding = new Binding(nameof(ModelValueItem.Note)) });
        _table.View = grid;
        AutomationProperties.SetName(_table, L.T("Values of the model and of the plant"));

        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        body.Children.Add(_table);

        WriteButton.Click += async (_, _) => await WriteAsync();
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
        WriteButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        ModelValuesWritten written;
        _writing = true;
        try { written = await _write(chosen); }
        catch (Exception ex)
        {
            DialogKit.ShowError(Summary, L.T("Writing failed: {0}", ex.Message));
            CloseButton.IsEnabled = true;
            WriteButton.IsEnabled = true;
            return;
        }
        finally { _writing = false; }
        Written = written.Results.Count(r => r.Result.Good);
        Refused = written.Results.Count - Written;
        // One element may hold two bindings to one variable (a NodeId and a BPR DataVariable): both rows, one key.
        var results = written.Results.GroupBy(r => Key(r.Row)).ToDictionary(g => g.Key, g => g.First().Result);
        _done = L.T("Wrote {0} value(s) into the plant, {1} refused.", Written, Refused);
        Show(written.Rows.Select(r => results.TryGetValue(Key(r), out var result)
            ? new ModelValueItem(r, ModelValueTexts.Result(result)) { Write = false }
            : new ModelValueItem(r) { Write = false }));
        CloseButton.Content = L.T("Close");
        CloseButton.IsEnabled = true;
        DialogKit.Announce(Summary);
    }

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
