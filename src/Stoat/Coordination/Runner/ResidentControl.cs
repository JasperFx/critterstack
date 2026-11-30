using Stoat.Coordination.PlanRunners;

namespace Stoat.Coordination.Runner;

/// <summary>What a resident runner is doing, as a person controls it from the plan page (stoat#102).</summary>
/// <param name="PausedBy">Who paused it and when (stoat#176), reported with its state so a ready node held by the pause can
/// name them. Null while it runs.</param>
public record ResidentState(bool Paused, PlanRunnerPause? PausedBy = null)
{
    /// <summary>A runner that starts paused (<c>--paused</c>) was paused by that flag, at its start.</summary>
    public static ResidentState Starting(bool paused, DateTimeOffset at)
        => new(paused, paused ? new PlanRunnerPause(PlanRunnerPauses.StartedPaused, at) : null);
}

/// <summary>A command applied: the new state, the acknowledgement to send, and a node to restart, whose
/// question a person dismissed, or whose agent to resume with a person's answer (stoat#141).</summary>
public record ResidentDecision(ResidentState State, PlanRunnerAck Ack, string? RestartNode = null, string? DismissQuestion = null,
    AnswerForAgent? Answer = null);

/// <summary>A person's answer to hand the node's exited agent (stoat#141).</summary>
public record AnswerForAgent(string Node, string Text, string By);

/// <summary>
/// The resident runner's response to a person's command, as a pure function, like
/// <see cref="ChapterRun.Decide"/>: the loop executes what this decides.
/// </summary>
/// <remarks>
/// A pause is about what to START, exactly like <c>.stoat-stop</c>: agents already out there finish.
/// Restarting a node releases its claim and clears its attempts so the next poll launches it afresh;
/// a running agent on it is stopped first, which is the one thing here that ends work in flight, and
/// is the point of asking.
/// </remarks>
public static class ResidentControl
{
    /// <param name="cannotAnswer">Why this runner cannot hand a node's agent an answer right now, or null when it can
    /// (stoat#141): no question waiting on it, no session to resume, an agent already on it.</param>
    public static ResidentDecision Apply(ResidentState state, PlanRunnerCommand command, IReadOnlyCollection<string> planNodes,
        Func<string, string?>? cannotAnswer = null)
    {
        switch (command.Kind)
        {
            case PlanRunnerCommands.Start or PlanRunnerCommands.Resume:
                return new ResidentDecision(state with { Paused = false, PausedBy = null },
                    new PlanRunnerAck(command.CommandId, true,
                        state.Paused ? $"{(command.Kind == PlanRunnerCommands.Start ? "started" : "resumed")} by {command.By}" : "already running"));

            // A second pause keeps the first one's who and when: that is the pause still holding the nodes.
            case PlanRunnerCommands.Pause:
                return new ResidentDecision(state with { Paused = true, PausedBy = state.Paused ? state.PausedBy : new PlanRunnerPause(command.By, command.At) },
                    new PlanRunnerAck(command.CommandId, true, state.Paused ? "already paused" : $"paused by {command.By}: no new claims; agents out there finish"));

            case PlanRunnerCommands.RestartNode when command.Node is { } node && planNodes.Contains(node):
                return new ResidentDecision(state, new PlanRunnerAck(command.CommandId, true, $"restarting '{node}' as {command.By} asked"), node);

            case PlanRunnerCommands.RestartNode:
                return new ResidentDecision(state, new PlanRunnerAck(command.CommandId, false, $"this plan has no node '{command.Node}'"));

            // stoat#115: the person answered (or decided it needs none), so the node may be launched again.
            case PlanRunnerCommands.DismissQuestion when command.Node is { } asked && planNodes.Contains(asked):
                return new ResidentDecision(state,
                    new PlanRunnerAck(command.CommandId, true, $"{command.By} dismissed the question on '{asked}'"), DismissQuestion: asked);

            case PlanRunnerCommands.DismissQuestion:
                return new ResidentDecision(state, new PlanRunnerAck(command.CommandId, false, $"this plan has no node '{command.Node}'"));

            // stoat#141: the answer goes to the agent that asked, in its own session. Refused (the callout stays) when there is
            // no question, no session to resume, or an agent already on the node: a second process on one session is two writers.
            case PlanRunnerCommands.AnswerQuestion when command.Node is { } node && planNodes.Contains(node):
                if (string.IsNullOrWhiteSpace(command.Text))
                    return new ResidentDecision(state, new PlanRunnerAck(command.CommandId, false, "an answer needs some text"));
                if (cannotAnswer?.Invoke(node) is { } why)
                    return new ResidentDecision(state, new PlanRunnerAck(command.CommandId, false, why));
                return new ResidentDecision(state,
                    new PlanRunnerAck(command.CommandId, true, $"resuming the agent on '{node}' with {command.By}'s answer"),
                    Answer: new AnswerForAgent(node, command.Text.Trim(), command.By));

            case PlanRunnerCommands.AnswerQuestion:
                return new ResidentDecision(state, new PlanRunnerAck(command.CommandId, false, $"this plan has no node '{command.Node}'"));

            default:
                return new ResidentDecision(state, new PlanRunnerAck(command.CommandId, false, $"'{command.Kind}' is not a command this runner knows"));
        }
    }
}

