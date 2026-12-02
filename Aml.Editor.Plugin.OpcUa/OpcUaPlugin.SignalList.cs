// Bind from signal list… and Save bindings as table… (More ▾, with Bind model):
// a spreadsheet's rows bound to the variables they name, and the document's
// bindings written as a table that comes back the same way.

using System.IO;
using System.Windows;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Microsoft.Win32;
using OpcUaAml.Binding;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>
    /// The filter of a dialog saving CSV for the spreadsheet on this computer: it names the list separator the file gets,
    /// that of Windows' regional format (cleanup 2026-12-01; "semicolons" was wrong in English, US).
    /// </summary>
    internal static string CsvFilter(System.Globalization.CultureInfo culture)
    {
        var separator = string.IsNullOrEmpty(culture.TextInfo.ListSeparator) ? ";" : culture.TextInfo.ListSeparator;
        // A '|' breaks the filter, a blank cannot be seen: then the plain filter (review 2026-12-01, R6).
        return separator.Contains('|') || string.IsNullOrWhiteSpace(separator) ? "CSV (*.csv)|*.csv" : L.T("CSV, separated by {0} (*.csv)|*.csv", separator);
    }

    /// <summary>Picks the signal list; tests give a path without a dialog.</summary>
    internal Func<string?>? ChooseSignalList { get; set; }

    /// <summary>Shows the dialog of Bind from signal list…; tests answer it without a window.</summary>
    internal Func<SignalListWindow, Task>? ShowSignalList { get; set; }

    /// <summary>Picks where the table of bindings goes; tests give a path without a dialog.</summary>
    internal Func<string?>? ChooseBindingTable { get; set; }

    private async void BindListButton_Click(object sender, RoutedEventArgs e) => await BindSignalListAsync();

    private async void SaveBindingsButton_Click(object sender, RoutedEventArgs e) => await SaveBindingTableAsync();

    /// <summary>
    /// Bind from signal list…: a CSV or xlsx read, the variables below the selected object
    /// (the whole server without one) read, and the rows ticked in the dialog bound.
    /// </summary>
    internal async Task BindSignalListAsync()
    {
        var document = _document;
        if (document == null || _busy) return;
        var client = ClientFor(L.T("Bind from signal list"));
        if (client == null) return;
        // Taken now: the file dialog leaves the selection in the tree as it is, but it may not stay so.
        var start = SelectedNodeOf(client) is { NodeClass: "Object" } node ? node : null;
        var path = ChooseSignalList != null ? ChooseSignalList() : AskSignalList();
        if (path == null) return;
        SignalWorkbook book;
        try { book = SignalWorkbook.Read(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            PluginLog.Warn($"Reading the signal list {path} failed: {ex.Message}");
            SetStatus(L.T("The signal list cannot be read: {0}", ex.Message));
            return;
        }
        if (book.Sheets.All(s => s.Rows.Count == 0))
        {
            SetStatus(L.T("The signal list '{0}' is empty.", Path.GetFileName(path)));
            return;
        }

        SetBusy(true, start == null ? L.T("Reading the server's variables …") : L.T("Reading the variables below {0} …", start.DisplayName));
        var token = BeginCancellable();
        IReadOnlyList<ServerVariable> variables;
        IReadOnlyDictionary<System.Xml.Linq.XElement, OpcUaAml.Addressing.UaNodeAddress> resolved;
        string? note = null;
        try
        {
            var found = await ServerVariables.CollectAsync(client, start?.Address, ct: token);
            // Their paths begin below the object selected; a list names them from the top.
            var prefix = start == null ? [] : (await client.PathAsync(start.Address, token)).Skip(1).Select(p => p.BrowseName).ToList();
            variables = SignalList.Rooted(found.Variables, prefix);
            if (found.Truncated) note = L.T("The search stopped after {0} variables; select a part of the server to narrow it.", found.Variables.Count);
            else if (found.Unbrowsed > 0) note = L.T("{0} node(s) of the server could not be browsed; what is below them is missing.", found.Unbrowsed);
            if (note != null) PluginLog.Warn($"Bind from signal list: {note}");
            // Values bound by a browse path or an alias: the server says which variables they take.
            resolved = await ModelBinder.ResolveIndirectAsync(document, client, token);
            // NodeIds the list names beyond the search: the server says whether it has them.
            variables = [.. variables, .. await SignalList.CompleteAsync(book, variables, client, token)];
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            SetStatus(L.T("Reading the server's variables cancelled."));
            return;
        }
        catch (Exception ex)
        {
            PluginLog.Error("Reading the server's variables failed", ex);
            SetStatus(L.T("Reading the server's variables failed: {0}", ex.Message));
            return;
        }
        finally
        {
            EndCancellable();
            SetBusy(false, null);
        }
        if (_released || !ReferenceEquals(_document, document) || !Connected(client)) return;

        var file = Path.GetFileName(path);
        var window = new SignalListWindow(book, file, client.EndpointUrl, start?.DisplayName ?? WholeServer(client),
            (table, columns) => SignalList.Propose(document, table, columns, variables, client.NamespaceTable, resolved, client.Serves), RememberedColumns,
            rows => SignalList.Judge(rows, resolved, client.Serves), note)
        { Owner = Window.GetWindow(this) };
        await (ShowSignalList ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
        if (!window.Accepted || _released || !ReferenceEquals(_document, document)) return;
        Remember(window.Sheet, window.Columns);
        int bound;
        try { bound = SignalList.Apply(window.Rows, client.ServerUri); }
        catch (Exception ex)
        {
            PluginLog.Error("Binding from the signal list failed", ex);
            SetStatus(L.T("Binding from the signal list failed: {0}", ex.Message));
            return;
        }
        foreach (var r in window.Rows.Where(r => r.Bind && r.Bindable))
            PluginLog.Info($"Bound {r.Variable!.Address} to '{ElementPath(r.Element!)}' (row {r.Line} of {file}).");
        RefreshBound();
        SetStatus(L.T("Bound {0} value(s) from '{1}'.", bound, file) + L.T(" Press Ctrl+S to save."));
        UpdateServerState();
    }

    private string? AskSignalList()
    {
        var dialog = new OpenFileDialog
        {
            Title = L.T("Bind from signal list"),
            Filter = L.T("Signal lists (*.xlsx, *.csv)|*.xlsx;*.xlsm;*.csv;*.txt|All files (*.*)|*.*"),
        };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    /// <summary>
    /// The columns chosen last, where this sheet's heading names them again (by their
    /// heading), or where it has none (by their place); otherwise those guessed.
    /// </summary>
    internal SignalColumns RememberedColumns(SignalTable table)
    {
        var guessed = SignalList.Guess(table);
        string? element = _settings.SignalListElement, variable = _settings.SignalListVariable;
        if (element == null || variable == null) return guessed;
        if (guessed.Header >= 0)
        {
            var heading = table.Rows[guessed.Header];
            int Find(string h) => heading.Select((c, i) => (c, i)).Where(x => x.c.Trim() == h).Select(x => x.i).DefaultIfEmpty(-1).First();
            var (e, v) = (Find(element), Find(variable));
            return e >= 0 && v >= 0 && e != v ? guessed with { Element = e, Variable = v } : guessed;
        }
        return element.StartsWith('#') && variable.StartsWith('#') && int.TryParse(element[1..], out var ei) && int.TryParse(variable[1..], out var vi)
            ? guessed with { Element = ei, Variable = vi } : guessed;
    }

    /// <summary>For tests: the columns of the last list forgotten.</summary>
    internal void ForgetSignalListColumns()
    {
        _settings.SignalListElement = _settings.SignalListVariable = null;
        _settings.Save();
    }

    private void Remember(SignalTable table, SignalColumns columns)
    {
        var heading = columns.Header >= 0 && columns.Header < table.Rows.Count ? table.Rows[columns.Header] : null;
        string Name(int column) => heading != null && SignalTable.Cell(heading, column).Trim() is { Length: > 0 } h ? h : "#" + column;
        _settings.SignalListElement = Name(columns.Element);
        _settings.SignalListVariable = Name(columns.Variable);
        _settings.Save();
    }

    /// <summary>Save bindings as table…: the bindings to this server as CSV, to open in a spreadsheet and read back.</summary>
    internal async Task SaveBindingTableAsync()
    {
        var document = _document;
        if (document == null || _busy) return;
        var client = ClientFor(L.T("Save bindings as table"));
        if (client == null) return;
        string csv;
        SetBusy(true, L.T("Reading the bindings …"));
        try { csv = await BindingTable.ToCsvAsync(document, client); }
        catch (Exception ex)
        {
            PluginLog.Error("Reading the bindings failed", ex);
            SetStatus(L.T("Reading the bindings failed: {0}", ex.Message));
            return;
        }
        finally { SetBusy(false, null); }
        var count = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length - 1;
        if (count == 0)
        {
            SetStatus(NothingBoundTo(client));
            return;
        }
        var path = ChooseBindingTable != null ? ChooseBindingTable() : AskBindingTable();
        if (path == null) return;
        try
        {
            File.WriteAllText(path, csv, new System.Text.UTF8Encoding(true));
            var text = L.T("Saved {0} binding(s) to {1}.", count, path);
            PluginLog.Info(text);
            SetStatus(text);
        }
        catch (Exception ex)
        {
            PluginLog.Error($"Saving the bindings to {path} failed", ex);
            SetStatus(L.T("Saving the bindings failed: {0}", ex.Message));
        }
    }

    private string? AskBindingTable()
    {
        var dialog = new SaveFileDialog
        {
            Title = L.T("Save bindings as table"),
            Filter = CsvFilter(System.Globalization.CultureInfo.CurrentCulture),
            FileName = $"bindings-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
        };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }
}
