using JasperFx.Events;

namespace CritterStack.Coordination.Gates;

// A test-run gate's evidence when its suite does not report to Bobcat. One stream per
// gate, `gate/{plan}/{node}`. Two provenances, kept apart exactly as everywhere else in CritterStack:
//
// - OBSERVED: `critterstack gate exec` ran the command and watched it exit. That is the same trust a
//   Bobcat publisher gets (it is a process posting what it saw), and less detail: an exit code and
//   a commit, never which tests ran.
// - ASSERTED: an agent's word, `report_gate_result`. Recorded always, and allowed to decide the gate
//   only where a person said so (`GateAssertionsAllowed` on the plan).

/// <summary><c>critterstack gate exec</c> started a command. <see cref="Step"/> is null for the gate as a whole.</summary>
/// <param name="Pid">The <c>critterstack gate exec</c> process itself, which waits on the command, so it dies with
/// the agent that ran it. With <see cref="ProcessStartedAt"/> it is how a run whose process is
/// gone is told from one still going. Null on runs recorded before that.</param>
public record GateRunStarted(Guid RunId, string? Step, string Command, string? Commit, bool Dirty, string? Host, DateTimeOffset At,
    int? Pid = null, DateTimeOffset? ProcessStartedAt = null);

/// <summary>The command <see cref="GateRunStarted"/> started has exited.</summary>
/// <param name="Duration">How long the command ran, as the wrapper measured it. Null on runs
/// recorded before that, which fall back to the gap between the two events.</param>
/// <param name="OutputTail">The last lines the command printed, bounded by <see cref="GateOutput.TailLimit"/>:
/// why it failed, as description. Never decides anything.</param>
/// <param name="Timeout">The limit the command was killed at, when it was: the step's declared <c>timeout</c>.
/// Null for a command that exited on its own.</param>
public record GateRunFinished(Guid RunId, int ExitCode, DateTimeOffset At, TimeSpan? Duration = null, string? OutputTail = null,
    TimeSpan? Timeout = null);

/// <summary>An agent's own word on the gate. Never evidence unless a person allowed it.</summary>
public record GateResultAsserted(bool Passed, string By, string? Note, DateTimeOffset At);

/// <summary>One command run under <c>critterstack gate exec</c>.</summary>
/// <param name="Dirty">The tree had changes no commit carries: evidence of a run, not of a mergeable branch.</param>
/// <param name="OutputTail">The last lines it printed: description, never evidence.</param>
/// <param name="Gone">Its process was found gone with no finish recorded, when the snapshot was read.
/// Set by <see cref="GateEvidenceCache"/> per load, never stored: it is a probe's answer about now.</param>
public record GateRun(
    Guid RunId, string? Step, string Command, string? Commit, bool Dirty, string? Host,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt = null, int? ExitCode = null,
    int? Pid = null, DateTimeOffset? ProcessStartedAt = null,
    [property: System.Text.Json.Serialization.JsonIgnore] bool Gone = false,
    TimeSpan? Duration = null, string? OutputTail = null, TimeSpan? Timeout = null)
{
    public bool Finished => ExitCode is not null;

    /// <summary>Killed at its declared timeout, rather than exiting on its own.</summary>
    public bool TimedOut => Timeout is not null;

    /// <summary>How long it ran: the wrapper's own measure, else the gap between start and finish.</summary>
    public TimeSpan? Took => Duration ?? (FinishedAt is { } finished ? finished - StartedAt : null);

    /// <summary><c>exited 1 after 7s: error NETSDK1005 …</c> — what a failed run says on the card and in the detail;
    /// <c>timed out (limit 20m) after 20m 0s: …</c> for one killed at its timeout.</summary>
    public string DescribeExit()
        => (Timeout is { } limit ? $"timed out (limit {Durations.Format(limit)})" : $"exited {ExitCode}")
           + (Took is { } took ? $" after {GateOutput.Duration(took)}" : "")
           + (GateOutput.Reason(OutputTail) is { } reason ? $": {reason}" : "");

    /// <summary>Started and never finished, and not running any more: its process is gone, or it has been
    /// so long that it must be. Saying "running" forever is the crashed-agent failure observe-never-own
    /// exists for, and a running gate is never ready, so nothing would ever launch it again.</summary>
    public bool AbandonedAsOf(DateTimeOffset now) => !Finished && (Gone || now - StartedAt > GateEvidence.RunStaleAfter);
}

public record GateAssertion(bool Passed, string By, string? Note, DateTimeOffset At);

