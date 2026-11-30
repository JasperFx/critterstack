using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Reviews;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#125: a review node before a plan's PR, whose findings become fix nodes only when a person accepts them. Each
/// refusal has a test named for it.
/// </summary>
public class ReviewNodeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: outbox
        nodes:
          - id: branch-green
            kind: test-run-gate
          - id: review
            kind: review
            brief: Look hardest at the inline send path.
            depends_on: [branch-green]
          - id: pr
            kind: test-run-gate
            depends_on: [review]
        """;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("review-node");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("outbox", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private Task claim(string agent = "claude")
        => _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("outbox", "review"), "outbox", "review", agent, NodeClaim.DefaultLease), ct);

    private Task<ReviewCommandResult> submit(params ReviewFindingSpec[] findings)
        => _host.Bus.InvokeAsync<ReviewCommandResult>(new SubmitReview("outbox", "review", "claude", "Read the whole branch.", findings), ct);

    private async Task<NodeStatusView> node(string id)
        => PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("outbox")!, await _host.Reader.LoadAsync(ct)).Nodes.Single(x => x.Id == id);

    private static readonly ReviewFindingSpec Loss =
        new("Inline send only queues on batching transports", "BatchedSender.SendAsync only enqueues: send inline and await the flush.", "critical");

    [Fact]
    public async Task a_reviewers_finding_never_becomes_plan_work_without_a_person_accepting_it()
    {
        await claim();
        (await submit(Loss, new ReviewFindingSpec("InboxStaleTime default", "Make it 5 minutes and say why."))).Succeeded.ShouldBeTrue();

        (await _host.Plans.LoadAsync(ct)).Find("outbox")!.Document!.Nodes.Select(x => x.Id).ShouldBe(["branch-green", "review", "pr"]);
        var review = await node("review");
        review.Status.ShouldBe("findings");
        review.Ready.ShouldBeFalse();
        review.Detail.ShouldBe("2 of 2 findings wait for a person to accept or reject");
        review.Review!.Findings.Select(x => x.Id).ShouldBe(["f1", "f2"]);
    }

    [Fact]
    public async Task a_review_never_decides_its_own_completion()
    {
        await claim();
        await submit();

        // It found nothing, and says so; a person still has to.
        var unsigned = await node("review");
        (unsigned.Status, unsigned.Ready).ShouldBe(("findings", false));
        unsigned.Detail.ShouldBe("the review found nothing — a person signs it off before it counts");

        (await _host.Bus.InvokeAsync<ReviewCommandResult>(new SignOffReview("outbox", "review", "jeremy"), ct)).Appended.ShouldBeTrue();
        (await node("review")).ShouldSatisfyAllConditions(x => x.Status.ShouldBe("done"), x => x.Detail.ShouldBe("found nothing; signed off by jeremy"));

        // And no agent but the plan's live lead, relaying a person's word (stoat#244), can decide a finding or sign a review off.
        RelayedControls.OnlyTheLeadRelays(x => x.Contains("finding") || x.Contains("sign_off") || x.Contains("accept") || x.Contains("review")
                                                && x != "submit_review")
            .ShouldContain("decide_review");
    }

    [Fact]
    public async Task only_the_holder_of_a_review_node_submits_findings()
    {
        (await submit(Loss)).Errors.Single().ShouldContain("claim_node first");

        await claim("codex");
        (await submit(Loss)).Errors.Single().ShouldContain("only the holder submits");

        // A test-run gate takes findings too (stoat#270), from its holder alone; any other kind takes none.
        (await _host.Bus.InvokeAsync<ReviewCommandResult>(new SubmitReview("outbox", "branch-green", "claude", null, [Loss]), ct))
            .Errors.Single().ShouldContain("claim_node first");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AddPlanNode("outbox", new NodeSpec { Id = "xcode", Kind = "person", Title = "Install Xcode" }, "seed"), ct))
            .Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<ReviewCommandResult>(new SubmitReview("outbox", "xcode", "claude", null, [Loss]), ct))
            .Errors.Single().ShouldContain("only a review node or a test-run gate takes findings");
    }

    [Fact]
    public async Task a_resubmission_replaces_only_the_findings_nobody_decided()
    {
        await claim();
        await submit(Loss, new ReviewFindingSpec("Old", "Old brief."));
        await _host.Bus.InvokeAsync<ReviewCommandResult>(new RejectFinding("outbox", "review", "f2", "not a problem", "jeremy"), ct);

        await submit(new ReviewFindingSpec("New", "New brief."));

        (await node("review")).Review!.Findings.Select(x => (x.Id, x.Title, x.Decision)).ShouldBe([
            ("f2", "Old", "rejected"), ("f3", "New", null)]);
    }

    [Fact]
    public void the_proposed_fix_starts_from_what_the_review_started_from_and_takes_a_persons_edits()
    {
        var review = PlanParser.Parse(Document)!.Document!.FindNode("review")!;
        var record = new ReviewRecord { Submitted = true, Findings = [new ReviewFinding("f1", "Loss", "Send inline.", "critical", null)] };

        var proposed = ReviewEndpoints.ProposedFix(review, record, record.Findings[0], null);
        (proposed.Id, proposed.Kind, proposed.Title, proposed.Brief).ShouldBe(("review-f1", "test-run-gate", "Loss", "Send inline."));
        proposed.DependsOn.ShouldBe(["branch-green"]);

        var edited = ReviewEndpoints.ProposedFix(review, record, record.Findings[0], new NodeSpec { Id = "inline-send", Title = "Send inline" });
        (edited.Id, edited.Title, edited.Brief).ShouldBe(("inline-send", "Send inline", "Send inline."));
    }

    [Fact]
    public void the_runner_launches_a_review_and_its_work_ends_at_its_findings()
    {
        ChapterRun.IsLaunchable("review").ShouldBeTrue();
        ChapterRun.Succeeded(new RunnerNode("review", "review", "findings", false, null)).ShouldBeTrue();
        ChapterRun.Succeeded(new RunnerNode("review", "review", "waiting", true, null)).ShouldBeFalse();

        var prompt = RunPlanCommand.reviewPrompt("outbox", new SpawnAgent("review", 1), new RunnerNode("review", "review", "waiting", true, null),
            "/code/wolverine-review", "stoat/outbox/review", integration: "gh-5016", brief: "Look hardest at the inline send path.");
        prompt.ShouldContain("submit_review");
        prompt.ShouldContain("Do NOT change, commit or push any code.");
        prompt.ShouldContain("<brief>\nLook hardest at the inline send path.\n</brief>");
    }
}
