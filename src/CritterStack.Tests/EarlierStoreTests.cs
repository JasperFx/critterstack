using System.Text.Json;
using JasperFx.Events;
using JasperFx.Events.Documents;
using Microsoft.Data.Sqlite;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Reviews;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// A store an earlier version wrote still loads, through the one-time migration to today's names
/// (<see cref="Persistence.EarlierStoreMigration"/>, critterstack#72). Each fixture under <c>Fixtures/</c> was written by
/// <see cref="writes_a_store_fixture"/> on the stack it names in its <c>manifest.json</c>, beside the event list it holds:
/// <c>earlier-store</c> on the stack critterstack started from (JasperFx 2.96, Fisher 1.24.1, WolverineFx 6.55.1),
/// <c>before-rename</c> by the code just before the rename (JasperFx 3.20.1, Fisher 2.0.0-rc.4, WolverineFx 7.0.0-rc.5).
/// Both hold a store under the earlier names. Each test opens a COPY of each in a temporary folder, migrates it as a
/// start-up would, and opens the result with today's code.
/// </summary>
/// <remarks>
/// ⚠️ Never regenerate a fixture to make these tests pass: it is the earlier stack's file, and the point is that a newer
/// stack reads it. Regenerating it on a newer stack proves only that the newer stack reads its own files. To add coverage,
/// add another fixture written by the release that wrote it.
/// </remarks>
public class EarlierStoreTests
{
    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Plan = "earlier-train";

    private const string Document =
        """
        schema: 1
        plan: earlier-train
        title: A plan written by an earlier critterstack
        repos:
          jasperfx: JasperFx/jasperfx
          bobcat: JasperFx/bobcat
        resources:
          postgres: { capacity: 1 }
        nodes:
          - id: fix
            kind: issue
            repo: jasperfx
            issue: 1100
            title: Fix the thing
            brief: |
              Do the fix.
          - id: ship
            kind: publish
            package: JasperFx.Events
            bump: minor
            depends_on: [fix]
          - id: take
            kind: consume
            repo: bobcat
            package: JasperFx.Events
            depends_on: [ship]
          - id: gate
            kind: test-run-gate
            uses: [postgres]
            steps:
              - id: core
                title: CoreTests
                run: dotnet test --project src/CoreTests
              - id: docs
                run: npm run docs-build
                timeout: 20m
            depends_on: [take]
          - id: slice
            kind: slice
            pattern: command
            specs: [Cart/Adding an item]
          - id: review
            kind: review
            brief: Read the whole branch.
            depends_on: [gate]
          - id: demo
            kind: person
            title: Record the demo
        """;

    private static readonly DateTimeOffset Noon = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Every fixture, by its folder under <c>Fixtures/</c>.</summary>
    public static TheoryData<string> Fixtures => new() { "earlier-store", "before-rename" };

