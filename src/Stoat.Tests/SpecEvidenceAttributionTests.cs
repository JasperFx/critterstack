using Shouldly;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// Issue #29: several agents run the same suite at once, and a run only speaks for the node it was
/// tagged with.
/// </summary>
/// <remarks>
/// The bug this pins is not subtle in effect but is invisible in the logs: every agent runs the
/// WHOLE spec suite from its own worktree, holding only its own slice's work, so it reports on
/// every other slice's identities from a tree that does not contain their fixes. Folded
/// last-writer-wins per identity, a slice that had gone green un-finished the moment a neighbour's
/// agent finished a run, and the plan converged on whoever happened to finish last.
/// </remarks>
public class SpecEvidenceAttributionTests
{
    private const string Identity = "BookingAppointments/A proposed appointment is confirmed";

    private static DateTimeOffset At(int minute) => new(2026, 9, 7, 12, minute, 0, TimeSpan.Zero);

    private static SpecEvidenceCache cacheOf(params SpecVerdict[] verdicts)
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(new SpecEvidenceObservation(verdicts, null, At(59)));
        return cache;
    }

    [Fact]
    public void a_neighbours_failing_run_does_not_un_finish_a_slice()
    {
        // confirm-appointment's agent proved its own work at 12:10. cancel-appointment's agent —
        // a worktree branched before that fix — reported the same identity red at 12:12, later.
        var cache = cacheOf(
            new SpecVerdict(Identity, "CleanPass", Guid.NewGuid(), At(10), "crittercrush/confirm-appointment"),
            new SpecVerdict(Identity, "Failed", Guid.NewGuid(), At(12), "crittercrush/cancel-appointment"));

        cache.VerdictFor(Identity, "crittercrush", "confirm-appointment")!.Green.ShouldBeTrue();
    }

    [Fact]
    public void a_node_reads_nothing_from_a_run_tagged_for_another_node()
    {
        // Not "weak evidence" — evidence about a different tree. Unproven is the honest answer,
        // and it leaves the slice waiting rather than failed.
        var cache = cacheOf(
            new SpecVerdict(Identity, "CleanPass", Guid.NewGuid(), At(10), "crittercrush/cancel-appointment"));

        cache.VerdictFor(Identity, "crittercrush", "confirm-appointment").ShouldBeNull();
    }

    [Fact]
    public void an_untagged_run_still_speaks_for_everything()
    {
        // CI, or a person running the suite. The old behaviour, unchanged, and the reason the
        // fold suppresses cross-talk rather than requiring a tag.
        var cache = cacheOf(new SpecVerdict(Identity, "CleanPass", Guid.NewGuid(), At(10)));

        cache.VerdictFor(Identity, "crittercrush", "confirm-appointment")!.Green.ShouldBeTrue();
        cache.VerdictFor(Identity)!.Green.ShouldBeTrue();
    }

    [Fact]
    public void the_nodes_own_run_beats_an_untagged_one_even_when_older()
    {
        // The agent's run is the one that holds the slice's work. A stale full-suite run from
        // before the fix must not outrank it.
        var cache = cacheOf(
            new SpecVerdict(Identity, "CleanPass", Guid.NewGuid(), At(10), "crittercrush/confirm-appointment"),
            new SpecVerdict(Identity, "Failed", Guid.NewGuid(), At(30)));

        cache.VerdictFor(Identity, "crittercrush", "confirm-appointment")!.Green.ShouldBeTrue();
    }

    [Fact]
    public void the_tag_is_computed_in_one_place()
    {
        // The writer (run-plan's spawned process) and the reader (the slice gate) must agree
        // exactly, and a mistyped tag does not fail — it silently makes every agent's evidence
        // look like somebody else's, which is the bug this all exists to fix.
        RunTag.For("crittercrush", "confirm-appointment").ShouldBe("crittercrush/confirm-appointment");
        RunTag.Variable.ShouldBe("BOBCAT_RUN_TAG");
    }

    [Fact]
    public void a_run_with_no_observable_evidence_at_all_is_refused_before_any_agent_starts()
    {
        // Both usual causes — no Bobcat viewer, or a suite publishing to none — present as agents
        // working and nothing ever going green.
        var nodes = new[]
        {
            new RunnerNode("confirm-appointment", "slice", "unknown", true, "ConfirmAppointment", "Bobcat unreachable — connection refused"),
            new RunnerNode("cancel-appointment", "slice", "unknown", true, "CancelAppointment", "Bobcat unreachable — connection refused"),
        };

        var why = RunPlanCommand.EvidenceIsBlind(nodes);

        why.ShouldNotBeNull();
        why.ShouldContain("connection refused");
        why.ShouldContain("all 2 of them");
    }

    [Fact]
    public void a_plan_of_gates_whose_runs_cannot_be_observed_is_refused_too()
    {
        // stoat#97: a gate reads the same run evidence a slice does, so the same absent source
        // runs every gate agent to give-up with its work done.
        var nodes = new[]
        {
            new RunnerNode("core-mode", "test-run-gate", "unknown", true, null, "Bobcat unreachable — connection refused"),
            new RunnerNode("ship", "publish", "waiting", false, null),
        };

        RunPlanCommand.EvidenceIsBlind(nodes).ShouldNotBeNull().ShouldContain("gate's runs");
    }

    [Fact]
    public void one_unknown_slice_is_ordinary_and_does_not_refuse_the_run()
    {
        // Every slice unknown is the evidence source being absent; one is just a slice whose specs
        // have not run yet, which is the state every plan starts in.
        var nodes = new[]
        {
            new RunnerNode("confirm-appointment", "slice", "unknown", true, "ConfirmAppointment", "Bobcat not polled yet"),
            new RunnerNode("cancel-appointment", "slice", "waiting", true, "CancelAppointment", "1 of 1 specs unproven"),
        };

        RunPlanCommand.EvidenceIsBlind(nodes).ShouldBeNull();
    }

    [Fact]
    public void an_unrealized_slice_does_not_make_a_plan_look_blind()
    {
        // MyAppointments is deliberately spec-less, and a plan of nothing but unrealized slices
        // has no evidence to be missing.
        var nodes = new[]
        {
            new RunnerNode("my-appointments", "slice", "unrealized", true, "MyAppointments", "no specifications bound"),
            new RunnerNode("confirm-appointment", "slice", "waiting", true, "ConfirmAppointment", "1 of 1 specs unproven"),
        };

        RunPlanCommand.EvidenceIsBlind(nodes).ShouldBeNull();
    }
}

