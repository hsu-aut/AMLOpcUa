// Tutorial › Exercises (idea 24, 2026-11-28): tasks a lecturer writes as JSON files
// (docs/exercises.md), worked on freely and checked on request (OpcUaAml.Exercises). The panel
// of the tutorial shows them below the lessons; an exercise opened shows its task, a Check
// button, and per point ✓ or ✗ with the lecturer's hint. Save result… writes what to hand in.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Microsoft.Win32;
using OpcUaAml.Addressing;
using OpcUaAml.Exercises;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    private Exercise? _exercise;
    private IReadOnlyList<CheckOutcome>? _outcomes;
    private DateTime _exerciseCheckedAt;

    /// <summary>For tests: the exercise file to open; null cancels.</summary>
    internal Func<string?>? ChooseExerciseFile { get; set; }

    /// <summary>For tests: where the result goes; null cancels.</summary>
    internal Func<string?>? ChooseExerciseReport { get; set; }

    /// <summary>How the exercise open came out at its last check; null before one.</summary>
    internal IReadOnlyList<CheckOutcome>? ExerciseOutcomes => _outcomes;

    private static string ExercisesFolder =>
        Path.Combine(Path.GetDirectoryName(typeof(OpcUaPlugin).Assembly.Location) ?? AppContext.BaseDirectory, "examples", "exercises");

    private static string ExerciseLanguage => L.German ? "de" : "en";

    /// <summary>The exercises the plugin brings, in its language; a file that cannot be read is left out and logged.</summary>
    internal IReadOnlyList<Exercise> BuiltInExercises()
    {
        if (!Directory.Exists(ExercisesFolder)) return [];
        var list = new List<Exercise>();
        foreach (var file in Directory.GetFiles(ExercisesFolder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            try { list.Add(ExerciseFile.Load(file, ExerciseLanguage)); }
            catch (Exception ex) when (ex is ExerciseFormatException or IOException or UnauthorizedAccessException)
            {
                PluginLog.Error($"The exercise {file} cannot be used", ex);
            }
        }
        return list;
    }

    /// <summary>Opens the tutorial at its list of lessons and exercises.</summary>
    internal void ShowTutorial()
    {
        _lesson = null;
        _exercise = null;
        _tourTimer?.Stop();
        TourPanel.Visibility = Visibility.Visible;
        ShowTour();
    }

    internal void OpenExercise(Exercise exercise)
    {
        _lesson = null;
        _tourTimer?.Stop();
        _exercise = exercise;
        _outcomes = null;
        TourPanel.Visibility = Visibility.Visible;
        PluginLog.Info($"Exercise opened: {exercise.Title} ({exercise.Source}).");
        ShowTour();
    }

    internal Task OpenExerciseFileAsync()
    {
        string? path;
        if (ChooseExerciseFile != null) path = ChooseExerciseFile();
        else
        {
            var dialog = new OpenFileDialog { Title = L.T("Open an exercise"), Filter = L.T("Exercise (*.json)|*.json") };
            path = dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }
        if (path == null) return Task.CompletedTask;
        try
        {
            OpenExercise(ExerciseFile.Load(path, ExerciseLanguage));
        }
        catch (Exception ex) when (ex is ExerciseFormatException or IOException or UnauthorizedAccessException)
        {
            PluginLog.Error($"The exercise {path} cannot be used", ex);
            SetStatus(L.T("{0} is no exercise the plugin can use: {1}", Path.GetFileName(path), ex.Message));
        }
        return Task.CompletedTask;
    }

    /// <summary>Checks the exercise open in the document, and in the plant over the servers connected.</summary>
    internal async Task CheckExerciseAsync()
    {
        if (_exercise is not { } exercise) return;
        if (_document == null)
        {
            SetStatus(L.T("Open a document to check the exercise in."));
            return;
        }
        Func<UaNodeAddress, CancellationToken, Task<object?>>? read = _connections.Count == 0 ? null : ReadPlantAsync;
        _outcomes = await ExerciseChecker.CheckAsync(exercise, _document, read);
        _exerciseCheckedAt = DateTime.UtcNow;
        var met = _outcomes.Count(o => o.Passed);
        PluginLog.Info($"Exercise '{exercise.Title}' checked: {met} of {_outcomes.Count} point(s) met.");
        foreach (var o in _outcomes) PluginLog.Info($"  {(o.Passed ? "met" : "not met")}: {o.Check.Text}{(o.Detail != null ? $" ({o.Detail})" : "")}");
        SetStatus(L.T("Exercise checked: {0} of {1} point(s) met.", met, _outcomes.Count));
        ShowTour();
    }

    /// <summary>Reads a bound variable from the server it names, or from the one in front when it names none known.</summary>
    private async Task<object?> ReadPlantAsync(UaNodeAddress address, CancellationToken ct)
    {
        var client = _connections.FirstOrDefault(c => address.ServerUri != null && c.Client.ServerUri != null
                         && OwnApplicationUris.Same(c.Client.ServerUri, address.ServerUri))?.Client
                     ?? _client ?? _connections[0].Client;
        var result = await client.ReadAsync(address, ct);
        if (!result.Good) throw new InvalidOperationException(result.Status);
        return result.Value;
    }

    internal void SaveExerciseResult()
    {
        if (_exercise is not { } exercise || _outcomes is not { } outcomes) return;
        string? path;
        if (ChooseExerciseReport != null) path = ChooseExerciseReport();
        else
        {
            var name = string.Concat(exercise.Title.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            var dialog = new SaveFileDialog
            {
                Title = L.T("Save the result of the exercise"), Filter = L.T("Markdown (*.md)|*.md"),
                FileName = $"{name} {DateTime.Now:yyyy-MM-dd}.md",
            };
            path = dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }
        if (path == null) return;
        try
        {
            File.WriteAllText(path, ExerciseReport.Markdown(exercise, outcomes, _documentPath ?? EditorFilePath(), _exerciseCheckedAt),
                new System.Text.UTF8Encoding(false));
            SetStatus(L.T("Saved the result to {0}.", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PluginLog.Error($"Saving the result to {path} failed", ex);
            SetStatus(L.T("Saving the result failed: {0}", ex.Message));
        }
    }

    /// <summary>The list's section of exercises.</summary>
    private void AddExerciseList(StackPanel body, ThemePalette palette)
    {
        body.Children.Add(new TextBlock { Text = L.T("Exercises"), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 20, 0, 0) });
        body.Children.Add(Paragraph(L.T("A task to work on freely in the document and the practice plant; Check says what is done and gives a hint for what is not. A lecturer can write more as files."), palette.Muted));
        foreach (var exercise in BuiltInExercises())
        {
            var card = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            card.Children.Add(new TextBlock { Text = exercise.Title, FontWeight = FontWeights.SemiBold, Foreground = palette.Foreground, TextWrapping = TextWrapping.Wrap });
            var open = DialogKit.Action(L.T("Open"));
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.Margin = new Thickness(0, 4, 0, 0);
            open.Click += (_, __) => OpenExercise(exercise);
            card.Children.Add(open);
            body.Children.Add(card);
        }
        var file = DialogKit.Action(L.T("Open exercise…"));
        file.HorizontalAlignment = HorizontalAlignment.Left;
        file.Margin = new Thickness(0, 12, 0, 0);
        file.Click += async (_, __) => await OpenExerciseFileAsync();
        body.Children.Add(file);
    }

    /// <summary>The exercise open: its task, Check, and how it came out.</summary>
    private void ShowExercise(StackPanel body, ThemePalette palette)
    {
        var exercise = _exercise!;
        TourTitle.Text = exercise.Title;
        body.Children.Add(Paragraph(exercise.Text, palette.Foreground));
        var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        var check = DialogKit.Action(L.T("Check"), primary: true);
        check.Click += async (_, __) => await CheckExerciseAsync();
        row.Children.Add(check);
        if (_outcomes != null)
        {
            var save = DialogKit.Action(L.T("Save result…"));
            save.Margin = new Thickness(6, 0, 0, 0);
            save.Click += (_, __) => SaveExerciseResult();
            row.Children.Add(save);
        }
        body.Children.Add(row);

        if (_outcomes is { } outcomes)
        {
            var met = outcomes.Count(o => o.Passed);
            body.Children.Add(new TextBlock
            {
                Text = L.T("{0} of {1} point(s) met", met, outcomes.Count), FontWeight = FontWeights.SemiBold,
                Foreground = met == outcomes.Count ? palette.Create : palette.Foreground, Margin = new Thickness(0, 14, 0, 0),
            });
            foreach (var o in outcomes) body.Children.Add(Point(o, palette));
        }
        else
        {
            body.Children.Add(Paragraph(L.T("Points to meet:"), palette.Muted));
            foreach (var c in exercise.Checks) body.Children.Add(Paragraph("•  " + c.Text, palette.Foreground));
        }

        var back = new Hyperlink(new Run(L.T("All lessons and exercises"))) { Foreground = palette.Exchange };
        back.Click += (_, __) => ShowTutorial();
        body.Children.Add(new TextBlock(back) { Margin = new Thickness(0, 16, 0, 0) });
    }

    private static UIElement Point(CheckOutcome o, ThemePalette palette)
    {
        var point = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var line = new DockPanel();
        var mark = new TextBlock
        {
            Text = o.Passed ? "✓" : "✗", FontWeight = FontWeights.Bold, Width = 18,
            Foreground = o.Passed ? palette.Create : DialogKit.Danger,
        };
        DockPanel.SetDock(mark, Dock.Left);
        line.Children.Add(mark);
        line.Children.Add(new TextBlock { Text = o.Check.Text, TextWrapping = TextWrapping.Wrap, Foreground = palette.Foreground });
        point.Children.Add(line);
        if (!o.Passed)
        {
            var found = o.Format != null ? L.T(o.Format, o.Args.Cast<object?>().ToArray()) : o.Detail;
            var said = string.Join(" ", new[] { found != null ? char.ToUpper(found[0]) + found[1..] + "." : null, o.Check.Hint }.Where(s => s != null));
            if (said.Length > 0) point.Children.Add(new TextBlock { Text = said, TextWrapping = TextWrapping.Wrap, Foreground = palette.Muted, Margin = new Thickness(18, 2, 0, 0) });
        }
        // A screen reader hears whether it is met.
        System.Windows.Automation.AutomationProperties.SetName(point, (o.Passed ? L.T("met") : L.T("not met")) + ": " + o.Check.Text);
        return point;
    }
}