    private static string fixturesDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "critterstack.slnx")))
        {
            directory = directory.Parent;
        }

        directory.ShouldNotBeNull("could not find critterstack.slnx above the test directory");
        return Path.Combine(directory.FullName, "src", "CritterStack.Tests", "Fixtures");
    }

    /// <summary>Every event in the file, read straight from the events table, in the order it was appended.</summary>
    private static List<StoredEvent> eventsIn(string dbPath)
    {
        using var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"select stream_id, version, type from {Persistence.CritterStackStorage.SchemaName}_fi_events order by seq_id";
        using var reader = command.ExecuteReader();
        var events = new List<StoredEvent>();
        while (reader.Read()) events.Add(new StoredEvent(reader.GetString(0), reader.GetInt64(1), reader.GetString(2)));
        return events;
    }

    public sealed record StoredEvent(string Stream, long Version, string Type);

    /// <summary>
    /// Writes a fixture on today's stack, into a new temporary folder it prints: a person copies it under <c>Fixtures/</c>
    /// on purpose, adds it to <see cref="Fixtures"/> and commits it alone. Explicit, and never into <c>Fixtures/</c>, so no
    /// test run can regenerate a fixture (see the remarks on the class).
    /// <c>dotnet test --project src/CritterStack.Tests/ -f net10.0 --filter-method "*writes_a_store_fixture" --explicit only</c>
    /// </summary>
    [Fact(Explicit = true)]
    public async Task writes_a_store_fixture()
    {
        var output = Directory.CreateTempSubdirectory("critterstack-store-fixture-").FullName;
        TestContext.Current.SendDiagnosticMessage($"writing the store fixture to {output}");

        var host = await CritterStackHost.StartAsync("earlier-store-writer");
        try
        {
            await writeAsync(host);
            await host.StopAsync();
            SqliteConnection.ClearAllPools();

            var target = Path.Combine(output, Persistence.CritterStackStorage.DatabaseFileName);
            if (File.Exists(target)) File.Delete(target);
            using (var connection = new SqliteConnection($"Data Source={host.DbPath};Pooling=False"))
            {
                connection.Open();
                using var vacuum = connection.CreateCommand();
                vacuum.CommandText = $"VACUUM INTO '{target.Replace("'", "''")}'";
                vacuum.ExecuteNonQuery();
            }

            var manifest = new
            {
                WrittenBy = $"critterstack (name the commit): JasperFx.Events {versionOf("JasperFx.Events")}, Fisher {versionOf("Fisher")}, "
                            + $"WolverineFx {versionOf("Wolverine")}, net{Environment.Version.Major}.0",
                Events = eventsIn(target)
            };
            await File.WriteAllTextAsync(Path.Combine(output, "manifest.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    private static async Task writeAsync(CritterStackHost host)
    {
        var bus = host.Bus;

        // A plan, and what a person does to it.
        (await bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        // The go-ahead the stack this fixture stands for recorded; nothing appends one since critterstack#41.
        await using (var approval = host.Store.LightweightSession())
        {
            approval.Events.Append(PlanRecord.KeyFor(Plan), new NodeApprovedForAgents("fix", "jeremy", DateTimeOffset.UtcNow));
            await approval.SaveChangesAsync(ct);
        }

        (await bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy(Plan, "fix", "merge-on-green", "jeremy"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<PlanCommandResult>(new AddPlanNote(Plan, "fix", "Watch the inline send path.", null, "jeremy"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<PlanCommandResult>(new AddPlanNote(Plan, null, "Train starts Monday.", ["https://example.com/train"], "jeremy"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<PlanCommandResult>(new LinkNodePr(Plan, "fix", 1101, "worker"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<PlanCommandResult>(new TakePlanLead(Plan, "lead-session", "lead"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<PlanCommandResult>(new MarkNodeDone(Plan, "demo", "jeremy"), ct)).Succeeded.ShouldBeTrue();

        // A worker's claim, its checklist, a question and the answer, a report and a release.
        var fix = NodeClaim.KeyFor(Plan, "fix");
        (await bus.InvokeAsync<ClaimResult>(new ClaimNode(fix, Plan, "fix", "worker", NodeClaim.DefaultLease, "worker-session"), ct)).Claim.ShouldNotBeNull();
        (await bus.InvokeAsync<ClaimStepsResult>(new DeclareClaimSteps(fix, "worker", [new ClaimStepSpec("build", "Build it"), new ClaimStepSpec("specs", "Specs green", RunTag: $"{Plan}/fix")]), ct))
            .Appended.ShouldBeTrue();
        (await bus.InvokeAsync<ClaimStepsResult>(new ReportClaimStep(fix, "worker", "build", "done"), ct)).Appended.ShouldBeTrue();
        var asked = await bus.InvokeAsync<ClaimQuestionResult>(new AskPerson(fix, "worker", "Squash or merge?", ["squash", "merge"], Needs: "person", Recommended: "squash"), ct);
        asked.Question.ShouldNotBeNull();
        (await bus.InvokeAsync<ClaimQuestionResult>(new AnswerQuestion(fix, asked.Question!.Id, "squash", "jeremy"), ct)).Appended.ShouldBeTrue();
        (await bus.InvokeAsync<ReportResult>(new ReportNode(fix, "worker", "half of it", TimeSpan.FromMinutes(30), LeftOut: ["the docs"], ScopeDone: 1, ScopeTotal: 2), ct))
            .Claim.ShouldNotBeNull();
        (await bus.InvokeAsync<ReleaseResult>(new ReleaseNode(fix, "worker"), ct)).Released.ShouldBeTrue();
        (await bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode(Plan, "fix", "jeremy"), ct)).Succeeded.ShouldBeTrue();

        // A gate's own runs, one per step, and a claim on it.
        var gate = NodeClaim.KeyFor(Plan, "gate");
        (await bus.InvokeAsync<ClaimResult>(new ClaimNode(gate, Plan, "gate", "gater", NodeClaim.DefaultLease), ct)).Claim.ShouldNotBeNull();
        var core = Guid.Parse("8a8b6f0e-0d49-4b55-8d3f-1a2b3c4d5e01");
        var docs = Guid.Parse("8a8b6f0e-0d49-4b55-8d3f-1a2b3c4d5e02");
        (await bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted(Plan, "gate", core, "core", "dotnet test --project src/CoreTests", "abc1234def5678", false, "box"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished(Plan, "gate", core, 0, TimeSpan.FromSeconds(42), "Passed!"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted(Plan, "gate", docs, "docs", "npm run docs-build", "abc1234def5678", true, "box"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished(Plan, "gate", docs, 1, TimeSpan.FromSeconds(7), "error TS2304"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<ReleaseResult>(new ReleaseNode(gate, "gater"), ct)).Released.ShouldBeTrue();

        // A review's findings and a person's decision on one.
        var review = NodeClaim.KeyFor(Plan, "review");
        (await bus.InvokeAsync<ClaimResult>(new ClaimNode(review, Plan, "review", "reviewer", NodeClaim.DefaultLease), ct)).Claim.ShouldNotBeNull();
        var submitted = await bus.InvokeAsync<ReviewCommandResult>(new SubmitReview(Plan, "review", "reviewer", "Read the whole branch.",
            [new ReviewFindingSpec("Null check", "The send path takes a null.", "high"), new ReviewFindingSpec("Typo", "In the docs.", "low")]), ct);
        submitted.Errors.ShouldBeEmpty();
        (await bus.InvokeAsync<ReviewCommandResult>(new RejectFinding(Plan, "review", "f2", "not worth it", "jeremy"), ct))
            .Errors.ShouldBeEmpty();

        // Repository facts and a note, which is also a memory.
        (await bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("JasperFx/jasperfx", null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryGate("JasperFx/jasperfx", "CommitGate", "./build.sh CommitGate", ["compile", "tests"], null, "agent"), ct))
            .Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<RepositoryCommandResult>(new AddRepositoryNote("JasperFx/jasperfx", "## Codegen\nStatic in CI.", "agent"), ct)).Succeeded.ShouldBeTrue();

        // Memories: recorded, revised, linked, one archived.
        (await bus.InvokeAsync<MemoryCommandResult>(new RecordMemory("sqlite-busy", "SQLite busy under load", "Retry the write; the file has one writer.",
            "gotcha", ["sqlite", "fisher"], "repository", "JasperFx/jasperfx", 0.8, "a gate run", false, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<MemoryCommandResult>(new RecordMemory("train-order", "Train order", "JasperFx, then Weasel, then the stores.",
            "decision", ["train"], null, null, null, null, true, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<MemoryCommandResult>(new ReviseMemory("sqlite-busy", null, "Retry the write; the file has exactly one writer.", null, null, null, "clearer", "agent"), ct))
            .Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<MemoryCommandResult>(new LinkMemories("sqlite-busy", "train-order", "relates-to", "agent"), ct)).Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<MemoryCommandResult>(new RecordMemory("old", "Old advice", "Superseded.", null, null, null, null, null, null, false, "agent"), ct))
            .Succeeded.ShouldBeTrue();
        (await bus.InvokeAsync<MemoryCommandResult>(new ArchiveMemory("old", "superseded", "agent"), ct)).Succeeded.ShouldBeTrue();

        // Observations, the way the pollers record them: GitHub, NuGet, a pin, Bobcat runs and spec verdicts, a baseline.
        var recorder = host.Recorder;
        (await recorder.RecordAsync(new GitHubObservation("JasperFx/jasperfx#1100", "issue", "open", "Fix the thing", [], [], [], false, Noon), ct)).ShouldBeTrue();
        (await recorder.RecordAsync(new GitHubObservation("JasperFx/jasperfx#1100", "issue", "closed", "Fix the thing", [], [], [], false, Noon.AddHours(1)), ct)).ShouldBeTrue();
        (await recorder.RecordAsync(new GitHubObservation("JasperFx/jasperfx#1100", "issue", "open", "Fix the thing again", [], [], [], false, Noon.AddHours(2)), ct)).ShouldBeTrue();
        (await recorder.RecordAsync(new NuGetObservation("nuget.org", "JasperFx.Events", ["2.95.0", "2.96.0"], null, Noon), ct)).ShouldBeTrue();
        (await recorder.RecordAsync(new PackagePin("JasperFx/bobcat", "JasperFx.Events", "2.95.0", "Directory.Packages.props", Noon), ct)).ShouldBeTrue();
        var run = Guid.Parse("8a8b6f0e-0d49-4b55-8d3f-1a2b3c4d5e03");
        (await recorder.RecordAsync(new BobcatObservation([new BobcatRun(run, "suite", true, false, 0, Noon, $"{Plan}/gate/core", 10, 10, 10, 0, 0, 0)], null, Noon), ct))
            .ShouldBeTrue();
        (await recorder.RecordAsync(new SpecEvidenceObservation([new SpecVerdict("Cart/Adding an item", "CleanPass", run, Noon)], null, Noon), ct)).ShouldBeTrue();
        await recorder.CaptureBaselineAsync(Plan, "ship", "2.96.0", ct);

        // An observed stream compacted, as db-compact and the retention service leave one: a Compacted<T> event in it.
        // Fisher 2 refuses to compact what the critterstack-live subscription has not processed yet.
        await host.WaitForProjectionsAsync();
        var compactor = new ObservationCompactor(host.Store);
        (await compactor.CompactAsync(keep: 1, ct: ct)).ShouldNotBeEmpty();

        // Events earlier versions wrote that nothing writes now: they must still load.
        var at = Noon;
        await using (var session = host.Store.LightweightSession())
        {
            session.Events.Append(PlanRecord.KeyFor(Plan),
                new NodeExpedited("fix", "jeremy", at),
                new NodeMarkedForCloud("fix", "jeremy", at),
                new NodeCloudMarkWithdrawn("fix", "jeremy", at),
                new PlanRealizeIssuesSet(true, "jeremy", at));
            session.Events.StartStream<AgentDeclaration>("declaration/old-session",
                new AgentDeclared("old-session", "claude", "box", "/code/x", "JasperFx/x", "main", "fix it", "reading", at, at.AddMinutes(30)),
                new AgentActivityReported("writing", at.AddMinutes(1), at.AddMinutes(31)),
                new AgentDeparted("done", at.AddMinutes(2)));
            session.Events.StartStream<SessionJournal>("journal/old-session",
                new SessionBegan("old-session", "startup", "/code/x", "opus", at),
                new SessionCommitted("old-session", "abc1234", "main", "Fix it", "/code/x", at.AddMinutes(1)),
                new SessionOpenedPullRequest("old-session", "https://github.com/JasperFx/x/pull/1", at.AddMinutes(2)),
                new SessionEnded("old-session", "exit", at.AddMinutes(3)));
            session.Events.StartStream<AgentSessionState>("session/old-session",
                // Written while this event's observation was plain JSON (between the cuts and critterstack#17); the fixture holds that.
                new AgentSessionObserved(JsonSerializer.Deserialize<AgentSessionObservation>("""{ "sessionId": "old-session", "state": "running" }""",
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))!));
            await session.SaveChangesAsync(ct);
        }
    }

    private static string versionOf(string assembly)
        => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == assembly)?.GetName().Version?.ToString() ?? "?";

    /// <summary>
    /// A copy of the fixture's database in a temporary folder, migrated to today's names as a start-up migrates the default
    /// file (<see cref="Persistence.EarlierStoreMigration.Run"/>), and a host opened on the result.
    /// </summary>
    private static async Task<CritterStackHost> openCopyAsync(string fixture, string name)
    {
        var folder = Path.Combine(fixturesDirectory(), fixture);
        var source = Directory.GetFiles(folder, "*.db").ShouldHaveSingleItem($"the fixture {folder} holds no single database");

        var directory = Directory.CreateTempSubdirectory($"{name}-").FullName;
        File.Copy(source, Path.Combine(directory, Path.GetFileName(source)));

        var target = Path.Combine(directory, Persistence.CritterStackStorage.DatabaseFileName);
        var migration = Persistence.EarlierStoreMigration.Run($"Data Source={target}");
        migration.Failed.ShouldBeFalse(migration.Message);
        if (Path.GetFileName(source) != Persistence.CritterStackStorage.DatabaseFileName) migration.Migrated.ShouldBeTrue();

        return await CritterStackHost.StartAsync(name, dbPath: target);
    }

    private static IReadOnlyList<StoredEvent> manifest(string fixture)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixturesDirectory(), fixture, "manifest.json")));
        return document.RootElement.GetProperty("Events").Deserialize<List<StoredEvent>>()!;
    }

    [Theory, MemberData(nameof(Fixtures))]
    public async Task every_event_an_earlier_store_holds_still_reads_back_as_its_type(string fixture)
    {
        var expected = manifest(fixture);
        expected.Count.ShouldBeGreaterThan(50);

        await using var host = await openCopyAsync(fixture, "earlier-store-events");

        // Opening the store migrated the file; nothing was lost or renamed on the way.
        eventsIn(host.DbPath).Take(expected.Count).ShouldBe(expected);

        await using var session = host.Store.QuerySession();
        foreach (var stream in expected.GroupBy(x => x.Stream))
        {
            var events = await session.Events.FetchStreamAsync(stream.Key, token: ct);
            events.Select(x => x.Version).ShouldBe(stream.Select(x => x.Version), $"stream {stream.Key}");
            events.ShouldAllBe(x => x.Data != null);
            events.Select(x => x.EventTypeName).ShouldBe(stream.Select(x => x.Type), $"stream {stream.Key}");
        }
    }

    [Theory, MemberData(nameof(Fixtures))]
    public async Task every_snapshot_an_earlier_store_holds_is_still_what_its_stream_folds_to(string fixture)
    {
        await using var host = await openCopyAsync(fixture, "earlier-store-snapshots");

        var mismatches = new List<string>();

        async Task check<T>(Func<T, string> keyOf) where T : class
        {
            await using var session = host.Store.QuerySession();
            var documents = await session.Query<T>().ToListAsync(ct);
            foreach (var document in documents)
            {
                var rebuilt = await session.Events.AggregateStreamAsync<T>(keyOf(document), token: ct);
                if (JsonSerializer.Serialize(document) != JsonSerializer.Serialize(rebuilt)) mismatches.Add($"{typeof(T).Name} {keyOf(document)}");
            }
        }

        await check<PlanRecord>(x => x.Id);
        await check<RepositoryRecord>(x => x.Id);
        await check<NodeClaim>(x => x.Id);
        await check<MachineSlots>(x => x.Id);
        await check<GitHubIssueState>(x => x.Id);
        await check<PackageFeedState>(x => x.Id);
        await check<PackagePinState>(x => x.Id);
        await check<BobcatRunsState>(x => x.Id);
        await check<GateEvidence>(x => x.Id);
        await check<ReviewRecord>(x => x.Id);
        await check<SpecEvidenceState>(x => x.Id);
        await check<PublishBaseline>(x => x.Id);
        await check<MemoryRecord>(x => x.Id);

        mismatches.ShouldBeEmpty();
    }

    [Theory, MemberData(nameof(Fixtures))]
    public async Task an_earlier_store_derives_the_same_plan_and_takes_new_writes(string fixture)
    {
        await using var host = await openCopyAsync(fixture, "earlier-store-plan");

        var plan = (await host.Plans.LoadAsync(ct)).Find(Plan).ShouldNotBeNull();
        var status = PlanStatus.For(plan, await host.Reader.LoadAsync(ct));
        var nodes = status.Nodes.ToDictionary(x => x.Id);

        // The fixture's go-ahead folds to nothing (critterstack#41): no need, no hold, and the plan loads.
        nodes["fix"].Needs.ShouldNotContain("go-ahead");
        nodes["fix"].Merge.ShouldBe("merge-on-green");
        nodes["fix"].PersonNote.ShouldNotBeNull().Text.ShouldBe("Watch the inline send path.");
        nodes["demo"].Status.ShouldBe("done");
        nodes["gate"].Steps.ShouldNotBeNull().Select(x => (x.Id, x.State)).ShouldBe([("core", "passed"), ("docs", "failed")]);
        nodes["slice"].Status.ShouldBe("done");
        status.Lead.ShouldNotBeNull();

        // The timeline reads every stream the plan's nodes have.
        (await PlanTimeline.LoadAsync(host.Store, Plan, plan.Document.Nodes, 50, ct)).ShouldNotBeEmpty();

        // Memories recall through the full-text index the file already had.
        (await host.MemorySearch.SearchAsync(new MemoryQuery("busy writer"), ct)).Select(x => x.Memory.Id).ShouldContain(MemoryRecord.KeyFor("sqlite-busy"));
        (await host.Memories.FindAsync("old", ct)).ShouldNotBeNull().Archived.ShouldBeTrue();

        (await host.Repositories.LoadAsync(ct)).Find("JasperFx/jasperfx").ShouldNotBeNull().Gates.Select(x => x.Name).ShouldContain("CommitGate");

        // And it takes new writes on old streams.
        (await host.Bus.InvokeAsync<PlanCommandResult>(new AddPlanNote(Plan, "fix", "Still here after the upgrade.", null, "jeremy"), ct)).EventsAppended.ShouldBe(1);
        (await host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor(Plan, "gate"), Plan, "gate", "gater", NodeClaim.DefaultLease), ct)).Claim.ShouldNotBeNull();
        (await host.Recorder.RecordAsync(new GitHubObservation("JasperFx/jasperfx#1100", "issue", "closed", "Fix the thing again", [], [], [], false, Noon.AddHours(3)), ct))
            .ShouldBeTrue();
    }
}