/// <summary>
/// Follow-on from #29: the two <c>--allow-…</c> flags need distinct short forms.
/// </summary>
/// <remarks>
/// JasperFx.CommandLine derives a short alias from the flag name, so two flags starting "allow-"
/// both wanted <c>-a</c>. An ambiguous alias is not resolved, it is dropped: <c>-a</c> printed
/// usage and the run did not start, which reads like a malformed command rather than a naming
/// clash — and it silently took the short form away from #28's flag, which had worked before this
/// one existed.
/// </remarks>
public class RunPlanFlagAliasTests
{
    [Fact]
    public void the_two_allow_flags_do_not_share_a_short_alias()
    {
        var aliases = typeof(RunPlanInput).GetProperties()
            .Select(x => x.GetCustomAttributes(typeof(JasperFx.CommandLine.FlagAliasAttribute), false)
                .Cast<JasperFx.CommandLine.FlagAliasAttribute>()
                .FirstOrDefault())
            .Where(x => x?.OneLetterAlias is not null)
            .Select(x => x!.OneLetterAlias)
            .ToList();

        aliases.ShouldBeUnique();
    }
}

/// <summary>
/// Follow-on from #29, from the first real chapter run: agents set <c>BOBCAT_RUN_TAG</c> themselves,
/// and every shape but the canonical one made a passing slice invisible to its own gate.
/// </summary>
/// <remarks>
/// Observed across ten slices in one run: the canonical tag, bare node ids, a truncated node id
/// (<c>propose-foster-handover</c> for <c>propose-foster-handover-appointment</c>) and one with a
/// timestamp (<c>propose-home-check-1788801326</c>). The slices whose agents invented a tag did the
/// work, published a green run, and still ran to give-up.
/// </remarks>
public class RunTagMatchingTests
{
    private const string Plan = "crittercrush-appointments";
    private const string Node = "propose-home-check-appointment";

    [Fact]
    public void the_canonical_tag_the_runner_stamps_matches()
        => RunTag.Matches(RunTag.For(Plan, Node), Plan, Node).ShouldBeTrue();

    [Fact]
    public void a_bare_node_id_matches_because_that_is_what_an_agent_reaches_for()
        => RunTag.Matches(Node, Plan, Node).ShouldBeTrue();

    [Fact]
    public void a_truncated_or_decorated_tag_does_not_match()
    {
        // Deliberately NOT rescued. Fuzzy matching is the dangerous direction: a tag attributed to
        // the wrong node marks a slice done off another slice's run, which is the exact failure
        // this mechanism exists to prevent. Losing evidence is recoverable; inventing it is not.
        RunTag.Matches("propose-home-check", Plan, Node).ShouldBeFalse();
        RunTag.Matches("propose-home-check-1788801326", Plan, Node).ShouldBeFalse();
    }

    [Fact]
    public void a_tag_for_a_different_node_never_matches_even_with_a_shared_prefix()
    {
        // These ids share long prefixes, which is why the match stays exact.
        RunTag.Matches("reschedule-appointment", Plan, "request-reschedule").ShouldBeFalse();
        RunTag.Matches(RunTag.For(Plan, "cancel-appointment"), Plan, "confirm-appointment").ShouldBeFalse();
    }

