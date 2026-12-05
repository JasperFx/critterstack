using Shouldly;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Progress;
using CritterStack.Coordination.Sessions;
using CritterStack.Coordination.Timeline;

namespace CritterStack.Tests;

/// <summary>The Timeline page (critterstack#52), pure: every agent's lines, newest first, each naming its agent, repository and node.</summary>
public class AgentTimelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static AgentSessionObservation session(string id, string? name, string? repository)
        => new(id, name, "/code/x", "/code/x", "x", true, "main", 1, "2.1", "cli", SessionStates.Running, null, Now.AddHours(-1), Now, [], Now,
            Repository: repository);

    private static IReadOnlyList<AgentTimelineLine> build(
        IReadOnlyList<PlanActivity>? plans = null, IEnumerable<ProgressRecord>? progress = null, IEnumerable<BobcatRun>? runs = null,
        IEnumerable<NodeClaim>? claims = null, IEnumerable<SessionJournal>? journals = null)
        => AgentTimeline.Build(plans ?? [], progress ?? [], runs ?? [], claims ?? [], journals ?? [],
            [session("s-1", "net11-lead", "JasperFx/wolverine"), session("s-2", null, "JasperFx/marten")]);

    [Fact]
    public void a_plans_claim_and_gate_lines_carry_the_plan_the_nodes_repository_and_the_agents_title()
    {
        var activity = new PlanActivity("net11", [
            new TimelineEntry(Now, "claim", "asserted", "tfm", "claimed by claude", "claude", "s-1"),
            new TimelineEntry(Now.AddMinutes(-1), "plan", "asserted", null, "plan created"),
            new TimelineEntry(Now.AddMinutes(-2), "github", "observed", "tfm", "issue closed"),
        ], new Dictionary<string, string?> { ["tfm"] = "JasperFx/wolverine" });

        var line = build(plans: [activity]).ShouldHaveSingleItem();

        line.Kind.ShouldBe("claim");
        line.Agent.ShouldBe("net11-lead");
        line.Repository.ShouldBe("JasperFx/wolverine");
        line.Plan.ShouldBe("net11");
        line.Node.ShouldBe("tfm");
    }

    [Fact]
    public void a_progress_says_its_start_its_steps_its_messages_and_its_finish_as_its_reporters_word()
    {
        var record = new ProgressRecord();
        record.Apply(new ProgressStarted("pg", "PushGate", "s-2", null, null, null, null, [new ProgressStepSpec("core", "CoreTests")], Now.AddMinutes(-10)));
        record.Apply(new ProgressReported("core", "running", null, null, false, null, null, null, null, false, null, null, null, Now.AddMinutes(-9)));
        record.Apply(new ProgressReported(null, null, null, null, false, null, null, null, "Resetting Docker", true, null, null, null, Now.AddMinutes(-5)));
        record.Apply(new ProgressReported("core", "failed", null, null, false, null, "3 tests", null, null, false, null, null, null, Now.AddMinutes(-2)));
        record.Apply(new ProgressFinished("failed", null, 1, Now));

        var lines = build(progress: [record]);

        lines.Select(x => x.Summary).ShouldBe([
            "PushGate finished failed",
            "PushGate: CoreTests failed (3 tests)",
            "PushGate: “Resetting Docker”",
            "PushGate: CoreTests started",
            "PushGate started (1 steps)"]);
        lines.ShouldAllBe(x => x.Kind == "progress" && x.Provenance == "asserted" && x.Progress == "pg" && x.Repository == "JasperFx/marten");
        lines[0].Agent.ShouldBe("s-2"[..3]);
    }

    [Fact]
    public void a_run_is_observed_and_links_its_console_page()
    {
        var run = new BobcatRun(Guid.NewGuid(), "CoreTests", true, false, 0, Now, "net11/gate", 10, 10, 10, 0, 0, 0, Session: "s-1");

        var line = build(runs: [run]).ShouldHaveSingleItem();

        line.Kind.ShouldBe("run");
        line.Provenance.ShouldBe("observed");
        line.Summary.ShouldBe("CoreTests passed · net11/gate");
        line.Link.ShouldBe($"/runs/{run.RunId}");
        line.Agent.ShouldBe("net11-lead");
    }

    [Fact]
    public void a_run_from_a_session_nobody_saw_names_no_agent_and_a_nameless_known_one_its_short_id()
    {
        // critterstack#67: a raw id where the agent's name goes read as a name. The page says "unknown session" instead.
        var stranger = new BobcatRun(Guid.NewGuid(), "McpTests", true, false, 1, Now, null, 10, 10, 8, 2, 0, 0, Session: "d31c6a07-aaaa-bbbb");
        var nameless = new BobcatRun(Guid.NewGuid(), "Marten.Tests", true, false, 0, Now.AddMinutes(-1), null, 10, 10, 10, 0, 0, 0, Session: "s-2");

        var lines = build(runs: [stranger, nameless]);

        lines.Single(x => x.Run == stranger.RunId).Agent.ShouldBeNull();
        lines.Single(x => x.Run == stranger.RunId).Session.ShouldBe("d31c6a07-aaaa-bbbb");
        lines.Single(x => x.Run == nameless.RunId).Agent.ShouldBe("s-2");
    }

    [Fact]
    public void an_opened_pull_request_line_names_its_title_from_the_hook_or_the_sweep()
    {
        // critterstack#74: the hook's typed title first, else the sweep's.
        var journal = new SessionJournal();
        journal.Apply(new SessionOpenedPullRequest("s-1", "https://github.com/JasperFx/wolverine/pull/6179", Now, "Inbox partitioning regression"));
        journal.Apply(new SessionOpenedPullRequest("s-1", "https://github.com/JasperFx/wolverine/pull/6180", Now.AddMinutes(1)));

        var lines = AgentTimeline.Build([], [], [], [], [journal], [session("s-1", "net11-lead", "JasperFx/wolverine")],
            prTitleOf: pr => pr == "JasperFx/wolverine#6180" ? "7.0 fixes" : null);

        lines.Select(x => x.Summary).ShouldBe(["opened JasperFx/wolverine#6180: 7.0 fixes", "opened JasperFx/wolverine#6179: Inbox partitioning regression"]);
    }

    [Fact]
    public void a_line_carries_the_plans_it_is_tied_to_for_the_plan_filter()
    {
        // critterstack#76: the Timeline's plan filter had no options, and lines carried a plan only from the plan's own Activity.
        var tagged = new BobcatRun(Guid.NewGuid(), "CoreTests", true, false, 0, Now, "net11/gate", 10, 10, 10, 0, 0, 0, Session: "s-2");
        var untagged = new BobcatRun(Guid.NewGuid(), "Docs", true, false, 0, Now.AddMinutes(-1), null, 10, 10, 10, 0, 0, 0, Session: "s-1");
        var stranger = new BobcatRun(Guid.NewGuid(), "Other", true, false, 0, Now.AddMinutes(-2), null, 10, 10, 10, 0, 0, 0, Session: "s-9");

        var lines = AgentTimeline.Build([], [], [tagged, untagged, stranger], [], [], [session("s-1", "net11-lead", "JasperFx/wolverine")],
            activePlans: new HashSet<string> { "net11" }, sessionPlans: new Dictionary<string, IReadOnlyList<string>> { ["s-1"] = ["net11"] });

        lines.Single(x => x.Run == tagged.RunId).Plans.ShouldBe(["net11"]);
        lines.Single(x => x.Run == untagged.RunId).Plans.ShouldBe(["net11"]);
        lines.Single(x => x.Run == stranger.RunId).Plans.ShouldBeNull();
    }

    [Fact]
    public void a_question_is_a_line_when_asked_and_another_when_answered()
    {
        var claim = new NodeClaim
        {
            Id = NodeClaim.KeyFor("net11", "tfm"), Plan = "net11", NodeId = "tfm", Agent = "claude",
            Questions = [new ClaimQuestion("q1", "Bump to rc.2?", [], "claude", "s-1", Now.AddMinutes(-3), "yes", "jeremy", Now)]
        };

        build(claims: [claim]).Select(x => x.Summary).ShouldBe(["answered: yes", "asked: Bump to rc.2?"]);
    }

    [Fact]
    public void a_sessions_commits_and_pull_requests_come_from_its_journal_and_its_starts_do_not()
    {
        var journal = new SessionJournal { Id = "journal/s-1", SessionId = "s-1" };
        journal.Entries.Add(new JournalEntry(JournalKinds.Started, Now.AddMinutes(-9), "started", null, null));
        journal.Entries.Add(new JournalEntry(JournalKinds.PullRequest, Now, "opened JasperFx/wolverine#5475", null, "https://github.com/JasperFx/wolverine/pull/5475"));

        var line = build(journals: [journal]).ShouldHaveSingleItem();
        line.Kind.ShouldBe("journal");
        line.Link.ShouldBe("https://github.com/JasperFx/wolverine/pull/5475");
        line.Provenance.ShouldBe("observed");
    }
}
