using Shouldly;
using System.Text;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Microsoft.Extensions.Logging.Abstractions;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;
using Wolverine;

namespace CritterStack.Tests.Measurement;

/// <summary>
/// A store at the scale #15's numbers came from, written through the server's own commands and recorder so every stream,
/// snapshot and document is the shape the server writes: 8 plans (one of 200 nodes), claims renewed over days, GitHub,
/// feed, gate and session observations, memories, and a run archive of full gates on every unit, folded by the same
/// sweep the server runs. Everything is under one output folder, laid out the way the measurement script points a
/// server at it.
/// </summary>
/// <remarks>Layout: <c>coordination/critterstack.db</c>, <c>monitor/</c> (the run archive), <c>feed/</c>, <c>plans/</c>, <c>claude/</c>, <c>home/</c>.</remarks>
public sealed class SyntheticStore
{
    public const string Feed = "measure";

    private static readonly (string Alias, string Repository)[] Repos =
    [
        ("wolverine", "JasperFx/wolverine"), ("marten", "JasperFx/marten"), ("jasperfx", "JasperFx/jasperfx"),
        ("polecat", "JasperFx/polecat"), ("weasel", "JasperFx/weasel"), ("fisher", "JasperFx/fisher"),
        ("bobcat", "JasperFx/bobcat"), ("critterstack", "JasperFx/critterstack"),
    ];

    private readonly Random _random = new(1515);
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;
    private readonly List<(string Plan, string Node, string Kind, string? Ref)> _nodes = new();
    private readonly List<(string Plan, string Node, string Repository)> _gates = new();
    private readonly List<string> _sliceSpecs = new();

    public sealed record Summary(int Plans, int Nodes, int Claims, int GitHubObservations, int Memories, int Runs, int RunsOnBoard,
        long ScenariosOnBoard, long ArchiveBytes, long StoreBytes);

    public static string StorePath(string output) => Path.Combine(output, "coordination", Persistence.CritterStackStorage.DatabaseFileName);