    [Fact]
    public void an_untagged_run_is_not_claimed_by_any_node()
        => RunTag.Matches(null, Plan, Node).ShouldBeFalse();
}

/// <summary>
/// Follow-on from #29: the cache reports what it was handed, and what it is handed has already
/// been folded and persisted.
/// </summary>
/// <remarks>
/// This class used to assert that the CACHE accumulated across sweeps. It does not, and cannot —
/// the observation reader builds it fresh on every read (issue #33). The guarantees those tests
/// were reaching for live in <see cref="SpecEvidenceFoldTests"/> now, against the observation that
/// actually gets stored.
/// </remarks>
public class SpecEvidenceCacheTests
{
    private const string Identity = "BookingAppointments/A proposed appointment is confirmed";
    private const string Tag = "crittercrush-appointments/confirm-appointment";

    private static DateTimeOffset At(int minute) => new(2026, 9, 7, 12, minute, 0, TimeSpan.Zero);

    [Fact]
    public void a_folded_observation_is_read_back_through_the_node_that_owns_it()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(new SpecEvidenceObservation(
            [new SpecVerdict(Identity, "CleanPass", Guid.NewGuid(), At(10), Tag)], null, At(11)));

        cache.VerdictFor(Identity, "crittercrush-appointments", "confirm-appointment")!
            .Green.ShouldBeTrue();
        cache.Observed.ShouldBeTrue();
    }
}

/// <summary>
/// Issue #33: the fold has to live on the thing that gets persisted, or it does not survive a
/// sweep, let alone a restart.
/// </summary>
/// <remarks>
/// #32 put the accumulation on <c>SpecEvidenceCache</c>, which the observation reader builds fresh
/// on every read — so it folded one observation into an empty dictionary and accumulated nothing,
/// while <c>SpecEvidenceState.Apply</c> replaced the stored document wholesale each sweep. The
/// symptom was the whole plan reading `waiting` after a deploy, with ten slices green and merged.
/// </remarks>
public class SpecEvidenceFoldTests
{
    private const string Confirm = "BookingAppointments/A proposed appointment is confirmed";
    private const string Cancel = "BookingAppointments/An appointment is cancelled before it happens";
    private const string Tag = "crittercrush-appointments/confirm-appointment";

    private static DateTimeOffset At(int minute) => new(2026, 9, 7, 12, minute, 0, TimeSpan.Zero);

    private static SpecEvidenceObservation Obs(int minute, params SpecVerdict[] verdicts)
        => new(verdicts, null, At(minute));

    [Fact]
    public void a_verdict_survives_a_window_that_no_longer_holds_its_run()
    {
        var known = Obs(11, new SpecVerdict(Confirm, "CleanPass", Guid.NewGuid(), At(10), Tag));

        // The next sweep sees a window that scrolled past that run entirely.
        var folded = known.MergedWith(Obs(20));

        folded.Verdicts.ShouldHaveSingleItem().Outcome.ShouldBe("CleanPass");
        folded.ObservedAt.ShouldBe(At(20));
    }

    [Fact]
    public void evidence_from_different_sweeps_adds_up()
    {
        var first = Obs(11, new SpecVerdict(Confirm, "CleanPass", Guid.NewGuid(), At(10), Tag));
        var second = Obs(21, new SpecVerdict(Cancel, "CleanPass", Guid.NewGuid(), At(20), Tag));

        first.MergedWith(second).Verdicts.Select(x => x.Identity)
            .ShouldBe([Confirm, Cancel]);
    }

    [Fact]
    public void a_newer_verdict_for_the_same_identity_and_tag_still_wins()
    {
        // Remembering must not mean freezing: a re-run going red is the news.
        var green = Obs(11, new SpecVerdict(Confirm, "CleanPass", Guid.NewGuid(), At(10), Tag));
        var red = Obs(21, new SpecVerdict(Confirm, "Failed", Guid.NewGuid(), At(20), Tag));

        green.MergedWith(red).Verdicts.ShouldHaveSingleItem().Outcome.ShouldBe("Failed");
    }

    [Fact]
    public void a_shrinking_window_is_not_news()
    {
        // The change-detection half. Evidence accumulates, so a sweep that merely lost sight of a
        // run adds nothing — and recording it would append an event per sweep, forever.
        var known = Obs(11, new SpecVerdict(Confirm, "CleanPass", Guid.NewGuid(), At(10), Tag));

        known.MergedWith(Obs(20)).SameAs(known).ShouldBeTrue();
    }

    [Fact]
    public void a_genuinely_new_verdict_is_news()
    {
        var known = Obs(11, new SpecVerdict(Confirm, "CleanPass", Guid.NewGuid(), At(10), Tag));
        var more = Obs(21, new SpecVerdict(Cancel, "CleanPass", Guid.NewGuid(), At(20), Tag));

        known.MergedWith(more).SameAs(known).ShouldBeFalse();
    }
}