/// <summary>One declared step and where it stands: <c>pending</c> (no run), <c>running</c>, <c>passed</c>,
/// <c>failed</c>, or <c>mismatch</c> (it passed, under a different command than the step declares),
/// from its latest <c>critterstack gate exec --step</c> run.</summary>
/// <param name="Evidence"><c>run</c> (a Bobcat run under the step's tag) or <c>exec</c>; null while pending.</param>
/// <param name="Reason">Why a failed exec run failed, from the end of its output: description only.</param>
/// <param name="Cwd">The step's declared working directory, environment and timeout, as the plan states them, so
/// the editor and <c>get_node</c> carry them; null where the step declares none.</param>
/// <param name="Rerun">The exact command that runs this step again under its gate, with the step's declared
/// <c>--cwd</c>/<c>--env</c>/<c>--timeout</c>, or null when the step declares no command.</param>
/// <param name="DurationMs">How long the step's deciding <c>critterstack gate exec</c> run took; null for a Bobcat run (the run
/// console has its two stamps) and while the run is going.</param>
/// <param name="Progress">How far the step's Bobcat run has got while it is in flight, from the run console's
/// memory; null otherwise. Folded on by the derivation, never by the evidence.</param>
/// <param name="TimedOut">The step's deciding exec run was killed at its declared timeout. Its
/// <paramref name="State"/> stays <c>failed</c>, which is what the verdict reads; this says which kind.</param>
/// <param name="Units">The Bobcat runs that decided the step when it ran a Bobcat <c>Gate</c>, one per unit
/// (<c>{project}.{framework}</c>) under <c>{plan}/{node}/{step}/</c>; null when no unit run decided it. With more than one,
/// <paramref name="RunId"/> is null and each unit carries its own.</param>
/// <param name="Failure">What kind of red it is (<see cref="GateFailureKinds"/>): <c>build</c>, <c>tests</c>, <c>timeout</c>,
/// <c>mismatch</c> or <c>abandoned</c>; null for a step that is not red, or one nothing says the kind of. ⚠️ Description only: it never
/// decides the step or the gate.</param>
/// <param name="FailedTests">How many tests failed, for <c>tests ✕ 12</c>: the runs' own counts, else memory's, else the output's summary.</param>
/// <param name="Failing">The failing tests, at most <see cref="GateFailures.OnCard"/> on a card (the zoom's read lists every one), from
/// the run receiver's memory per load: NEVER stored, and null once the receiver no longer holds the run.</param>
public record GateStepView(string Id, string? Title, string? Run, string State, int? ExitCode, DateTimeOffset? At,
    string? Evidence = null, Guid? RunId = null, string? Reason = null,
    string? Cwd = null, IReadOnlyDictionary<string, string>? Env = null, TimeSpan? Timeout = null,
    string? Rerun = null, long? DurationMs = null, LiveRunProgress? Progress = null, bool TimedOut = false,
    IReadOnlyList<GateUnitView>? Units = null, string? Failure = null, int? FailedTests = null, IReadOnlyList<FailingTestView>? Failing = null);

/// <summary>One unit of a step that ran a Bobcat <c>Gate</c>: its run under <c>{plan}/{node}/{step}/{Name}</c>.</summary>
/// <param name="Name">The unit, <c>{project}.{framework}</c>; null for a run under the step's own tag.</param>
/// <param name="State"><c>running</c>, <c>passed</c> or <c>failed</c> (an orphaned run is failed).</param>
/// <param name="Progress">Its live count while in flight, from the run console's memory; folded on by the derivation.</param>
public record GateUnitView(string? Name, Guid RunId, string Suite, string State, int? ExitCode, DateTimeOffset? At,
    LiveRunProgress? Progress = null);

/// <summary>What a gate's own evidence says: a status and the sentence that explains it.</summary>
/// <param name="ProvenAt">The one clean commit every deciding run passed on, or null: not done,
/// a run on an uncommitted tree, runs on different commits, one that recorded none, or a step a Bobcat run
/// decided, since Bobcat stamps no commit. It is what tells a verification gate that rightly
/// committed nothing from a green run of code that never reached the branch.</param>
/// <param name="Units">The Bobcat runs that decided a gate with no steps when its suite was a Bobcat <c>Gate</c>.</param>
/// <param name="Proof">The commit a done gate's runs passed on, dirty or not: what the card says it proved. Unlike
/// <paramref name="ProvenAt"/> a dirty tree keeps it, because "proven at 96b9202 · dirty" is the honest sentence.</param>
/// <param name="Failure">What kind of red a gate with no steps is: description only, set only on a failed verdict.</param>
public record GateVerdict(string Status, string Detail, DateTimeOffset? ObservedAt, string? ProvenAt = null,
    IReadOnlyList<GateUnitView>? Units = null, GateProofView? Proof = null, GateFailure? Failure = null);

/// <summary>
/// What a done gate proved: the commit its runs passed on and whether the tree was dirty, from the evidence. A gate
/// whose proof is dirty is never a bare ✓.
/// </summary>
public record GateProofView(string Commit, bool Dirty)
{
    /// <summary>The card's sentence: <c>proven at 96b9202 · dirty</c>.</summary>
    public string Describe()
        => $"proven at {Commit[..Math.Min(7, Commit.Length)]}" + (Dirty ? " · dirty" : "");
}

