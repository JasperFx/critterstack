using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>Every action a person owes a plan, in one place, and a stalled plan saying so.</summary>
public class PlanNeedsTests
{
    private static NodeStatusView node(string id, string status, bool ready = true, string kind = "issue")
        => new(id, kind, $"Title of {id}", status, ready, null, null, null, null, null, null, []);

    [Fact]
    public void ready_work_with_nothing_running_is_stalled_and_says_what_a_person_owes()
    {
        var needs = PlanNeeds.For([node("a", "unrealized")])!;

        needs.Stalled.ShouldBeTrue();
        needs.Headline.ShouldBe(PlanNeeds.StalledHeadline);
        needs.Actions.Single().Title.ShouldBe("Bind an issue");
    }

    [Fact]
    public void ready_work_nobody_has_claimed_is_stalled_with_nothing_owed()
    {
        var needs = PlanNeeds.For([node("a", "waiting", kind: "test-run-gate") with { Launch = new NodeLaunch(LaunchReasons.Next, "") }])!;

        needs.Stalled.ShouldBeTrue();
        needs.Headline.ShouldBe(PlanNeeds.UnclaimedHeadline);
        needs.Actions.ShouldBeEmpty();
    }

    [Fact]
    public void a_running_plan_is_never_called_stalled()
    {
        var needs = PlanNeeds.For(
        [
            node("a", "unrealized"),
            node("b", "claimed") with { ClaimedBy = "claude", ClaimHealth = CritterStack.Coordination.Sessions.ClaimHealth.Held },
        ])!;

        needs.Stalled.ShouldBeFalse();
        needs.Headline.ShouldBe(PlanNeeds.WorkingHeadline);
        needs.Actions.Single().Title.ShouldBe("Bind an issue");
    }

    [Fact]
    public void a_plan_that_needs_nothing_says_nothing()
    {
        PlanNeeds.For([node("a", "done", ready: false)]).ShouldBeNull();
        PlanNeeds.For([node("a", "running", ready: false)]).ShouldBeNull();
    }

    [Fact]
    public void every_action_a_person_owes_is_grouped_by_what_they_do()
    {
        var needs = PlanNeeds.For(
        [
            node("bump-a", "waiting", kind: "consume") with { BumpDue = "2.97.0" },
            node("bump-b", "waiting", kind: "consume") with { BumpDue = "2.97.0" },
            node("unbound", "unrealized"),
            node("review", "open") with { ForPerson = true, Unblocks = 6 },
            node("half", "partial", ready: false),
        ])!;

        needs.Actions.Select(x => (x.Kind, x.Count)).ShouldBe([("partial", 1), ("person", 1), ("bump", 2), ("bind", 1)]);
        needs.Actions.Single(x => x.Kind == "bump").Items[0].Label.ShouldContain("2.97.0 has shipped");
        needs.Actions.Single(x => x.Kind == "person").Items[0].Label.ShouldBe("Title of review");
    }

    [Fact]
    public void no_need_line_says_its_leverage_in_its_own_words_since_the_badge_says_it()
    {
        // critterstack#47: a person's line read "…: unblocks 2  unblocks 2", its text and the panel's badge both saying it.
        var needs = PlanNeeds.For(
        [
            node("review", "open") with { ForPerson = true, Unblocks = 2, Holds = 2 },
            node("unbound", "unrealized") with { Unblocks = 3, Holds = 3 },
            node("half", "partial", ready: false) with { Unblocks = 4, Holds = 4 },
        ])!;

        needs.Actions.SelectMany(x => x.Items).ShouldAllBe(x => !x.Label.Contains("unblocks"));
        needs.Actions.SelectMany(x => x.Items).Select(x => x.Holds).ShouldAllBe(x => x > 0);
    }

    [Fact]
    public void an_item_never_leaves_out_which_repository_its_node_is_in()
    {
        // nov-5 and critter-stack-net11: three needs titled "Pack --version/--feed", in a plan of 13 repositories.
        var needs = PlanNeeds.For(
        [
            node("jfx-pack", "unrealized") with { Title = "Pack --version/--feed", Repository = "JasperFx/jasperfx" },
            node("weasel-pack", "unrealized") with { Title = "Pack --version/--feed", Repository = "JasperFx/weasel" },
            node("sdk", "unrealized") with { Title = "Install the SDK" },
        ])!;

        needs.Actions.Single().Items.Select(x => (x.Node, x.Repository)).ShouldBe([
            ("jfx-pack", "JasperFx/jasperfx"), ("weasel-pack", "JasperFx/weasel"), ("sdk", (string?)null),
        ]);
    }
}
