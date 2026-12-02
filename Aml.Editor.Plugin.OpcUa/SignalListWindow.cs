// Bind from signal list…: the rows of a spreadsheet beside what each finds in
// the model and on the server (OpcUaAml.Binding.SignalList). The sheet and the
// two columns are guessed and can be chosen; a row that names several elements
// or variables offers them to choose. Ticked rows are bound when accepted.

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Binding;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>A row of the table: a row of the list, whether it is bound, and the choice among several.</summary>
public sealed class SignalListItem : INotifyPropertyChanged
{
    private bool _bind;
    private readonly Action<SignalListItem> _chosen;

    internal SignalListItem(SignalRow row, Action<SignalListItem> chosen, bool? bind = null)
    {
        Row = row;
        _chosen = chosen;
        _bind = row.Bindable && (bind ?? row.Bind);
    }

    public SignalRow Row { get; }
    public int Line => Row.Line;
    public bool CanBind => Row.Bindable;

    public bool Bind
    {
        get => _bind && CanBind;
        set
        {
            if (value == _bind) return;
            _bind = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Bind)));
        }
    }

    public string ElementText => Row.Element is { } e ? OpcUaPlugin.ElementPath(e) : Row.ElementText;
    public string VariableText => Row.Variable is { } v ? (v.PathText.Length > 0 ? v.PathText : v.Address.ToString()) : Row.VariableText;

    /// <summary>The elements to choose among, for a row that names several.</summary>
    public IReadOnlyList<string> ElementChoices => Row.Elements.Count > 1 ? Row.Elements.Select(OpcUaPlugin.ElementPath).ToList() : [];
    public IReadOnlyList<string> VariableChoices => Row.Variables.Count > 1 ? Row.Variables.Select(v => v.PathText).ToList() : [];
    public Visibility ElementChoiceShown => ElementChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ElementTextShown => ElementChoices.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility VariableChoiceShown => VariableChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VariableTextShown => VariableChoices.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>The element chosen among several, by its place in <see cref="ElementChoices"/>; -1 for none yet.</summary>
    public int ElementChoice
    {
        get => Row.Element is { } e ? IndexOf(Row.Elements, x => x.Node == e.Node) : -1;
        set { if (value >= 0 && value < Row.Elements.Count && value != ElementChoice) { ChosenElement = value; _chosen(this); } }
    }

    public int VariableChoice
    {
        get => Row.Variable is { } v ? IndexOf(Row.Variables, x => x.Address == v.Address) : -1;
        set { if (value >= 0 && value < Row.Variables.Count && value != VariableChoice) { ChosenVariable = value; _chosen(this); } }
    }

    internal int? ChosenElement { get; private set; }
    internal int? ChosenVariable { get; private set; }

    public string Note => SignalListTexts.Note(Row.State);

    public event PropertyChangedEventHandler? PropertyChanged;

    private static int IndexOf<T>(IReadOnlyList<T> list, Func<T, bool> match)
    {
        for (var i = 0; i < list.Count; i++) if (match(list[i])) return i;
        return -1;
    }

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{Line}: {ElementText}, {VariableText}, {Note}";
}

/// <summary>What the table says about a row, in the user's language.</summary>
public static class SignalListTexts
{
    public static string Note(SignalRowState state) => state switch
    {
        SignalRowState.Found => L.T("found"),
        SignalRowState.BoundAlready => L.T("bound so already"),
        SignalRowState.BoundElsewhere => L.T("bound to another variable or server; ticked, it is bound to this one"),
        SignalRowState.ElementMissing => L.T("no such element in the model"),
        SignalRowState.ElementAmbiguous => L.T("several elements: choose one"),
        SignalRowState.VariableMissing => L.T("no such variable on the server"),
        SignalRowState.VariableAmbiguous => L.T("several variables: choose one"),
        SignalRowState.Twice => L.T("a row above binds this element"),
        SignalRowState.BoundOtherwise => L.T("bound another way already (aml-opcua-variable or a BPR DataVariable)"),
        _ => L.T("skipped"),
    };
}

/// <summary>The dialog of Bind from signal list….</summary>
public sealed class SignalListWindow : Window
{
    private readonly SignalWorkbook _book;
    private readonly Func<SignalTable, SignalColumns, IReadOnlyList<SignalRow>> _propose;
    private readonly Func<IReadOnlyList<SignalRow>, IReadOnlyList<SignalRow>> _judge;
    private readonly ListView _table = new();
    private List<SignalListItem> _items = [];
    private SignalColumns _columns = new(-1, 0, 1);
    private bool _filling;