/// <summary>The inline snapshot of a gate's evidence stream.</summary>
public class GateEvidence
{
    /// <summary>A run with no finish after this long is not running: its process is gone, and saying
    /// "running" forever is the crashed-agent failure the whole observe-never-own stance exists for.</summary>
    public static readonly TimeSpan RunStaleAfter = TimeSpan.FromHours(6);

    public static string KeyFor(string plan, string nodeId) => $"gate/{plan}/{nodeId}";

    public string Id { get; set; } = null!;

    /// <summary>The newest run per step, keyed by step ("" for the gate as a whole): a re-run of a
    /// step replaces its last attempt, which is the question a gate asks.</summary>
    public Dictionary<string, GateRun> Runs { get; set; } = new();

    public GateAssertion? Asserted { get; set; }

    /// <summary>
    /// The evidence as of a re-verify request: only the runs that started at or after <paramref name="at"/>. A run
    /// that started before it ran the tree as it was before the request, so after one every step reads <c>pending</c> until it is
    /// run again. A copy: the stream's snapshot, and the zoom's list of runs, keep the older runs as history.
    /// </summary>
    public GateEvidence Since(DateTimeOffset at) => new()
    {
        Id = Id,
        Runs = Runs.Where(x => x.Value.StartedAt >= at).ToDictionary(x => x.Key, x => x.Value),
        Asserted = Asserted
    };

    /// <summary>
    /// The commit a Bobcat run under the gate's own tag ran on (net11 gotcha 26): a Bobcat run stamps none, so only the green
    /// <c>critterstack gate exec</c> run that launched it says one, as for a Bobcat <c>Gate</c>'s units. Null otherwise.
    /// </summary>
    public (string? ProvenAt, GateProofView? Proof) WrappingProof(Bobcat.BobcatRun run)
        => Runs.GetValueOrDefault("") is { Finished: true, ExitCode: 0 } exec && wraps(exec, run)
            ? (provenAt([(exec.Commit, exec.Dirty)]), proofOf([(exec.Commit, exec.Dirty)]))
            : (null, null);

    /// <summary>
    /// What kind of red a Bobcat run under the gate's own tag is, with the gate's exec run when it launched the run. Null
    /// for a run that is not red. Description only.
    /// </summary>
    public GateFailure? FailureOf(Bobcat.BobcatRun run, FailingTestCache? failing = null)
    {
        if (!(run.Orphaned || run is { Finished: true, ExitCode: not 0 })) return null;
        var exec = Runs.GetValueOrDefault("") is { } launcher && wraps(launcher, run) ? launcher : null;
        return GateFailures.Classify("failed", exec, [run], failing);
    }

    public void Apply(IEvent<GateRunStarted> e)
    {
        Id = e.StreamKey!;
        var run = e.Data;
        Runs[run.Step ?? ""] = new GateRun(run.RunId, run.Step, run.Command, run.Commit, run.Dirty, run.Host, run.At,
            Pid: run.Pid, ProcessStartedAt: run.ProcessStartedAt);
    }

    public void Apply(IEvent<GateRunFinished> e)
    {
        Id = e.StreamKey!;
        // Only the attempt it belongs to: a finish for an attempt a newer one already replaced says
        // nothing about the step any more.
        foreach (var (step, run) in Runs.ToList())
        {
            if (run.RunId == e.Data.RunId)
            {
                Runs[step] = run with
                {
                    FinishedAt = e.Data.At, ExitCode = e.Data.ExitCode, Duration = e.Data.Duration, OutputTail = e.Data.OutputTail,
                    Timeout = e.Data.Timeout
                };
            }
        }
    }

    public void Apply(IEvent<GateResultAsserted> e)
    {
        Id = e.StreamKey!;
        Asserted = new GateAssertion(e.Data.Passed, e.Data.By, e.Data.Note, e.Data.At);
    }