/// <summary>
/// What a run is waiting on a person for (stoat#102), recomputed each poll from what the loop already
/// knows, so a callout leaves the list the moment its cause does: an issue gets its go-ahead, a PR is
/// merged, a node is restarted.
/// </summary>
/// <remarks>
/// A callout about a node an agent of this runner ran carries that agent's <see cref="AgentResume"/>
/// (stoat#113), so the person can answer in the agent's own context. A <c>go-ahead</c> and a <c>limit</c>
/// never do: the first is about a node no agent may start yet, the second about no node at all, and a
/// resume offered there would put a person into some earlier agent's context that the callout is not about.
/// </remarks>
public static class RunnerCallouts
{
    /// <summary>"merging origin/main (3 commits the integration branch lacks) would conflict in IEndpointPolicy.cs — 1a2b3c4 Fix serverless startup (#5041). …"</summary>
    public static string DriftDetail(BaseDrift drift)
        => $"merging {drift.Base} ({drift.Behind} commit{(drift.Behind == 1 ? "" : "s")} the integration branch lacks) would conflict in "
           + string.Join(", ", drift.Conflicts)
           + (drift.Commits.Count > 0 ? $" — {string.Join("; ", drift.Commits.Take(5))}{(drift.Commits.Count > 5 ? $"; and {drift.Commits.Count - 5} more" : "")}" : "")
           + ". Nothing is merged: catching up is a person's call.";

    /// <summary>
    /// The agents a usage limit stopped (stoat#144), said ONCE for the runner rather than once per node, and as information:
    /// the runner resumes them itself at the reset, so there is nothing for a person to do. Null when none waits.
    /// </summary>
    public static PlanRunnerCallout? UsageLimit(IReadOnlyDictionary<string, DateTimeOffset> limited, DateTimeOffset now)
    {
        var waiting = limited.Where(x => x.Value > now).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
        if (waiting.Count == 0) return null;

        var at = UsageLimits.Describe(waiting.Max(x => x.Value));
        return new PlanRunnerCallout("usage-limit", null,
            $"{waiting.Count} agent{(waiting.Count == 1 ? "" : "s")} stopped on a usage limit ({string.Join(", ", waiting.Select(x => x.Key))}); "
            + $"no new launches until it resets, and {(waiting.Count == 1 ? "it is" : "they are")} resumed where {(waiting.Count == 1 ? "it" : "they")} stopped at {at}. Nothing to do.",
            now);
    }

