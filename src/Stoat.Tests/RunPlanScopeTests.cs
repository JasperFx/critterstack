using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#88: scoping a run. In the CritterCrush.v3 run eleven slices were known to be unpassable, and
/// the only way to stop two attempts on each was <c>.stoat-stop</c>, which halts everything.
/// </summary>
public class RunPlanScopeTests
{
    private static RunnerNode slice(string id, string status = "waiting", bool ready = true)
        => new(id, "slice", status, ready, id);

    private static RunnerDecision decide(IReadOnlyList<RunnerNode> nodes, RunnerConfig config)
        => ChapterRun.Decide(nodes, new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(), config);

    private static RunnerConfig config(IEnumerable<string>? only = null, IEnumerable<string>? skip = null, bool ignoreDependencies = false)
        => new(4, 2, Only: only?.ToHashSet(), Skip: skip?.ToHashSet(), IgnoreDependencies: ignoreDependencies);

    [Fact]
    public void only_the_named_nodes_are_launched()
    {
        decide([slice("a"), slice("b"), slice("c")], config(only: ["b"]))
            .Spawn.Select(x => x.NodeId).ShouldBe(["b"]);
    }

    [Fact]
    public void a_skipped_node_is_never_launched()
    {
        decide([slice("a"), slice("unpassable"), slice("c")], config(skip: ["unpassable"]))
            .Spawn.Select(x => x.NodeId).ShouldBe(["a", "c"]);
    }

    [Fact]
    public void a_node_outside_the_scope_never_keeps_the_run_from_finishing()
    {
        // "unpassable" is ready and untried — in scope, the run would spawn it rather than finish.
        decide([slice("a", "done"), slice("unpassable")], config(skip: ["unpassable"]))
            .Finished.ShouldBeTrue();
    }

    [Fact]
    public void a_named_node_waits_for_its_upstream_unless_the_operator_vouches_for_it()
    {
        var blocked = slice("propose-home-check-appointment", ready: false);

        decide([blocked], config(only: [blocked.Id])).Spawn.ShouldBeEmpty();
        decide([blocked], config(only: [blocked.Id], ignoreDependencies: true))
            .Spawn.Select(x => x.NodeId).ShouldBe([blocked.Id]);
    }

    [Fact]
    public void ignoring_dependencies_never_relaunches_a_node_that_is_done_or_running()
    {
        var done = slice("a", "done", ready: false);
        var running = slice("b", "running", ready: false);

        decide([done, running], config(only: ["a", "b"], ignoreDependencies: true)).Spawn.ShouldBeEmpty();
    }

    [Fact]
    public void ignoring_dependencies_vouches_only_for_named_nodes()
    {
        var errors = ChapterRun.ScopeErrors([slice("a", ready: false)], config(ignoreDependencies: true));

        errors.ShouldHaveSingleItem().ShouldContain("needs --node");
    }

    [Fact]
    public void a_mistyped_node_id_is_refused_rather_than_matching_nothing()
    {
        // A scope that silently matches nothing is a run that does nothing and reports success.
        ChapterRun.ScopeErrors([slice("propose-foster-handover-appointment")], config(only: ["propose-foster-handover"]))
            .ShouldHaveSingleItem().ShouldContain("no node 'propose-foster-handover'");

        ChapterRun.ScopeErrors([slice("a")], config(skip: ["b"]))
            .ShouldHaveSingleItem().ShouldContain("no node 'b'");
    }

    [Fact]
    public void naming_a_node_the_runner_cannot_launch_is_refused()
    {
        var publish = new RunnerNode("ship", "publish", "waiting", true, null);

        ChapterRun.ScopeErrors([publish], config(only: ["ship"]))
            .ShouldHaveSingleItem().ShouldContain("launches only slice, issue and test-run-gate nodes");
    }

    [Fact]
    public void naming_a_gate_is_a_scope_the_runner_can_work()
    {
        var gate = new RunnerNode("suite-green", "test-run-gate", "waiting", true, null);

        ChapterRun.ScopeErrors([gate], config(only: ["suite-green"])).ShouldBeEmpty();
    }
}

/// <summary>
/// stoat#87: a slice gate reads green runs, and cannot see which TREE ran green. "Merge when ready"
/// is the runner's own claim, so it checks the branch before making it.
/// </summary>
public class SliceBranchTests
{
    [Fact]
    public void a_slice_whose_agent_is_still_working_is_not_announced_yet()
    {
        // #89's second report: the node went green while the agent was still working, uncommitted.
        SliceBranch.Judge(new BranchFacts(AgentRunning: true, Exists: true, Dirty: true, CommitsAhead: 0))
            .ShouldBe(BranchVerdict.NotYet);
    }

    [Fact]
    public void a_green_run_with_nothing_committed_is_never_called_mergeable()
    {
        // A probe run and reverted: the tree is clean and the branch has nothing new.
        SliceBranch.Judge(new BranchFacts(false, true, false, 0)).ShouldBe(BranchVerdict.NothingCommitted);
    }