    /// <summary>
    /// What the observed runs say, or null when there are none. With <paramref name="declared"/> steps
    /// only those count, and the gate is done only when every one of them has passed: a
    /// gate of three steps with two green is not done, however green the two are.
    /// </summary>
    public GateVerdict? Observed(DateTimeOffset now, IReadOnlyList<GateStep>? declared = null, FailingTestCache? failing = null)
    {
        if (declared is { Count: > 0 }) return ObservedSteps(declared, now, null, out _);
        if (Runs.Count == 0) return null;

        var runs = Runs.Values.OrderBy(x => x.Step ?? "", StringComparer.Ordinal).ToList();
        var latest = runs.Max(x => x.FinishedAt ?? x.StartedAt);

        var abandoned = runs.Where(x => x.AbandonedAsOf(now)).ToList();
        if (abandoned.Count > 0)
        {
            return new GateVerdict("failed",
                abandoned.All(x => x.Gone)
                    ? $"{describe(abandoned)} never finished — its critterstack gate exec process is gone"
                    : $"{describe(abandoned)} started {Math.Round((now - abandoned.Max(x => x.StartedAt)).TotalHours)}h ago and never finished — its process is gone", latest,
                Failure: new GateFailure(GateFailureKinds.Abandoned));
        }

        var running = runs.Where(x => !x.Finished).ToList();
        if (running.Count > 0) return new GateVerdict("running", $"{describe(running)} running under critterstack gate exec", latest);

        var failed = runs.Where(x => x.ExitCode != 0).ToList();
        if (failed.Count > 0)
        {
            // No Bobcat run under the gate's tag spoke (it would have decided first), so none started inside the window.
            return new GateVerdict("failed",
                string.Join("; ", failed.Select(x => $"{name(x)} {x.DescribeExit()}")) + " (critterstack gate exec)", latest,
                Failure: GateFailures.Classify("failed", failed[0], [], failing));
        }

        var commit = runs.Select(x => x.Commit).FirstOrDefault(x => x is not null);
        return new GateVerdict("done",
            $"{describe(runs)} passed under critterstack gate exec"
            + (commit is not null ? $" at {commit[..Math.Min(7, commit.Length)]}" : "")
            + (runs.Any(x => x.Dirty) ? ", with uncommitted changes in the tree" : ""), latest,
            provenAt(runs.Select(x => (x.Commit, x.Dirty))), Proof: proofOf(runs.Select(x => (x.Commit, x.Dirty))));
    }

    /// <summary>
    /// A gate with no steps whose suite is a Bobcat <c>Gate</c>: one run per unit under the gate's own tag, read by
    /// the rules a step's units follow. Null when no unit speaks for the newest attempt. A Bobcat run stamps no
    /// commit, so only a green exec run wrapping the units proves one; without that, a verification gate that
    /// exec used to decide would lose its <c>ProvenAt</c> the day its units became visible.
    /// </summary>
    public GateVerdict? ObservedUnits(IReadOnlyList<Bobcat.UnitRun>? runs, DateTimeOffset now, FailingTestCache? failing = null)
    {
        var exec = Runs.GetValueOrDefault("");
        var attempt = bobcatAttempt(runs?.Where(x => x.IsGateUnit).ToList(), exec);
        if (attempt.Count == 0) return null;

        var result = unitsResult(WholeGate, attempt, exec, now) with { Window = unitWindow(exec, attempt) };
        var status = result.State switch { "passed" => "done", Empty => "waiting", var state => state };
        var green = status == "done" && exec is { Finished: true, ExitCode: 0 };
        var proven = green ? provenAt([(exec!.Commit, exec.Dirty)]) : null;
        return new GateVerdict(status, $"{result.Reason} in Bobcat runs", result.At, proven, attempt.Select(unitView).ToList(),
            green ? proofOf([(exec!.Commit, exec.Dirty)]) : null, failureOf(result, failing));
    }

    private static readonly GateStep WholeGate = new("gate", null, null);

    /// <summary>One declared step's newest evidence: its Bobcat run under the step's tag or its
    /// <c>critterstack gate exec</c> run, whichever started later. A re-run replaces the step's last attempt
    /// whichever channel saw it, so a step run again under exec after a failed Bobcat run reads the re-run.</summary>
    /// <param name="Window">The <c>critterstack gate exec</c> run that is this attempt or launched it, and the Bobcat runs that are this attempt:
    /// what <see cref="GateFailures.Classify"/> reads to say what kind of red the step is.</param>
    private sealed record StepResult(GateStep Step, string State, int? ExitCode, DateTimeOffset At, string Source,
        Guid? RunId, string? Commit, bool Dirty, GateRun? Exec = null, IReadOnlyList<Bobcat.UnitRun>? Units = null,
        string? Reason = null, (GateRun? Exec, IReadOnlyList<Bobcat.BobcatRun> Runs)? Window = null);

    /// <summary>A unit attempt's window: its runs, and the exec run only when it launched one of them, since an exec run that
    /// finished before the units started (a timeout an hour ago) says nothing about what kind of red they are.</summary>
    private static (GateRun?, IReadOnlyList<Bobcat.BobcatRun>) unitWindow(GateRun? exec, IReadOnlyList<Bobcat.UnitRun> attempt)
        => (exec is not null && attempt.Any(x => wraps(exec, x.Run)) ? exec : null, attempt.Select(x => x.Run).ToList());

    /// <summary>What kind of red a step is: description, read after its state is decided and never before.</summary>
    private static GateFailure? failureOf(StepResult result, FailingTestCache? failing)
        => result.State is "failed" or "mismatch" or "abandoned"
            ? GateFailures.Classify(result.State, result.Window?.Exec ?? result.Exec, result.Window?.Runs ?? [], failing)
            : null;

