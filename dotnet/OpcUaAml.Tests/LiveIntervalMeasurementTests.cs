using System.Diagnostics;
using System.Globalization;
using Aml.Engine.CAEX;
using OpcUaAml.Addressing;
using OpcUaAml.Server;
using Xunit.Abstractions;

namespace OpcUaAml.Tests;

/// <summary>A fact that runs only with LIVE_INTERVAL_RESULT set (the file the result goes to); the normal run skips it.</summary>
public sealed class MeasurementFactAttribute : FactAttribute
{
    public MeasurementFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LIVE_INTERVAL_RESULT"))) Skip = "Measurement: set LIVE_INTERVAL_RESULT to run it.";
    }
}

/// <summary>
/// Measurement of the Live update interval (not part of the normal run: Trait Measurement). Nine in-process servers
/// with 224 Double variables each, all changing every 100 ms, followed into one document; a second scenario with one
/// variable that changes twice, 300 ms apart. Run:
/// <c>dotnet test --filter "Measurement=LiveInterval"</c>, with DOTNET_GCHeapHardLimit=0x200000000.
/// The delegate given to FollowAsync runs on one dedicated thread that stands in for the editor's UI thread.
/// </summary>
[Trait("Measurement", "LiveInterval")]
public class LiveIntervalMeasurementTests(ITestOutputHelper output)
{
    private const int Servers = 9, PerServer = 224, Seconds = 20;
    private static readonly int[] Intervals = { 500, 250, 100 };

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var p = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    /// <summary>The one thread that runs what FollowAsync dispatches, as the UI thread does; it also times each run.</summary>
    private sealed class FakeUiThread : IDisposable
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _queue = new();
        private readonly Thread _thread;
        public readonly List<double> Flushes = new();
        public readonly object Gate = new();

        public FakeUiThread()
        {
            _thread = new Thread(() =>
            {
                foreach (var action in _queue.GetConsumingEnumerable())
                {
                    // The servers' documents are written on another thread of this process; Aml.Engine is not thread-safe,
                    // so both take the gate. The time is taken inside it: what the flush itself takes.
                    lock (Gate)
                    {
                        var t = Stopwatch.GetTimestamp();
                        action();
                        var ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                        lock (Flushes) Flushes.Add(ms);
                    }
                }
            }) { IsBackground = true, Name = "fake-ui" };
            _thread.Start();
        }

