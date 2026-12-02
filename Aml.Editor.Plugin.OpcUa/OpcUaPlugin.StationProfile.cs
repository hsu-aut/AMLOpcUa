// Server › More › Station profile as PDF… (idea 28, 2026-11-29): a page per station of what the
// document says of it, its bound values with their limits and alarms, and the values read now when
// a server is connected (OpcUaAml.Server.StationProfile). The page is printed to PDF by a WebView2
// the plugin keeps out of sight; without the WebView2 runtime it is saved as a web page.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using Aml.Editor.Plugin.OpcUa.Diagnostics;
using Aml.Editor.Plugin.OpcUa.Localization;
using Aml.Engine.CAEX;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using OpcUaAml.Server;

namespace Aml.Editor.Plugin.OpcUa;

public partial class OpcUaPlugin
{
    /// <summary>For tests: answers the window without showing it.</summary>
    internal Func<StationProfileWindow, Task>? ShowStationProfile { get; set; }

    /// <summary>Where WebView2 keeps its profile; null the plugin's folder in the user's local data (tests: a folder of their own).</summary>
    internal string? WebViewDataFolder { get; set; }

    private async void StationProfileButton_Click(object sender, RoutedEventArgs e) => await ShowStationProfileWindowAsync();

    internal async Task ShowStationProfileWindowAsync()
    {
        var window = new StationProfileWindow(this) { Owner = Window.GetWindow(this) };
        await (ShowStationProfile ?? (w => { w.ShowDialog(); return Task.CompletedTask; }))(window);
    }

    /// <summary>
    /// The element a profile is of: the element selected in the editor (or the one an attribute
    /// selected belongs to); with a hierarchy or nothing selected, the first top element.
    /// </summary>
    internal InternalElementType? ProfileElement()
    {
        if (_document is not { } document) return null;
        for (var o = _editorSelection; o != null; o = o.CAEXParent as CAEXBasicObject)
        {
            if (!ReferenceEquals(o.CAEXDocument, document)) break;
            if (o is InternalElementType ie && InInstanceHierarchy(ie)) return ie;
            if (o is InstanceHierarchyType ih) return ih.InternalElement.FirstOrDefault();
        }
        return document.CAEXFile.InstanceHierarchy.SelectMany(h => h.InternalElement).FirstOrDefault();
    }

    private static bool InInstanceHierarchy(InternalElementType ie)
    {
        for (var o = ie.CAEXParent as CAEXBasicObject; o != null; o = o.CAEXParent as CAEXBasicObject)
            if (o is InstanceHierarchyType) return true;
        return false;
    }

    internal bool AnyConnected => _connections.Count > 0;

    internal static string PluginVersion => typeof(OpcUaPlugin).Assembly.GetName().Version?.ToString(3) ?? "?";

    /// <summary>
    /// Prints <paramref name="html"/> to a PDF at <paramref name="path"/> (A4 portrait) with a WebView2 out of
    /// sight. Throws WebView2RuntimeNotFoundException without the runtime, IOException when the PDF is not written.
    /// </summary>
    internal async Task PrintPdfAsync(string html, string path)
    {
        // A file, not NavigateToString: that takes 2 MB at most, a line of many stations is more.
        var page = Path.Combine(Path.GetTempPath(), $"amlopcua-profile-{Guid.NewGuid():N}.html");
        await File.WriteAllTextAsync(page, html, new System.Text.UTF8Encoding(false));
        var host = new Window
        {
            Width = 900, Height = 1200, Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Title = "AMLOpcUa print",
        };
        var view = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = WebViewDataFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AMLOpcUa", "WebView2"),
                Language = L.Language,
            },
        };
        host.Content = view;
        host.Show();
        try
        {
            await view.EnsureCoreWebView2Async();
            var core = view.CoreWebView2;
            core.Settings.IsScriptEnabled = false;
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
            core.Navigate(new Uri(page).AbsoluteUri);
            if (await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(30))) != loaded.Task || !await loaded.Task)
                throw new IOException(L.T("The page of the profile did not load."));
            var settings = core.Environment.CreatePrintSettings();
            settings.Orientation = CoreWebView2PrintOrientation.Portrait;
            settings.PageWidth = 8.27;
            settings.PageHeight = 11.69;
            settings.MarginTop = settings.MarginBottom = 0.6;
            settings.MarginLeft = settings.MarginRight = 0.55;
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            if (!await core.PrintToPdfAsync(path, settings)) throw new IOException(L.T("WebView2 did not write the PDF."));
        }
        finally
        {
            view.Dispose();
            host.Close();
            try { File.Delete(page); } catch (Exception ex) { PluginLog.Info($"Station profile: {page} stays: {ex.Message}"); }
        }
    }
}

