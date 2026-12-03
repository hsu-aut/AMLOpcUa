using Aml.Engine.CAEX.Extensions;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Aml.Editor.Plugin.OpcUa;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Binding;
using OpcUaAml.Server;
using static PluginTests.LessonHarness;

namespace PluginTests;

/// <summary>Time the UI thread spends in dispatcher operations (what keeps the editor from answering), outermost only.</summary>
internal sealed class UiMeter : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private int _depth;
    private long _started, _busy;

    public UiMeter(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        dispatcher.Hooks.OperationStarted += Started;
        dispatcher.Hooks.OperationCompleted += Done;
        dispatcher.Hooks.OperationAborted += Done;
    }

    private void Started(object? sender, DispatcherHookEventArgs e)
    {
        if (_depth++ == 0) _started = Stopwatch.GetTimestamp();
    }

    private void Done(object? sender, DispatcherHookEventArgs e)
    {
        if (_depth == 0) return;
        if (--_depth == 0) _busy += Stopwatch.GetTimestamp() - _started;
    }

    /// <summary>Busy time so far, the operation running now included up to this moment.</summary>
    public TimeSpan Busy => TimeSpan.FromSeconds((_busy + (_depth > 0 ? Stopwatch.GetTimestamp() - _started : 0)) / (double)Stopwatch.Frequency);

    public void Dispose()
    {
        _dispatcher.Hooks.OperationStarted -= Started;
        _dispatcher.Hooks.OperationCompleted -= Done;
        _dispatcher.Hooks.OperationAborted -= Done;
    }
}

/// <summary>
/// Industry round P3: the plugin and the core against a generated plant of 10 000 variables and a
/// document of 5 000 bindings (500 limits). Measures only when AMLOPCUA_MEASURE names a file the
/// table is appended to (it takes minutes); otherwise it passes at once.
/// </summary>
public class LargePlantMeasure
{
    private const int Stations = 100, PerStation = 100, Bound = 5000;

