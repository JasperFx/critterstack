using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>stoat#185: which skills a node's work uses.</summary>
public class WorkerSkillsTests
{
    private static PlanNode node(PlanNodeKind kind, params string[] skills)
        => new() { Id = "x", Kind = kind, Title = "x", DependsOn = [], Skills = skills };

    [Fact]
    public void a_nodes_skills_win_then_the_plans_then_the_default_for_its_kind()
    {
        WorkerSkills.For(node(PlanNodeKind.Slice, "own"), ["plan"]).ShouldBe(["own"]);
        WorkerSkills.For(node(PlanNodeKind.Slice), ["plan"]).ShouldBe(["plan"]);
        WorkerSkills.For(node(PlanNodeKind.Slice), []).ShouldBe([WorkerSkills.CodeFromSpecs]);
        WorkerSkills.For(node(PlanNodeKind.Issue), []).ShouldBeEmpty();
    }

    [Fact]
    public void a_node_no_agent_works_uses_no_skills_whatever_the_plan_says()
    {
        WorkerSkills.For(node(PlanNodeKind.Publish), ["plan"]).ShouldBeEmpty();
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
