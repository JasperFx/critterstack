using Shouldly;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// bobcat#906 on critterstack's side: who ran a run (the session's name and its Agents page), and a run that ran no tests read as
/// <c>empty</c>, never <c>passed</c>, wherever critterstack gives a run a verdict.
/// </summary>
public class RunSessionLinksTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static AgentSessionObservation observed(string session, string? name) =>
        new(session, name, "/code/critterstack", "/code/critterstack", "critterstack", TreeExists: true, Branch: "main", Pid: 4242,
            Version: "2.1.0", Entrypoint: "cli", State: SessionStates.Running, StopCause: null, StartedAt: Now.AddHours(-1),
            LastActivityAt: Now, SubAgents: [], ObservedAt: Now);

    private static AgentDeclaration declared(string session, string agent) => new() { Id = AgentDeclaration.KeyFor(session), SessionId = session, Agent = agent, Host = "box" };

    [Fact]
    public void a_session_reads_as_the_agents_page_names_it_and_links_to_its_page()
    {
        var link = RunSessionLinks.Describe("4f1c2a9e-77aa-4b1e-9d1a-0c3b2e5f6a7b", observed("4f1c2a9e-77aa-4b1e-9d1a-0c3b2e5f6a7b", "net11 lead"), null)!;
        link.Label.ShouldBe("net11 lead");
        link.Url.ShouldBe("/agents/4f1c2a9e-77aa-4b1e-9d1a-0c3b2e5f6a7b");
    }

    [Fact]
    public void a_session_with_no_name_falls_back_to_its_declaration_then_its_short_id()
    {
        RunSessionLinks.Describe("s-1", observed("s-1", null), declared("s-1", "codex"))!.Label.ShouldBe("codex");
        RunSessionLinks.Describe("4f1c2a9e-77aa-4b1e", observed("4f1c2a9e-77aa-4b1e", " "), null)!.Label.ShouldBe("4f1c2a9e-77a…");
    }

    [Fact]
    public void a_session_critterstack_has_never_seen_is_left_to_the_console()
        => RunSessionLinks.Describe("s-unknown", null, null).ShouldBeNull();

    [Fact]
    public void a_session_id_is_escaped_in_its_link()
        => RunSessionLinks.PathFor("a b").ShouldBe("/agents/a%20b");

    private static BobcatRun run(bool finished = true, int? exitCode = 0, int? passed = 0, int? failed = 0, int? retried = 0, int? indeterminate = 0,
        bool orphaned = false)
        => new(Guid.NewGuid(), "CoreTests", finished, orphaned, exitCode, Now, "plan/gate", 0, 0, passed, failed, retried, indeterminate);

    [Fact]
    public void a_finished_run_that_ran_no_tests_never_reads_as_passed()
    {
        RunVerdicts.Of(run()).ShouldBe(RunVerdicts.Empty);
        NodeRuns.StateOf(run()).ShouldBe(RunVerdicts.Empty);
        RepositoryLanes.Verdict(Guid.NewGuid(), "CoreTests", "main", true, false, 0, 0, 0, Now, Now).Verdict.ShouldBe(RunVerdicts.Empty);
    }

    [Fact]
    public void a_run_that_ran_nothing_and_exited_non_zero_is_failed()
        => RunVerdicts.Of(run(exitCode: 1)).ShouldBe(RunVerdicts.Failed);

    [Fact]
    public void a_run_that_ran_anything_keeps_its_verdict()
    {
        RunVerdicts.Of(run(passed: 3)).ShouldBe(RunVerdicts.Passed);
        RunVerdicts.Of(run(passed: 0, retried: 1)).ShouldBe(RunVerdicts.Passed);
        RunVerdicts.Of(run(passed: 0, indeterminate: 1, exitCode: 1)).ShouldBe(RunVerdicts.Failed);
    }

    [Fact]
    public void a_run_whose_counts_are_unknown_or_that_is_not_over_is_never_called_empty()
    {
        RunVerdicts.Of(run(passed: null, failed: null, retried: null, indeterminate: null)).ShouldBe(RunVerdicts.Passed);
        RunVerdicts.Of(run(finished: false, exitCode: null)).ShouldBe(RunVerdicts.Running);
        RunVerdicts.Of(run(orphaned: true)).ShouldBe(RunVerdicts.Orphaned);
    }
}