    private StepResult? resolve(GateStep step, DateTimeOffset now, IReadOnlyDictionary<string, IReadOnlyList<Bobcat.UnitRun>>? stepRuns)
    {
        var exec = Runs.GetValueOrDefault(step.Id);
        var attempt = bobcatAttempt(stepRuns?.GetValueOrDefault(step.Id), exec);

        if (attempt.Count == 1 && attempt[0].Unit is null)
        {
            var run = attempt[0].Run;
            return exec is not null && wraps(exec, run)
                ? wrapped(step, run, exec, now) with { Window = (exec, [run]) }
                : new StepResult(step, unitState(run), run.ExitCode, run.StartedAt ?? now, "run", run.RunId, null, false, Window: (null, [run]));
        }

        if (attempt.Count > 0) return unitsResult(step, attempt, exec, now) with { Window = unitWindow(exec, attempt) };

        if (exec is null) return null;

        // A pass under another command than the step declares never passes the step.
        var execState = !exec.Finished
            ? exec.AbandonedAsOf(now) ? "abandoned" : "running"
            : exec.ExitCode != 0 ? "failed"
            : GateCommands.Matches(step.Run, exec.Command) ? "passed" : "mismatch";
        // No Bobcat run under the step's tag started inside this exec run's window: it is the whole attempt.
        return new StepResult(step, execState, exec.ExitCode, exec.FinishedAt ?? exec.StartedAt, "exec", null, exec.Commit, exec.Dirty, exec,
            Window: (exec, []));
    }

    /// <summary>
    /// The Bobcat runs that are a step's newest attempt, or none when its exec run is newer.
    /// </summary>
    /// <remarks>
    /// The newer attempt is the step's evidence, by start time since Bobcat records no finish. A tie is the
    /// Bobcat run's: it knows which tests ran. That is also the wrapped case, <c>critterstack gate exec --step</c>
    /// around a suite that reports to Bobcat, where the exec run starts first and the runs it launches after,
    /// so with an exec run only the runs started at or after it are its attempt: a unit an earlier attempt
    /// published, and this one did not, says nothing about this one. With no exec run every unit's latest
    /// run counts. A run under the step's own tag and a gate's unit runs are two ways of running the step,
    /// and the newer way is the attempt. A Bobcat run with no start time is the oldest, as LatestFor reads it.
    /// </remarks>
    private static IReadOnlyList<Bobcat.UnitRun> bobcatAttempt(IReadOnlyList<Bobcat.UnitRun>? runs, GateRun? exec)
    {
        if (runs is not { Count: > 0 }) return [];

        static DateTimeOffset start(Bobcat.UnitRun x) => x.Run.StartedAt ?? DateTimeOffset.MinValue;

        var current = exec is null ? runs : runs.Where(x => exec.StartedAt <= start(x)).ToList();
        var whole = current.FirstOrDefault(x => x.Unit is null);
        var units = current.Where(x => x.Unit is not null).ToList();
        if (whole is null || units.Count == 0) return current;

        return start(whole) > units.Max(start) ? [whole] : units;
    }

    /// <summary>Whether a Bobcat run started inside an exec run's window, so the command the exec run wraps launched it.</summary>
    private static bool wraps(GateRun exec, Bobcat.BobcatRun run)
        => run.StartedAt is { } start && exec.StartedAt <= start && (exec.FinishedAt is not { } finished || start <= finished);

    /// <summary>
    /// A Bobcat run under the step's own tag that the step's exec run launched: one part of that attempt, never
    /// newer evidence. A command running a dozen suites publishes a dozen runs under one tag and only the newest is kept, so
    /// the exec run's exit code is the verdict on the whole command: red fails the step however green the run, and the step
    /// is running until the command finishes. A green exit leaves the Bobcat run's verdict, since it knows which tests ran.
    /// </summary>
    private static StepResult wrapped(GateStep step, Bobcat.BobcatRun run, GateRun exec, DateTimeOffset now)
    {
        var at = run.StartedAt ?? now;
        if (exec is { Finished: false } && !exec.AbandonedAsOf(now))
            return new StepResult(step, "running", null, at, "run", run.RunId, null, false);

        if (exec is { Finished: true, ExitCode: not 0 })
            return new StepResult(step, "failed", exec.ExitCode, exec.FinishedAt ?? at, "exec", null, exec.Commit, exec.Dirty, exec);

        // A green exit leaves the Bobcat run's verdict, on the commit the exec run recorded (net11 gotcha 26): a run-backed pass
        // still says what it ran on, so its proof can be measured against its release branch.
        var launcher = exec is { Finished: true, ExitCode: 0 } ? exec : null;
        return new StepResult(step, unitState(run), run.ExitCode, at, "run", run.RunId, launcher?.Commit, launcher?.Dirty ?? false);
    }

    /// <summary>A Bobcat run's word for a step or unit. <c>empty</c>: it finished green and ran no tests, so it decides nothing
    /// (critterstack#59): the step or gate stays not done and says "no tests ran". A red exit still fails it.</summary>
    private static string unitState(Bobcat.BobcatRun run) => run switch
    {
        { Orphaned: true } => "failed",
        { Finished: false } => "running",
        { ExitCode: 0 } when Bobcat.RunVerdicts.RanNothing(run) => Empty,
        { ExitCode: 0 } => "passed",
        _ => "failed"
    };

