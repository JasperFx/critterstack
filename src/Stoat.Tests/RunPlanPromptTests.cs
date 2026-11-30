using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// The two things the runner controls on every invocation, both from #28: what the agent is
/// told about the machine it is sharing, and whether a run that cannot work is allowed to start.
/// </summary>
/// <remarks>
/// The worktree bounds file edits and nothing else. On a box running several sessions and
/// several suites, a slice agent's routine cleanup — <c>pkill -f testhost</c>,
/// <c>docker compose down</c>, <c>dotnet build-server shutdown</c> — reaches straight into
/// other people's work, and on this machine already discarded ~23 minutes of another session's
/// test lanes. The prompt is the only fence the runner can put there.
/// </remarks>
public class RunPlanPromptTests
{
    private static string prompt() => RunPlanCommand.prompt(
        "crittercrush-appointments",
        new SpawnAgent("book-appointment", 1),
        new RunPlanCommand.SliceInfo("Book an appointment", "command", "Scheduling", ["Appointments/Books a slot"]),
        "/code/CritterStackSamples-book-appointment",
        "stoat/crittercrush-appointments/book-appointment");

    [Fact]
    public void the_prompt_forbids_reaching_outside_the_worktree_on_a_shared_machine()
    {
        var text = prompt();

        text.ShouldContain("SHARED");
        text.ShouldContain("pkill");
        text.ShouldContain("build-server shutdown");
        text.ShouldContain("docker compose down");
        // The point is not a list of banned commands but the rule behind it.
        text.ShouldContain("Scope every command to this worktree");
    }

    [Fact]
    public void the_prompt_still_carries_the_claim_the_specs_and_the_branch_bounds()
    {
        var text = prompt();

        text.ShouldContain("ALREADY CLAIMED");
        text.ShouldContain("Appointments/Books a slot");
        text.ShouldContain("stoat/crittercrush-appointments/book-appointment");
        text.ShouldContain("do NOT merge");
    }

