using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Runner;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#178: what a run-plan worker starts with. On 2026-10-26 eight unattended workers of one plan each inherited the user's
/// interactive model (Fable), every Stoat tool and every user skill: ~110K tokens before the first thing they did, ~$95.
/// </summary>
public class WorkerLaunchTests
{
    private static LauncherProfile claude => LauncherProfiles.BuiltIn["claude"];
    private static LauncherProfile codex => LauncherProfiles.BuiltIn["codex"];

    // ------------------------------------------------------------------- 1. an explicit worker model

    [Fact]
    public void a_claude_worker_asked_for_nothing_gets_stoats_documented_default_never_the_users_interactive_one()
    {
        var choice = WorkerModel.Resolve(node: null, run: null, plan: null, claude);
        choice.Model.ShouldBe(WorkerModel.Default);
        choice.Model.ShouldBe("claude-sonnet-5-5");
        choice.Describe().ShouldBe("claude-sonnet-5-5");

        var launch = LauncherProfiles.Render(claude, "p", null, choice.Model, "abc", "--dangerously-skip-permissions", []);
        var at = launch.Arguments.ToList().IndexOf("--model");
        at.ShouldBeGreaterThan(0, "a claude worker launched with no --model inherits ~/.claude/settings.json");
        launch.Arguments[at + 1].ShouldBe("claude-sonnet-5-5");
    }

    [Fact]
    public void the_most_specific_word_on_the_model_wins_node_then_run_then_plan_then_default()
    {
        WorkerModel.Resolve("claude-opus-5-5", "haiku", "fable", claude).ShouldBe(new WorkerModelChoice("claude-opus-5-5", "node"));
        WorkerModel.Resolve(null, "haiku", "fable", claude).ShouldBe(new WorkerModelChoice("haiku", "--model"));
        WorkerModel.Resolve(null, null, "fable", claude).ShouldBe(new WorkerModelChoice("fable", "plan"));
        WorkerModel.Resolve(" ", null, null, claude).Source.ShouldBe(WorkerModel.DefaultSource);
        WorkerModel.Resolve("claude-opus-5-5", null, null, claude).Describe().ShouldBe("claude-opus-5-5 (node)");
    }

    [Fact]
    public void a_launcher_with_no_default_leaves_an_unasked_model_to_the_tool_and_says_so()
    {
        var choice = WorkerModel.Resolve(null, null, null, codex);
        choice.Model.ShouldBeNull();
        choice.Describe().ShouldBe("the tool's own model");
        LauncherProfiles.Render(codex, "p", null, choice.Model, null, null, []).Arguments.ShouldNotContain("--model");
    }

    // ------------------------------------------------------------------- 2. a worker MCP profile

    [Fact]
    public void a_worker_is_handed_the_worker_profile_of_the_stoat_mcp_server()
    {
        using var json = System.Text.Json.JsonDocument.Parse(LauncherProfiles.StoatMcpConfig("http://localhost:5526/"));
        json.RootElement.GetProperty("mcpServers").GetProperty("stoat").GetProperty("url").GetString()
            .ShouldBe("http://localhost:5526/api/mcp?profile=worker");
        McpProfiles.All.ShouldContainKey(McpProfiles.Worker);
    }

    // ------------------------------------------------------------------- 3. a lean launch

    [Fact]
    public void a_lean_claude_worker_starts_without_the_users_mcp_servers_settings_and_skills_and_gets_its_own_back_as_a_plugin()
    {
        var errors = new List<string>();
        var launch = LauncherProfiles.Render(claude, "p", null, "claude-sonnet-5-5", "abc", "--dangerously-skip-permissions", errors,
            LauncherProfiles.StoatMcpConfig("http://localhost:5526"), lean: true, skillsDir: "/home/x/.stoat/worker-skills/ui");

        errors.ShouldBeEmpty();
        var arguments = launch.Arguments.ToList();
        arguments.ShouldContain("--strict-mcp-config");
        arguments[arguments.IndexOf("--setting-sources") + 1].ShouldBe("project,local");
        arguments[arguments.IndexOf("--plugin-dir") + 1].ShouldBe("/home/x/.stoat/worker-skills/ui");
        // --strict-mcp-config keeps the servers --mcp-config names: Stoat's, or a lean worker could not ask a person.
        arguments.ShouldContain("--mcp-config");
    }

    [Fact]
    public void a_worker_launched_without_lean_is_launched_exactly_as_before()
    {
        var launch = LauncherProfiles.Render(claude, "p", null, null, "abc", null, []);
        launch.Arguments.ShouldNotContain("--strict-mcp-config");
        launch.Arguments.ShouldNotContain("--setting-sources");
        launch.Arguments.ShouldNotContain("--plugin-dir");
    }

