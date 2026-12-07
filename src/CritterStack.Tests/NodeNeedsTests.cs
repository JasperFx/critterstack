using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Leads;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// What a person owes on one node, decided by the rule the plan's panel reads, so the card and the panel give one answer and a
/// filter built on the card loses nothing to the panel's <c>MaxItems</c>.
/// </summary>
public class NodeNeedsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static NodeStatusView node(string id, string status = "open", bool ready = true, string kind = "issue", string? merge = "manual-review")
        => new(id, kind, $"Title of {id}", status, ready, null, null, null, null, null, null, []) { Merge = merge };

    private static PullRequestView pr(int number, string state)
        => new(number, $"https://github.com/JasperFx/critterstack/pull/{number}", state, null, null, [], null, null, null, null, null, null);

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
            {string.Join("\n", Enumerable.Range(1, count).Select(n => $"  - id: issue-{n}\n    kind: issue\n    repo: JasperFx/critterstack"))}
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
    public void an_open_pr_owes_a_merge_only_under_manual_review()
    {
        PlanNeeds.Of(node("open") with { Prs = [pr(1, "closed"), pr(2, "open")] }).ShouldBe([NodeNeeds.Merge]);
        PlanNeeds.Of(node("green", merge: "merge-on-green") with { Prs = [pr(1, "open")] }).ShouldBeEmpty();
    }

    [Fact]
    public void a_pr_not_ready_for_review_never_owes_a_person_a_merge()
    {
        // critterstack#61: a draft, a conflict or red CI is the agent side's to fix first. CI still running is ready for review.
        PlanNeeds.Of(node("draft") with { Prs = [pr(1, "draft")] }).ShouldBeEmpty();
        PlanNeeds.Of(node("conflicts") with { Prs = [pr(1, "open") with { Mergeable = "conflicting" }] }).ShouldBeEmpty();
        PlanNeeds.Of(node("red") with { Prs = [pr(1, "open") with { Checks = "failure" }] }).ShouldBeEmpty();
        PlanNeeds.Of(node("running") with { Prs = [pr(1, "open") with { Checks = "pending" }] }).ShouldBe([NodeNeeds.Merge]);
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

        // Eleven issues nobody has filed and bound yet: eleven binds.
        var panel = status.Needs!.Actions.Single(x => x.Kind == NodeNeeds.Bind);
        panel.Count.ShouldBe(11);
        panel.Items.Count.ShouldBe(8);

        status.Nodes.Count(x => x.Needs.Contains(NodeNeeds.Bind)).ShouldBe(11);
    }

    [Fact]
    public void the_card_and_the_panel_give_one_answer()
    {
        NodeStatusView[] own =
        [
            node("asked") with { Question = new ClaimQuestion("q1", "Which?", [], "claude", null, Now), QuestionRoute = QuestionRoutes.Person },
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
            // A merge critterstack stopped (critterstack#39): a person's to look at.
            node("stopped", "pr-open", ready: false, merge: "merge-on-green") with
            {
                Prs = [pr(2, "open")],
                MergeRequest = new CritterStack.Coordination.Merging.MergeRequestView("refused", "lead", Now, 2, Reason: "gh pr merge refused: not mergeable")
            },
        ];

        var panel = PlanNeeds.For(own)!.Actions.ToDictionary(x => x.Kind, x => x.Items.Select(i => i.Node).ToArray());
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
        PlanNeeds.For([both])!.Actions.Single().Count.ShouldBe(2);
    }

    [Fact]
    public void a_pull_request_that_closes_several_nodes_is_one_merge_line_that_unblocks_their_union()
    {
        // critterstack#46: one PR closing six issue nodes read as six merges.
        var shared = pr(6145, "open");
        NodeStatusView closing(string id, int rank, int holds) => node(id) with
        {
            Title = $"Title of {id}", Prs = [shared], Holds = holds, MergeOrder = new MergeOrderView(rank, [], null)
        };
        NodeStatusView[] own = [closing("wv-6128", 2, 3), closing("wv-6126", 1, 2), closing("wv-6127", 3, 1)];

        var merge = PlanNeeds.For(own, ids => ids.Count == 3 ? 4 : 0)!.Actions.Single(x => x.Kind == NodeNeeds.Merge);

        merge.Count.ShouldBe(1);
        var line = merge.Items.Single();
        line.Label.ShouldBe("PR #6145 closes Title of wv-6126, Title of wv-6128, +1");
        line.Node.ShouldBe("wv-6126");

        // With the PR's own title read, it leads, and the issues are counted (critterstack#61).
        NodeStatusView titled(NodeStatusView x) => x with { Prs = [shared with { Title = "7.0 fixes: Oracle dead-letter duplicates" }] };
        PlanNeeds.For(own.Select(titled).ToList())!.Actions.Single(x => x.Kind == NodeNeeds.Merge).Items.Single().Label
            .ShouldBe("PR #6145: 7.0 fixes: Oracle dead-letter duplicates · closes 3 issues");
        line.Nodes.ShouldBe(["wv-6126", "wv-6128", "wv-6127"]);
        line.Holds.ShouldBe(4);

        // Each card still owes its own merge.
        own.ShouldAllBe(x => PlanNeeds.Of(x).Contains(NodeNeeds.Merge));
    }

    [Fact]
    public void what_several_nodes_hold_together_counts_a_shared_dependent_once()
    {
        NodeStatusView open(string id) => node(id, "waiting", ready: false);
        var views = new Dictionary<string, NodeStatusView> { ["p/a"] = open("a"), ["p/b"] = open("b"), ["p/shared"] = open("shared"), ["p/after"] = open("after") };
        var dependents = new Dictionary<string, List<string>> { ["p/a"] = ["p/shared"], ["p/b"] = ["p/shared"], ["p/shared"] = ["p/after"] };

        NodeStances.HeldBy(["p/a", "p/b"], dependents, views).ShouldBe(2);
        NodeStances.HeldBy(["p/a"], dependents, views).ShouldBe(2);
    }

    [Fact]
    public void a_question_with_the_lead_is_not_a_persons_need()
    {
        var asked = node("asked") with { Question = new ClaimQuestion("q1", "Which?", [], "claude", null, Now), QuestionRoute = QuestionRoutes.Lead };

        PlanNeeds.Of(asked).ShouldBeEmpty();
        PlanNeeds.Of(asked with { QuestionRoute = QuestionRoutes.Person }).ShouldBe([NodeNeeds.Question]);
    }

    [Fact]
    public void a_ready_unbound_issue_needs_a_person_to_bind_it()
    {
        PlanNeeds.Of(node("unbound", "unrealized")).ShouldBe([NodeNeeds.Bind]);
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
        borrowed.Needs.ShouldBe([NodeNeeds.Bind]);
    }

    [Fact]
    public void a_pin_with_its_bump_pr_open_is_never_asked_of_a_person_as_a_bump()
    {
        // The pin rides the runner's pin-bump PR. Under manual review that is a merge for a person, never a second ask to bump.
        var due = node("wv-take-weasel", "waiting", kind: "consume", merge: null) with { BumpDue = "9.49.0" };
        PlanNeeds.Of(due).ShouldBe([NodeNeeds.Bump]);

        PlanNeeds.Of(due with { Prs = [pr(40, "open")], Merge = "manual-review" }).ShouldBe([NodeNeeds.Merge]);
        PlanNeeds.Of(due with { Prs = [pr(40, "open")], Merge = "merge-on-green" }).ShouldBeEmpty();

        // Closed unmerged, the pin is a person's to bump again.
        PlanNeeds.Of(due with { Prs = [pr(40, "closed")], Merge = "manual-review" }).ShouldBe([NodeNeeds.Bump]);
    }
}
