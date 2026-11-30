using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Leads;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Sessions;

namespace Stoat.Tests;

/// <summary>
/// stoat#233: every card is in one of five classes, and a waiting card names what it is ultimately waiting on. Found on a 207-node plan,
/// where "waiting" answered neither why nothing moved nor what a person should do.
/// </summary>
public class NodeStanceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static NodeStatusView node(string id, string status = "open", bool ready = true, string kind = "issue", string? merge = "manual-review")
        => new(id, kind, $"Title of {id}", status, ready, null, null, null, null, null, null, []) { Merge = merge };

    private static PullRequestView pr(string state = "open", string? checks = null, string? mergeable = null, BaseRedView? baseRed = null,
        IReadOnlyList<string>? failing = null)
        => new(1, "https://github.com/JasperFx/stoat/pull/1", state, checks, null, failing ?? [], null, mergeable, null, null, null, "main",
            BaseRed: baseRed);

    private static (string Stance, string Why)? stanceOf(NodeStatusView view, IReadOnlyCollection<string>? callouts = null, bool gitHubUnreadable = false)
        => NodeStances.Of(view with { Needs = PlanNeeds.Of(view) }, callouts ?? [], gitHubUnreadable);

    private static RegisteredPlan plan(string yaml)
    {
        var parsed = PlanParser.Parse(yaml);
        parsed.Errors.ShouldBeEmpty();
        return new RegisteredPlan(parsed.Document!.Plan, PlanSource.Store, parsed.Document!, null, Now, []);
    }

    // ------------------------------------------------------------------- the five classes

    [Fact]
    public void a_person_owes_it_reads_you()
    {
        stanceOf(node("go") with { Launch = new NodeLaunch(LaunchReasons.GoAhead, "") })!.Value.ShouldBe((Stances.You, "your go-ahead"));
        stanceOf(node("asked") with { Question = new ClaimQuestion("q1", "Which?", [], "claude", null, Now), QuestionRoute = QuestionRoutes.Person })!.Value.Stance
            .ShouldBe(Stances.You);
        stanceOf(node("review") with { Prs = [pr()] })!.Value.ShouldBe((Stances.You, "your merge"));
        stanceOf(node("half", "partial", ready: false))!.Value.Stance.ShouldBe(Stances.You);
        stanceOf(node("yours") with { ForPerson = true })!.Value.ShouldBe((Stances.You, "your step"));
        stanceOf(node("pin", "waiting", kind: "consume", merge: null) with { BumpDue = "2.100.1" })!.Value.ShouldBe((Stances.You, "your pin bump"));
        stanceOf(node("unbound", "unrealized"))!.Value.ShouldBe((Stances.You, "an issue to bind"));
        stanceOf(node("found", "findings", ready: false, kind: "review", merge: null))!.Value.ShouldBe((Stances.You, "your call on findings"));
    }

    [Fact]
    public void a_done_node_reads_no_stance_unless_a_person_still_owes_it_something()
    {
        stanceOf(node("shipped", "done", ready: false)).ShouldBeNull();

        var skewed = node("pin", "done", ready: false, kind: "consume", merge: null) with { VersionSkew = ["Polecat 5.49.0 needs JasperFx ≥ 2.100.1; JasperFx/wolverine pins 2.100.0"] };
        stanceOf(skewed)!.Value.ShouldBe((Stances.You, "a version to align"));
    }

    [Fact]
    public void something_failed_reads_broken()
    {
        stanceOf(node("gate", "failed", kind: "test-run-gate", merge: null))!.Value.ShouldBe((Stances.Broken, "failed"));
        stanceOf(node("red", merge: "merge-on-green") with { Prs = [pr(checks: "failure")] })!.Value.ShouldBe((Stances.Broken, "CI failing"));
        stanceOf(node("tangled", merge: "merge-on-green") with { Prs = [pr(mergeable: "conflicting")] })!.Value.ShouldBe((Stances.Broken, "its PR conflicts"));
        stanceOf(node("main-red", merge: "merge-on-green") with
            {
                Prs = [pr(checks: "failure", failing: ["build"], baseRed: new BaseRedView("main", ["build"], [], null, null, Now))]
            })!.Value
            .ShouldBe((Stances.Broken, "the base branch is red"));
        stanceOf(node("gave-up"), [ "give-up" ])!.Value.ShouldBe((Stances.Broken, "the runner gave up"));
        stanceOf(node("gone", "claimed") with { ClaimedBy = "claude", ClaimHealth = ClaimHealth.Orphaned })!.Value.ShouldBe((Stances.Broken, "its agent is gone"));
        stanceOf(node("idle", "claimed") with { ClaimedBy = "claude", ClaimHealth = ClaimHealth.Stalled })!.Value.ShouldBe((Stances.Broken, "its agent stalled"));
        stanceOf(node("blind", "unknown"), gitHubUnreadable: true)!.Value.ShouldBe((Stances.Broken, "GitHub cannot be read"));
        stanceOf(node("pr-closed", "abandoned", kind: "pr"))!.Value.Stance.ShouldBe(Stances.Broken);
    }

    [Fact]
    public void an_unknown_gate_is_not_broken_just_because_github_is_unreadable()
    {
        stanceOf(node("gate", "unknown", kind: "test-run-gate", merge: null), gitHubUnreadable: true)!.Value.Stance.ShouldNotBe(Stances.Broken);
    }

    [Fact]
    public void a_node_waiting_for_heavy_work_elsewhere_reads_held_and_names_the_resource()
    {
        // stoat#191 stamps a machine resource as the launch and as WaitingOn, which names it.
        stanceOf(node("wv-gate", kind: "test-run-gate", merge: null) with
            {
                Launch = new NodeLaunch(LaunchReasons.MachineResource, ""), WaitingOn = ["heavy"]
            })!.Value.ShouldBe((Stances.Held, "waiting on heavy"));
    }

    [Fact]
    public void a_control_stopping_a_ready_node_reads_held()
    {
        foreach (var (reason, why) in new[]
                 {
                     (LaunchReasons.Paused, "runner paused"), (LaunchReasons.NoRunner, "no runner"), (LaunchReasons.SessionLimit, "session limit"),
                     (LaunchReasons.Exclusive, "machine reserved"), (LaunchReasons.AgentCap, "agent cap"), (LaunchReasons.Limited, "usage limit"),
                     (LaunchReasons.Slot, "no free slot"), (LaunchReasons.MachineResource, "heavy work elsewhere on the machine")
                 })
        {
            stanceOf(node(reason, kind: "test-run-gate", merge: null) with { Launch = new NodeLaunch(reason, "") })!.Value.ShouldBe((Stances.Held, why));
        }

        stanceOf(node("pg", kind: "test-run-gate", merge: null) with { WaitingOn = ["postgres"] })!.Value.ShouldBe((Stances.Held, "waiting on postgres"));
        stanceOf(node("cloud"), ["cloud"])!.Value.ShouldBe((Stances.Held, "kept for a cloud agent"));
    }

    [Fact]
    public void work_under_way_reads_moving()
    {
        stanceOf(node("claimed", "claimed") with { ClaimedBy = "claude", ClaimHealth = ClaimHealth.Held })!.Value.Stance.ShouldBe(Stances.Moving);
        stanceOf(node("gate", "running", kind: "test-run-gate", merge: null))!.Value.ShouldBe((Stances.Moving, "running"));
        stanceOf(node("next", kind: "test-run-gate", merge: null) with { Launch = new NodeLaunch(LaunchReasons.Next, "") })!.Value.ShouldBe((Stances.Moving, "launching next"));
        stanceOf(node("ci", merge: "merge-on-green") with { Prs = [pr(checks: "pending")] })!.Value.ShouldBe((Stances.Moving, "CI running"));
    }

    [Fact]
    public void an_agent_still_on_a_red_pr_reads_moving_not_broken()
    {
        stanceOf(node("fixing", merge: "merge-on-green") with { ClaimedBy = "claude", ClaimHealth = ClaimHealth.Held, Prs = [pr(checks: "failure")] })!.Value.Stance
            .ShouldBe(Stances.Moving);
    }

    [Fact]
    public void a_healthy_wait_reads_waiting()
    {
        stanceOf(node("later", "waiting", ready: false))!.Value.ShouldBe((Stances.Waiting, "waiting on its dependencies"));
        stanceOf(node("feed", "waiting", kind: "publish", merge: null))!.Value.Stance.ShouldBe(Stances.Waiting);
    }

    // ------------------------------------------------------------------- the refused answers

    [Fact]
    public void a_cards_stance_never_disagrees_with_the_needs_panel()
    {
        var status = PlanStatus.ForAll(new PlanRegistry([plan(
            """
            schema: 1
            plan: net11
            nodes:
              - id: sdk
                kind: issue
                repo: JasperFx/jasperfx
                issue: 1
              - id: tooling
                kind: issue
                repo: JasperFx/marten
                issue: 2
                depends_on: [sdk]
              - id: mine
                kind: person
                title: Release notes
              - id: gate
                kind: test-run-gate
                title: Marten green
                depends_on: [tooling]
            """)]), ObservationStores.Empty())["net11"];

        var panel = status.Needs!.Actions.SelectMany(x => x.Items).Select(x => x.Node).OfType<string>().ToHashSet();
        foreach (var card in status.Nodes)
        {
            (card.Stance == Stances.You).ShouldBe(card.Needs.Count > 0, card.Id);
            (card.Stance == Stances.You).ShouldBe(panel.Contains(card.Id), card.Id);
        }
    }

    [Fact]
    public void a_waiting_card_never_hides_what_it_is_ultimately_waiting_on()
    {
        var registry = new PlanRegistry(
        [
            plan(
                """
                schema: 1
                plan: net11
                nodes:
                  - id: sdk
                    kind: issue
                    repo: JasperFx/jasperfx
                    issue: 1
                  - id: tooling
                    kind: issue
                    repo: JasperFx/marten
                    issue: 2
                    depends_on: [sdk]
                  - id: gate
                    kind: test-run-gate
                    title: Marten green
                    depends_on: [tooling]
                """),
            plan(
                """
                schema: 1
                plan: release
                nodes:
                  - id: ship
                    kind: test-run-gate
                    title: Ship it
                    depends_on: [net11/gate]
                """)
        ]);

        var all = PlanStatus.ForAll(registry, ObservationStores.Empty());
        var net11 = all["net11"].Nodes.ToDictionary(x => x.Id);

        // sdk needs a go-ahead; tooling and the gate wait behind it, two and three steps down.
        net11["sdk"].Stance.ShouldBe(Stances.You);
        net11["sdk"].Holds.ShouldBe(3);

        var gate = net11["gate"];
        gate.Stance.ShouldBe(Stances.Waiting);
        gate.BlockedBy!.Single().ShouldBe(new NodeBlocker("sdk", "net11", Stances.You, "your go-ahead", 3));

        // Across plans: the other plan's card names the root blocker as it would write a reference to it.
        var ship = all["release"].Nodes.Single();
        ship.BlockedBy!.Single().Id.ShouldBe("net11/sdk");
        ship.BlockedByTotal.ShouldBe(1);
    }

    // ------------------------------------------------------------------- where the walk stops

    [Fact]
    public void the_walk_stops_at_a_held_or_broken_node_and_at_a_node_whose_own_dependencies_are_done()
    {
        NodeStatusView view(string id, string status, bool ready, params string[] deps)
            => node(id, status, ready, kind: "test-run-gate", merge: null) with { DependsOn = deps, Plan = "p" };

        var views = new Dictionary<string, NodeStatusView>
        {
            ["p/root"] = view("root", "done", false),
            ["p/paused"] = view("paused", "waiting", true, "root") with { Launch = new NodeLaunch(LaunchReasons.Paused, "") },
            ["p/behind-paused"] = view("behind-paused", "waiting", false, "paused"),
            ["p/running"] = view("running", "running", true, "root"),
            ["p/end"] = view("end", "waiting", false, "behind-paused", "running"),
        };
        var deps = views.ToDictionary(x => x.Key, x => x.Value.DependsOn.Select(d => $"p/{d}").ToArray());
        var dependents = views.Keys.ToDictionary(x => x, x => deps.Where(d => d.Value.Contains(x)).Select(d => d.Key).ToList());

        var stamped = NodeStances.Stamp(views, deps, dependents, new Dictionary<string, IReadOnlyCollection<string>>(), false);

        stamped["p/end"].BlockedBy!.Select(x => (x.Id, x.Stance)).ShouldBe([("paused", Stances.Held), ("running", Stances.Moving)]);
        stamped["p/paused"].Holds.ShouldBe(2);
        stamped["p/root"].Stance.ShouldBeNull();
    }

    [Fact]
    public void a_card_carries_at_most_five_blockers_and_says_how_many_there_were()
    {
        var views = new Dictionary<string, NodeStatusView>();
        var deps = new Dictionary<string, string[]>();
        for (var i = 1; i <= 7; i++)
        {
            views[$"p/up-{i}"] = node($"up-{i}") with { Plan = "p", Launch = new NodeLaunch(LaunchReasons.GoAhead, ""), Needs = [NodeNeeds.GoAhead] };
            deps[$"p/up-{i}"] = [];
        }

        views["p/down"] = node("down", "waiting", ready: false) with { Plan = "p" };
        deps["p/down"] = Enumerable.Range(1, 7).Select(i => $"p/up-{i}").ToArray();
        var dependents = views.Keys.ToDictionary(x => x, x => deps.Where(d => d.Value.Contains(x)).Select(d => d.Key).ToList());

        var down = NodeStances.Stamp(views, deps, dependents, new Dictionary<string, IReadOnlyCollection<string>>(), false)["p/down"];

        down.BlockedBy!.Count.ShouldBe(NodeStances.MaxBlockers);
        down.BlockedByTotal.ShouldBe(7);
    }

    [Fact]
    public void a_dependency_no_loaded_plan_has_is_named_as_a_broken_blocker()
    {
        var views = new Dictionary<string, NodeStatusView> { ["p/down"] = node("down", "waiting", ready: false) with { Plan = "p" } };
        var deps = new Dictionary<string, string[]> { ["p/down"] = ["gone/node"] };

        var down = NodeStances.Stamp(views, deps, new Dictionary<string, List<string>> { ["p/down"] = [] },
            new Dictionary<string, IReadOnlyCollection<string>>(), false)["p/down"];

        down.BlockedBy!.Single().ShouldBe(new NodeBlocker("gone/node", "gone", Stances.Broken, "not in any loaded plan", 0));
    }

    // ------------------------------------------------------------------- leverage

    [Fact]
    public void the_needs_panel_lists_the_node_that_holds_the_most_first()
    {
        var status = PlanStatus.ForAll(new PlanRegistry([plan(
            """
            schema: 1
            plan: net11
            nodes:
              - id: small
                kind: issue
                repo: JasperFx/stoat
                issue: 1
              - id: big
                kind: issue
                repo: JasperFx/stoat
                issue: 2
              - id: one
                kind: test-run-gate
                title: one
                depends_on: [big]
              - id: two
                kind: test-run-gate
                title: two
                depends_on: [one]
            """)]), ObservationStores.Empty())["net11"];

        var goAheads = status.Needs!.Actions.Single(x => x.Kind == NodeNeeds.GoAhead).Items;
        goAheads.Select(x => (x.Node, x.Holds)).ShouldBe([("big", (int?)2), ("small", null)]);
    }
}