    [Fact]
    public void Measure_a_large_plant()
    {
        var output = Environment.GetEnvironmentVariable("AMLOPCUA_MEASURE");
        if (string.IsNullOrEmpty(output)) return;
        var label = Environment.GetEnvironmentVariable("AMLOPCUA_MEASURE_LABEL") ?? "run";
        // Parts left out (comma separated: check, live, limits, tree, bind, write, page, aas), for a part that does not end.
        var skip = (Environment.GetEnvironmentVariable("AMLOPCUA_MEASURE_SKIP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        File.AppendAllText(output, $"\n### {label} ({DateTime.Now:yyyy-MM-dd HH:mm})\n\n| What | Wall | UI thread | Note |\n|---|---|---|---|\n");
        ProvideConverter();
        var folder = Directory.CreateTempSubdirectory("opcuaaml-largeplant-measure-").FullName;
        var auditBefore = WriteAudit.DefaultFolder;
        WriteAudit.DefaultFolder = Path.Combine(folder, "audit");
        var rows = new List<(string What, string Wall, string Ui, string Note)>();
        try
        {
            OnUiThread(async () =>
            {
                var nodeSet = LargePlant.WriteNodeSet(folder, Stations, PerStation);
                await using var host = await NodeSetServerHost.StartAsync(new[] { nodeSet }, new NodeSetServerOptions
                {
                    Port = FreePort(), PkiRoot = Path.Combine(folder, "server"), Simulate = true,
                });
                var window = new Window { Width = 1200, Height = 900, ShowInTaskbar = false, Left = -4000 };
                var plugin = new OpcUaPlugin { ClientPkiRoot = Path.Combine(folder, "client") };
                window.Content = plugin;
                using var meter = new UiMeter(Dispatcher.CurrentDispatcher);
                async Task<(TimeSpan Wall, TimeSpan Ui)> Time(Func<Task> what)
                {
                    var ui = meter.Busy;
                    var wall = Stopwatch.StartNew();
                    await what();
                    return (wall.Elapsed, meter.Busy - ui);
                }
                void Row(string what, string wall, string ui, string note)
                {
                    rows.Add((what, wall, ui, note));
                    File.AppendAllText(output, $"| {what} | {wall} | {ui} | {note} |\n");
                }
                async Task Steady(string what, int seconds = 10)
                {
                    var ui = meter.Busy;
                    var wall = Stopwatch.StartNew();
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                    var perSecond = (meter.Busy - ui).TotalMilliseconds / wall.Elapsed.TotalSeconds;
                    Row(what, $"{wall.Elapsed.TotalSeconds:0.0} s", $"{perSecond:0} ms/s", "UI thread busy per second while it runs");
                }
                void Add(string what, (TimeSpan Wall, TimeSpan Ui) t, string note = "") =>
                    Row(what, $"{t.Wall.TotalSeconds:0.00} s", $"{t.Ui.TotalSeconds:0.00} s", note);
                bool Do(string part) => !skip.Contains(part);
                try
                {
                    window.Show();
                    var document = LargePlant.Document(Stations, PerStation, Bound, limitEvery: 10);
                    plugin.DocumentLoaded(document);
                    var client = await UaClient.ConnectAsync(new UaConnectOptions
                    {
                        EndpointUrl = host.EndpointUrl, UseSecurity = false, PkiRoot = Path.Combine(folder, "client"),
                        AuditFolder = Path.Combine(folder, "audit"),
                    });
                    await plugin.AttachClientAsync(client, host.EndpointUrl);
                    await Until(() => plugin.WatchingLimits, 120);
                    await plugin.StopLimitWatchAsync();
                    await Steady("Idle: connected, document of 5000 bindings, nothing running", 5);

                    // Live values: start until the last bound value is written, then following.
                    if (Do("live"))
                    {
                    var last = document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!.InternalElement["Station050"]!.InternalElement["Value100"]!;
                    Add("Live values: start (5000 bound, until every value written)", await Time(async () =>
                    {
                        Click(plugin.LiveButton);
                        await Until(() => !string.IsNullOrEmpty(last.Attribute["Value"]?.Value), 180);
                    }));
                    await Steady("Live values: following (values every 0.5 s)");
                    Click(plugin.LiveButton);
                    await Until(() => !plugin.LiveRunning, 30);
                    }

                    // Check bindings.
                    if (Do("check"))
                    {
                    Add("Check bindings: start (5000 rows, until each heard)", await Time(async () =>
                    {
                        await plugin.StartBindingCheckAsync();
                        await Until(() => plugin.CheckRows.Count == Bound && plugin.CheckRows.All(r => r.Status.Length > 0), 180);
                    }), $"{plugin.CheckRows.Count} rows");
                    await Steady("Check bindings: running");
                    await plugin.StopBindingCheckAsync();
                    }

                    // Watch limits.
                    if (Do("limits"))
                    {
                    Add("Watch limits: start (500 limits)", await Time(async () =>
                    {
                        await plugin.StartLimitWatchAsync();
                        await Until(() => plugin.WatchingLimits, 120);
                    }));
                    await Steady("Watch limits: running");
                    await plugin.StopLimitWatchAsync();
                    }

                    // The address tree: a folder of 10 000 children.
                    if (Do("tree"))
                    {
                    await Until(() => plugin.AddressTree.Items.OfType<TreeViewItem>().Any(i => i.Tag is UaBrowseItem { DisplayName: "LargePlant" }), 30);
                    var root = plugin.AddressTree.Items.OfType<TreeViewItem>().First(i => i.Tag is UaBrowseItem { DisplayName: "LargePlant" });
                    var signals = await Child(root, "Signals");
                    var shown = 0;
                    Add("Address tree: expand a folder of 10000 variables (until shown and laid out)", await Time(async () =>
                    {
                        signals.IsExpanded = true;
                        await Until(() => signals.Items.Count > 0 && signals.Items[0] is not string, 120);
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        shown = signals.Items.Count;
                    }), $"{shown} items in the folder");
                    signals.IsExpanded = false;
                    }

                    // Bind model: the variables collected, the proposals for a model of 5000 values, the window.
                    if (Do("bind"))
                    {
                    var model = LargePlant.Document(Stations, PerStation, Bound, limitEvery: 0);
                    foreach (var e in model.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()))
                        e.Attribute[AnnexANodeId.AttributeName]?.Remove();
                    CollectedVariables found = null!;
                    Add("Bind model: collect the server's variables", await Time(async () => found = await ServerVariables.CollectAsync(client)),
                        $"{found.Variables.Count} variables");
                    var signalsOfModel = ModelBinder.OwnSignals(model.CAEXFile.InstanceHierarchy["Plant"]!);
                    BindingPlan plan = null!;
                    Add("Bind model: propose for 5000 values", await Time(() => Task.Run(() => plan = ModelBinder.Propose(signalsOfModel, found.Variables))),
                        $"{plan.Proposals.Count(p => p.Keep)} kept");
                    Add("Bind model: open the window with 5000 rows", await Time(async () =>
                    {
                        var dialog = new ModelBindWindow([model.CAEXFile.InstanceHierarchy["Plant"]!], null, found, "the whole server") { Left = -4000, ShowInTaskbar = false };
                        dialog.Show();
                        await dialog.Proposed;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        dialog.Close();
                    }));
                    }

                    // Write model values: 2000 values differing from the plant.
                    if (Do("write"))
                    {
                    var writeDoc = LargePlant.Document(Stations, PerStation, 2000, limitEvery: 0);
                    foreach (var e in writeDoc.CAEXFile.InstanceHierarchy.SelectMany(ih => ih.Descendants<InternalElementType>()))
                        if (e.Attribute["Value"] is { } v) v.Value = "55.5";
                    IReadOnlyList<ModelValueRow> compared = [];
                    Add("Write model values: compare 2000 values", await Time(async () => compared = await ModelValues.CompareAsync(writeDoc, client, null)),
                        $"{compared.Count(r => r.State == ModelValueState.Differs)} differ");
                    ModelValueWriteReport report = null!;
                    Add("Write model values: write 2000 values", await Time(async () =>
                        report = await ModelValues.WriteEachAsync(client, compared.Where(r => r.State == ModelValueState.Differs).ToList(), stopAtFirstRefusal: true)),
                        $"{report.Written} written, {report.Refused} refused");
                    }

                    // Live values page with ten viewers, each asking two seconds after its answer, for twenty seconds.
                    if (Do("page"))
                    {
                    var page = await plugin.StartLivePageAsync(0, false);
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                    var answers = 0;
                    var failures = 0;
                    long latency = 0;
                    var ui10 = meter.Busy;
                    var wall10 = Stopwatch.StartNew();
                    var viewers = Enumerable.Range(0, 10).Select(async k =>
                    {
                        await Task.Delay(k * 200);
                        while (wall10.Elapsed < TimeSpan.FromSeconds(20))
                        {
                            var asked = Stopwatch.StartNew();
                            try
                            {
                                var r = await http.GetAsync($"http://127.0.0.1:{page.Port}/values?t={page.Token}");
                                if (r.IsSuccessStatusCode) Interlocked.Increment(ref answers); else Interlocked.Increment(ref failures);
                            }
                            catch (Exception) { Interlocked.Increment(ref failures); }
                            Interlocked.Add(ref latency, asked.ElapsedMilliseconds);
                            await Task.Delay(2000);
                        }
                    }).ToList();
                    await Task.WhenAll(viewers);
                    var busy = (meter.Busy - ui10).TotalMilliseconds / wall10.Elapsed.TotalSeconds;
                    Row("Live page: 10 viewers for 20 s", $"{latency / Math.Max(1, answers + failures)} ms per answer", $"{busy:0} ms/s",
                        $"{answers} answers, {failures} failed");
                    await plugin.StopLivePageAsync();
                    }

                    // AAS export of the whole plant with the values read now.
                    if (Do("aas"))
                    {
                    var line = document.CAEXFile.InstanceHierarchy["Plant"]!.InternalElement["Line"]!;
                    Add("AAS export: read 5000 values and build the shells", await Time(async () =>
                    {
                        var values = await BoundValueQuery.ReadAsync(document, [(client, "Large plant")], null, 10000, () => DateTimeOffset.Now);
                        // One shell per station.
                        var result = AasExport.Build(document, line, true, values,
                            [new AasServer("Large plant", host.EndpointUrl, false, client.ServerUri)]);
                        _ = AasExport.Json(result.Environment).Length;
                    }));
                    BoundValuePlan plan5000 = null!;
                    Add("AAS export: take what to read from the document (once until it changes)", await Time(async () =>
                        plan5000 = await BoundValuePlan.PrepareAsync(document, [(client, "Large plant")], null)));
                    BoundValueAnswer read5000 = null!;
                    Add("AAS export: read 5000 values with it (each request after)", await Time(async () =>
                        read5000 = await Task.Run(() => plan5000.ReadAsync(10000, () => DateTimeOffset.Now))));
                    AasShellPlan shells = null!;
                    Add("AAS export: take what the shells need from the document (once until it changes)", await Time(() =>
                    {
                        shells = AasExport.Plan(document, line, true);
                        return Task.CompletedTask;
                    }));
                    Add("AAS export: build the shells with it (each request, off the UI thread)", await Time(() => Task.Run(() =>
                        _ = AasExport.Json(AasExport.Build(shells, read5000, [new AasServer("Large plant", host.EndpointUrl, false, client.ServerUri)]).Environment).Length)));
                    }
                }
                finally
                {
                    await plugin.StopLivePageAsync();
                    await plugin.DisconnectAsync();
                    window.Close();
                }
            });
        }
        finally
        {
            WriteAudit.DefaultFolder = auditBefore;
            File.AppendAllText(output, $"\n({rows.Count} rows, ended {DateTime.Now:HH:mm})\n");
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }
}
