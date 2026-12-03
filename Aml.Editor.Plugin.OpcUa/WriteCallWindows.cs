// Write value… and Call method…: what to type for a variable or each argument
// of a method, checked before anything goes to the server, and the server's
// answer. Both act on a running plant, so both say so and ask once.

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

/// <summary>Values typed by the user: what to type, and what was wrong, in the user's language.</summary>
public static class ValueTexts
{
    public static string Describe(ValueEntryException ex)
    {
        var text = ex.Problem switch
        {
            ValueProblem.NotBoolean => L.T("'{0}' is not a Boolean: write true or false.", ex.Text),
            ValueProblem.NotWholeNumber => L.T("'{0}' is not a whole number.", ex.Text),
            ValueProblem.OutOfRange => L.T("'{0}' is out of range: a {1} is {2}.", ex.Text, ex.Type,
                ex.Min != null && ex.Max != null ? L.T("{0} to {1}", ex.Min, ex.Max) : ex.Range ?? ""),
            ValueProblem.NotNumber => L.T("'{0}' is not a number: write 1.5, for instance.", ex.Text),
            ValueProblem.NotTime => L.T("'{0}' is not a time: write 2026-11-24T10:00:00Z, for instance.", ex.Text),
            ValueProblem.NotGuid => L.T("'{0}' is not a GUID.", ex.Text),
            ValueProblem.NotBase64 => L.T("'{0}' is not Base64.", ex.Text),
            ValueProblem.Matrix => L.T("Values with {0} dimensions cannot be typed in.", ex.Range ?? ""),
            ValueProblem.OpenQuote => L.T("'{0}': a quote is not closed.", ex.Text),
            ValueProblem.Structure => L.T("A structure cannot be written as a whole: write its fields one by one, where the server has them as variables of their own."),
            _ => L.T("Values of the type {0} cannot be typed in.", ex.Type),
        };
        return ex.Argument != null ? ex.Argument + ": " + text : text;
    }

    /// <summary>What to type for a value of the built-in type and value rank.</summary>
    public static string Hint(string type, int valueRank)
    {
        var array = valueRank is 0 or 1;
        return type switch
        {
            "Boolean" => array ? L.T("true or false, separated by spaces") : L.T("true or false"),
            "SByte" or "Byte" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64" =>
                array ? L.T("whole numbers, separated by spaces") : L.T("a whole number"),
            "Float" or "Double" => array ? L.T("numbers, separated by spaces, such as 1.5 2") : L.T("a number, such as 1.5"),
            "Enumeration" => array ? L.T("numbers of values, separated by spaces") : L.T("the number of a value"),
            "String" or "LocalizedText" => array ? L.T("texts separated by spaces; a text with spaces in quotes") : L.T("any text"),
            "DateTime" => L.T("a time, such as 2026-11-24T10:00:00Z"),
            "Guid" => L.T("a GUID"),
            "ByteString" => L.T("Base64"),
            _ => L.T("a value of this type cannot be typed in"),
        };
    }
}

/// <summary>The ranges a value may lie in, in the user's language.</summary>
public static class WriteRangeTexts
{
    private static string Number(double? d) => d?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private static string Unit(string? unit) => unit is { Length: > 0 } ? " " + unit : "";

    /// <summary>A range of the server: "0 to 3000 1/min".</summary>
    public static string Range(UaRange range, string? unit) => L.T("{0} to {1}", Number(range.Low), Number(range.High)) + Unit(unit);

    /// <summary>A limit of the model in the unit of its own attribute, never the server's (review 2026-12-02): "Allowed speed: at most 2000 1/min".</summary>
    public static string Limit(Limit limit) =>
        $"{limit.Name}: {OpcUaPlugin.RuleText(limit)}" + (limit.Kind == LimitKind.Allowed ? "" : Unit(limit.Unit));

    /// <summary>A range a value lies outside: "the EURange 0 to 3000 1/min".</summary>
    public static string Describe(RangeViolation outside) => outside.Source switch
    {
        RangeSource.EURange => L.T("the EURange {0}", Range(new UaRange(outside.Low ?? 0, outside.High ?? 0), outside.Unit)),
        RangeSource.InstrumentRange => L.T("the InstrumentRange {0}", Range(new UaRange(outside.Low ?? 0, outside.High ?? 0), outside.Unit)),
        _ => outside.Limit != null ? L.T("the model's limit {0}", Limit(outside.Limit)) : L.T("the model's limit {0}", outside.Name),
    };
}

