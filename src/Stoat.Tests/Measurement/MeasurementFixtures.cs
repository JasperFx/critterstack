using Shouldly;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bobcat.Ui;
using Bobcat.Ui.Contracts;

namespace Stoat.Tests.Measurement;

/// <summary>
/// The two halves of critterstack#15's measurement, as explicit tests so they build with the suite and never run in it.
/// <c>build/measure/measure.sh</c> runs them; see <c>build/measure/README.md</c>. Neither touches the box's own data:
/// the store is written under <c>CRITTERSTACK_MEASURE_DIR</c>, and the burst posts only to <c>CRITTERSTACK_MEASURE_URL</c>,
/// which the script points at the throwaway server it started.
/// </summary>
public class MeasurementFixtures
{
    private static string? setting(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    private static double number(string name, double fallback)
        => double.TryParse(setting(name), System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>
    /// Writes the synthetic store: <c>dotnet test --project src/Stoat.Tests/ -f net10.0 --filter-method "*writes_the_synthetic_store" --explicit only</c>
    /// with <c>CRITTERSTACK_MEASURE_DIR</c> set to an empty folder.
    /// </summary>
    [Fact(Explicit = true)]
    public async Task writes_the_synthetic_store()
    {
        var output = setting("CRITTERSTACK_MEASURE_DIR") ?? throw new InvalidOperationException("Set CRITTERSTACK_MEASURE_DIR to an empty folder.");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Path.GetFullPath(output).StartsWith(Path.Combine(home, ".critterstack"), StringComparison.Ordinal).ShouldBeFalse();
        Path.GetFullPath(output).StartsWith(Path.Combine(home, ".stoat"), StringComparison.Ordinal).ShouldBeFalse();

        var watch = Stopwatch.StartNew();
        var summary = await new SyntheticStore().WriteAsync(output,
            number("CRITTERSTACK_MEASURE_RUN_SCALE", 1.0), (int)number("CRITTERSTACK_MEASURE_RUNS_PER_UNIT", 7));

        await File.WriteAllTextAsync(Path.Combine(output, "store-summary.json"),
            JsonSerializer.Serialize(new { summary, seconds = (int)watch.Elapsed.TotalSeconds }, new JsonSerializerOptions { WriteIndented = true }),
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Publishes a burst shaped like several full gates at once to <c>CRITTERSTACK_MEASURE_URL</c>: <c>_GATES</c> gates (default
    /// 3), each running <c>_PARALLEL</c> units at a time (default 6), each unit <c>_RATE</c> tests a second (default 40),
    /// batched as Bobcat's publisher batches (up to 200 events a post). Stops at <c>_BURST_SECONDS</c> (default 90, never more
    /// than 180), finishing every open run, and writes what it posted to <c>_BURST_OUT</c>.
    /// </summary>
    [Fact(Explicit = true)]
    public async Task publishes_a_burst_of_runs()
    {
        var url = setting("CRITTERSTACK_MEASURE_URL") ?? throw new InvalidOperationException("Set CRITTERSTACK_MEASURE_URL to the throwaway server.");
        var port = new Uri(url).Port;
        (port is 5525 or 5526 or 5527).ShouldBeFalse("the burst never posts to a real critterstack, Stoat or bobcat ui port");

        var seconds = Math.Min(number("CRITTERSTACK_MEASURE_BURST_SECONDS", 90), 180);
        var gates = (int)number("CRITTERSTACK_MEASURE_GATES", 3);
        var parallel = (int)number("CRITTERSTACK_MEASURE_PARALLEL", 6);
        var rate = number("CRITTERSTACK_MEASURE_RATE", 40);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        var stats = new BurstStats();
        using var http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };

        var generator = new SyntheticRuns(seed: 1517);
        var units = generator.Units();
        var repositories = units.Select(u => u.Repository).Distinct().Take(gates).ToList();

        var workers = new List<Task>();
        foreach (var repository in repositories)
        {
            var queue = new Queue<SyntheticRuns.Unit>(units.Where(u => u.Repository == repository));
            for (var w = 0; w < parallel; w++)
                workers.Add(Task.Run(() => worker(http, queue, repository, rate, deadline, stats, seed: 2000 + workers.Count)));
        }

        await Task.WhenAll(workers);

        var output = setting("CRITTERSTACK_MEASURE_BURST_OUT");
        if (output is not null)
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(stats.Summary(seconds, gates, parallel, rate),
                new JsonSerializerOptions { WriteIndented = true }), TestContext.Current.CancellationToken);
        stats.Failures.ShouldBe(0, "every post was accepted");
    }

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private static async Task worker(HttpClient http, Queue<SyntheticRuns.Unit> queue, string repository, double rate,
        DateTimeOffset deadline, BurstStats stats, int seed)
    {
        var generator = new SyntheticRuns(seed);
        while (DateTimeOffset.UtcNow < deadline)
        {
            SyntheticRuns.Unit unit;
            lock (queue)
            {
                if (queue.Count == 0) return;
                unit = queue.Dequeue();
                queue.Enqueue(unit);
            }

            var runId = Guid.NewGuid();
            var started = DateTimeOffset.UtcNow;
            var batch = new List<MonitorEvent>(200);
            var lastPost = started;
            var tests = 0;
            var finished = false;
            int passed = 0, failed = 0;

            foreach (var e in generator.Run(unit, runId, $"measure-burst/{repository.Split('/')[1]}/gate/{unit.Suite}", started,
                         clock: () => DateTimeOffset.UtcNow))
            {
                batch.Add(e);
                if (e is TestFinished t) { tests++; if (t.State == "Failed") failed++; else passed++; }
                if (e is ScenarioFinished s) { tests++; if (s.Outcome == "Failed") failed++; else passed++; }
                if (e is RunFinished) finished = true;

                if (batch.Count >= 200 || DateTimeOffset.UtcNow - lastPost > TimeSpan.FromMilliseconds(250))
                {
                    await post(http, batch, stats);
                    batch = new List<MonitorEvent>(200);
                    lastPost = DateTimeOffset.UtcNow;
                }

                // Pace the unit at its rate.
                var due = started.AddSeconds(tests / rate);
                if (due > DateTimeOffset.UtcNow) await Task.Delay(due - DateTimeOffset.UtcNow);

                if (DateTimeOffset.UtcNow >= deadline) break;
            }

            if (!finished) batch.Add(new RunFinished(runId, failed > 0 ? 1 : 0, passed, failed, 0, 0, DateTimeOffset.UtcNow));
            await post(http, batch, stats);
            stats.Run();
        }
    }

    private static async Task post(HttpClient http, List<MonitorEvent> batch, BurstStats stats)
    {
        if (batch.Count == 0) return;
        var body = JsonSerializer.Serialize(new IngestBatch(batch.ToArray()), Wire);
        var watch = Stopwatch.StartNew();
        using var response = await http.PostAsync("/api/ingest", new StringContent(body, Encoding.UTF8, "application/json"));
        stats.Post(batch.Count, body.Length, watch.Elapsed, response.IsSuccessStatusCode);
    }

    private sealed class BurstStats
    {
        private readonly Lock _gate = new();
        private readonly List<double> _latencies = new();
        private long _events;
        private long _bytes;
        private int _runs;
        public int Failures { get; private set; }

        public void Post(int events, int bytes, TimeSpan latency, bool ok)
        {
            lock (_gate)
            {
                _events += events;
                _bytes += bytes;
                _latencies.Add(latency.TotalMilliseconds);
                if (!ok) Failures++;
            }
        }

        public void Run()
        {
            lock (_gate) _runs++;
        }

        public object Summary(double seconds, int gates, int parallel, double rate)
        {
            lock (_gate)
            {
                var sorted = _latencies.Order().ToList();
                double at(double q) => sorted.Count == 0 ? 0 : sorted[(int)Math.Min(sorted.Count - 1, q * sorted.Count)];
                return new
                {
                    seconds, gates, parallel, ratePerUnit = rate, runs = _runs, posts = sorted.Count, events = _events,
                    eventsPerSecond = _events / seconds, megabytes = _bytes / 1_048_576.0, failures = Failures,
                    postMs = new { p50 = at(0.5), p95 = at(0.95), p99 = at(0.99), max = sorted.LastOrDefault() },
                };
            }
        }
    }
}