    public static IReadOnlyList<PlanRunnerCallout> For(
        IReadOnlyList<RunnerNode> nodes, RunnerConfig config, IEnumerable<GiveUp> gaveUp,
        IReadOnlyDictionary<string, string> unmergeable, string? stopReason, DateTimeOffset now,
        IReadOnlyDictionary<string, string>? mergeHeld = null, IReadOnlyDictionary<string, AgentResume>? agents = null,
        IReadOnlyDictionary<string, AgentQuestion>? questions = null, BaseDrift? drift = null,
        IReadOnlyDictionary<string, FollowUpDecision>? followUps = null)
    {
        var callouts = new List<PlanRunnerCallout>();
        AgentResume? resume(string node) => agents?.GetValueOrDefault(node);

        // Kept for a cloud agent and ready, with nobody on it and nothing here that will launch one (stoat#140): a person or
        // the lead launches it. An issue still needs its go-ahead first, which the go-ahead callout says.
        foreach (var node in nodes.Where(x => x.Cloud && config.InScope(x.Id) && x.Ready && x.Status != "done" && x.ClaimedBy is null
                                              && (x.Kind != "issue" || x.Approved) && x.OpenPrs == 0))
        {
            if (config.CloudLauncher && node.Kind == "issue") continue;
            callouts.Add(new PlanRunnerCallout("cloud", node.Id,
                $"ready, and marked for a cloud agent — launch one; it claims {node.Id} as itself with where: cloud and renews through report", now));
        }

        foreach (var node in nodes.Where(x => x.Kind == "issue" && config.InScope(x.Id) && x.Status != "done"))
        {
            var here = config.ProjectRepository is not null && string.Equals(node.Repo, config.ProjectRepository, StringComparison.OrdinalIgnoreCase);
            // A cloud agent works any repository (stoat#140), so a cloud-marked issue is this run's to call out wherever it lives.
            if (!here && !node.Cloud) continue;

            // A merge-on-green PR is the runner's to merge; when it cannot, the merge callout says why.
            if (node.OpenPrs > 0 && node.Merge == MergeOnGreen.Policy) continue;
            // A PR that is red or conflicting is not ready for review (stoat#129, #132): its agent is on it, or a person is
            // needed for the fix (the `fix` callout below), not for a review.
            var followUp = followUps?.GetValueOrDefault(node.Id);
            if (node.OpenPrs > 0 && followUp?.NeedsPerson is null)
                callouts.Add(new PlanRunnerCallout("review", node.Id,
                    followUp is { Resume: { } resuming }
                        ? $"{resuming.Problem} — resuming its agent ({resuming.Attempt}/{resuming.MaxAttempts}); not ready for review yet"
                        : followUp?.InHand is { } inHand
                            ? $"{inHand}; not ready for review yet"
                            : $"a PR that closes {node.Ref ?? node.Id} is open — it is done when a person merges it", now,
                    resume(node.Id)));
            else if (node.Ready && !node.Approved && !node.ForPerson && node.Status != "unrealized")
                callouts.Add(new PlanRunnerCallout("go-ahead", node.Id, $"ready, and waiting for a person's go-ahead before the loop may claim it", now));
        }

        foreach (var quit in gaveUp)
            callouts.Add(new PlanRunnerCallout("give-up", quit.NodeId, $"given up after {quit.Attempts} attempt(s), last status {quit.LastStatus} — restart it once the cause is fixed", now,
                resume(quit.NodeId)));

        // What an agent left for a person (stoat#115): its own words, which the detail quotes whole.
        foreach (var (node, asked) in (questions ?? new Dictionary<string, AgentQuestion>()).OrderBy(x => x.Key, StringComparer.Ordinal))
            callouts.Add(new PlanRunnerCallout("question", node, asked.Words, now, resume(node), asked.Flagged));

        foreach (var (node, why) in unmergeable.OrderBy(x => x.Key, StringComparer.Ordinal))
            callouts.Add(new PlanRunnerCallout("unmergeable", node, why, now, resume(node)));

        foreach (var (node, why) in (mergeHeld ?? new Dictionary<string, string>()).OrderBy(x => x.Key, StringComparer.Ordinal))
            callouts.Add(new PlanRunnerCallout("merge", node, why, now, resume(node)));

        // A PR the runner handed back to its agent and could not get fixed (stoat#129, #132): red CI or a conflict after the
        // fix attempts, an agent that pushed nothing, or no agent to resume. A merge-on-green node already says it in its
        // merge callout, so it is said once.
        foreach (var (node, decision) in (followUps ?? new Dictionary<string, FollowUpDecision>()).OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (decision.NeedsPerson is not { } person || mergeHeld?.ContainsKey(node) == true) continue;
            callouts.Add(new PlanRunnerCallout("fix", node, person, now, resume(node)));
        }

        // A red default branch (stoat#143): said ONCE per base, naming the PRs it holds, rather than as a fix on every one of
        // them. Nothing is resumed for those PRs until it is green; then each is rebased so its CI runs against the fix.
        foreach (var red in (followUps ?? new Dictionary<string, FollowUpDecision>())
                     .Where(x => x.Value.BaseRed is not null)
                     .GroupBy(x => x.Value.BaseRed!.Describe(), StringComparer.Ordinal)
                     .OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var held = red.Select(x => nodes.FirstOrDefault(n => n.Id == x.Key)?.Prs?.FirstOrDefault(p => p.IsOpen) is { } pr ? $"#{pr.Number} ('{x.Key}')" : $"'{x.Key}'")
                .Order(StringComparer.Ordinal);
            callouts.Add(new PlanRunnerCallout("main-red", null,
                $"{red.Key} — needs a fix on {red.First().Value.BaseRed!.Branch}, not in any PR. Holding the fixes for {string.Join(", ", held)}; "
                + "each is rebased once it is green.", now));
        }

        // The base moved in a way the integration branch would conflict with (stoat#118). A clean merge is no alarm.
        if (drift is { Conflicted: true }) callouts.Add(new PlanRunnerCallout("drift", null, DriftDetail(drift), now));

        if (stopReason is not null)
            callouts.Add(new PlanRunnerCallout("limit", null, $"stopped claiming: {stopReason}", now));

        return callouts;
    }
}