    [Theory]
    [InlineData("--dangerously-skip-permissions")]
    [InlineData("--permission-mode acceptEdits")]
    [InlineData("--permission-mode=acceptEdits")]
    [InlineData("--allowedTools Bash,Edit")]
    [InlineData("--verbose --dangerously-skip-permissions")]
    public void a_named_permission_posture_lets_the_run_start(string agentArgs)
        => RunPlanCommand.NamesAPermissionPosture(agentArgs).ShouldBeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("--verbose")]
    // Near-misses must not count: a flag that merely mentions permissions is not a posture.
    [InlineData("--model opus")]
    public void no_permission_posture_is_refused_rather_than_stalling_every_agent(string? agentArgs)
        => RunPlanCommand.NamesAPermissionPosture(agentArgs).ShouldBeFalse();

    // ------------------------------------------------------------------- stoat#68 / #69

    [Fact]
    public void an_issue_agents_work_is_not_done_when_its_pr_opens()
    {
        // stoat#129, #132: agents exited at "PR open" while their PRs went red or conflicting.
        var text = issuePrompt();

        text.ShouldContain("NOT done when the pull request opens");
        text.ShouldContain("gh pr checks <n> --watch");
        text.ShouldContain("re-run the failed jobs");
        text.ShouldContain("once");
        text.ShouldContain("with the evidence");
        text.ShouldContain("Never edit or skip a test");
        text.ShouldContain("keep both sides' intent");
        text.ShouldContain("regenerate generated files rather than hand-merging");
        text.ShouldContain("--force-with-lease");
        text.ShouldContain("ask a person");
    }

    [Fact]
    public void every_agent_is_told_how_to_reach_a_person_with_its_claims_own_identity()
    {
        var mcp = RunPlanCommand.PersonChannel("http://localhost:5526", "bobcat-1-0", "theory-row-identity", "stoat-runner", "abc", mcp: true);
        mcp.ShouldContain("ask_person");
        mcp.ShouldContain("agent 'stoat-runner'");
        mcp.ShouldContain("session 'abc'");

        // Without the MCP server, the prompt never tells the agent to call a tool it does not have.
        var rest = RunPlanCommand.PersonChannel("http://localhost:5526", "bobcat-1-0", "theory-row-identity", "stoat-runner", null, mcp: false);
        rest.ShouldContain("no Stoat MCP tools");
        rest.ShouldContain("http://localhost:5526/api/plans/bobcat-1-0/nodes/theory-row-identity/questions");
        rest.ShouldContain(AgentFinalMessage.Marker);
    }

    private static string issuePrompt() => RunPlanCommand.issuePrompt(
        "train",
        new SpawnAgent("fix-lanes", 1),
        new RunnerNode("fix-lanes", "issue", "open", true, null, Repo: "JasperFx/stoat", Approved: true, Ref: "JasperFx/stoat#68"),
        "/code/stoat-fix-lanes",
        "stoat/train/fix-lanes");

    [Fact]
    public void an_issue_agent_ends_at_a_pr_that_closes_the_issue_and_never_merges_it()
    {
        var text = issuePrompt();

        text.ShouldContain("gh issue view 68 --repo JasperFx/stoat");
        text.ShouldContain("\"Fixes #68\"");
        text.ShouldContain("Do NOT merge it");
        text.ShouldContain("do NOT push to the default branch");
    }

    [Fact]
    public void the_prompt_says_who_merges_by_the_nodes_policy_and_it_is_never_the_agent()
    {
        issuePrompt().ShouldContain("A person reviews and merges");

        var auto = RunPlanCommand.issuePrompt("train", new SpawnAgent("fix-lanes", 1),
            new RunnerNode("fix-lanes", "issue", "open", true, null, Repo: "JasperFx/stoat", Approved: true, Ref: "JasperFx/stoat#68",
                Merge: MergeOnGreen.Policy),
            "/code/stoat-fix-lanes", "stoat/train/fix-lanes");
        auto.ShouldContain("the runner merges your PR once its CI is green");
        auto.ShouldContain("Do NOT merge it");
        auto.ShouldNotContain("A person reviews and merges");
    }

    [Fact]
    public void an_issue_agent_gets_the_same_shared_machine_fence()
    {
        issuePrompt().ShouldContain("do NOT kill processes you did not start");
    }

    // ------------------------------------------------------------------- stoat#97

    private static string gatePrompt() => RunPlanCommand.gatePrompt(
        "serverless-with-outbox",
        new SpawnAgent("core-mode", 1),
        new RunnerNode("core-mode", "test-run-gate", "waiting", true, null,
            Title: "CoreTests green: DurabilityMode.ServerlessWithOutbox"),
        "/code/wolverine-core-mode",
        "stoat/serverless-with-outbox/core-mode");

    [Fact]
    public void a_gate_agent_is_given_the_gate_as_the_plan_states_it_and_the_tag_that_proves_it()
    {
        var text = gatePrompt();

        text.ShouldContain("node 'core-mode'");
        text.ShouldContain("ALREADY CLAIMED");
        text.ShouldContain("CoreTests green: DurabilityMode.ServerlessWithOutbox");
        text.ShouldContain("a test run tagged serverless-with-outbox/core-mode finishes green");
        text.ShouldContain("BOBCAT_RUN_TAG=serverless-with-outbox/core-mode is already set");
        text.ShouldContain("Do NOT set, change or override it");
        // A suite that reports to no Bobcat monitor still has an observed path (stoat#98).
        text.ShouldContain("stoat gate exec -- <command>");
    }

    [Fact]
    public void a_gate_agent_commits_and_never_pushes_or_merges()
    {
        // Commits only where they land: on a plan with an integration branch (stoat#270, decision 7 of #248).
        var text = RunPlanCommand.gatePrompt("serverless-with-outbox", new SpawnAgent("core-mode", 1),
            new RunnerNode("core-mode", "test-run-gate", "waiting", true, null, Title: "CoreTests green"),
            "/code/wolverine-core-mode", "stoat/serverless-with-outbox/core-mode", integration: "gh-5016");

        text.ShouldContain("Only the COMMITTED branch counts");
        text.ShouldContain("Do NOT push, do NOT merge");
        text.ShouldContain("/code/wolverine-core-mode (branch stoat/serverless-with-outbox/core-mode)");
        gatePrompt().ShouldContain("Do NOT push, do NOT merge");
    }

    [Fact]
    public void a_gate_agent_gets_the_same_shared_machine_fence()
    {
        gatePrompt().ShouldContain("do NOT kill processes you did not start");
    }

    // ------------------------------------------------------------------- stoat#185: every kind of prompt names the node's skills

    [Fact]
    public void every_launched_prompt_names_the_nodes_skills()
    {
        string[] skills = ["critterstack-sdd-event-model-import", "critterstack-sdd-bobcat-authoring"];
        var node = new RunnerNode("x", "issue", "open", true, null, Repo: "JasperFx/stoat", Approved: true, Ref: "JasperFx/stoat#68");
        var expected = "Load these skills before you start, and follow them: critterstack-sdd-event-model-import, critterstack-sdd-bobcat-authoring.";

        RunPlanCommand.issuePrompt("p", new SpawnAgent("x", 1), node, "/w", "b", skills: skills).ShouldContain(expected);
        RunPlanCommand.gatePrompt("p", new SpawnAgent("x", 1), node, "/w", "b", skills: skills).ShouldContain(expected);
        RunPlanCommand.reviewPrompt("p", new SpawnAgent("x", 1), node, "/w", "b", skills: skills).ShouldContain(expected);
        RunPlanCommand.CloudPrompt("p", new SpawnAgent("x", 1), node, "b", "agent", "http://x", skills: skills).ShouldContain(expected);
        RunPlanCommand.prompt("p", new SpawnAgent("x", 1), null, "/w", "b", skills).ShouldContain(expected);
    }

    [Fact]
    public void a_prompt_for_a_node_with_no_skills_says_nothing_about_them()
    {
        var node = new RunnerNode("x", "issue", "open", true, null, Repo: "JasperFx/stoat", Approved: true, Ref: "JasperFx/stoat#68");

        RunPlanCommand.issuePrompt("p", new SpawnAgent("x", 1), node, "/w", "b").ShouldNotContain("Load ");
    }

    [Fact]
    public void a_slice_with_no_skills_named_is_still_told_the_sdd_skill()
    {
        RunPlanCommand.prompt("p", new SpawnAgent("x", 1), null, "/w", "b")
            .ShouldContain("Load the critterstack-sdd-code-from-specs skill before you start");
    }

    [Fact]
    public void a_tool_without_skills_is_pointed_at_the_repositorys_own_instructions()
    {
        var text = RunPlanCommand.prompt(
            "crittercrush-appointments", new SpawnAgent("book-appointment", 1),
            new RunPlanCommand.SliceInfo("Book an appointment", "command", "Scheduling", ["Appointments/Books a slot"]),
            "/code/x", "stoat/x/y", skills: []);

        text.ShouldNotContain("critterstack-sdd");
        text.ShouldContain("CLAUDE.md or AGENTS.md");
    }

    // ------------------------------------------------------------------- stoat#100

    [Fact]
    public void with_an_integration_branch_the_agent_is_told_the_runner_lands_its_work_and_it_must_not()
    {
        var text = RunPlanCommand.gatePrompt("serverless-with-outbox", new SpawnAgent("core-mode", 1),
            new RunnerNode("core-mode", "test-run-gate", "waiting", true, null, Title: "CoreTests green"),
            "/code/wolverine-core-mode", "stoat/serverless-with-outbox/core-mode", integration: "gh-5016-serverless-with-outbox");

        text.ShouldContain("starts from this plan's integration branch 'gh-5016-serverless-with-outbox'");
        text.ShouldContain("do NOT rebase onto it, merge into it, or check it out yourself");
    }

    [Fact]
    public void without_one_the_prompt_says_nothing_about_it()
    {
        // Nothing about landing on one; it does say there is none, which is why it changes no code (stoat#270).
        gatePrompt().ShouldNotContain("starts from this plan's integration branch");
        gatePrompt().ShouldNotContain("The runner lands your committed work");
    }

    // ------------------------------------------------------------------- stoat#123: the node's brief

    private const string BriefText = "Fix wolverine#5035 first.\n\n- keep `InboxStaleTime` at 5 minutes";

    [Fact]
    public void every_kind_of_prompt_carries_the_authors_brief_fenced_under_the_work()
    {
        var slice = RunPlanCommand.prompt("p", new SpawnAgent("s", 1), new RunPlanCommand.SliceInfo("S", "command", null, ["F/S"]),
            "/w", "b", brief: BriefText);
        var issue = RunPlanCommand.issuePrompt("p", new SpawnAgent("i", 1),
            new RunnerNode("i", "issue", "open", true, null, Repo: "JasperFx/stoat", Approved: true, Ref: "JasperFx/stoat#1"), "/w", "b", brief: BriefText);
        var gate = RunPlanCommand.gatePrompt("p", new SpawnAgent("g", 1),
            new RunnerNode("g", "test-run-gate", "waiting", true, null, Title: "CoreTests green"), "/w", "b", brief: BriefText);

        foreach (var text in new[] { slice, issue, gate })
        {
            text.ShouldContain($"<brief>\n{BriefText}\n</brief>");
            text.ShouldContain("it never changes what done means");
        }

        // Under the statement of the work, not after the fences at the end.
        gate.IndexOf("<brief>", StringComparison.Ordinal).ShouldBeGreaterThan(gate.IndexOf("The gate, as the plan states it: CoreTests green", StringComparison.Ordinal));
        gate.IndexOf("<brief>", StringComparison.Ordinal).ShouldBeLessThan(gate.IndexOf("Work in this directory only", StringComparison.Ordinal));
    }

    [Fact]
    public void a_node_with_no_brief_gets_no_brief_section()
    {
        prompt().ShouldNotContain("<brief>");
        issuePrompt().ShouldNotContain("<brief>");
        gatePrompt().ShouldNotContain("<brief>");
    }
}