    [Fact]
    public void lean_on_a_launcher_with_no_lean_mode_is_refused_not_dropped()
    {
        var errors = new List<string>();
        LauncherProfiles.Render(codex, "p", null, null, null, null, errors, lean: true);
        errors.ShouldContain(x => x.Contains("no lean mode"));
    }

    [Fact]
    public void a_lean_worker_keeps_the_plans_skills_and_the_one_its_prompt_names_and_only_the_installed_ones()
    {
        var installed = new HashSet<string> { "/s/critterstack-sdd-code-from-specs", "/s/wolverine-handlers-fundamentals" };
        var (included, missing) = LeanWorkers.Choose(["wolverine-handlers-fundamentals", "not-installed"], "/s", installed.Contains);

        included.ShouldBe(["critterstack-sdd-code-from-specs", "wolverine-handlers-fundamentals"]);
        missing.ShouldBe(["not-installed"]);
    }

    [Fact]
    public void the_lean_plugin_links_exactly_the_kept_skills_and_forgets_one_the_plan_dropped()
    {
        var root = Path.Combine(Path.GetTempPath(), "stoat-lean-tests", Guid.NewGuid().ToString("N"));
        var userSkills = Path.Combine(root, "skills");
        foreach (var skill in new[] { "critterstack-sdd-code-from-specs", "alpha", "beta" })
        {
            Directory.CreateDirectory(Path.Combine(userSkills, skill));
            File.WriteAllText(Path.Combine(userSkills, skill, "SKILL.md"), $"---\nname: {skill}\n---\n");
        }

        try
        {
            var plugin = Path.Combine(root, "plugin");
            var first = LeanWorkers.Prepare("ui", ["alpha", "beta"], userSkills, plugin);
            first.PluginDir.ShouldBe(plugin);
            File.ReadAllText(Path.Combine(plugin, ".claude-plugin", "plugin.json")).ShouldContain(LeanWorkers.PluginName);
            Directory.GetFileSystemEntries(Path.Combine(plugin, "skills")).Select(Path.GetFileName).Order()
                .ShouldBe(["alpha", "beta", "critterstack-sdd-code-from-specs"]);
            File.Exists(Path.Combine(plugin, "skills", "alpha", "SKILL.md")).ShouldBeTrue("a link to the user's own skill, read through");

            LeanWorkers.Prepare("ui", ["alpha"], userSkills, plugin);
            Directory.GetFileSystemEntries(Path.Combine(plugin, "skills")).Select(Path.GetFileName).Order()
                .ShouldBe(["alpha", "critterstack-sdd-code-from-specs"]);
            Directory.Exists(Path.Combine(userSkills, "beta")).ShouldBeTrue("dropping a link never touches the skill it pointed at");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void with_no_installed_skill_there_is_no_plugin_to_hand_over()
    {
        LeanWorkers.Prepare("ui", ["nope"], Path.Combine(Path.GetTempPath(), "stoat-no-skills-" + Guid.NewGuid().ToString("N")), "/nowhere")
            .PluginDir.ShouldBeNull();
    }

    // ------------------------------------------------------------------- 4. --max-total-usd without --budget-usd

    [Fact]
    public void without_a_per_attempt_budget_the_total_counts_what_the_agents_reported()
    {
        var limits = new LoopLimits(MaxTotalUsd: 20);

        LoopStop.Reason(limits, new LoopProgress(0, TimeSpan.Zero, 0, SpentUsd: 19.99), nextAttemptUsd: null).ShouldBeNull();
        LoopStop.Reason(limits, new LoopProgress(0, TimeSpan.Zero, 0, SpentUsd: 22.46), nextAttemptUsd: null)
            .ShouldNotBeNull().ShouldContain("reported $22.46");
    }

    [Fact]
    public void with_a_per_attempt_budget_the_total_still_counts_the_budgets_handed_out()
    {
        var limits = new LoopLimits(MaxTotalUsd: 10);
        LoopStop.Reason(limits, new LoopProgress(6, TimeSpan.Zero, 0, SpentUsd: 1), nextAttemptUsd: 5).ShouldNotBeNull().ShouldContain("total budget");
    }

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

    [Fact]
    public void a_running_agents_claim_is_renewed_well_inside_its_lease()
    {
        var at = new DateTimeOffset(2026, 10, 31, 0, 13, 0, TimeSpan.Zero);

        ClaimRenewals.Due(at, at.AddMinutes(9)).ShouldBeFalse();
        ClaimRenewals.Due(at, at.AddMinutes(10)).ShouldBeTrue();
        (ClaimRenewals.Every * 2).ShouldBeLessThan(Stoat.Coordination.Claims.NodeClaim.DefaultLease);
    }
}