/// <summary>The dialog of Write value….</summary>
public sealed class WriteValueWindow : Window
{
    private readonly UaVariableInfo _info;
    private readonly UaValueRange _range;
    private readonly IReadOnlyList<Limit> _limits;

    public TextBox Input { get; } = new() { MinWidth = 320 };
    public TextBlock Error { get; } = DialogKit.Message();
    /// <summary>Says when the server's ranges could not be read.</summary>
    internal TextBlock RangesNote { get; } = new() { TextWrapping = TextWrapping.Wrap };

    /// <summary>For tests: answers the second question for a value outside its range; true writes.</summary>
    internal Func<string, bool>? ConfirmOutside { get; set; }

    public WriteValueWindow(string node, string address, UaVariableInfo info, string current)
        : this(node, address, info, current, UaValueRange.None, [])
    {
    }

    /// <param name="range">The EURange, InstrumentRange and unit the server states for the variable.</param>
    /// <param name="limits">The limits the model sets for it (ranges and lists of values).</param>
    public WriteValueWindow(string node, string address, UaVariableInfo info, string current, UaValueRange range, IReadOnlyList<Limit> limits,
        string? modelUnit = null, bool rangesUnknown = false)
    {
        _info = info;
        _range = range;
        _limits = limits.Where(l => l.Kind is LimitKind.Range or LimitKind.Allowed).ToList();
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Input.Text = current;
        AutomationProperties.SetName(Input, L.T("New value"));

        var body = new StackPanel();
        // What the value means and may be, before it is typed (industry round P4).
        var unit = UnitOf(range);
        var facts = new List<(string, string, bool)>
        {
            (L.T("Node"), node, false),
            (L.T("NodeId"), address, true),
            (L.T("DataType"), info.DataType == info.BuiltInType ? info.DataType : $"{info.DataType} ({info.BuiltInType})", false),
            (L.T("Value now"), current + (unit != null && current.Length > 0 ? " " + unit : ""), true),
        };
        if (range.Unit is { } shown && unit != null)
            facts.Add((L.T("Unit"), shown.Description.Length > 0 && shown.Description != unit ? $"{unit} ({shown.Description})" : unit, false));
        if (range.EURange is { Meaningful: true } eu) facts.Add(("EURange", WriteRangeTexts.Range(eu, unit), false));
        if (range.InstrumentRange is { Meaningful: true } instrument) facts.Add(("InstrumentRange", WriteRangeTexts.Range(instrument, unit), false));
        if (_limits.Count > 0) facts.Add((L.T("Limits in the model"), string.Join("; ", _limits.Select(WriteRangeTexts.Limit)), false));
        // The model's number in another unit than the plant's means another quantity (review 2026-12-02).
        if (modelUnit != null && range.Unit is { } plantUnit && !EngineeringUnit.Same(modelUnit, plantUnit))
            facts.Add((L.T("Unit in the model"), L.T("{0}, not the plant's {1}", modelUnit, unit ?? plantUnit.DisplayName), false));
        body.Children.Add(DialogKit.Facts(facts.ToArray()));
        if (rangesUnknown)
        {
            RangesNote.Text = L.T("The ranges could not be read from the server: the value is not checked against them.");
            RangesNote.Foreground = DialogKit.Danger;
            RangesNote.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(RangesNote);
        }
        body.Children.Add(DialogKit.Label(L.T("New value")));
        body.Children.Add(Input);
        body.Children.Add(new TextBlock { Text = ValueTexts.Hint(info.BuiltInType, info.ValueRank), Foreground = DialogKit.Muted, Margin = new Thickness(0, 3, 0, 0) });
        Error.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(Error);

        var write = DialogKit.Action(L.T("Write"), primary: true);
        write.Click += (_, _) => { if (TryWrite()) DialogResult = true; };
        DialogKit.Frame(this, "", DialogKit.Danger, L.T("Write a value into the server"),
            L.T("The server takes the value at once; a PLC may act on it. Write only into a plant you may change."),
            body, null, write, DialogKit.Action(L.T("Cancel"), cancel: true));
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    /// <summary>The unit's symbol, else its name; null without a unit.</summary>
    private static string? UnitOf(UaValueRange range) =>
        range.Unit is { } u ? (u.DisplayName.Length > 0 ? u.DisplayName : u.Description.Length > 0 ? u.Description : null) : null;

    /// <summary>
    /// True when the text is a value of the variable's type and inside its ranges, or the user, asked a
    /// second time, wants it written outside them.
    /// </summary>
    public bool TryWrite()
    {
        if (!Accept()) return false;
        var outside = WriteRanges.Check(ValueEntry.Parse(_info.BuiltInType, _info.ValueRank, Input.Text), _range, _limits);
        if (outside.Count == 0) return true;
        var unit = UnitOf(_range);
        var question = L.T("{0} is outside {1}. Write it anyway?", Input.Text.Trim() + (unit != null ? " " + unit : ""),
            string.Join("; ", outside.Select(WriteRangeTexts.Describe)));
        return (ConfirmOutside ?? AskOutside)(question);
    }

    private bool AskOutside(string question) =>
        DialogKit.Confirm(this, "", DialogKit.Danger, L.T("Outside the range"), question, L.T("Write anyway"), risky: true);

    /// <summary>True when the text is a value of the variable's type; otherwise says why.</summary>
    public bool Accept()
    {
        try
        {
            ValueEntry.Parse(_info.BuiltInType, _info.ValueRank, Input.Text);
            Error.Text = "";
            return true;
        }
        catch (ValueEntryException ex)
        {
            DialogKit.ShowError(Error, ValueTexts.Describe(ex));
            return false;
        }
    }
}

/// <summary>The dialog of Acknowledge…: which alarm, a warning, and a comment if the user gives one.</summary>
public sealed class AcknowledgeWindow : Window
{
    public TextBox Comment { get; } = new() { MinWidth = 320 };