    [Fact]
    public void uncommitted_changes_are_never_called_mergeable()
    {
        SliceBranch.Judge(new BranchFacts(false, true, true, 2)).ShouldBe(BranchVerdict.Uncommitted);
    }

    [Fact]
    public void a_slice_this_run_never_touched_has_no_branch_to_merge()
    {
        // The second form: an untagged run in the main checkout satisfied three gates no agent touched.
        SliceBranch.Judge(new BranchFacts(false, false, false, 0)).ShouldBe(BranchVerdict.NotThisRun);
    }

    [Fact]
    public void committed_work_on_a_clean_tree_is_mergeable()
    {
        SliceBranch.Judge(new BranchFacts(false, true, false, 1)).ShouldBe(BranchVerdict.Committed);
    }

    // ------------------------------------------------------------------- stoat#111: a verification gate

    [Fact]
    public void a_verification_gate_that_changed_nothing_is_never_called_unmergeable()
    {
        // branch-full-solution-green: every step passed on the branch's own clean tip, which carries
        // nothing new. That is the gate doing its job, not a green run of code that never reached it.
        SliceBranch.Judge(new BranchFacts(false, true, false, 0, ProvenAtTip: true)).ShouldBe(BranchVerdict.Verified);
    }

    [Fact]
    public void nothing_committed_is_still_refused_when_the_proof_is_not_of_the_branchs_tip()
    {
        // #87's probe-and-revert, and a run in another checkout: neither proved this tip.
        SliceBranch.Judge(new BranchFacts(false, true, false, 0, ProvenAtTip: false)).ShouldBe(BranchVerdict.NothingCommitted);
    }

    [Fact]
    public void a_passing_gate_with_nothing_to_land_never_raises_an_unmergeable_callout()
    {
        // stoat#258, overnight 11/12: a gate that passed with no code change read "no commits beyond this checkout's HEAD … Nothing to
        // merge", an unmergeable callout. Its evidence named no commit (a Bobcat run stamps none). For a verification that is success.
        SliceBranch.Judge(new BranchFacts(false, true, false, 0, ProvenAtTip: false, Gate: true)).ShouldBe(BranchVerdict.Verified);
        SliceBranch.Judge(new BranchFacts(false, true, false, 0, ProvenAtTip: true, Gate: true)).ShouldBe(BranchVerdict.Verified);

        // Still not with uncommitted changes, and still not for a slice, whose job is code.
        SliceBranch.Judge(new BranchFacts(false, true, true, 0, Gate: true)).ShouldBe(BranchVerdict.Uncommitted);
        SliceBranch.Judge(new BranchFacts(false, true, false, 0, Gate: false)).ShouldBe(BranchVerdict.NothingCommitted);

        // A gate that did commit something still has it to land.
        SliceBranch.Judge(new BranchFacts(false, true, false, 1, Gate: true)).ShouldBe(BranchVerdict.Committed);
    }

    [Fact]
    public void a_proof_of_the_tip_never_excuses_uncommitted_changes()
    {
        SliceBranch.Judge(new BranchFacts(false, true, true, 0, ProvenAtTip: true)).ShouldBe(BranchVerdict.Uncommitted);
    }

    [Fact]
    public void committed_work_proven_at_its_tip_is_still_committed_work_to_land()
    {
        SliceBranch.Judge(new BranchFacts(false, true, false, 2, ProvenAtTip: true)).ShouldBe(BranchVerdict.Committed);
    }

    [Theory]
    [InlineData("660011268f00dcafe", "660011268f00dcafe", true)]
    [InlineData("660011268F00DCAFE", "660011268f00dcafe", true)]
    [InlineData("660011268f00dcafe", "660011268", true)]
    [InlineData("660011268f00dcafe", "25cc35dc8", false)]
    [InlineData("660011268f00dcafe", null, false)]
    [InlineData(null, "660011268", false)]
    [InlineData("660011268f00dcafe", "", false)]
    [InlineData("660011268f00dcafe", "660", false)]
    public void the_proof_names_the_tip_only_when_the_commits_match(string? tip, string? provenAt, bool expected)
    {
        SliceBranch.ProvenAtTip(tip, provenAt).ShouldBe(expected);
    }
}

/// <summary>stoat#90: a worktree isolates files and nothing else, so each agent gets its own resources.</summary>
public class AgentEnvironmentTests
{
    [Fact]
    public void templates_are_filled_per_node()
    {
        var environment = AgentEnvironment.For(
            ["ConnectionStrings__marten=Host=localhost;Database=crittercrush;Search Path={ident}", "WORKTREE={worktree}"],
            "crittercrush-v3", "approve-volunteer", "/code/cc-approve-volunteer");

        environment["ConnectionStrings__marten"].ShouldBe("Host=localhost;Database=crittercrush;Search Path=crittercrush_v3_approve_volunteer");
        environment["WORKTREE"].ShouldBe("/code/cc-approve-volunteer");
    }