/// <summary>Choose the element and the pages, save the profile as PDF.</summary>
public sealed class StationProfileWindow : Window
{
    private readonly OpcUaPlugin _plugin;
    private readonly InternalElementType? _element;
    private readonly CheckBox _perChild = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly CheckBox _values = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _elementText = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = DialogKit.Message();
    private readonly Button _save = DialogKit.Action(L.T("Save as PDF…"), primary: true);
    private bool _saving, _closed;
    private CancellationTokenSource? _reading;

    internal Func<string?>? ChooseFile { get; set; }

    /// <summary>For tests: prints the page; null prints with WebView2.</summary>
    internal Func<string, string, Task>? Print { get; set; }

    internal string ElementText => _elementText.Text;
    internal bool PagePerChild { get => _perChild.IsChecked == true; set => _perChild.IsChecked = value; }
    internal bool WithValues { get => _values.IsChecked == true; set => _values.IsChecked = value; }
    internal bool WithValuesEnabled => _values.IsEnabled;
    internal string MessageText => string.Concat(_message.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));

    public StationProfileWindow(OpcUaPlugin plugin)
    {
        _plugin = plugin;
        _element = plugin.ProfileElement();
        Width = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = L.T("Element"), Foreground = DialogKit.Muted });
        _elementText.Text = _element == null ? L.T("The document has no element in an instance hierarchy.") : StationProfile.PathOf(_element);
        body.Children.Add(_elementText);
        var stations = _element == null ? 0 : StationProfile.StationsOf(_element);
        _perChild.Content = L.T("A page for each element below that holds bindings ({0})", stations);
        _perChild.IsChecked = stations >= 2;
        _perChild.IsEnabled = stations >= 1;
        body.Children.Add(_perChild);
        _values.Content = plugin.AnyConnected ? L.T("With the values read now") : L.T("With the values read now (connect to a server first)");
        _values.IsEnabled = plugin.AnyConnected;
        _values.IsChecked = plugin.AnyConnected;
        body.Children.Add(_values);

        _save.IsEnabled = _element != null;
        Closed += (_, __) => { _closed = true; _reading?.Cancel(); };
        _save.Click += async (_, __) => await SaveAsync();
        DialogKit.Frame(this, "", DialogKit.Verify, L.T("Station profile"),
            L.T("A page for each station: what it is, its properties, its bound values with their limits and alarms, and the values read now; as a PDF to print or file."),
            body, _message, _save, DialogKit.Action(L.T("Close"), cancel: true));
    }

    internal async Task SaveAsync()
    {
        if (_saving || _element == null || _plugin.Document is not { } document) return;
        _saving = true;
        _save.IsEnabled = false;
        try
        {
            BoundValueAnswer? values = null;
            if (WithValues)
            {
                DialogKit.ShowInfo(_message, L.T("Reading the values …"));
                using var reading = _reading = new CancellationTokenSource();
                (BoundValueAnswer? State, string? Why) answer;
                try { answer = await _plugin.ReadStateAsync(reading.Token, _element); }
                catch (OperationCanceledException) { return; }
                finally { _reading = null; }
                if (_closed) return;
                if (answer.State == null) { DialogKit.ShowError(_message, answer.Why!); return; }
                values = answer.State;
            }
            var profile = StationProfile.Build(document, _element, PagePerChild, values, _plugin.DocumentNameForFiles);
            var html = StationProfile.Html(profile, (format, args) => L.T(format, args), OpcUaPlugin.PluginVersion);
            var path = (ChooseFile ?? AskFile)();
            if (path == null || _closed) { DialogKit.ShowInfo(_message, ""); return; }
            DialogKit.ShowInfo(_message, L.T("Printing the profile …"));
            try
            {
                await (Print ?? _plugin.PrintPdfAsync)(html, path);
                PluginLog.Info($"Station profile of {profile.Pages.Count} page(s) saved to {path}.");
                DialogKit.ShowInfo(_message, L.T("Saved {0} page(s) to {1}.", profile.Pages.Count, Path.GetFileName(path)));
            }
            // Whatever keeps WebView2 from printing (no runtime, one without PrintToPdf, a profile folder it cannot use):
            // the page is saved, to print from a browser.
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var page = Path.ChangeExtension(path, ".html");
                File.WriteAllText(page, html, new System.Text.UTF8Encoding(true));
                PluginLog.Info($"Station profile: no PDF ({ex.Message}); saved as {page}.");
                DialogKit.ShowError(_message, L.T("No PDF: WebView2 could not print ({0}). Saved as a web page to {1}; print it from a browser.", OpcUaPlugin.Why(ex), Path.GetFileName(page)));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PluginLog.Error("Station profile", ex);
            DialogKit.ShowError(_message, L.T("Saving failed: {0}", OpcUaPlugin.Why(ex)));
        }
        finally
        {
            _saving = false;
            _save.IsEnabled = true;
        }
    }

    private string? AskFile()
    {
        var name = string.Concat($"profile {_element!.Name} {DateTime.Now:yyyy-MM-dd}.pdf".Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var dialog = new SaveFileDialog { Title = L.T("Save the station profile"), Filter = L.T("PDF (*.pdf)|*.pdf"), FileName = name };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
