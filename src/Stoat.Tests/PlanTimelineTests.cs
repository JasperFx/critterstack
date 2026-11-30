using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// The plan page's Activity (2026-10-15): one timeline over the plan's own stream, its nodes' claims,
/// their gate runs and the GitHub observations of their issues and PRs, so a line says which node,
/// which agent and what happened rather than only an event type. Every line says whether an agent
/// asserted it or a poll observed it.
/// </summary>
public class PlanTimelineTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private static TimelineEvent at(int minute, object data) => new(data, Noon.AddMinutes(minute));

    private static PlanNode gate(string id) => new() { Id = id, Kind = PlanNodeKind.TestRunGate, Title = id, DependsOn = [] };

    private static PlanNode issue(string id, int number)
        => new() { Id = id, Kind = PlanNodeKind.Issue, Title = id, Repo = "JasperFx/wolverine", Issue = number, DependsOn = [] };

    private static TimelineSources sources(
        IEnumerable<TimelineEvent>? plan = null,
        Dictionary<string, IReadOnlyList<TimelineEvent>>? claims = null,
        Dictionary<string, IReadOnlyList<TimelineEvent>>? gates = null,
        Dictionary<string, IReadOnlyList<TimelineEvent>>? gitHub = null)
        => new(plan?.ToList() ?? [], claims ?? [], gates ?? [], gitHub ?? []);

    [Fact]
    public void an_authoring_event_names_the_node_and_who()
    {
        var entries = PlanTimeline.Build(sources(plan:
        [
            at(1, new NodeAdded(gate("pass-safety"), "jeremy", Noon.AddMinutes(1))),
            at(2, new DependencyAdded("pass-safety", "inline-send", "jeremy", Noon.AddMinutes(2))),
            at(3, new NodeBound("settle", "JasperFx/wolverine", 5017, null, "claude", Noon.AddMinutes(3)))
        ]));

        entries.Select(x => (x.Node, x.Summary, x.By, x.Source)).ShouldBe(
        [
            ("settle", "bound to JasperFx/wolverine#5017", "claude", "plan"),
            ("pass-safety", "now depends on inline-send", "jeremy", "plan"),
            ("pass-safety", "added (test-run-gate)", "jeremy", "plan")
        ]);
    }

    [Fact]
    public void a_claim_says_which_agent_and_session_and_is_asserted()
    {
        var entries = PlanTimeline.Build(sources(claims: new()
        {
            ["pass-safety"] =
            [
                at(1, new NodeClaimed("p", "pass-safety", "stoat-runner", Noon.AddMinutes(1), Noon.AddMinutes(31), "sess-1")),
                at(9, new ClaimReleased("stoat-runner", Noon.AddMinutes(9)))
            ]
        }));

        var claimed = entries.Single(x => x.Summary == "claimed by stoat-runner");
        claimed.Node.ShouldBe("pass-safety");
        claimed.Session.ShouldBe("sess-1");
        claimed.Provenance.ShouldBe("asserted");
        entries.First().Summary.ShouldBe("released by stoat-runner");
    }

    [Fact]
    public void a_renewal_is_only_news_when_its_note_changed()
    {
        // report_node renews every few minutes; a line per renewal would drown everything else.
        var entries = PlanTimeline.Build(sources(claims: new()
        {
            ["docs"] =
            [
                at(1, new NodeClaimed("p", "docs", "codex", Noon.AddMinutes(1), Noon.AddMinutes(31))),
                at(2, new ClaimRenewed("codex", Noon.AddMinutes(2), Noon.AddMinutes(32), "writing the guide")),
                at(3, new ClaimRenewed("codex", Noon.AddMinutes(3), Noon.AddMinutes(33), "writing the guide")),
                at(4, new ClaimRenewed("codex", Noon.AddMinutes(4), Noon.AddMinutes(34), null))
            ]
        }));

        entries.Select(x => x.Summary).ShouldBe(["codex: writing the guide", "claimed by codex"]);
    }

    [Fact]
    public void a_gate_step_says_how_it_finished_with_its_commit_and_is_observed()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                at(1, new GateRunStarted(run, "http", "dotnet test -f net9.0", "48d5763ac1db", false, "box", Noon.AddMinutes(1))),
                at(2, new GateRunFinished(run, 1, Noon.AddMinutes(1).AddSeconds(7)))
            ]
        }));

        var finished = entries.First();
        finished.Summary.ShouldBe("step http failed (exit 1) after 7s at 48d5763");
        finished.Tone.ShouldBe("failed");
        finished.Provenance.ShouldBe("observed");
        entries.Last().Summary.ShouldBe("step http started at 48d5763");
        entries.Last().Tone.ShouldBe("running");
    }

    [Fact]
    public void a_step_that_started_and_finished_in_one_millisecond_never_reads_as_still_running()
    {
        // stoat#163: ordered by time alone, a tie kept stream order and newest-first put the start on top.
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                new TimelineEvent(new GateRunStarted(run, "http", "dotnet test", null, false, "box", Noon), Noon, 41),
                new TimelineEvent(new GateRunFinished(run, 1, Noon), Noon, 42)
            ]
        }));

        entries.Select(x => x.Tone).ShouldBe(["failed", "running"]);
    }

    [Fact]
    public void a_failed_gate_step_says_why_and_how_long_the_wrapper_measured()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                at(1, new GateRunStarted(run, "http", "dotnet test -f net9.0", "48d5763ac1db", false, "box", Noon.AddMinutes(1))),
                at(2, new GateRunFinished(run, 1, Noon.AddMinutes(2), TimeSpan.FromSeconds(7),
                    "Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'.\nBuild FAILED."))
            ]
        }));

        entries.First().Summary.ShouldBe(
            "step http failed (exit 1) after 7s at 48d5763: Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'.");
    }

    [Fact]
    public void a_step_passed_under_another_command_says_so_and_that_it_does_not_count()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                at(1, new GateRunStarted(run, "http", "dotnet test --project src/Http.Tests -f net10.0", "48d5763ac1db", false, "box", Noon.AddMinutes(1))),
                at(2, new GateRunFinished(run, 0, Noon.AddMinutes(2), TimeSpan.FromSeconds(90)))
            ]
        }) with { Steps = new Dictionary<string, IReadOnlyList<GateStep>> { ["pass-safety"] = [new("http", null, "dotnet test --project src/Http.Tests -f net9.0")] } });

        var finished = entries.First();
        finished.Summary.ShouldBe("step http passed after 1m 30s, but ran `dotnet test --project src/Http.Tests -f net10.0` "
                                  + "where the step declares `dotnet test --project src/Http.Tests -f net9.0` — it does not count");
        finished.Tone.ShouldBe("failed");
    }

    [Fact]
    public void an_agents_asserted_gate_result_is_never_drawn_as_observed()
    {
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["docs-gate"] = [at(1, new GateResultAsserted(true, "claude", "ran it by hand", Noon.AddMinutes(1)))]
        }));

        entries.Single().Provenance.ShouldBe("asserted");
        entries.Single().Summary.ShouldBe("claude asserted it passing: ran it by hand");
    }

    [Fact]
    public void github_lines_are_the_transitions_with_a_link_not_every_sweep()
    {
        GitHubObservation seen(string state, int minute, string? checks = null, params ClosingPr[] prs)
            => new("JasperFx/wolverine#5017", "issue", state, "Decide the model", [], [], prs, false, Noon.AddMinutes(minute), checks);

        var pr = new ClosingPr(5027, "open", false, "pending");
        var entries = PlanTimeline.Build(sources(gitHub: new()
        {
            ["settle"] =
            [
                at(1, new GitHubIssueObserved(seen("open", 1))),
                at(2, new GitHubIssueObserved(seen("open", 2, null, pr))),
                at(3, new GitHubIssueObserved(seen("open", 3, null, pr with { Checks = "success" }))),
                at(4, new GitHubIssueObserved(seen("closed", 4, null, pr with { State = "closed", Merged = true, Checks = "success" })))
            ]
        }));

        entries.Select(x => x.Summary).ShouldBe(
        [
            "closed",
            "PR #5027 merged",
            "PR #5027 CI success",
            "PR #5027 opened",
            "issue JasperFx/wolverine#5017 open: Decide the model"
        ]);
        entries.Single(x => x.Summary == "PR #5027 opened").Link.ShouldBe("https://github.com/JasperFx/wolverine/pull/5027");
        entries.Last().Link.ShouldBe("https://github.com/JasperFx/wolverine/issues/5017");
        entries.ShouldAllBe(x => x.Provenance == "observed" && x.Node == "settle");
    }

    [Fact]
    public void a_pr_turning_conflicting_and_a_review_decision_are_activity_lines()
    {
        // stoat#132: three PRs went CONFLICTING as their siblings merged, and nothing in the run said so.
        GitHubObservation seen(int minute, params ClosingPr[] prs)
            => new("JasperFx/bobcat#560", "issue", "open", "Theory rows", [], [], prs, false, Noon.AddMinutes(minute));

        var pr = new ClosingPr(587, "open", false, "success", Mergeable: "mergeable", Base: "main");
        var entries = PlanTimeline.Build(sources(gitHub: new()
        {
            ["rows"] =
            [
                at(1, new GitHubIssueObserved(seen(1, pr))),
                at(2, new GitHubIssueObserved(seen(2, pr with { Mergeable = "conflicting" }))),
                at(3, new GitHubIssueObserved(seen(3, pr with { Mergeable = "mergeable", Review = "approved" })))
            ]
        }));

        entries.Select(x => x.Summary).ShouldBe(
        [
            "PR #587 no longer conflicts",
            "PR #587 review: approved",
            "PR #587 now conflicts with main",
            "issue JasperFx/bobcat#560 open: Theory rows"
        ], ignoreOrder: true);
        entries.Single(x => x.Summary == "PR #587 now conflicts with main").Tone.ShouldBe("failed");
    }

    [Fact]
    public void the_timeline_is_newest_first_across_every_source()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(
            plan: [at(1, new NodeAdded(gate("g"), "jeremy", Noon.AddMinutes(1)))],
            claims: new() { ["g"] = [at(2, new NodeClaimed("p", "g", "runner", Noon.AddMinutes(2), Noon.AddMinutes(32)))] },
            gates: new() { ["g"] = [at(3, new GateRunStarted(run, null, "dotnet test", null, false, "box", Noon.AddMinutes(3)))] }));

        entries.Select(x => x.Source).ShouldBe(["gate", "claim", "plan"]);
    }

    [Fact]
    public void the_nodes_to_read_are_every_node_with_its_github_ref()
    {
        PlanTimeline.NodesOf([gate("g"), issue("settle", 5017)]).ShouldBe([("g", null), ("settle", "JasperFx/wolverine#5017")]);
    }
}
