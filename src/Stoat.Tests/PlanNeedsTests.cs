using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;
using Stoat.Coordination.PlanRunners;

namespace Stoat.Tests;

/// <summary>stoat#196: every action a person owes a plan, in one place, and a stalled plan saying so.</summary>
public class PlanNeedsTests
{
    private static NodeStatusView node(string id, string status, bool ready = true, string kind = "issue")
        => new(id, kind, $"Title of {id}", status, ready, null, null, null, null, null, null, []);

    private static PlanRunnerRow row(string repository, string state, int ready = 0)
        => new(repository, state, "", ready, 0, [], null, null);

    [Fact]
    public void ready_work_with_nothing_running_is_stalled_and_says_which_runner_to_start()
    {
        var needs = PlanNeeds.For("cw", [node("a", "open")], [row("JasperFx/wolverine", PlanRunnerRows.NoRunner, ready: 2), row("JasperFx/polecat", PlanRunnerRows.NoWork)])!;

        needs.Stalled.ShouldBeTrue();
        needs.Headline.ShouldBe(PlanNeeds.StalledHeadline);
        var start = needs.Actions.Single();
        start.Title.ShouldBe("Start a runner");
        start.Items.Single().Label.ShouldBe("JasperFx/wolverine (2 ready)");
        start.Items.Single().Command.ShouldContain("stoat run-plan cw <a checkout of JasperFx/wolverine> --watch");
    }

    [Fact]
    public void a_running_plan_is_never_called_stalled()
    {
        var needs = PlanNeeds.For("cw", [node("a", "open") with { Launch = new NodeLaunch(LaunchReasons.GoAhead, "") }], [row("JasperFx/wolverine", PlanRunnerRows.Running)])!;

        needs.Stalled.ShouldBeFalse();
        needs.Headline.ShouldBe(PlanNeeds.WorkingHeadline);
        needs.Actions.Single().Title.ShouldBe("Give a go-ahead");
    }

    [Fact]
    public void a_plan_that_needs_nothing_says_nothing()
    {
        PlanNeeds.For("cw", [node("a", "done", ready: false)], [row("JasperFx/wolverine", PlanRunnerRows.NoWork)]).ShouldBeNull();
        PlanNeeds.For("cw", [node("a", "running", ready: false)], [row("JasperFx/wolverine", PlanRunnerRows.Running)]).ShouldBeNull();
    }

    [Fact]
    public void every_action_a_person_owes_is_grouped_by_what_they_do()
    {
        var needs = PlanNeeds.For("cw",
        [
            node("bump-a", "waiting", kind: "consume") with { BumpDue = "2.97.0" },
            node("bump-b", "waiting", kind: "consume") with { BumpDue = "2.97.0" },
            node("unbound", "unrealized"),
            node("review", "open") with { ForPerson = true, Unblocks = 6 },
            node("half", "partial", ready: false),
        ], [])!;

        needs.Actions.Select(x => (x.Kind, x.Count)).ShouldBe([("partial", 1), ("person", 1), ("bump", 2), ("bind", 1)]);
        needs.Actions.Single(x => x.Kind == "bump").Items[0].Label.ShouldContain("2.97.0 has shipped");
        needs.Actions.Single(x => x.Kind == "person").Items[0].Label.ShouldContain("unblocks 6");
    }

    [Fact]
    public void an_item_never_leaves_out_which_repository_its_node_is_in()
    {
        // nov-5 and critter-stack-net11: three go-aheads titled "Pack --version/--feed", in a plan of 13 repositories (stoat#237).
        var needs = PlanNeeds.For("net11",
        [
            node("jfx-pack", "open") with { Title = "Pack --version/--feed", Repository = "JasperFx/jasperfx", Launch = new NodeLaunch(LaunchReasons.GoAhead, "") },
            node("weasel-pack", "open") with { Title = "Pack --version/--feed", Repository = "JasperFx/weasel", Launch = new NodeLaunch(LaunchReasons.GoAhead, "") },
            node("sdk", "open") with { Title = "Install the SDK", Launch = new NodeLaunch(LaunchReasons.GoAhead, "") },
        ], [])!;

        needs.Actions.Single().Items.Select(x => (x.Node, x.Repository)).ShouldBe([
            ("jfx-pack", "JasperFx/jasperfx"), ("weasel-pack", "JasperFx/weasel"), ("sdk", (string?)null),
        ]);
    }

    [Fact]
    public void a_paused_runner_is_only_an_action_when_it_has_work_to_start()
    {
        PlanNeeds.For("cw", [node("a", "open")], [row("JasperFx/wolverine", PlanRunnerRows.Paused, ready: 1)])!.Actions.Single().Kind.ShouldBe("start-paused");
        PlanNeeds.For("cw", [node("a", "waiting", ready: false)], [row("JasperFx/wolverine", PlanRunnerRows.Paused)]).ShouldBeNull();
    }
}