    internal ComboBox SheetBox { get; } = new() { MinWidth = 140, Margin = new Thickness(4, 0, 16, 0) };
    internal ComboBox ElementColumn { get; } = new() { MinWidth = 180, Margin = new Thickness(4, 0, 16, 0) };
    internal ComboBox VariableColumn { get; } = new() { MinWidth = 180, Margin = new Thickness(4, 0, 0, 0) };
    internal TextBlock Summary { get; } = DialogKit.Message();
    internal Button BindButton { get; } = DialogKit.Action(L.T("Bind"), primary: true);
    internal Button CancelButton { get; } = DialogKit.Action(L.T("Cancel"), cancel: true);
    internal IReadOnlyList<SignalListItem> Items => _items;

    /// <summary>The rows as they stand, with the ticks; read after the dialog was accepted.</summary>
    public IReadOnlyList<SignalRow> Rows => _items.Select(i => i.Row with { Bind = i.Bind }).ToList();

    /// <summary>The sheet and the columns chosen, to be remembered.</summary>
    public SignalTable Sheet => _book.Sheets[Math.Max(0, SheetBox.SelectedIndex)];
    public SignalColumns Columns => _columns;

    /// <summary>Whether the person chose Bind.</summary>
    public bool Accepted { get; private set; }

    public SignalListWindow(SignalWorkbook book, string file, string server, string scope,
        Func<SignalTable, SignalColumns, IReadOnlyList<SignalRow>> propose, Func<SignalTable, SignalColumns>? columns = null,
        Func<IReadOnlyList<SignalRow>, IReadOnlyList<SignalRow>>? judge = null, string? note = null)
    {
        _book = book;
        _propose = propose;
        _judge = judge ?? (rows => SignalList.Judge(rows));
        Width = 1050;
        Height = 600;
        ResizeMode = ResizeMode.CanResizeWithGrip;

        var top = new TextBlock
        {
            Text = L.T("File") + ": " + file + "    " + L.T("Server") + ": " + server + "    " + L.T("Variables") + ": " + scope
                + (note == null ? "" : Environment.NewLine + note),
            Foreground = DialogKit.Muted, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap,
        };
        var choose = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        if (book.Sheets.Count > 1)
        {
            choose.Children.Add(new TextBlock { Text = L.T("Sheet"), VerticalAlignment = VerticalAlignment.Center });
            choose.Children.Add(SheetBox);
        }
        choose.Children.Add(new TextBlock { Text = L.T("Element column"), VerticalAlignment = VerticalAlignment.Center });
        choose.Children.Add(ElementColumn);
        choose.Children.Add(new TextBlock { Text = L.T("Variable column"), VerticalAlignment = VerticalAlignment.Center });
        choose.Children.Add(VariableColumn);
        AutomationProperties.SetName(SheetBox, L.T("Sheet"));
        AutomationProperties.SetName(ElementColumn, L.T("Element column"));
        AutomationProperties.SetName(VariableColumn, L.T("Variable column"));

        var grid = new GridView();
        grid.Columns.Add(new GridViewColumn { Header = L.T("Bind"), Width = 56, CellTemplate = Check() });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Row"), Width = 50, DisplayMemberBinding = new Binding(nameof(SignalListItem.Line)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Element in the model"), Width = 300, CellTemplate = Choice(nameof(SignalListItem.ElementText),
            nameof(SignalListItem.ElementTextShown), nameof(SignalListItem.ElementChoices), nameof(SignalListItem.ElementChoice), nameof(SignalListItem.ElementChoiceShown)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Variable on the server"), Width = 300, CellTemplate = Choice(nameof(SignalListItem.VariableText),
            nameof(SignalListItem.VariableTextShown), nameof(SignalListItem.VariableChoices), nameof(SignalListItem.VariableChoice), nameof(SignalListItem.VariableChoiceShown)) });
        grid.Columns.Add(new GridViewColumn { Header = L.T("Note"), Width = 260, DisplayMemberBinding = new Binding(nameof(SignalListItem.Note)) });
        _table.View = grid;
        AutomationProperties.SetName(_table, L.T("Rows of the signal list"));

        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(choose, Dock.Top);
        body.Children.Add(top);
        body.Children.Add(choose);
        body.Children.Add(_table);

        foreach (var sheet in book.Sheets) SheetBox.Items.Add(sheet.Name);
        SheetBox.SelectionChanged += (_, _) => { if (!_filling) FillColumns(columns); };
        ElementColumn.SelectionChanged += (_, _) => ColumnsChosen();
        VariableColumn.SelectionChanged += (_, _) => ColumnsChosen();
        BindButton.Click += (_, _) => Accept();
        DialogKit.Frame(this, "", DialogKit.Relate, L.T("Bind from signal list"),
            L.T("Each row of the list beside the element and the variable it names. Ticked rows are bound; the rows found are ticked."),
            body, Summary, BindButton, CancelButton);
        _filling = true;
        SheetBox.SelectedIndex = 0;
        _filling = false;
        FillColumns(columns);
    }

    /// <summary>Bind: the dialog closes with the ticked rows.</summary>
    internal void Accept()
    {
        if (!_items.Any(i => i.Bind)) return;
        Accepted = true;
        try { DialogResult = true; }
        // Not shown as a dialog (tests).
        catch (InvalidOperationException) { }
    }

    /// <summary>The columns of the sheet as "A: heading", the guessed or remembered ones chosen.</summary>
    private void FillColumns(Func<SignalTable, SignalColumns>? columns)
    {
        var table = Sheet;
        var guessed = columns?.Invoke(table) ?? SignalList.Guess(table);
        var heading = guessed.Header >= 0 && guessed.Header < table.Rows.Count ? table.Rows[guessed.Header] : [];
        var names = Enumerable.Range(0, Math.Max(2, table.Columns))
            .Select(i => SignalTable.Cell(heading, i) is { Length: > 0 } h ? $"{Letter(i)}: {h}" : Letter(i)).ToList();
        _filling = true;
        ElementColumn.ItemsSource = names;
        VariableColumn.ItemsSource = names;
        ElementColumn.SelectedIndex = guessed.Element;
        VariableColumn.SelectedIndex = guessed.Variable;
        _filling = false;
        _columns = guessed;
        Propose();
    }

    private void ColumnsChosen()
    {
        if (_filling || ElementColumn.SelectedIndex < 0 || VariableColumn.SelectedIndex < 0) return;
        _columns = _columns with { Element = ElementColumn.SelectedIndex, Variable = VariableColumn.SelectedIndex };
        Propose();
    }

    private void Propose() => Show(_propose(Sheet, _columns).Select(r => new SignalListItem(r, Chosen)));

    /// <summary>A choice among several: every row judged again (a row above may now bind the same element), the ticks kept where the state stays.</summary>
    private void Chosen(SignalListItem item)
    {
        var rows = _items.Select(i =>
        {
            var row = i.Row;
            if (i.ChosenElement is { } e) row = row with { Element = row.Elements[e] };
            if (i.ChosenVariable is { } v) row = row with { Variable = row.Variables[v] };
            return row;
        }).ToList();
        var judged = _judge(rows);
        var before = _items;
        Show(judged.Select((r, k) => new SignalListItem(r, Chosen,
            before[k].Row.State == r.State && before[k] != item ? before[k].Bind : null)));
    }

    private void Show(IEnumerable<SignalListItem> items)
    {
        foreach (var i in _items) i.PropertyChanged -= ItemChanged;
        _items = items.ToList();
        foreach (var i in _items) i.PropertyChanged += ItemChanged;
        _table.ItemsSource = _items;
        Summarize();
    }

    private void ItemChanged(object? sender, PropertyChangedEventArgs e) => Summarize();

    private void Summarize()
    {
        var ticked = _items.Count(i => i.Bind);
        var found = _items.Count(i => i.Row.State == SignalRowState.Found);
        Summary.Text = L.T("{0} of {1} row(s) will be bound; {2} found, {3} bound so already.", ticked, _items.Count, found,
            _items.Count(i => i.Row.State == SignalRowState.BoundAlready));
        BindButton.Content = L.T("Bind {0} value(s)", ticked);
        BindButton.IsEnabled = ticked > 0;
    }

    private static string Letter(int column)
    {
        var s = "";
        for (var n = column + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s;
        return s;
    }

    private static DataTemplate Check()
    {
        var box = new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(SignalListItem.Bind)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        box.SetBinding(IsEnabledProperty, new Binding(nameof(SignalListItem.CanBind)));
        box.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(SignalListItem.ElementText)));
        return new DataTemplate { VisualTree = box };
    }

    /// <summary>The text of a row, or a choice among several where it names several.</summary>
    private static DataTemplate Choice(string text, string textShown, string choices, string choice, string choiceShown)
    {
        var panel = new FrameworkElementFactory(typeof(Grid));
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new Binding(text));
        label.SetBinding(ToolTipProperty, new Binding(text));
        label.SetBinding(VisibilityProperty, new Binding(textShown));
        var combo = new FrameworkElementFactory(typeof(ComboBox));
        combo.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(choices));
        combo.SetBinding(Selector.SelectedIndexProperty, new Binding(choice) { Mode = BindingMode.TwoWay });
        combo.SetBinding(VisibilityProperty, new Binding(choiceShown));
        combo.SetValue(MinWidthProperty, 240.0);
        combo.SetBinding(AutomationProperties.NameProperty, new Binding(text));
        panel.AppendChild(label);
        panel.AppendChild(combo);
        return new DataTemplate { VisualTree = panel };
    }
}
