using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Progress;
using CritterStack.Coordination.Supervisor;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary>
/// A progress (critterstack#51) against the real store: commands through Wolverine, events on <c>progress/{id}</c>, the inline
/// snapshot read back. Each test is named for an answer the contract (docs/reference/progress.md) refuses.
/// </summary>
public class ProgressTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("progress");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<ProgressResult> send(object command) => _host.Bus.InvokeAsync<ProgressResult>(command, ct);

    private static ProgressStepSpec step(string id, string? title = null, params ProgressStepSpec[] steps)
        => new(id, title, null, steps.Length == 0 ? null : steps);

    private Task<ProgressResult> start(string id = "pushgate-1", params ProgressStepSpec[] steps)
        => send(new StartProgress(id, "PushGate", "sess-1", null, null, "JasperFx/critterwatch", "push-gate.sh", steps));

    private static ReportProgress report(string step, string? state = null, int? done = null, int? total = null, bool clears = false,
        string? message = null)
        => new("pushgate-1", step, state, done, total, clears, null, null, null, message, false, null, null, null);

    private async Task<ProgressView> read(string id = "pushgate-1")
    {
        await using var session = _host.Store.QuerySession();
        var record = await session.LoadAsync<ProgressRecord>(ProgressRecord.KeyFor(id), ct);
        record.ShouldNotBeNull();
        return ProgressViews.For(record, null, null, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task declared_steps_read_back_nested_and_queued_with_the_leaf_counts()
    {
        (await start("pushgate-1", step("frontend", "Frontend checks"), step("suites", "Gate suites", step("core"), step("explorer")))).Started.ShouldBeTrue();

        var view = await read();

        view.V.ShouldBe(1);
        view.State.ShouldBe("running");
        view.Steps.Select(x => x.Id).ShouldBe(["frontend", "suites"]);
        view.Steps[1].Steps!.Select(x => x.Id).ShouldBe(["core", "explorer"]);
        view.Counts.ShouldBe(new ProgressCounts(3, 0, 0, 0, 0, 3));
    }

    [Fact]
    public async Task a_parent_takes_its_state_from_its_children_until_it_is_reported_itself()
    {
        await start("pushgate-1", step("suites", null, step("core"), step("explorer")));
        await send(report("core", "done"));
        await send(report("explorer", "running", 37, 120));

        var view = await read();

        view.Steps[0].State.ShouldBe("running");
        view.Current.ShouldBe(["explorer"]);
        view.Counts.Done.ShouldBe(1);
        ProgressViews.Summary(view).ShouldBe("PushGate 1/2 · explorer 37/120");

        await send(report("explorer", "failed"));
        (await read()).Steps[0].State.ShouldBe("failed");
    }

    [Fact]
    public async Task a_report_naming_a_step_never_declared_adds_it()
    {
        await start();
        await send(report("docker", "running") with { Title = "Docker reset" });

        var docker = (await read()).Steps.ShouldHaveSingleItem();
        docker.Title.ShouldBe("Docker reset");
        docker.State.ShouldBe("running");
    }

    [Fact]
    public async Task a_report_that_changes_nothing_records_nothing()
    {
        await start("pushgate-1", step("core"));
        (await send(report("core", "running", 10, 100))).Recorded.ShouldBeTrue();
        (await send(report("core", "running", 10, 100))).Recorded.ShouldBeFalse();
    }

    [Fact]
    public async Task a_null_total_makes_it_unknown_and_a_left_out_total_keeps_it()
    {
        await start("pushgate-1", step("core"));
        await send(report("core", "running", 10, 100));
        await send(report("core", done: 20));
        (await read()).Steps[0].Total.ShouldBe(100);

        await send(report("core", clears: true));
        (await read()).Steps[0].Total.ShouldBeNull();
    }

    [Fact]
    public async Task done_above_total_is_refused()
        => (await startThen(report("core", "running", 121, 120))).Errors.ShouldContain("'done' (121) is above 'total' (120)");

    [Fact]
    public async Task a_report_naming_neither_a_step_nor_a_message_is_refused()
    {
        await start();
        (await send(new ReportProgress("pushgate-1", null, null, null, null, false, null, null, null, null, false, null, null, null)))
            .Errors.ShouldContain("a report names a 'step' or carries a 'message'");
    }

    [Fact]
    public async Task a_bare_message_is_a_report_and_a_line_of_history()
    {
        await start();
        await send(new ReportProgress("pushgate-1", null, null, null, null, false, null, null, null, "Resetting Docker", true, null, null, null));

        var view = await read();
        view.Message.ShouldBe("Resetting Docker");
        view.Lines.ShouldHaveSingleItem().Speak.ShouldBeTrue();
    }

    [Fact]
    public async Task a_finished_progress_takes_no_more_reports()
    {
        await start("pushgate-1", step("core"));
        await send(report("core", "failed"));
        var finished = await send(new FinishProgress("pushgate-1", null, null, 1));
        finished.Record!.State.ShouldBe("failed");

        (await send(report("core", "done"))).Conflict.ShouldNotBeNull();
        (await send(new FinishProgress("pushgate-1", "failed", null, null))).Recorded.ShouldBeFalse();
        (await send(new FinishProgress("pushgate-1", "done", null, null))).Conflict.ShouldNotBeNull();
    }

    [Fact]
    public async Task starting_an_open_id_again_adds_only_the_new_steps_and_a_finished_or_renamed_one_is_refused()
    {
        await start("pushgate-1", step("core"));
        var again = await start("pushgate-1", step("core"), step("explorer"));
        again.Started.ShouldBeFalse();
        again.Recorded.ShouldBeTrue();
        (await read()).Steps.Select(x => x.Id).ShouldBe(["core", "explorer"]);

        (await send(new StartProgress("pushgate-1", "Another", null, null, null, null, null, []))).Conflict.ShouldNotBeNull();
        await send(new FinishProgress("pushgate-1", "done", null, null));
        (await start("pushgate-1")).Conflict.ShouldNotBeNull();
    }

    [Fact]
    public async Task an_unknown_progress_is_a_not_found()
        => (await send(report("core", "running"))).NotFound.ShouldBeTrue();

    [Fact]
    public async Task a_step_declared_twice_is_refused()
        => (await start("pushgate-1", step("core"), step("suites", null, step("core")))).Errors
            .ShouldContain("step 'core' is declared twice: step ids are unique within a progress");

    [Fact]
    public async Task a_progress_never_moves_a_nodes_status()
    {
        // Describes, never decides: nothing in a plan's derivation reads progress. The store holds it, the plan status is the same.
        await start("pushgate-1", step("core"));
        await send(report("core", "done"));
        var stores = await _host.Reader.LoadAsync(ct);

        stores.Progress.ShouldHaveSingleItem().ProgressId.ShouldBe("pushgate-1");
        typeof(PlanStatus).Assembly.GetTypes()
            .Where(t => t.Namespace == "CritterStack.Coordination.Plans")
            .SelectMany(t => t.GetMethods())
            .ShouldNotContain(m => m.GetParameters().Any(p => p.ParameterType == typeof(ProgressRecord)));
    }

    [Fact]
    public async Task retention_removes_a_progress_finished_past_it_and_keeps_the_rest()
    {
        await start("old", step("a"));
        await send(new FinishProgress("old", "done", null, null));
        await start("open", step("a"));

        var service = new ProgressRetentionService(_host.Host.Services.GetRequiredService<IDocumentSessionFactory>(),
            _host.Host.Services.GetRequiredService<CritterStack.Coordination.Plans.IStreamPurger>(),
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ProgressRetentionService>.Instance);

        (await service.SweepAsync(TimeSpan.FromDays(7), DateTimeOffset.UtcNow.AddDays(8), ct)).ShouldBe(2);
        (await ProgressReads.AllAsync(_host.Host.Services.GetRequiredService<IDocumentSessionFactory>(), ct)).ShouldBeEmpty();
    }

    private async Task<ProgressResult> startThen(ReportProgress report)
    {
        await start("pushgate-1", step("core"));
        return await send(report);
    }
}

/// <summary>The pure halves of a progress: ids, the list's filter, retention, the stream's facts and the command line.</summary>
public class ProgressRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("PushGate", "pushgate-")]
    [InlineData("Push Gate / CritterWatch!", "push-gate-critterwatch-")]
    [InlineData("  ", "progress-")]
    public void a_minted_id_is_the_names_kebab_and_a_suffix(string name, string prefix)
    {
        var id = ProgressHandler.MintId(name);
        id.ShouldStartWith(prefix);
        ProgressHandler.IsProgressId(id).ShouldBeTrue();
    }

    [Fact]
    public void the_list_by_default_is_the_open_ones_and_those_finished_within_the_hour()
    {
        ProgressRecord record(string id, DateTimeOffset? finished) => new() { Id = ProgressRecord.KeyFor(id), ProgressId = id, Name = id, ReportedAt = Now, FinishedAt = finished };
        var records = new[] { record("open", null), record("recent", Now.AddMinutes(-30)), record("old", Now.AddHours(-2)) };

        ProgressReads.Filter(records, null, null, null, null, null, Now)!.Select(x => x.ProgressId).ShouldBe(["open", "recent"], ignoreOrder: true);
        ProgressReads.Filter(records, null, null, null, null, "all", Now)!.Count.ShouldBe(3);
        ProgressReads.Filter(records, null, null, null, null, "sideways", Now).ShouldBeNull();
    }

    [Fact]
    public void retention_counts_from_the_finish_else_the_last_report()
    {
        var silent = new ProgressRecord { ProgressId = "silent", ReportedAt = Now.AddDays(-8) };
        var busy = new ProgressRecord { ProgressId = "busy", ReportedAt = Now.AddHours(-1) };
        ProgressRetentionService.Expired([silent, busy], TimeSpan.FromDays(7), Now).ShouldHaveSingleItem().ProgressId.ShouldBe("silent");
    }

    [Fact]
    public void the_stream_says_a_progress_started_a_step_moved_and_it_finished()
    {
        var record = new ProgressRecord();
        record.Apply(new ProgressStarted("pg", "PushGate", "sess-1", null, null, null, null, [new ProgressStepSpec("core", "CoreTests")], Now));
        var before = facts(record);

        record.Apply(new ProgressReported("core", "running", null, null, false, null, null, null, null, false, null, null, null, Now));
        var running = facts(record);
        record.Apply(new ProgressFinished("done", null, 0, Now));
        var finished = facts(record);

        SupervisorFacts.Diff(new Dictionary<string, Dictionary<string, string?>>(), before, Now, Now)
            .Select(x => x.Kind).ShouldBe([SupervisorKinds.ProgressStarted]);
        var step = SupervisorFacts.Diff(fields(before), running, Now, Now).ShouldHaveSingleItem();
        step.Kind.ShouldBe(SupervisorKinds.ProgressStep);
        step.Step.ShouldBe("core");
        step.Summary.ShouldBe("PushGate: CoreTests running");
        SupervisorFacts.Diff(fields(running), finished, Now, Now).Select(x => x.Kind).ShouldBe([SupervisorKinds.ProgressFinished]);
    }

    private static IReadOnlyDictionary<string, SupervisorFact> facts(ProgressRecord record)
        => SupervisorFacts.Of(new PlanRegistry([]), new Dictionary<string, PlanStatusView>(), ObservationStores.Empty() with { Progress = [record] },
            new CritterStack.Coordination.GitHub.GitHubSweepState(false, null, new Dictionary<string, (DateTimeOffset Since, string Reason)>()), Now);

    private static IReadOnlyDictionary<string, Dictionary<string, string?>> fields(IReadOnlyDictionary<string, SupervisorFact> facts)
        => facts.ToDictionary(x => x.Key, x => x.Value.Fields.ToDictionary(f => f.Key, f => f.Value));

    [Fact]
    public void the_command_line_reads_its_id_from_the_environment_and_sends_the_session()
    {
        var env = new Dictionary<string, string?> { ["CRITTERSTACK_PROGRESS"] = "pg-1", ["CLAUDE_CODE_SESSION_ID"] = "sess-9" };
        var errors = new List<string>();

        var report = ProgressCommand.Parse(["progress", "report", "--step", "core", "--state", "running", "--done", "3", "--total", "unknown"],
            k => env.GetValueOrDefault(k), errors)!;
        errors.ShouldBeEmpty();
        report.Id.ShouldBe("pg-1");
        report.Body["step"]!.GetValue<string>().ShouldBe("core");
        report.Body.ContainsKey("total").ShouldBeTrue();
        report.Body["total"].ShouldBeNull();

        var start = ProgressCommand.Parse(["progress", "start", "PushGate", "--step", "core:CoreTests", "--run-tag", "pg/core"], k => env.GetValueOrDefault(k), errors)!;
        start.Body["session"]!.GetValue<string>().ShouldBe("sess-9");
        start.Body["steps"]![0]!["title"]!.GetValue<string>().ShouldBe("CoreTests");
        start.Body["steps"]![0]!["runTag"]!.GetValue<string>().ShouldBe("pg/core");
    }

    [Fact]
    public async Task the_command_line_never_fails_the_script_when_no_server_answers()
    {
        var options = new ProgressCommand.Options("start", null, "http://localhost:9", new System.Text.Json.Nodes.JsonObject { ["name"] = "PushGate" });
        using var http = new HttpClient(new RefusingHandler()) { BaseAddress = new Uri("http://localhost:9/") };
        var output = new StringWriter();
        var log = new StringWriter();

        (await ProgressCommand.RunAsync(options, http, output, log)).ShouldBe(0);
        output.ToString().Trim().ShouldStartWith("pushgate-");
        log.ToString().ShouldContain("not recorded");
    }

    private sealed class RefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("connection refused");
    }
}