    /// <param name="since">Since when the alarm is active (<see cref="EventHistory.ActiveSince"/>); null for one that is not.</param>
    public AcknowledgeWindow(EventRow row, DateTimeOffset? since)
    {
        var e = row.Event ?? throw new ArgumentException("A connection row is no alarm.", nameof(row));
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        AutomationProperties.SetName(Comment, L.T("Comment"));

        // An active alarm says since when it is active; another, when it last changed.
        var (label, time) = since is { } came ? (L.T("Since"), came) : (L.T("Last change"), row.Time);
        var body = new StackPanel();
        body.Children.Add(DialogKit.Facts(
            (L.T("Alarm"), e.Message, false),
            (L.T("Source"), e.SourceName, false),
            (label, L.T("{0}, severity {1}", time.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), e.Severity), false)));
        body.Children.Add(DialogKit.Label(L.T("Comment")));
        body.Children.Add(Comment);
        body.Children.Add(new TextBlock { Text = L.T("Optional. The server keeps it with the acknowledgement."), Foreground = DialogKit.Muted, Margin = new Thickness(0, 3, 0, 0) });

        var acknowledge = DialogKit.Action(L.T("Acknowledge"), primary: true);
        acknowledge.Click += (_, _) => { if (Accept()) DialogResult = true; };
        DialogKit.Frame(this, "", DialogKit.Danger, L.T("Acknowledge the alarm"),
            L.T("The controller gets the acknowledgement at once. Acknowledge only when you know the cause."),
            body, null, acknowledge, DialogKit.Action(L.T("Cancel"), cancel: true));
        Loaded += (_, _) => Comment.Focus();
    }

    /// <summary>The comment is optional: there is nothing to refuse.</summary>
    public bool Accept() => true;
}

/// <summary>The dialog of Call method…: a field per input argument, the server's answer below.</summary>
public sealed class CallMethodWindow : Window
{
    private readonly UaMethodInfo _info;
    private readonly string _method;
    private readonly Func<IReadOnlyList<string>, Task<UaCallResult>> _call;
    private readonly Button _go;

    public IReadOnlyList<TextBox> Inputs { get; }
    public TextBlock Result { get; } = new() { TextWrapping = TextWrapping.Wrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Margin = new Thickness(0, 10, 0, 0) };

