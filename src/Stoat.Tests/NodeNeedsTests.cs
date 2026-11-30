using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Leads;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#210: what a person owes on one node, decided by the rule the plan's panel reads, so the card and the panel give one answer and a
/// filter built on the card loses nothing to the panel's <c>MaxItems</c>.
/// </summary>
public class NodeNeedsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static NodeStatusView node(string id, string status = "open", bool ready = true, string kind = "issue", string? merge = "manual-review")
        => new(id, kind, $"Title of {id}", status, ready, null, null, null, null, null, null, []) { Merge = merge };

    private static PullRequestView pr(int number, string state)
        => new(number, $"https://github.com/JasperFx/stoat/pull/{number}", state, null, null, [], null, null, null, null, null, null);

    private static RegisteredPlan plan(string yaml, Func<PlanDocument, PlanDocument>? change = null)
    {
        var parsed = PlanParser.Parse(yaml);
        parsed.Errors.ShouldBeEmpty();
        var document = change is null ? parsed.Document! : change(parsed.Document!);
        return new RegisteredPlan(document.Plan, PlanSource.Store, document, null, Now, []);
    }

    private static string issues(string slug, int count)
        => $"""
            schema: 1
            plan: {slug}
            nodes:
            {string.Join("\n", Enumerable.Range(1, count).Select(n => $"  - id: issue-{n}\n    kind: issue\n    repo: JasperFx/stoat\n    issue: {n}"))}
            """;

    [Fact]
    public void an_issue_with_no_open_pr_never_owes_a_merge_under_manual_review()
    {
        PlanNeeds.Of(node("no-pr")).ShouldNotContain(NodeNeeds.Merge);
        PlanNeeds.Of(node("empty") with { Prs = [] }).ShouldNotContain(NodeNeeds.Merge);
        PlanNeeds.Of(node("closed") with { Prs = [pr(1, "closed")] }).ShouldNotContain(NodeNeeds.Merge);
        PlanNeeds.Of(node("merged") with { Prs = [pr(1, "merged")] }).ShouldNotContain(NodeNeeds.Merge);
    }

    [Fact]
    public void an_open_or_draft_pr_owes_a_merge_only_under_manual_review()
    {
        PlanNeeds.Of(node("open") with { Prs = [pr(1, "closed"), pr(2, "open")] }).ShouldBe([NodeNeeds.Merge]);
        PlanNeeds.Of(node("draft") with { Prs = [pr(1, "draft")] }).ShouldBe([NodeNeeds.Merge]);
        PlanNeeds.Of(node("green", merge: "merge-on-green") with { Prs = [pr(1, "open")] }).ShouldBeEmpty();
    }

    [Fact]
    public void a_persons_node_called_manual_review_owes_person_and_not_merge()
    {
        var review = new NodeStatusView("manual-review", "person", "Manual review: the store", "open", true, null, null, null, null, null, null, []) { ForPerson = true };

        PlanNeeds.Of(review).ShouldBe([NodeNeeds.Person]);
    }

    [Fact]
    public void a_node_keeps_its_need_past_the_panels_max_items()
    {
        var status = PlanStatus.ForAll(new PlanRegistry([plan(issues("net11", 11))]), ObservationStores.Empty())["net11"];

        var panel = status.Needs!.Actions.Single(x => x.Kind == NodeNeeds.GoAhead);
        panel.Count.ShouldBe(11);
        panel.Items.Count.ShouldBe(8);

        status.Nodes.Count(x => x.Needs.Contains(NodeNeeds.GoAhead)).ShouldBe(11);
    }

    [Fact]
    public void the_card_and_the_panel_give_one_answer()
    {
        NodeStatusView[] own =
        [
            node("asked") with { Question = new ClaimQuestion("q1", "Which?", [], "claude", null, Now), QuestionRoute = QuestionRoutes.Person },
            node("waiting") with { Launch = new NodeLaunch(LaunchReasons.GoAhead, "") },
            node("reviewing") with { Prs = [pr(1, "open")] },
            node("half", "partial", ready: false),
            node("found", "findings", ready: false, kind: "review", merge: null),
            node("yours") with { ForPerson = true },
            node("pin", "waiting", kind: "consume", merge: null) with { BumpDue = "2.97.0" },
            node("diamond", "done", kind: "consume", merge: null, ready: false) with { VersionSkew = ["Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0"] },
            node("unbound", "unrealized"),
            node("ship", "waiting", kind: "publish", merge: null) with { RehearsedBy = "ship-local" },
            node("broke", "done", ready: false) with
            {
                BrokeBase = new BrokeBaseView("JasperFx/bobcat", "main", "7c438f1aa", 819, "https://github.com/JasperFx/bobcat/pull/819", ["build"], ["NETSDK1045"], Now)
            },
            node("nothing", "done", ready: false),
        ];

        var panel = PlanNeeds.For("cw", own, [])!.Actions.ToDictionary(x => x.Kind, x => x.Items.Select(i => i.Node).ToArray());
        var cards = own.SelectMany(x => PlanNeeds.Of(x).Select(need => (Need: need, x.Id)))
            .GroupBy(x => x.Need).ToDictionary(g => g.Key, g => g.Select(x => (string?)x.Id).ToArray());

        cards.Keys.ShouldBe(NodeNeeds.All, ignoreOrder: true);
        cards.Keys.ShouldBe(panel.Keys, ignoreOrder: true);
        foreach (var (need, nodes) in cards) nodes.ShouldBe(panel[need]);
    }

    [Fact]
    public void one_node_with_two_open_prs_owes_one_need_and_the_panel_still_lists_both()
    {
        var both = node("both") with { Prs = [pr(1, "open"), pr(2, "open")] };

        PlanNeeds.Of(both).ShouldBe([NodeNeeds.Merge]);
        PlanNeeds.For("cw", [both], [])!.Actions.Single().Count.ShouldBe(2);
    }

    [Fact]
    public void a_question_with_the_lead_is_not_a_persons_need()
    {
        var asked = node("asked") with { Question = new ClaimQuestion("q1", "Which?", [], "claude", null, Now), QuestionRoute = QuestionRoutes.Lead };

        PlanNeeds.Of(asked).ShouldBeEmpty();
        PlanNeeds.Of(asked with { QuestionRoute = QuestionRoutes.Person }).ShouldBe([NodeNeeds.Question]);
    }

    [Fact]
    public void an_unbound_issue_needs_no_bind_when_the_plans_runners_create_issues()
    {
        var unbound = node("unbound", "unrealized");

        PlanNeeds.Of(unbound).ShouldBe([NodeNeeds.Bind]);
        PlanNeeds.Of(unbound, realizeIssues: true).ShouldBeEmpty();
    }

    [Fact]
    public void realizing_issues_reaches_the_stamped_node()
    {
        const string unbound =
            """
            schema: 1
            plan: unbound
            nodes:
              - id: write-it
                kind: issue
                repo: JasperFx/stoat
            """;

        var stamped = (bool realize) => PlanStatus.ForAll(new PlanRegistry([plan(unbound, x => x with { RealizeIssues = realize })]), ObservationStores.Empty())["unbound"].Nodes.Single();

        stamped(false).Needs.ShouldContain(NodeNeeds.Bind);
        stamped(true).Needs.ShouldNotContain(NodeNeeds.Bind);
    }

    [Fact]
    public void starting_a_runner_stays_on_the_repository_and_never_reaches_a_node()
    {
        var status = PlanStatus.ForAll(new PlanRegistry([plan(issues("idle", 1))]), ObservationStores.Empty())["idle"];

        var panel = PlanNeeds.For("idle", [node("a")], [new PlanRunnerRow("JasperFx/stoat", PlanRunnerRows.NoRunner, "", 1, 0, [], null, null)])!;
        panel.Actions.Single().Kind.ShouldBe("start-runner");

        NodeNeeds.All.ShouldNotContain("start-runner");
        NodeNeeds.All.ShouldNotContain("start-paused");
        status.Nodes.SelectMany(x => x.Needs).ShouldAllBe(x => NodeNeeds.All.Contains(x));
    }

    [Fact]
    public void a_full_agent_cap_never_takes_a_go_ahead_off_the_card_or_the_panel()
    {
        var capped = plan(issues("capped", 2), x => x with { AgentCap = 1 });
        var held = new NodeClaim
        {
            Id = NodeClaim.KeyFor("capped", "issue-1"),
            Plan = "capped",
            NodeId = "issue-1",
            Agent = "agent-a",
            ClaimedAt = Now,
            ExpiresAt = Now.AddMinutes(25)
        };

        var status = PlanStatus.ForAll(new PlanRegistry([capped]), ObservationStores.Empty() with { Claims = new ClaimSnapshot([held]) })["capped"];

        status.AgentCap!.Full.ShouldBeTrue();
        status.Nodes.Single(x => x.Id == "issue-2").Needs.ShouldBe([NodeNeeds.GoAhead]);
        status.Needs!.Actions.Single(x => x.Kind == NodeNeeds.GoAhead).Items.Single().Node.ShouldBe("issue-2");
    }

    [Fact]
    public void a_borrowed_node_carries_its_repository_and_its_home_plans_needs()
    {
        const string upstream =
            """
            schema: 1
            plan: upstream
            nodes:
              - id: fix
                kind: issue
                repo: JasperFx/jasperfx
                issue: 700
            """;
        const string downstream =
            """
            schema: 1
            plan: downstream
            nodes:
              - id: wait
                kind: test-run-gate
                depends_on: [upstream/fix]
            """;

        var borrowed = PlanStatus.ForAll(new PlanRegistry([plan(upstream), plan(downstream)]), ObservationStores.Empty())["downstream"].Borrowed.Single();

        borrowed.Repository.ShouldBe("JasperFx/jasperfx");
        borrowed.Needs.ShouldBe([NodeNeeds.GoAhead]);
    }

    [Fact]
    public void a_pin_with_its_bump_pr_open_is_never_asked_of_a_person_as_a_bump()
    {
        // stoat#226: the pin rides the runner's pin-bump PR. Under manual review that is a merge for a person, never a second ask to bump.
        var due = node("wv-take-weasel", "waiting", kind: "consume", merge: null) with { BumpDue = "9.49.0" };
        PlanNeeds.Of(due).ShouldBe([NodeNeeds.Bump]);

        PlanNeeds.Of(due with { Prs = [pr(40, "open")], Merge = "manual-review" }).ShouldBe([NodeNeeds.Merge]);
        PlanNeeds.Of(due with { Prs = [pr(40, "open")], Merge = "merge-on-green" }).ShouldBeEmpty();

        // Closed unmerged, the pin is a person's to bump again.
        PlanNeeds.Of(due with { Prs = [pr(40, "closed")], Merge = "manual-review" }).ShouldBe([NodeNeeds.Bump]);
    }
}
