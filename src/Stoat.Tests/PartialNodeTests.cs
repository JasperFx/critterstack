using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>stoat#200: a worker's word that it left work out holds a node, even once GitHub says its issue closed.</summary>
public class PartialNodeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("partial-node");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: work
        repos:
          app: JasperFx/app
        nodes:
          - id: page
            kind: issue
            repo: app
            issue: 1528
          - id: after
            kind: test-run-gate
            depends_on: [page]
        """;

    private static readonly string Key = NodeClaim.KeyFor("work", "page");

    private Task<ClaimResult> claim() => _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "work", "page", "worker", TimeSpan.FromMinutes(30)), ct);

    private Task<ReportResult> report(params string[] leftOut)
        => _host.Bus.InvokeAsync<ReportResult>(new ReportNode(Key, "worker", "done what I could", TimeSpan.FromMinutes(30), LeftOut: leftOut, ScopeDone: 2, ScopeTotal: 5), ct);

    private Task release() => _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(Key, "worker"), ct);

    private Task observeTheIssue(string state)
        => _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/app#1528", "issue", state, "t", [], [], [], false, DateTimeOffset.UtcNow), ct);

    private Task closeTheIssue() => observeTheIssue("closed");

    private async Task<(NodeStatusView Page, NodeStatusView After)> status()
    {
        var nodes = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["work"].Nodes;
        return (nodes.Single(x => x.Id == "page"), nodes.Single(x => x.Id == "after"));
    }

    private async Task seed()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("work", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        await observeTheIssue("open");
        (await claim()).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task an_issue_closed_with_work_left_out_never_reads_done()
    {
        await seed();
        await report("the live state page", "the shared reader", "the read capability");
        await release();
        await closeTheIssue();

        var (page, after) = await status();

        page.Status.ShouldBe("partial");
        page.Ready.ShouldBeFalse();
        page.Detail.ShouldContain("partial: 2 of 5");
        page.Detail.ShouldContain("the live state page; the shared reader; the read capability");
        after.Ready.ShouldBeFalse();
    }

    [Fact]
    public async Task an_issue_left_open_with_a_partial_is_held_rather_than_relaunched()
    {
        await seed();
        await report("the rest");
        await release();

        var (page, _) = await status();

        page.Status.ShouldBe("partial");
        page.Ready.ShouldBeFalse();
        ChapterRun.Succeeded(new RunnerNode("page", "issue", "partial", false, null)).ShouldBeTrue();
    }

    [Fact]
    public async Task a_node_still_claimed_is_only_marked_partial_on_the_side()
    {
        await seed();
        await report("the rest");

        var (page, _) = await status();

        page.Status.ShouldNotBe("partial");
        page.Partial.ShouldNotBeNull();
    }

    [Fact]
    public async Task a_person_accepting_lets_what_depends_on_it_go_on_and_the_gap_stays_said()
    {
        await seed();
        await report("the rest");
        await release();
        await closeTheIssue();

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode("work", "page", "jeremy"), ct)).Succeeded.ShouldBeTrue();

        var (page, after) = await status();
        page.Status.ShouldBe("done");
        page.Detail.ShouldBe("accepted as partial by jeremy; left out: the rest");
        after.Ready.ShouldBeTrue();
    }

    [Fact]
    public async Task an_accepted_partial_with_its_pr_open_never_releases_its_dependents()
    {
        // Gotcha 24 (stoat#261): weasel-tfm was accepted with weasel#790 open, and five dependents were cut from master without it.
        await seed();
        await report("the rest");
        await release();
        await _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/app#1528", "issue", "open", "t", [], [],
            [new ClosingPr(1529, "open", false, "success")], false, DateTimeOffset.UtcNow), ct);
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode("work", "page", "jeremy"), ct)).Succeeded.ShouldBeTrue();

        var (page, after) = await status();
        page.Status.ShouldBe("done");
        page.Landing.ShouldBe(new NodeLanding(1529));
        after.Ready.ShouldBeFalse();
        after.Unmet.ShouldBe(["page"]);

        // The PR merges and closes the issue: now it is done for its dependents too.
        await _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/app#1528", "issue", "closed", "t", [], [],
            [new ClosingPr(1529, "merged", true, "success")], false, DateTimeOffset.UtcNow), ct);

        (page, after) = await status();
        page.Landing.ShouldBeNull();
        after.Ready.ShouldBeTrue();
    }

    [Fact]
    public async Task a_withdrawn_acceptance_never_leaves_the_node_counting_as_done()
    {
        // nov-5-releases: five issues stayed open after their partials were accepted, and gating a release on them took a second node.
        await seed();
        await report("the rest");
        await release();
        await closeTheIssue();
        await _host.Bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode("work", "page", "jeremy"), ct);

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode("work", "page", "jeremy", Accept: false), ct)).Succeeded.ShouldBeTrue();

        var (page, after) = await status();
        page.Status.ShouldBe("partial");
        after.Ready.ShouldBeFalse();
    }

    [Fact]
    public async Task a_report_newer_than_the_accept_holds_the_node_again()
    {
        await seed();
        await report("the rest");
        await _host.Bus.InvokeAsync<PlanCommandResult>(new AcceptPartialNode("work", "page", "jeremy"), ct);
        await report("the rest", "something new");
        await release();

        (await status()).Page.Status.ShouldBe("partial");
    }

    [Fact]
    public async Task reporting_nothing_left_clears_it()
    {
        await seed();
        await report("the rest");
        await _host.Bus.InvokeAsync<ReportResult>(new ReportNode(Key, "worker", "finished", TimeSpan.FromMinutes(30), LeftOut: []), ct);
        await release();
        await closeTheIssue();

        var (page, after) = await status();
        page.Status.ShouldBe("done");
        page.Partial.ShouldBeNull();
        after.Ready.ShouldBeTrue();
    }

    [Fact]
    public async Task a_workers_word_never_makes_a_node_done()
    {
        await seed();
        await _host.Bus.InvokeAsync<ReportResult>(new ReportNode(Key, "worker", "all done", TimeSpan.FromMinutes(30), LeftOut: []), ct);
        await release();

        (await status()).Page.Status.ShouldNotBe("done");
    }

    [Fact]
    public void the_prompt_no_longer_tells_a_worker_to_close_the_issue_regardless()
    {
        var node = new RunnerNode("x", "issue", "open", true, null, Repo: "JasperFx/stoat", Approved: true, Ref: "JasperFx/stoat#68");

        var text = RunPlanCommand.issuePrompt("p", new SpawnAgent("x", 1), node, "/w", "b");

        text.ShouldContain("Write \"Fixes #68\" in its description only if every item of the issue is done");
        text.ShouldContain("Otherwise write \"Part of #68\"");
        text.ShouldContain("a brief adds to the issue, it does not shrink it");
    }

    [Fact]
    public void a_worker_can_never_accept_its_own_partial()
    {
        // stoat#244: accepting is a person's, relayed over MCP only by the plan's live lead, and never on a node the lead holds.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("partial") || x.Contains("accept")).ShouldContain("accept_partial");
    }
}