    /// <summary>A step or unit whose run ran no tests (critterstack#59).</summary>
    public const string Empty = "empty";

    private const string NothingProven = "a run that ran no tests never passes a gate";

    /// <summary>
    /// A step that ran a Bobcat <c>Gate</c>: one run per unit, and the step is the worst of them. It is
    /// running while any unit is, or while the exec run wrapping the gate is (the gate starts units as workers free
    /// up, so every unit started so far can be finished with more to come). A wrapping exec run that finished red
    /// fails the step even when every unit it published passed: the gate's exit code is the worst of its units, and
    /// a unit whose host never started publishes no run at all.
    /// </summary>
    private static StepResult unitsResult(GateStep step, IReadOnlyList<Bobcat.UnitRun> attempt, GateRun? exec, DateTimeOffset now)
    {
        var states = attempt.Select(x => (x.Unit, State: unitState(x.Run))).ToList();
        var failed = states.Where(x => x.State == "failed").Select(x => x.Unit ?? step.Id).ToList();
        var empty = states.Where(x => x.State == Empty).Select(x => x.Unit ?? step.Id).ToList();
        var finished = states.Count(x => x.State != "running");
        var execRunning = exec is { Finished: false } && !exec.AbandonedAsOf(now);
        var execRed = exec is { Finished: true, ExitCode: not 0 } && failed.Count == 0;
        var units = $"{attempt.Count} unit{(attempt.Count == 1 ? "" : "s")}";

        var (state, reason) = finished < states.Count || execRunning
            ? ("running", $"{finished} of {units} finished" + (failed.Count > 0 ? $", {failed.Count} failed: {string.Join(", ", failed)}" : ""))
            : failed.Count > 0
                ? ("failed", $"{failed.Count} of {units} failed: {string.Join(", ", failed)}")
                : execRed
                    ? ("failed", $"the gate exited {exec!.ExitCode}, though all {units} it published passed — a unit whose host never started publishes no run")
                    : empty.Count > 0
                        ? (Empty, $"{empty.Count} of {units} ran no tests: {string.Join(", ", empty)}")
                        : ("passed", $"all {units} passed");

        var exitCode = state == "running" ? null
            : execRed ? exec!.ExitCode
            : attempt.Max(x => x.Run.ExitCode);
        // Bobcat stamps no commit, so a passed step says one only through the green exec run that launched every unit (gotcha 26).
        var launcher = state == "passed" && exec is { Finished: true, ExitCode: 0 } && attempt.All(x => wraps(exec, x.Run)) ? exec : null;
        return new StepResult(step, state, exitCode, attempt.Max(x => x.Run.StartedAt) ?? now, "run",
            attempt.Count == 1 ? attempt[0].Run.RunId : null, launcher?.Commit, launcher?.Dirty ?? false, Units: attempt, Reason: reason);
    }

    /// <summary>
    /// The verdict over declared steps, from each step's best evidence. Null when no step has any.
    /// <paramref name="source"/> says what decided it: <c>run</c> when every step that spoke was a
    /// Bobcat run, else <c>exec</c>. With steps declared only those count, and the gate is done only
    /// when every one of them has passed: three steps with two green is not done.
    /// </summary>
    public GateVerdict? ObservedSteps(IReadOnlyList<GateStep> declared, DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<Bobcat.UnitRun>>? stepRuns, out string? source)
    {
        source = null;
        var results = declared.Select(x => resolve(x, now, stepRuns)).Where(x => x is not null).Select(x => x!).ToList();
        if (results.Count == 0) return null;

        source = results.All(x => x.Source == "run") ? "run" : "exec";
        var latest = results.Max(x => x.At);
        var missing = declared.Where(x => results.All(r => r.Step.Id != x.Id)).Select(x => x.Id).ToList();
        var by = source == "run" ? "in Bobcat runs" : "under critterstack gate exec";

        var abandoned = results.Where(x => x.State == "abandoned").ToList();
        if (abandoned.Count > 0)
            return new GateVerdict("failed", $"step {string.Join(", ", abandoned.Select(x => x.Step.Id))} started and never finished — its process is gone", latest);

        var failed = results.Where(x => x.State == "failed").ToList();
        if (failed.Count > 0)
            return new GateVerdict("failed", string.Join("; ", failed.Select(x => x.Source == "run"
                ? x.Units is not null
                    ? $"step {x.Step.Id} failed in Bobcat: {x.Reason}"
                    : $"step {x.Step.Id} failed its Bobcat run{(x.ExitCode is { } code ? $" (exit {code})" : "")}"
                : $"step {x.Step.Id} {x.Exec!.DescribeExit()}")) + (source == "exec" ? " (critterstack gate exec)" : ""), latest);

        var mismatched = results.Where(x => x.State == "mismatch").ToList();
        if (mismatched.Count > 0)
            return new GateVerdict("failed", string.Join("; ", mismatched.Select(x => GateCommands.Mismatch(x.Step.Id, x.Step.Run!, x.Exec!.Command))), latest);

        var running = results.Where(x => x.State == "running").ToList();
        if (running.Count > 0)
            return new GateVerdict("running", $"step {string.Join(", ", running.Select(x => x.Step.Id))} running {by}"
                + $" — {results.Count(x => x.State == "passed")} of {declared.Count} steps passed", latest);

        var empty = results.Where(x => x.State == Empty).ToList();
        if (empty.Count > 0)
            return new GateVerdict("waiting", string.Join("; ", empty.Select(x => x.Units is not null
                    ? $"step {x.Step.Id}: {x.Reason}"
                    : $"step {x.Step.Id}: {Bobcat.RunVerdicts.NothingRan} in its Bobcat run"))
                + $" — {NothingProven}; {results.Count(x => x.State == "passed")} of {declared.Count} steps passed", latest);

        if (missing.Count > 0)
            return new GateVerdict("waiting", $"{results.Count} of {declared.Count} steps passed {by}; not run yet: {string.Join(", ", missing)}", latest);

        var commit = results.Select(x => x.Commit).FirstOrDefault(x => x is not null);
        return new GateVerdict("done",
            $"all {declared.Count} steps passed {by}"
            + (commit is not null ? $" at {commit[..Math.Min(7, commit.Length)]}" : "")
            + (results.Any(x => x.Dirty) ? ", with uncommitted changes in the tree" : ""), latest,
            // A step a Bobcat run decided carries no commit unless the green exec run that launched it recorded one (gotcha 26).
            provenAt(results.Select(x => (x.Commit, x.Dirty))), Proof: proofOf(results.Select(x => (x.Commit, x.Dirty))));
    }

