using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Supervisor;

namespace CritterStack.Tests;

/// <summary>
/// A supervisor's asserted observation (critterstack#8): a fact the monitor has not seen yet, recorded with who and when, which
/// advances the node waiting on it at once, and which the next sweep that reads the subject confirms or contradicts, visibly, on the
/// node and on the stream.
/// </summary>
public class AssertedObservationTests : IAsyncLifetime
{
    private const string Plan = "asserted";

    private const string Document = """
        schema: 1
        plan: asserted
        nodes:
          - id: change
            kind: pr
            repo: JasperFx/bobcat
            pr: 7
          - id: next
            kind: issue
            repo: JasperFx/bobcat
            issue: 8
            depends_on: [change]
          - id: fix
            kind: issue
            repo: JasperFx/bobcat
            issue: 1
          - id: ship
            kind: publish
            package: Bobcat.Ui
            version: 1.2.0
        """;

    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("asserted");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task observePr(string state, DateTimeOffset at)
        => _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/bobcat#7", "pr", state, "the change", [], [], [], false, at,
            Checks: "success", HeadSha: "aaa1111aaa", MergedAt: state == "merged" ? at : null, MergeCommit: state == "merged" ? "bbb2222bbb" : null), ct);

    private Task<AssertionResult> assert(string kind, string? subject = null, string? package = null, string? version = null, DateTimeOffset? at = null)
        => _host.Bus.InvokeAsync<AssertionResult>(new AssertObservation(kind, subject, null, package, version, "supervisor", "session-9",
            "merged it myself", at), ct);

    private async Task<NodeStatusView> node(string id)
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))[Plan].Nodes.Single(x => x.Id == id);

    private AssertedObservationJudge judge(TimeSpan grace)
        => new(_host.Reader, _host.Store, _host.Reads, new AssertionGrace(grace, grace), _host.Runtime, _host.Signal, NullLogger<AssertedObservationJudge>.Instance);

    [Fact]
    public async Task an_asserted_merge_advances_the_waiting_node_before_the_sweep_sees_it()
    {
        await observePr("open", DateTimeOffset.UtcNow);
        (await node("change")).Status.ShouldNotBe("done");
        (await node("next")).Ready.ShouldBeFalse();

        var result = await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7");
        result.Appended.ShouldBeTrue();
        result.Assertion!.AssertionId.ShouldBe("pr-merged/jasperfx/bobcat#7");

        var change = await node("change");
        change.Status.ShouldBe("done");
        var said = change.Asserted.ShouldHaveSingleItem();
        (said.Kind, said.By, said.State, said.Note, said.Session).ShouldBe((AssertedKinds.PrMerged, "supervisor", AssertionStates.Pending, "merged it myself", "session-9"));
        (await node("next")).Ready.ShouldBeTrue();

        // What the monitor observed is untouched: the stream reports from it, and the judge reads it.
        (await _host.Reader.LoadAsync(ct)).ObservedGitHub.Find("JasperFx/bobcat#7")!.State.ShouldBe("open");
    }

    [Fact]
    public async Task an_asserted_merge_closes_the_issue_its_pr_closes_on_the_default_branch()
    {
        await _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/bobcat#1", "issue", "open", "fix", [], [],
            [new ClosingPr(12, "open", false, "success", HeadSha: "ccc", Base: "main")], false, DateTimeOffset.UtcNow), ct);
        (await node("fix")).Status.ShouldBe("pr-open");

        await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#12");

        var fix = await node("fix");
        fix.Status.ShouldBe("done");
        fix.Asserted!.Single().Subject.ShouldBe("JasperFx/bobcat#12");
    }

    [Fact]
    public async Task a_sweep_that_sees_the_merge_confirms_it_and_the_stream_says_so()
    {
        await observePr("open", DateTimeOffset.UtcNow.AddMinutes(-1));
        await _host.Feed.PassAsync(ct);

        await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7");
        var recorded = await _host.Feed.PassAsync(ct);
        var said = recorded.Single(x => x.Kind == SupervisorKinds.AssertionRecorded);
        (said.By, said.Repository, said.Pr, said.State).ShouldBe(("supervisor", "JasperFx/bobcat", 7, AssertionStates.Pending));
        said.Nodes.Select(x => x.Node).ShouldContain("change");
        // The asserted merge moved the node, and the stream says so; it never reports the PR merged, which the monitor has not seen.
        recorded.ShouldContain(x => x.Kind == SupervisorKinds.NodeStatus && x.Nodes.Single().Node == "change" && x.State == "done");
        recorded.ShouldNotContain(x => x.Kind == SupervisorKinds.PrMerged);

        await observePr("merged", DateTimeOffset.UtcNow);
        var verdict = (await judge(TimeSpan.Zero).JudgeAsync(ct)).Single();
        verdict.State.ShouldBe(AssertionStates.Confirmed);

        var confirmed = await _host.Feed.PassAsync(ct);
        confirmed.ShouldContain(x => x.Kind == SupervisorKinds.AssertionConfirmed && x.Pr == 7);
        confirmed.Single(x => x.Kind == SupervisorKinds.PrMerged).Sha.ShouldBe("bbb2222bbb");

        var change = await node("change");
        change.Status.ShouldBe("done");
        change.Asserted.ShouldBeNull();
    }

    [Fact]
    public async Task a_sweep_that_reads_the_pr_still_open_after_the_grace_contradicts_it_on_the_node_and_the_stream()
    {
        await observePr("open", DateTimeOffset.UtcNow.AddMinutes(-1));
        await _host.Feed.PassAsync(ct);
        await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7", at: DateTimeOffset.UtcNow.AddSeconds(-5));
        await _host.Feed.PassAsync(ct);

        // The next sweep reads it, still open: not news to the store, but a read all the same.
        await observePr("open", DateTimeOffset.UtcNow);
        var verdict = (await judge(TimeSpan.Zero).JudgeAsync(ct)).Single();
        verdict.State.ShouldBe(AssertionStates.Contradicted);
        verdict.Detail!.ShouldContain("open");

        var change = await node("change");
        change.Status.ShouldNotBe("done");
        var said = change.Asserted.ShouldHaveSingleItem();
        said.State.ShouldBe(AssertionStates.Contradicted);
        said.Detail.ShouldBe(verdict.Detail);
        (await node("next")).Ready.ShouldBeFalse();

        var events = await _host.Feed.PassAsync(ct);
        var contradicted = events.Single(x => x.Kind == SupervisorKinds.AssertionContradicted);
        (contradicted.By, contradicted.Pr, contradicted.Detail).ShouldBe(("supervisor", 7, verdict.Detail));
        contradicted.Nodes.Select(x => x.Node).ShouldContain("change");
        // The node goes back, and the PR is never reported as reopening: the monitor never saw it merge.
        events.ShouldContain(x => x.Kind == SupervisorKinds.NodeStatus && x.Nodes.Single().Node == "change" && x.From == "done");
        events.ShouldNotContain(x => x.Kind == SupervisorKinds.PrReopened);
    }

    [Fact]
    public async Task a_sweep_from_before_the_assertion_never_judges_it()
    {
        await observePr("open", DateTimeOffset.UtcNow.AddMinutes(-2));
        await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7");

        (await judge(TimeSpan.Zero).JudgeAsync(ct)).ShouldBeEmpty();
        (await node("change")).Asserted!.Single().State.ShouldBe(AssertionStates.Pending);
    }

    [Fact]
    public async Task a_read_inside_the_grace_never_contradicts_it()
    {
        await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7");
        await observePr("open", DateTimeOffset.UtcNow);

        (await judge(TimeSpan.FromMinutes(5)).JudgeAsync(ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task asserting_the_same_fact_while_it_is_pending_records_nothing()
    {
        (await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7")).Appended.ShouldBeTrue();
        var again = await assert(AssertedKinds.PrMerged, "jasperfx/BOBCAT#7");
        again.Succeeded.ShouldBeTrue();
        again.Appended.ShouldBeFalse();
    }

    [Fact]
    public async Task a_contradicted_fact_can_be_asserted_again_and_is_judged_again()
    {
        await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7", at: DateTimeOffset.UtcNow.AddSeconds(-5));
        await observePr("open", DateTimeOffset.UtcNow);
        (await judge(TimeSpan.Zero).JudgeAsync(ct)).Single().State.ShouldBe(AssertionStates.Contradicted);

        var again = await assert(AssertedKinds.PrMerged, "JasperFx/bobcat#7");
        again.Appended.ShouldBeTrue();
        again.Assertion!.State.ShouldBe(AssertionStates.Pending);
        (await node("change")).Status.ShouldBe("done");
    }

    [Fact]
    public async Task an_asserted_issue_close_advances_its_node()
    {
        await _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/bobcat#1", "issue", "open", "fix", [], [], [], false, DateTimeOffset.UtcNow), ct);
        await assert(AssertedKinds.IssueClosed, "JasperFx/bobcat#1");
        (await node("fix")).Status.ShouldBe("done");

        await _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "fix", [], [], [], false, DateTimeOffset.UtcNow), ct);
        (await judge(TimeSpan.Zero).JudgeAsync(ct)).Single().State.ShouldBe(AssertionStates.Confirmed);
    }

    [Fact]
    public async Task an_asserted_package_version_advances_its_publish_until_its_feed_says_otherwise()
    {
        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Bobcat.Ui", ["1.1.0"], null, DateTimeOffset.UtcNow.AddMinutes(-1)), ct);
        var before = (await node("ship")).Status;
        before.ShouldNotBe("done");

        await assert(AssertedKinds.PackagePublished, package: "Bobcat.Ui", version: "1.2.0", at: DateTimeOffset.UtcNow.AddSeconds(-5));
        var ship = await node("ship");
        ship.Status.ShouldBe("done");
        ship.Asserted!.Single().Version.ShouldBe("1.2.0");

        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Bobcat.Ui", ["1.1.0"], null, DateTimeOffset.UtcNow), ct);
        var verdict = (await judge(TimeSpan.Zero).JudgeAsync(ct)).Single();
        verdict.State.ShouldBe(AssertionStates.Contradicted);
        verdict.Detail!.ShouldContain("newest 1.1.0");
        (await node("ship")).Status.ShouldBe(before);
    }

    [Fact]
    public async Task an_unreachable_feed_never_contradicts_a_package_assertion()
    {
        await assert(AssertedKinds.PackagePublished, package: "Bobcat.Ui", version: "1.2.0", at: DateTimeOffset.UtcNow.AddSeconds(-5));
        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Bobcat.Ui", [], "503 from the feed", DateTimeOffset.UtcNow), ct);

        (await judge(TimeSpan.Zero).JudgeAsync(ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task an_assertion_needs_a_kind_a_subject_and_a_name()
    {
        (await assert("pr-approved", "JasperFx/bobcat#7")).Errors.ShouldContain(x => x.Contains("'kind'"));
        (await assert(AssertedKinds.PrMerged, "bobcat 7")).Errors.ShouldContain(x => x.Contains("owner/name#n"));
        (await assert(AssertedKinds.PackagePublished, package: "Bobcat.Ui", version: "soon")).Errors.ShouldContain(x => x.Contains("'version'"));

        var nameless = await _host.Bus.InvokeAsync<AssertionResult>(new AssertObservation(AssertedKinds.IssueClosed, "JasperFx/bobcat#1", null, null, null, " "), ct);
        nameless.Errors.ShouldContain(x => x.Contains("'by'"));
    }

    [Fact]
    public async Task the_mcp_tool_records_who_and_when()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-3);
        var answer = JsonDocument.Parse(await SupervisorTools.AssertObservation(_host.Bus, AssertedKinds.PrMerged, "lead-agent", "JasperFx/bobcat#7",
            at: at.ToString("O"), note: "merged on green", cancellationToken: ct)).RootElement;

        answer.GetProperty("recorded").GetBoolean().ShouldBeTrue();
        answer.GetProperty("state").GetString().ShouldBe(AssertionStates.Pending);
        var said = answer.GetProperty("assertion");
        said.GetProperty("by").GetString().ShouldBe("lead-agent");
        said.GetProperty("at").GetDateTimeOffset().ToUnixTimeSeconds().ShouldBe(at.ToUnixTimeSeconds());

        JsonDocument.Parse(await SupervisorTools.AssertObservation(_host.Bus, AssertedKinds.PrMerged, "lead-agent", "JasperFx/bobcat#7",
            at: "next tuesday", cancellationToken: ct)).RootElement.GetProperty("error").GetString()!.ShouldContain("ISO 8601");
    }

    [Fact]
    public void a_merge_found_only_among_an_issues_closing_prs_is_still_confirmed()
    {
        var gitHub = new GitHubStatusCache();
        var at = DateTimeOffset.UtcNow;
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "fix", [], [], [new ClosingPr(12, "merged", true)], false, at));
        var assertion = new AssertedObservation();
        assertion.Apply(new ObservationAsserted("pr-merged/jasperfx/bobcat#12", AssertedKinds.PrMerged, "JasperFx/bobcat#12", "JasperFx/bobcat", 12,
            null, null, null, "supervisor", null, null, at.AddMinutes(-1), at.AddMinutes(-1)));

        AssertedObservations.Judge(assertion, gitHub, new NuGetStatusCache(), _ => null, AssertionGrace.Default)!.Verdict
            .ShouldBe(AssertionStates.Confirmed);
    }

    private const string Releases = """
        schema: 1
        plan: releases
        nodes:
          - id: publish-1-2-5
            kind: publish
            package: Bobcat
            version: 1.2.5
          - id: publish-1-2-6
            kind: publish
            package: Bobcat
            version: 1.2.6
        """;

    private async Task<NodeStatusView> release(string id)
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["releases"].Nodes.Single(x => x.Id == id);

    [Fact]
    public async Task a_package_assertion_is_only_ever_on_the_publish_its_version_finishes()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("releases", Releases, "seed"), ct)).Succeeded.ShouldBeTrue();
        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Bobcat", ["1.2.4"], null, DateTimeOffset.UtcNow.AddMinutes(-1)), ct);
        await _host.Feed.PassAsync(ct);

        // Two versions of one package asserted: each lands on its own node, and neither on the other's.
        await assert(AssertedKinds.PackagePublished, package: "Bobcat", version: "1.2.5", at: DateTimeOffset.UtcNow.AddSeconds(-5));
        await assert(AssertedKinds.PackagePublished, package: "Bobcat", version: "1.2.6", at: DateTimeOffset.UtcNow.AddSeconds(-5));

        var older = await release("publish-1-2-5");
        var newer = await release("publish-1-2-6");
        (older.Status, newer.Status).ShouldBe(("done", "done"));
        older.Asserted!.Single().Version.ShouldBe("1.2.5");
        newer.Asserted!.Single().Version.ShouldBe("1.2.6");

        var recorded = await _host.Feed.PassAsync(ct);
        recorded.Single(x => x.Kind == SupervisorKinds.AssertionRecorded && x.Version == "1.2.5").Nodes.Select(x => x.Node).ShouldBe(["publish-1-2-5"]);
        recorded.Single(x => x.Kind == SupervisorKinds.AssertionRecorded && x.Version == "1.2.6").Nodes.Select(x => x.Node).ShouldBe(["publish-1-2-6"]);

        // The next sweep lists 1.2.5 and not 1.2.6: one confirmed, one contradicted, each on its own node.
        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Bobcat", ["1.2.4", "1.2.5"], null, DateTimeOffset.UtcNow), ct);
        (await judge(TimeSpan.Zero).JudgeAsync(ct)).Select(x => (x.Version, x.State))
            .ShouldBe([("1.2.5", AssertionStates.Confirmed), ("1.2.6", AssertionStates.Contradicted)], ignoreOrder: true);

        older = await release("publish-1-2-5");
        newer = await release("publish-1-2-6");
        (older.Status, older.Asserted).ShouldBe(("done", null));
        newer.Status.ShouldBe("waiting");
        var contradicted = newer.Asserted.ShouldHaveSingleItem();
        (contradicted.Version, contradicted.State).ShouldBe(("1.2.6", AssertionStates.Contradicted));

        var judged = await _host.Feed.PassAsync(ct);
        judged.Single(x => x.Kind == SupervisorKinds.AssertionConfirmed).Nodes.Select(x => x.Node).ShouldBe(["publish-1-2-5"]);
        judged.Single(x => x.Kind == SupervisorKinds.AssertionContradicted).Nodes.Select(x => x.Node).ShouldBe(["publish-1-2-6"]);
    }

    [Fact]
    public void a_bump_publish_takes_only_a_version_that_satisfies_its_bump_above_its_baseline()
    {
        var baselines = new PublishBaselines();
        baselines.Capture("releases", "minor", "1.2.4");
        var minor = new PlanNode { Id = "minor", Title = "minor", Kind = PlanNodeKind.Publish, Package = "Bobcat", Feed = "nuget.org", Bump = BumpKind.Minor, DependsOn = [] };

        PlanStatus.PublishTakes("releases", minor, null, "1.3.0", baselines).ShouldBeTrue();
        PlanStatus.PublishTakes("releases", minor, null, "1.2.5", baselines).ShouldBeFalse();
        PlanStatus.PublishTakes("releases", minor, null, "1.2.3", baselines).ShouldBeFalse();
        PlanStatus.PublishTakes("releases", minor with { Id = "unseen" }, null, "1.3.0", baselines).ShouldBeFalse();
        PlanStatus.PublishTakes("releases", minor with { Bump = null, Version = "1.2.5" }, null, "1.2.5", baselines).ShouldBeTrue();
    }

    [Fact]
    public void two_versions_of_one_package_asserted_together_are_both_laid_over_the_feed()
    {
        var nuGet = new NuGetStatusCache();
        var at = DateTimeOffset.UtcNow;
        nuGet.Upsert(new NuGetObservation("nuget.org", "Bobcat", ["1.2.4"], null, at));
        var pending = new[] { "1.2.5", "1.2.6" }.Select(version =>
        {
            var assertion = new AssertedObservation();
            assertion.Apply(new ObservationAsserted($"package-published/nuget.org/bobcat@{version}", AssertedKinds.PackagePublished,
                $"nuget.org/Bobcat@{version}", null, null, "nuget.org", "Bobcat", version, "supervisor", null, null, at, at));
            return assertion;
        });

        var (_, laid) = AssertedObservations.Overlay(new GitHubStatusCache(), nuGet, pending);
        laid.Find("nuget.org", "Bobcat")!.Versions.ShouldBe(["1.2.4", "1.2.5", "1.2.6"]);
    }
}