    public async Task<Summary> WriteAsync(string output, double runScale, int runsPerUnit)
    {
        foreach (var folder in new[] { "coordination", "monitor", "feed", "plans", "claude", "home" })
            Directory.CreateDirectory(Path.Combine(output, folder));

        var host = await CritterStackHost.StartAsync("measure", dbPath: StorePath(output));
        try
        {
            var bus = host.Bus;
            var units = new SyntheticRuns().Units(runScale);

            // The slices bind to the spec suites' identities, so a slice reads its verdict from the runs.
            foreach (var unit in units.Where(u => u.Specs && u.Framework == "net10.0").Take(3))
                for (var i = 0; i < 40; i++)
                    _sliceSpecs.Add($"{unit.Project.Replace(".Tests", "")}.{AreaOf(i)}Specs/scenario {i:D4} does what it says");

            await writePlansAsync(bus);
            var claims = await writeClaimsAsync(bus);
            var observations = await writeGitHubAsync(host);
            await writeFeedsAsync(host);
            await writeGateRunsAsync(bus);
            var memories = await writeMemoriesAsync(bus);
            await writeSessionsAsync(host);
            var (runs, onBoard, scenarios) = await writeRunsAsync(host, Path.Combine(output, "monitor"), units, runsPerUnit);

            await host.WaitForProjectionsAsync();
            var archive = Directory.EnumerateFiles(Path.Combine(output, "monitor"), "*.ndjson", SearchOption.AllDirectories)
                .Sum(f => new FileInfo(f).Length);
            await host.StopAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            var store = new[] { "", "-wal", "-shm" }.Select(x => StorePath(output) + x).Where(File.Exists).Sum(f => new FileInfo(f).Length);
            return new Summary(8, _nodes.Count, claims, observations, memories, runs, onBoard, scenarios, archive, store);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static readonly string[] Areas =
        ["Http", "Persistence", "Messaging", "Sagas", "Projections", "Events", "Linq", "Schema", "Tenancy", "Codegen", "Transport", "Core"];

    private static string AreaOf(int i) => Areas[i % Areas.Length];

    // ---- plans ----

    private async Task writePlansAsync(IMessageBus bus)
    {
        // The train: 200 nodes across 8 repositories, 25 each.
        var train = new StringBuilder();
        header(train, "net11-train", "The .NET 11 release train");
        var issue = 4000;
        foreach (var (alias, repository) in Repos)
        {
            var previous = (string?)null;
            for (var i = 0; i < 18; i++)
            {
                var id = $"{alias}-i{i:D2}";
                node(train, id, "issue", $"{alias}: train work item {i}", alias, [("issue", (++issue).ToString())],
                    deps: previous is null ? null : [previous], brief: true);
                track("net11-train", id, "issue", $"{repository}#{issue}");
                if (i % 3 == 2) previous = id;
            }

            for (var p = 0; p < 2; p++)
            {
                var id = $"{alias}-pr{p}";
                node(train, id, "pr", $"{alias}: release PR {p}", alias, [("pr", (++issue).ToString())], deps: [$"{alias}-i{17 - p:D2}"]);
                track("net11-train", id, "pr", $"{repository}#{issue}");
            }

            node(train, $"{alias}-gate", "test-run-gate", $"{alias}: full gate on net10 and net11", alias,
                deps: [$"{alias}-pr0"], steps: ["net10", "net11"]);
            track("net11-train", $"{alias}-gate", "test-run-gate", null);
            _gates.Add(("net11-train", $"{alias}-gate", repository));

            node(train, $"{alias}-publish", "publish", $"{alias}: publish", null, [("package", $"Measure.{alias}"), ("bump", "minor"),
                ("feed", Feed)], deps: [$"{alias}-gate"]);
            track("net11-train", $"{alias}-publish", "publish", null);

            var downstream = Repos[(Array.IndexOf(Repos, (alias, repository)) + 1) % Repos.Length].Alias;
            node(train, $"{downstream}-takes-{alias}", "consume", $"{downstream} takes {alias}", downstream, [("package", $"Measure.{alias}")],
                deps: [$"{alias}-publish"]);
            track("net11-train", $"{downstream}-takes-{alias}", "consume", null);

            node(train, $"{alias}-review", "review", $"{alias}: review", null, deps: [$"{alias}-publish"]);
            node(train, $"{alias}-demo", "person", $"{alias}: demo", null, deps: [$"{alias}-review"]);
            track("net11-train", $"{alias}-review", "review", null);
            track("net11-train", $"{alias}-demo", "person", null);
        }

        await import(bus, "net11-train", train.ToString());

        // The event model plan: slices bound to the spec suites, one gate, one review.
        var model = new StringBuilder();
        header(model, "shop-model", "Shop: the Event Model built");
        for (var i = 0; i < 30; i++)
        {
            var specs = _sliceSpecs.Skip(i * 4).Take(4).ToList();
            node(model, $"slice-{i:D2}", "slice", $"Slice {i}", null, [("pattern", i % 3 == 0 ? "view" : "command")],
                deps: i > 0 && i % 5 != 0 ? [$"slice-{i - 1:D2}"] : null, specs: specs);
            track("shop-model", $"slice-{i:D2}", "slice", null);
        }

        await import(bus, "shop-model", model.ToString());

        // Six smaller plans, 12 to 30 nodes each, some depending on the train.
        for (var p = 0; p < 6; p++)
        {
            var slug = $"side-{p}";
            var doc = new StringBuilder();
            header(doc, slug, $"Side work {p}");
            var (alias, repository) = Repos[p];
            var count = 12 + p * 3;
            for (var i = 0; i < count; i++)
            {
                var id = $"n{i:D2}";
                var deps = i == 0 ? (p % 2 == 0 ? new[] { $"net11-train/{alias}-publish" } : null)
                    : i % 4 == 0 ? null : new[] { $"n{i - 1:D2}" };
                node(doc, id, "issue", $"side {p} item {i}", alias, [("issue", (++issue).ToString())], deps: deps, brief: i % 2 == 0);
                track(slug, id, "issue", $"{repository}#{issue}");
            }

            node(doc, "gate", "test-run-gate", $"side {p} gate", alias, deps: [$"n{count - 1:D2}"], steps: ["tests"]);
            track(slug, "gate", "test-run-gate", null);
            _gates.Add((slug, "gate", repository));
            await import(bus, slug, doc.ToString());
        }

        // A person's decision on about half the issues: merge-on-green, as a person sets it.
        foreach (var (plan, id, _, _) in _nodes.Where(n => n.Kind == "issue").Where((_, i) => i % 2 == 0))
            (await bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy(plan, id, "merge-on-green", "measure-person"))).Succeeded.ShouldBeTrue();
    }

    private void track(string plan, string node, string kind, string? reference) => _nodes.Add((plan, node, kind, reference));

    private static void header(StringBuilder doc, string slug, string title)
    {
        doc.AppendLine("schema: 1").AppendLine($"plan: {slug}").AppendLine($"title: \"{title}\"").AppendLine("repos:");
        foreach (var (alias, repository) in Repos) doc.AppendLine($"  {alias}: {repository}");
        doc.AppendLine("nodes:");
    }

    private static void node(StringBuilder doc, string id, string kind, string title, string? repo, (string Key, string Value)[]? fields = null,
        string[]? deps = null, string[]? steps = null, List<string>? specs = null, bool brief = false)
    {
        doc.AppendLine($"  - id: {id}").AppendLine($"    kind: {kind}").AppendLine($"    title: \"{title}\"");
        if (repo is not null) doc.AppendLine($"    repo: {repo}");
        foreach (var (key, value) in fields ?? []) doc.AppendLine($"    {key}: {value}");
        if (specs is { Count: > 0 })
        {
            doc.AppendLine("    specs:");
            foreach (var spec in specs) doc.AppendLine($"      - \"{spec}\"");
        }

        if (steps is not null)
        {
            doc.AppendLine("    steps:");
            foreach (var step in steps) doc.AppendLine($"      - id: {step}").AppendLine($"        run: ./build.sh Gate --framework {step}");
        }

        if (brief)
        {
            doc.AppendLine("    brief: |");
            for (var line = 0; line < 6; line++)
                doc.AppendLine($"      Line {line} of the author's instructions for {id}: keep the public signature, add a test named for the refused answer.");
        }

        if (deps is { Length: > 0 }) doc.AppendLine($"    depends_on: [{string.Join(", ", deps.Select(d => $"\"{d}\""))}]");
    }

    private static async Task import(IMessageBus bus, string slug, string yaml)
    {
        var result = await bus.InvokeAsync<PlanCommandResult>(new ImportPlan(slug, yaml, "measure"));
        result.Succeeded.ShouldBeTrue(string.Join("\n", result.Errors));
    }

    // ---- claims ----

    private async Task<int> writeClaimsAsync(IMessageBus bus)
    {
        var workable = _nodes.Where(n => n.Kind is "issue" or "test-run-gate" or "slice").ToList();
        var claimed = 0;
        for (var i = 0; i < workable.Count; i += 3)
        {
            var (plan, node, kind, _) = workable[i];
            var id = NodeClaim.KeyFor(plan, node);
            var agent = $"agent-{i % 12}";
            var claim = await bus.InvokeAsync<ClaimResult>(new ClaimNode(id, plan, node, agent, TimeSpan.FromMinutes(30), Session: $"session-{i % 40:D2}"));
            if (claim.Claim is null) continue;
            claimed++;

            if (kind == "test-run-gate")
                await bus.InvokeAsync<ClaimStepsResult>(new DeclareClaimSteps(id, agent,
                    [new ClaimStepSpec("build", "Build"), new ClaimStepSpec("tests", "Run the tests", RunTag: $"{plan}/{node}/tests")]));

            // A worker reports through a day of work, a note at a time.
            for (var r = 0; r < 15; r++)
                await bus.InvokeAsync<ReportResult>(new ReportNode(id, agent, $"step {r}: still working through the failing tests in area {r % 7}",
                    TimeSpan.FromMinutes(30), $"session-{i % 40:D2}"));

            if (i % 2 == 0) await bus.InvokeAsync<ReleaseResult>(new ReleaseNode(id, agent));
        }

        return claimed;
    }

    // ---- observations ----

    private async Task<int> writeGitHubAsync(CritterStackHost host)
    {
        var count = 0;
        foreach (var (_, _, kind, reference) in _nodes.Where(n => n.Ref is not null))
        {
            var number = int.Parse(reference!.Split('#')[1]);
            var closes = _random.NextDouble() < 0.4;
            // A day or so of sweeps that saw something change: a PR opened, pushed, its checks going round, review, merge.
            for (var change = 0; change < 14; change++)
            {
                var head = $"{number:x4}{change:x2}abcdef0123456789";
                var checks = change % 3 == 0 ? "pending" : change % 3 == 1 ? "failure" : "success";
                var merged = closes && change == 13;
                var pr = new ClosingPr(number + 50_000, merged ? "merged" : "open", merged, checks, false,
                    change % 5 == 0 ? "conflicting" : "mergeable", change > 9 ? "approved" : null, head,
                    merged ? _now : null, "main", merged ? head : null);
                var observation = kind == "pr"
                    ? new GitHubObservation(reference, "pr", merged ? "merged" : "open", $"Release PR {number}", ["release"], ["jeremydmiller"],
                        [], false, _now.AddMinutes(-14 + change), checks, pr.Mergeable, pr.Review, head, pr.MergedAt, "main", pr.MergeCommit)
                    : new GitHubObservation(reference, "issue", merged ? "closed" : "open", $"Train work item {number}", ["enhancement", "net11"],
                        ["jeremydmiller"], change > 1 ? [pr] : [], false, _now.AddMinutes(-14 + change));
                if (await host.Recorder.RecordAsync(observation, CancellationToken.None)) count++;
            }
        }

        return count;
    }

    private async Task writeFeedsAsync(CritterStackHost host)
    {
        foreach (var (alias, _) in Repos)
        {
            var versions = new List<string>();
            for (var v = 0; v < 6; v++)
            {
                versions.Add($"1.{v}.0");
                await host.Recorder.RecordAsync(new NuGetObservation(Feed, $"Measure.{alias}", versions.ToList(), null, _now.AddHours(-6 + v)),
                    CancellationToken.None);
            }
        }
    }

    private async Task writeGateRunsAsync(IMessageBus bus)
    {
        foreach (var (plan, node, _) in _gates)
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                foreach (var step in plan == "net11-train" ? new[] { "net10", "net11" } : ["tests"])
                {
                    var runId = Guid.NewGuid();
                    await bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted(plan, node, runId, step,
                        $"./build.sh Gate --framework {step}", $"{attempt:x2}c0ffee", false, "measure-host"));
                    await bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished(plan, node, runId, attempt % 3 == 0 ? 1 : 0,
                        TimeSpan.FromMinutes(22), string.Concat(Enumerable.Repeat($"[{step}] Passed! - Failed: 0, Passed: 812, Skipped: 2 ", 12))));
                }
            }
        }
    }

    private async Task<int> writeMemoriesAsync(IMessageBus bus)
    {
        var count = 0;
        for (var i = 0; i < 300; i++)
        {
            var (_, repository) = Repos[i % Repos.Length];
            var body = string.Join("\n\n", Enumerable.Range(0, 5).Select(p =>
                $"Paragraph {p} of memory {i}: the {AreaOf(i + p)} suite needs the database reset between classes, or the second class reads the first one's tenants."));
            var result = await bus.InvokeAsync<MemoryCommandResult>(new RecordMemory($"measure-{i:D3}", $"Memory {i}: {AreaOf(i)} gotcha", body,
                i % 3 == 0 ? "gotcha" : "decision", ["measure", AreaOf(i).ToLowerInvariant()], "repository", repository, null, null, false, "measure"));
            if (result.Succeeded) count++;
        }

        return count;
    }

    private async Task writeSessionsAsync(CritterStackHost host)
    {
        string[] states = ["running", "idle", "running", "stopped"];
        for (var s = 0; s < 40; s++)
        {
            var (alias, repository) = Repos[s % Repos.Length];
            foreach (var state in states)
            {
                await host.Recorder.RecordAsync(new AgentSessionObservation($"session-{s:D2}", $"worker {s}", $"/measure/code/{alias}",
                    $"/measure/code/{alias}", alias, true, "main", 90_000 + s, "2.1.314", "cli", state, state == "stopped" ? "ended-idle" : null,
                    _now.AddHours(-8), _now.AddMinutes(-s), [], _now, Repository: repository), CancellationToken.None);
            }
        }
    }

    // ---- runs ----

    private async Task<(int Runs, int OnBoard, long Scenarios)> writeRunsAsync(CritterStackHost host, string monitor, IReadOnlyList<SyntheticRuns.Unit> units,
        int runsPerUnit)
    {
        var runs = new SyntheticRuns(seed: 1516);
        using var registry = new MonitorRunRegistry(monitor);
        var poller = new BobcatPoller(new LocalRunsClient(registry), host.Recorder, NullLogger<BobcatPoller>.Instance);
        var gateOf = _gates.Where(g => g.Plan == "net11-train").ToDictionary(g => g.Repository, g => (g.Plan, g.Node));
        var written = 0;

        // Full gates over the last few days: every unit of every repository, runsPerUnit times, oldest first.
        for (var round = 0; round < runsPerUnit; round++)
        {
            var started = _now.AddHours(-12 * (runsPerUnit - round));
            foreach (var group in units.GroupBy(u => u.Repository))
            {
                var (plan, node) = gateOf.TryGetValue(group.Key, out var gate) ? gate : ("unplanned", "gate");
                foreach (var unit in group)
                {
                    var step = plan == "net11-train" ? unit.Framework.Replace(".0", "") : "tests";
                    var tag = $"{plan}/{node}/{step}/{unit.Suite}";
                    var batch = new List<MonitorEvent>(200);
                    foreach (var e in runs.Run(unit, Guid.NewGuid(), tag, started))
                    {
                        batch.Add(e);
                        if (batch.Count == 200) { registry.Record(batch); batch = new List<MonitorEvent>(200); }
                    }

                    if (batch.Count > 0) registry.Record(batch);
                    written++;
                }

                // The server sweeps on every ingested batch; once a repository's gate is enough to give the store its streams.
                await poller.SweepAsync(CancellationToken.None);
            }
        }

        var (onBoard, scenarios) = registry.ReadAll(all => (all.Count(), all.Sum(r => (long)r.ScenarioCount)));
        return (written, onBoard, scenarios);
    }
}