    public CallMethodWindow(string method, string target, UaMethodInfo info, Func<IReadOnlyList<string>, Task<UaCallResult>> call)
    {
        _info = info;
        _method = method;
        _call = call;
        Width = 600;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel();
        body.Children.Add(DialogKit.Facts((L.T("Method"), method, false), (L.T("Called on"), target, false)));
        if (!info.Executable)
            body.Children.Add(new TextBlock { Text = L.T("The server says this method may not be called now."), Foreground = DialogKit.Danger, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        var inputs = new List<TextBox>();
        if (info.Inputs.Count == 0) body.Children.Add(DialogKit.Label(L.T("The method takes no arguments.")));
        foreach (var a in info.Inputs)
        {
            body.Children.Add(DialogKit.Label($"{a.Name}   ({a.DataType})"));
            var box = new TextBox { MinWidth = 320, ToolTip = a.Description.Length > 0 ? a.Description : null };
            AutomationProperties.SetName(box, a.Name);
            if (a.Description.Length > 0) AutomationProperties.SetHelpText(box, a.Description);
            body.Children.Add(box);
            body.Children.Add(new TextBlock { Text = ValueTexts.Hint(a.BuiltInType, a.ValueRank) + (a.Description.Length > 0 ? "  ·  " + a.Description : ""), Foreground = DialogKit.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            inputs.Add(box);
        }
        Inputs = inputs;
        // A name of its own would hide the answer from a screen reader: the
        // answer is the name, what it is goes into the help text.
        AutomationProperties.SetHelpText(Result, L.T("Answer of the server"));
        AutomationProperties.SetLiveSetting(Result, AutomationLiveSetting.Polite);
        body.Children.Add(Result);

        _go = DialogKit.Action(L.T("Call"), primary: true);
        _go.Click += async (_, _) => await CallAsync();
        DialogKit.Frame(this, "", DialogKit.Danger, L.T("Call a method of the server"),
            L.T("The server runs the method at once; on a PLC it may move the plant. Call only in a plant you may change."),
            body, null, _go, DialogKit.Action(L.T("Close"), cancel: true));
        Loaded += (_, _) => { if (Inputs.Count > 0) Inputs[0].Focus(); };
    }

    /// <summary>Checks the arguments, calls, and shows the answer; the dialog stays open for another call.</summary>
    public async Task CallAsync()
    {
        var texts = Inputs.Select(i => i.Text).ToList();
        for (var i = 0; i < texts.Count; i++)
        {
            try { ValueEntry.Parse(_info.Inputs[i].BuiltInType, _info.Inputs[i].ValueRank, texts[i]); }
            catch (ValueEntryException ex)
            {
                DialogKit.ShowError(Result, ValueTexts.Describe(ex.For(_info.Inputs[i].Name)));
                Announce();
                Inputs[i].Focus();
                return;
            }
        }
        _go.IsEnabled = false;
        Result.ClearValue(TextBlock.ForegroundProperty);
        Result.Text = L.T("Calling …");
        try
        {
            var answer = await _call(texts);
            var lines = new List<string> { answer.Good ? L.T("Done: {0}", answer.Status) : L.T("The server refused: {0}", answer.Status) };
            lines.AddRange(answer.Outputs.Select(o => $"{o.Name} = {o.Value}"));
            Result.Text = string.Join(Environment.NewLine, lines);
            if (!answer.Good) Result.Foreground = DialogKit.Danger;
        }
        catch (ValueEntryException ex) { DialogKit.ShowError(Result, ValueTexts.Describe(ex)); }
        // No answer: the method may have run (P4 follow-up); not "failed".
        catch (WriteOutcomeUnknownException ex) { DialogKit.ShowError(Result, OpcUaPlugin.CallUnknownText(_method, ex.Status)); }
        catch (Exception ex)
        {
            PluginLog.Error("Calling a method failed", ex);
            DialogKit.ShowError(Result, L.T("Calling failed: {0}", OpcUaPlugin.Why(ex)));
        }
        finally
        {
            _go.IsEnabled = true;
            Announce();
        }
    }

    private void Announce() => DialogKit.Announce(Result);
}