    /// <summary>The commit every run passed on, dirty or not: the same one-commit rule as <see cref="provenAt"/>, with the
    /// dirty tree said rather than refused. Null when a run recorded none or the runs are on different commits.</summary>
    private static GateProofView? proofOf(IEnumerable<(string? Commit, bool Dirty)> runs)
    {
        var all = runs.ToList();
        if (all.Count == 0 || all.Any(x => x.Commit is not { Length: > 0 })) return null;

        var commits = all.Select(x => x.Commit!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return commits.Count == 1 ? new GateProofView(commits[0], all.Any(x => x.Dirty)) : null;
    }

    /// <summary>The commit every run passed on, when there is exactly one and no run's tree was dirty.</summary>
    private static string? provenAt(IEnumerable<(string? Commit, bool Dirty)> runs)
    {
        var all = runs.ToList();
        if (all.Count == 0 || all.Any(x => x.Dirty || x.Commit is not { Length: > 0 })) return null;

        var commits = all.Select(x => x.Commit!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return commits.Count == 1 ? commits[0] : null;
    }

    /// <summary>Where each declared step stands, and what said so, for the card and the MCP status.
    /// With <paramref name="correlation"/> (the gate's <c>{plan}/{node}</c>) each step carries the exact command that
    /// runs it again.</summary>
    /// <param name="failing">The run receiver's memory of failing tests: which tests a red step's runs failed. Absent, a
    /// step still says its kind of failure and how many, never which.</param>
    public IReadOnlyList<GateStepView> StepsAgainst(IReadOnlyList<GateStep> declared, DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<Bobcat.UnitRun>>? stepRuns = null, string? correlation = null,
        FailingTestCache? failing = null)
        => declared.Select(step =>
            {
                var rerun = correlation is null ? null : GateCommands.Rerun(correlation, step);
                var result = resolve(step, now, stepRuns);
                var failure = result is null ? null : failureOf(result, failing);
                return result is not null
                    ? new GateStepView(step.Id, step.Title, step.Run, result.State == "abandoned" ? "failed" : result.State,
                        result.ExitCode, result.At, result.Source, result.RunId,
                        result.Exec is { } exec
                            ? result.State == "failed" ? exec.DescribeExit()
                            : result.State == "mismatch" ? GateCommands.Mismatch(step.Id, step.Run!, exec.Command)
                            : result.State == "abandoned" ? abandonedReason(exec, now)
                            : null
                            : result.Reason,
                        step.Cwd, step.Env, step.Timeout,
                        rerun,
                        result.Exec is { Finished: true } took ? (long?)took.Took?.TotalMilliseconds : null,
                        TimedOut: result.State == "failed" && result.Exec is { TimedOut: true },
                        Units: result.Units?.Select(unitView).ToList(),
                        Failure: failure?.Kind, FailedTests: failure?.FailedTests, Failing: failure?.Failing)
                    : new GateStepView(step.Id, step.Title, step.Run, "pending", null, null,
                        Cwd: step.Cwd, Env: step.Env, Timeout: step.Timeout, Rerun: rerun);
            })
            .ToList();

    private static GateUnitView unitView(Bobcat.UnitRun x)
        => new(x.Unit, x.Run.RunId, x.Run.Suite, unitState(x.Run), x.Run.ExitCode, x.Run.StartedAt);

    /// <summary>Why an unfinished exec run no longer counts as running: the same sentence <see cref="Observed"/> gives the gate.</summary>
    private static string abandonedReason(GateRun exec, DateTimeOffset now)
        => exec.Gone
            ? "never finished — its critterstack gate exec process is gone"
            : $"started {Math.Round((now - exec.StartedAt).TotalHours)}h ago and never finished — its process is gone";

    /// <summary>
    /// The runs of this node still going, said to a worker that reports or releases meanwhile: the gate has no result yet. Null when
    /// none is. A worker that read <c>gate run</c>'s start line as a pass finished on a gate 534 tests into 3054.
    /// </summary>
    public string? StillRunning(DateTimeOffset now)
    {
        var running = Runs.Values.Where(x => !x.Finished && !x.AbandonedAsOf(now)).OrderBy(x => x.StartedAt).ToList();
        if (running.Count == 0) return null;

        var which = string.Join(", ", running.Select(x => $"{name(x)} (started {Claims.MachineResources.Took(now - x.StartedAt)} ago)"));
        return $"the gate is still running here — {which} — and has no result until `critterstack gate exec` / `gate run` prints its exit code: wait for it before you finish";
    }

    /// <summary>What the agent asserted, when a person allowed assertions to decide this gate.</summary>
    public GateVerdict? AssertedVerdict()
        => Asserted is not { } said
            ? null
            : new GateVerdict(said.Passed ? "done" : "failed",
                $"asserted {(said.Passed ? "passing" : "failing")} by {said.By}{(said.Note is { Length: > 0 } note ? $": {note}" : "")} — not observed",
                said.At);

    private static string name(GateRun run) => run.Step ?? run.Command;

    private static string describe(IReadOnlyList<GateRun> runs)
        => runs.Count == 1 ? name(runs[0]) : $"{runs.Count} steps ({string.Join(", ", runs.Select(name))})";
}

/// <summary>Every gate's evidence, keyed by stream: the read-time view the derivation consumes.</summary>
public sealed class GateEvidenceCache
{
    private readonly Dictionary<string, GateEvidence> _byKey;

    /// <param name="asOf">When the snapshot was read: the clock a run is judged stale against, taken
    /// once per load like the declarations' leases, so the derivation stays a pure function.</param>
    /// <param name="gone">Is this unfinished run's process gone? Asked once per load, like
    /// <paramref name="asOf"/>, and folded onto the run as <see cref="GateRun.Gone"/>, so the derivation
    /// stays pure. Absent, nothing is probed and only the stale-after rule applies.</param>
    public GateEvidenceCache(IEnumerable<GateEvidence>? evidence = null, DateTimeOffset? asOf = null, Func<GateRun, bool>? gone = null)
    {
        _byKey = (evidence ?? []).ToDictionary(x => x.Id);
        AsOf = asOf ?? DateTimeOffset.UtcNow;

        if (gone is null) return;
        foreach (var gate in _byKey.Values)
        {
            foreach (var (step, run) in gate.Runs.ToList())
            {
                if (!run.Finished && gone(run)) gate.Runs[step] = run with { Gone = true };
            }
        }
    }

    public DateTimeOffset AsOf { get; }

    public GateEvidence? For(string plan, string nodeId) => _byKey.GetValueOrDefault(GateEvidence.KeyFor(plan, nodeId));
}

/// <summary>
/// Whether a <c>critterstack gate exec</c> run's process is gone. Only a run on THIS machine that
/// recorded its pid can be judged: a run elsewhere, or one recorded before pids were, is never called
/// gone, because a probe that cannot see a process has learned nothing about it.
/// </summary>
public static class GateRunLiveness
{
    public static bool IsGone(GateRun run, string machine, Func<int, DateTimeOffset?, bool> alive)
        => !run.Finished
           && run.Pid is { } pid
           && string.Equals(run.Host, machine, StringComparison.OrdinalIgnoreCase)
           && !alive(pid, run.ProcessStartedAt);

    /// <summary>The real probe: the pid is running AND started when the run said it did, since pids wrap
    /// and a recycled one must not keep a dead run "running". A failure to look reads as alive.</summary>
    public static bool IsAlive(int pid, DateTimeOffset? startedAt)
    {
        System.Diagnostics.Process process;
        try
        {
            process = System.Diagnostics.Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            return true;
        }

        using (process)
        {
            try
            {
                if (process.HasExited) return false;
                return startedAt is not { } recorded
                       || Math.Abs((process.StartTime.ToUniversalTime() - recorded.UtcDateTime).TotalSeconds) <= 2;
            }
            catch
            {
                return true;
            }
        }
    }
}
