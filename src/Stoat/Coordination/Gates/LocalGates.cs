using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Repositories;

namespace Stoat.Coordination.Gates;

/// <summary>What a repository gate is for (stoat#189). A gate with no role is on the record only, as every gate was before.</summary>
public static class RepositoryGateRoles
{
    /// <summary>A worker runs it on its final commit.</summary>
    public const string Commit = "commit";

    /// <summary>It runs before work reaches the default branch.</summary>
    public const string Push = "push";

    public static bool Known(string? role) => role is null or Commit or Push;
}

/// <summary>Where a repository gate may run (stoat#189).</summary>
public static class RepositoryGateCheckouts
{
    public const string Worktree = "worktree";

    /// <summary>Only the repository's primary checkout. CritterWatch's PushGate resets docker, and compose names its project after the
    /// directory, so a worktree would start a second fleet.</summary>
    public const string Primary = "primary";

    public static bool Known(string? checkout) => checkout is null or Worktree or Primary;
}

/// <summary>Where a declared gate stands on a node's work.</summary>
public static class LocalGateStates
{
    public const string NotRun = "not-run";
    public const string Running = "running";
    public const string Passed = "passed";
    public const string Failed = "failed";

    /// <summary>It passed, under another command than the one declared (stoat#122).</summary>
    public const string Mismatch = "mismatch";

    /// <summary>It passed, but not on this work: on an earlier commit, on a tree with uncommitted changes, or naming no commit.</summary>
    public const string Stale = "stale";
}

/// <summary>A repository gate on one node's work (stoat#189).</summary>
/// <param name="StandsIn">A person lets this gate stand in for CI, so merge-on-green reads it instead.</param>
/// <param name="Commit">The commit its deciding run recorded.</param>
/// <param name="Reason">Why it failed or doesn't count.</param>
/// <param name="Rerun">The command that runs it on this node.</param>
public record LocalGateView(string Name, string Command, string? Role, bool Primary, bool StandsIn, string State, string Rerun,
    string? Commit = null, DateTimeOffset? At = null, string? Reason = null, TimeSpan? Timeout = null,
    IReadOnlyList<GateUnitView>? Units = null, LiveRunProgress? Progress = null)
{
    private string shortCommit => Commit is { Length: > 7 } commit ? commit[..7] : Commit ?? "";

    /// <summary>"CommitGate passed on abc1234", "CommitGate failed: exited 1 after 7s".</summary>
    public string Sentence => State switch
    {
        LocalGateStates.Passed => $"{Name} passed on {shortCommit}",
        LocalGateStates.Running => $"{Name} is running",
        LocalGateStates.NotRun => $"{Name} has not run",
        _ => $"{Name}: {Reason ?? State}"
    };
}

/// <summary>
/// The repository's own gates on a node's work (stoat#189). GitHub CI is not the only way to know a change is good: CritterWatch's CI is parked and its real gates are
/// local Nuke targets, and a PR there had nothing to be green on. A gate proves a commit, not a node: a pass counts only on the commit it recorded, on a clean tree, under
/// the declared command, so a worker's word moves nothing and a rebase makes a pass stale. Pure, like the rest of the derivation.
/// </summary>
public static class LocalGates
{
    public static bool Applies(PlanNodeKind kind) => kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest;

    /// <param name="head">The open PR's head commit, or null with no PR yet: the worker is still committing, so any clean pass is the latest word.</param>
    public static IReadOnlyList<LocalGateView>? For(string plan, string nodeId, RepositoryRecord? repository, GateEvidence? evidence, string? head,
        DateTimeOffset now, BobcatStatusCache? runs, Func<Guid, LiveRunProgress?>? live = null)
    {
        var gates = repository?.Gates.Where(x => x.Role is not null).ToList();
        if (gates is not { Count: > 0 }) return null;

        var steps = gates.Select(x => new GateStep(x.Name, null, x.Command, Timeout: x.Timeout)).ToList();
        var stepRuns = runs is not { Observed: true, Error: null }
            ? null
            : steps.Select(x => (x.Id, Runs: runs.LatestUnder(RunTag.ForStep(plan, nodeId, x.Id))))
                .Where(x => x.Runs.Count > 0)
                .ToDictionary(x => x.Id, x => x.Runs);

        var views = (evidence ?? new GateEvidence()).StepsAgainst(steps, now, stepRuns, $"{plan}/{nodeId}");
        return gates.Zip(views, (gate, step) => view(plan, nodeId, gate, step, evidence?.Runs.GetValueOrDefault(gate.Name), head, live)).ToList();
    }

    private static LocalGateView view(string plan, string nodeId, RepositoryGate gate, GateStepView step, GateRun? exec, string? head, Func<Guid, LiveRunProgress?>? live)
    {
        var (state, reason) = step.State switch
        {
            "pending" => (LocalGateStates.NotRun, (string?)null),
            "passed" => proven(exec, head),
            var other => (other, step.Reason)
        };

        return new LocalGateView(gate.Name, gate.Command, gate.Role, gate.Primary, gate.StandsIn, state, $"critterstack gate run {plan}/{nodeId} --step {gate.Name}",
            exec?.Commit, step.At, reason, gate.Timeout,
            step.Units?.Select(x => x is { State: "running" } && live?.Invoke(x.RunId) is { } unit ? x with { Progress = unit } : x).ToList(),
            step is { State: "running", RunId: { } run } ? live?.Invoke(run) : null);
    }

    /// <summary>
    /// Did the gate's latest run pass on this commit, on a clean tree (stoat#268)? Under any command: with CI off a worker runs only the part
    /// of the commit gate its change needs (stoat#224), and a scoped pass on a conflict resolution's head is what lets merge-on-green merge it.
    /// </summary>
    public static bool PassedOn(string? gate, GateEvidence? evidence, string head)
        => gate is not null
           && evidence?.Runs.GetValueOrDefault(gate) is { Finished: true, ExitCode: 0, Dirty: false, Commit: { } commit }
           && string.Equals(commit, head, StringComparison.OrdinalIgnoreCase);

    /// <summary>A pass proves the commit it ran on and nothing after it. A Bobcat run stamps no commit, so one with no exec run around it proves none (stoat#111).</summary>
    private static (string State, string? Reason) proven(GateRun? exec, string? head)
    {
        if (exec?.Commit is not { } commit) return (LocalGateStates.Stale, "it recorded no commit");
        if (exec.Dirty) return (LocalGateStates.Stale, "it ran with uncommitted changes in the tree");
        if (head is not null && !string.Equals(commit, head, StringComparison.OrdinalIgnoreCase))
            return (LocalGateStates.Stale, $"it passed on {commit[..Math.Min(7, commit.Length)]}, not on the PR's head {head[..Math.Min(7, head.Length)]}");

        return (LocalGateStates.Passed, null);
    }
}
