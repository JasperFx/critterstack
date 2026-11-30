using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#178: what a run-plan worker starts with. On 2026-10-26 eight unattended workers of one plan each inherited the user's
/// interactive model (Fable), every Stoat tool and every user skill: ~110K tokens before the first thing they did, ~$95.
/// </summary>
public class WorkerLaunchTests
{

    // ------------------------------------------------------------------- 1. an explicit worker model

    // ------------------------------------------------------------------- 2. a worker MCP profile

    // ------------------------------------------------------------------- 3. a lean launch

    // ------------------------------------------------------------------- 4. --max-total-usd without --budget-usd

    // ------------------------------------------------------------------- stoat#185: which skills a node's work uses

    private static PlanNode launched(PlanNodeKind kind, params string[] skills)
        => new() { Id = "x", Kind = kind, Title = "x", DependsOn = [], Skills = skills };

    [Fact]
    public void a_nodes_skills_win_then_the_plans_then_the_default_for_its_kind()
    {
        WorkerSkills.For(launched(PlanNodeKind.Slice, "own"), ["plan"]).ShouldBe(["own"]);
        WorkerSkills.For(launched(PlanNodeKind.Slice), ["plan"]).ShouldBe(["plan"]);
        WorkerSkills.For(launched(PlanNodeKind.Slice), []).ShouldBe([WorkerSkills.CodeFromSpecs]);
        WorkerSkills.For(launched(PlanNodeKind.Issue), []).ShouldBeEmpty();
    }

    [Fact]
    public void a_node_no_agent_works_uses_no_skills_whatever_the_plan_says()
    {
        WorkerSkills.For(launched(PlanNodeKind.Publish), ["plan"]).ShouldBeEmpty();
    }

    [Fact]
    public void a_skill_that_is_not_installed_is_never_named_and_a_plugin_skill_cannot_be_looked_for()
    {
        var (named, missing) = WorkerSkills.Installed(["here", "gone", "productivity:memory"], x => x == "here");

        named.ShouldBe(["here", "productivity:memory"]);
        missing.ShouldBe(["gone"]);
    }

    // ------------------------------------------------------------------- stoat#201: a running agent's claim

}