        public void Post(Action a) { if (!_queue.IsAddingCompleted) _queue.Add(a); }
        public void Dispose() { _queue.CompleteAdding(); _thread.Join(); }
    }

    private sealed record Plant(AmlServerHost Host, CAEXDocument Doc, List<AttributeType> Values, string Pki);

    private static async Task<Plant> StartPlant(string name, int variables)
    {
        var doc = CAEXDocument.New_CAEXDocument();
        var unit = doc.CAEXFile.InstanceHierarchy.Append("Plant").InternalElement.Append(name);
        var values = new List<AttributeType>();
        for (var i = 0; i < variables; i++)
        {
            var a = unit.InternalElement.Append("V" + i).Attribute.Append("Value");
            a.AttributeDataType = "xs:double";
            a.Value = "0";
            values.Add(a);
        }
        var pki = Path.Combine(Path.GetTempPath(), "amlopcua-liveint-" + Guid.NewGuid().ToString("N")[..8]);
        var host = await AmlServerHost.StartAsync(doc, new AmlServerOptions { Port = FreePort(), PkiRoot = Path.Combine(pki, "server") });
        return new Plant(host, doc, values, pki);
    }

    private static Task<UaClient> Connect(Plant p) => UaClient.ConnectAsync(new UaConnectOptions
    {
        EndpointUrl = p.Host.EndpointUrl, UseSecurity = false, AcceptUntrustedServerCertificates = true, PkiRoot = Path.Combine(p.Pki, "client"),
    });

    private static void Bind(CAEXDocument doc, string name, UaClient client, int variables)
    {
        var unit = doc.CAEXFile.InstanceHierarchy.Append("Bound " + name).InternalElement.Append(name);
        for (var i = 0; i < variables; i++)
        {
            var ie = unit.InternalElement.Append("V" + i);
            AnnexANodeId.Write(ie, new UaNodeAddress("urn:amlopcua:document", UaIdType.String, $"Plant/{name}/V{i}", client.ServerUri));
            ie.Attribute.Append("Value");
        }
    }

    private static double Pct(List<double> sorted, double p) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];

    private static string F(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

    [MeasurementFact]
    public async Task Measure_load_and_lost_changes_per_interval()
    {
        var table = new List<string>
        {
            "| Interval | Flushes/s | Flush mean ms | Flush p95 ms | Flush max ms | Values written/s | CPU % | Working set MB |",
            "|---|---|---|---|---|---|---|---|",
        };
        var lost = new List<string> { "| Interval | Changes reaching the document (of 40) |", "|---|---|" };

        foreach (var interval in Intervals)
        {
            // ---- load: 9 servers x 224 values, all changing every 100 ms
            var plants = new List<Plant>();
            var clients = new List<UaClient>();
            var lives = new List<LiveValues>();
            using var ui = new FakeUiThread();
            try
            {
                for (var s = 0; s < Servers; s++) plants.Add(await StartPlant("S" + s, PerServer));
                var doc = CAEXDocument.New_CAEXDocument();
                for (var s = 0; s < Servers; s++) { clients.Add(await Connect(plants[s])); Bind(doc, "S" + s, clients[s], PerServer); }
                var written = 0L;
                for (var s = 0; s < Servers; s++)
                    lives.Add(await LiveValues.FollowAsync(doc, clients[s], ui.Post, u => Interlocked.Add(ref written, 1), interval));
                Assert.All(lives, l => Assert.Equal(PerServer, l.Count));

                using var stop = new CancellationTokenSource();
                var driver = Task.Run(() =>
                {
                    var tick = 0;
                    var next = Stopwatch.GetTimestamp();
                    while (!stop.IsCancellationRequested)
                    {
                        tick++;
                        lock (ui.Gate)
                            foreach (var p in plants)
                            {
                                foreach (var a in p.Values) a.Value = (tick + 0.5).ToString(CultureInfo.InvariantCulture);
                                p.Host.RefreshValues();
                            }
                        next += Stopwatch.Frequency / 10;
                        var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), next);
                        if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                    }
                });
                await Task.Delay(3000);   // settle: first values, JIT
                lock (ui.Flushes) ui.Flushes.Clear();
                var w0 = Interlocked.Read(ref written);
                var proc = Process.GetCurrentProcess();
                var cpu0 = proc.TotalProcessorTime;
                var t0 = Stopwatch.GetTimestamp();
                await Task.Delay(Seconds * 1000);
                var wall = Stopwatch.GetElapsedTime(t0).TotalSeconds;
                proc.Refresh();
                var cpu = (proc.TotalProcessorTime - cpu0).TotalSeconds / wall * 100;
                var ws = proc.WorkingSet64 / 1048576.0;
                var w1 = Interlocked.Read(ref written);
                List<double> f;
                lock (ui.Flushes) f = ui.Flushes.OrderBy(x => x).ToList();
                stop.Cancel();
                await driver;
                table.Add($"| {interval} ms | {F(f.Count / wall)} | {F(f.Count == 0 ? 0 : f.Average())} | {F(Pct(f, 0.95))} | {F(f.Count == 0 ? 0 : f.Max())} | {F((w1 - w0) / wall)} | {F(cpu)} | {F(ws)} |");
            }
            finally
            {
                foreach (var l in lives) await l.DisposeAsync();
                foreach (var c in clients) await c.DisposeAsync();
                foreach (var p in plants) { await p.Host.DisposeAsync(); try { Directory.Delete(p.Pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }

            // ---- two changes 300 ms apart, 20 times, one variable
            lost.Add($"| {interval} ms | {await TwoChanges(interval)} |");
        }
        var text = string.Join("\n", table) + "\n\n" + string.Join("\n", lost);
        output.WriteLine(text);
        var file = Environment.GetEnvironmentVariable("LIVE_INTERVAL_RESULT");
        if (!string.IsNullOrEmpty(file)) File.WriteAllText(file, text);
    }

    private static async Task<int> TwoChanges(int interval)
    {
        var plant = await StartPlant("S0", 1);
        await using var client = await Connect(plant);
        var doc = CAEXDocument.New_CAEXDocument();
        Bind(doc, "S0", client, 1);
        using var ui = new FakeUiThread();
        var seen = new HashSet<string>();
        await using var live = await LiveValues.FollowAsync(doc, client, ui.Post, u => { lock (seen) seen.Add(u.Value ?? ""); }, interval);
        try
        {
            await Task.Delay(1500);
            for (var pair = 0; pair < 20; pair++)
            {
                foreach (var change in new[] { 1, 2 })
                {
                    lock (ui.Gate)
                    {
                        plant.Values[0].Value = (pair * 10 + change).ToString(CultureInfo.InvariantCulture);
                        plant.Host.RefreshValues();
                    }
                    if (change == 1) await Task.Delay(300);
                }
                await Task.Delay(1200);   // quiet time, so a pair is judged on its own
            }
            await Task.Delay(1000);
            lock (seen) return Enumerable.Range(0, 20).SelectMany(p => new[] { p * 10 + 1, p * 10 + 2 }).Count(v => seen.Contains(v.ToString(CultureInfo.InvariantCulture)));
        }
        finally { await plant.Host.DisposeAsync(); try { Directory.Delete(plant.Pki, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