    [Fact]
    public void two_nodes_never_share_an_identifier_however_long_their_common_prefix()
    {
        // Truncating would put two agents onto one schema — the collision this exists to prevent.
        var plan = "crittercrush-appointments-with-a-deliberately-long-plan-name";
        var a = AgentEnvironment.Identifier(plan, "propose-foster-handover-appointment");
        var b = AgentEnvironment.Identifier(plan, "propose-surrender-intake-appointment");

        a.ShouldNotBe(b);
        a.Length.ShouldBeLessThanOrEqualTo(63);
        b.Length.ShouldBeLessThanOrEqualTo(63);
    }

    [Fact]
    public void an_identifier_is_a_plain_lower_case_sql_name()
    {
        AgentEnvironment.Identifier("V3", "Approve.Volunteer").ShouldBe("v3_approve_volunteer");
        AgentEnvironment.Identifier("3", "a").ShouldBe("s_3_a");
    }

    [Fact]
    public void a_template_that_is_not_key_equals_value_is_refused()
    {
        AgentEnvironment.Validate(["NOVALUE", "=x", "OK=1"]).Count.ShouldBe(2);
    }

    [Fact]
    public void the_prompt_names_the_agents_own_resources_so_it_does_not_fix_them_back()
    {
        var text = RunPlanCommand.prompt(
            "crittercrush-v3", new SpawnAgent("approve-volunteer", 1),
            new RunPlanCommand.SliceInfo("ApproveVolunteer", "command", null, ["Volunteers/Approve"]),
            "/code/cc-approve-volunteer", "stoat/crittercrush-v3/approve-volunteer", null,
            new Dictionary<string, string> { ["ConnectionStrings__marten"] = "Search Path=crittercrush_v3_approve_volunteer" });

        text.ShouldContain("ConnectionStrings__marten=Search Path=crittercrush_v3_approve_volunteer");
        text.ShouldContain("YOURS alone");
    }

    [Fact]
    public void with_no_agent_environment_the_prompt_says_nothing_about_one()
    {
        RunPlanCommand.prompt("p", new SpawnAgent("n", 1), null, "/w", "b").ShouldNotContain("YOURS alone");
    }
}

/// <summary>stoat#89: <c>--agent-args</c> is split the way a shell splits it.</summary>
public class AgentArgumentsTests
{
    private static IReadOnlyList<string> split(string text)
    {
        var errors = new List<string>();
        var result = AgentArguments.Split(text, errors);
        errors.ShouldBeEmpty();
        return result;
    }

    [Fact]
    public void a_double_quoted_value_reaches_the_agent_without_its_quotes()
    {
        split("""--permission-mode acceptEdits --allowedTools "Bash(dotnet:*),Bash(git:*)" """)
            .ShouldBe(["--permission-mode", "acceptEdits", "--allowedTools", "Bash(dotnet:*),Bash(git:*)"]);
    }

    [Fact]
    public void a_quoted_value_with_a_space_stays_one_argument()
    {
        split("--allowedTools 'Bash(git commit:*)' --model  opus")
            .ShouldBe(["--allowedTools", "Bash(git commit:*)", "--model", "opus"]);
    }

    [Fact]
    public void escapes_work_inside_double_quotes_and_outside_them()
    {
        split("""a\ b "say \"hi\"" 'it''s' """).ShouldBe(["a b", "say \"hi\"", "its"]);
    }

    [Fact]
    public void an_empty_quoted_argument_is_still_an_argument()
    {
        split("--flag \"\"").ShouldBe(["--flag", ""]);
    }

    [Fact]
    public void an_unterminated_quote_is_refused_rather_than_guessed()
    {
        var errors = new List<string>();
        AgentArguments.Split("--allowedTools \"Bash(git:*)", errors).ShouldBeEmpty();
        errors.ShouldHaveSingleItem().ShouldContain("unterminated");
    }

    [Fact]
    public void the_launcher_renders_the_tokenized_arguments()
    {
        var errors = new List<string>();
        var launch = LauncherProfiles.Render(LauncherProfiles.BuiltIn["claude"], "p", null, null, null,
            """--allowedTools "Bash(dotnet:*),Bash(git:*)" """, errors);

        errors.ShouldBeEmpty();
        launch.Arguments.ShouldBe(["-p", "p", "--output-format", "json", "--allowedTools", "Bash(dotnet:*),Bash(git:*)"]);
    }

    [Fact]
    public void a_quoted_posture_flag_value_still_counts_as_a_posture()
    {
        LauncherProfiles.NamesAPermissionPosture(LauncherProfiles.BuiltIn["claude"], """--allowedTools "Bash(git commit:*)" """)
            .ShouldBeTrue();
    }
}
