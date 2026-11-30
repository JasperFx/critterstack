using System.Text.Json.Serialization;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;

namespace Stoat.Coordination.Plans;

/// <summary>One line of a plan's activity.</summary>
/// <param name="Source"><c>plan</c> (authoring), <c>claim</c>, <c>gate</c> or <c>github</c>.</param>
/// <param name="Provenance"><c>asserted</c> (a person or an agent said so) or <c>observed</c> (a poll or
/// <c>stoat gate exec</c> saw it): the line says which, the way every event does.</param>
/// <param name="Node">The node the line is about; null for the plan as a whole.</param>
/// <param name="Session">The Claude Code session behind a claim, for the agent page's deep link.</param>
/// <param name="Link">Where the thing lives, for an issue or a pull request.</param>
/// <param name="Tone"><c>passed</c>, <c>failed</c> or <c>running</c> when the line has one.</param>
/// <param name="Sequence">The store's sequence of the event behind the line: the order of two lines with one
/// <see cref="At"/> (stoat#163). Never on the wire.</param>
/// <param name="RelayedBy">The plan's lead that applied a person's decision over MCP (stoat#244); <see cref="By"/> is the person.</param>
public record TimelineEntry(
    DateTimeOffset At, string Source, string Provenance, string? Node, string Summary,
    string? By = null, string? Session = null, string? Link = null, string? Tone = null,
    [property: JsonIgnore] long Sequence = 0, string? RelayedBy = null);

/// <summary>An event off one of the streams the timeline reads, with when it happened and its store sequence.</summary>
public record TimelineEvent(object Data, DateTimeOffset At, long Sequence = 0);

/// <summary>The streams behind one plan's timeline, keyed by node id.</summary>
public record TimelineSources(
    IReadOnlyList<TimelineEvent> Plan,
    IReadOnlyDictionary<string, IReadOnlyList<TimelineEvent>> Claims,
    IReadOnlyDictionary<string, IReadOnlyList<TimelineEvent>> Gates,
    IReadOnlyDictionary<string, IReadOnlyList<TimelineEvent>> GitHub,
    // Each gate's declared steps, so a run under another command than its step's says so (stoat#122).
    IReadOnlyDictionary<string, IReadOnlyList<GateStep>>? Steps = null);

/// <summary>
/// The plan page's Activity (2026-10-15): one timeline, newest first, over the plan's own stream, its
/// nodes' claims, their <c>stoat gate exec</c> runs and the GitHub observations of their issues and PRs.
/// <see cref="PlanHistory"/> answered "what happened to the plan document"; this answers "what
/// happened on this plan", naming the node, the agent and the issue or PR on every line.
/// </summary>
/// <remarks>
/// Only news: a renewal is a line when its note changed, and a GitHub sweep only for what moved. Pure
/// in <see cref="Build"/>; <see cref="LoadAsync"/> only reads the streams.
/// </remarks>
public static class PlanTimeline
{
    public const int DefaultLimit = 300;

    /// <summary>Every node the timeline reads, with the GitHub reference of an issue or pr node.</summary>
    public static IReadOnlyList<(string Id, string? Ref)> NodesOf(IEnumerable<PlanNode> nodes)
        => nodes.Select(x => (x.Id, gitHubRef(x))).ToList();

    public static async Task<IReadOnlyList<TimelineEntry>> LoadAsync(
        IDocumentSessionFactory store, string slug, IEnumerable<PlanNode> nodes, int limit, CancellationToken ct)
    {
        await using var session = store.QuerySession();

        async Task<IReadOnlyList<TimelineEvent>> read(string key, bool ownTime = false)
            => (await session.Events.FetchStreamAsync(key, token: ct))
                .Select(e => new TimelineEvent(e.Data, (ownTime ? PlanHistory.At(e.Data) : null) ?? e.Timestamp, e.Sequence))
                .ToList();

        var claims = new Dictionary<string, IReadOnlyList<TimelineEvent>>();
        var gates = new Dictionary<string, IReadOnlyList<TimelineEvent>>();
        var gitHub = new Dictionary<string, IReadOnlyList<TimelineEvent>>();
        foreach (var (id, @ref) in NodesOf(nodes))
        {
            claims[id] = await read(NodeClaim.KeyFor(slug, id));
            gates[id] = await read(GateEvidence.KeyFor(slug, id));
            if (@ref is not null) gitHub[id] = await read(GitHubIssueState.KeyFor(@ref));
        }

        var steps = nodes.Where(x => x.Steps.Count > 0).ToDictionary(x => x.Id, x => x.Steps);
        return Build(new TimelineSources(await read(PlanRecord.KeyFor(slug), ownTime: true), claims, gates, gitHub, steps)).Take(limit).ToList();
    }

    public static IReadOnlyList<TimelineEntry> Build(TimelineSources sources)
    {
        var entries = new List<TimelineEntry>();
        entries.AddRange(sources.Plan.Select(planLine).OfType<TimelineEntry>());
        foreach (var (node, events) in sources.Claims) entries.AddRange(claimLines(node, events));
        foreach (var (node, events) in sources.Gates) entries.AddRange(gateLines(node, events, sources.Steps?.GetValueOrDefault(node) ?? []));
        foreach (var (node, events) in sources.GitHub) entries.AddRange(gitHubLines(node, events));

        // Two lines in one millisecond go by the store's sequence, newest first, or a gate step's start could read
        // above its own finish (stoat#163). Stable, so lines from one event keep the order they were said in.
        return entries.OrderByDescending(x => x.At).ThenByDescending(x => x.Sequence).ToList();
    }

    private static string? gitHubRef(PlanNode node)
        => node.Kind switch
        {
            PlanNodeKind.Issue when node.Issue is { } issue => $"{node.Repo}#{issue}",
            PlanNodeKind.PullRequest when node.PullRequest is { } pr => $"{node.Repo}#{pr}",
            _ => null
        };

    // ------------------------------------------------------------------- the plan's own stream

    private static TimelineEntry? planLine(TimelineEvent e)
    {
        // A person's word (stoat#119): its own source, so the page can draw it as a person's and not as a plan edit.
        if (e.Data is PlanNoteAdded note)
            return new TimelineEntry(e.At, "note", "asserted", note.NodeId, note.Text + relayedSuffix(note.RelayedBy), note.By,
                Link: note.Links?.FirstOrDefault(), Sequence: e.Sequence, RelayedBy: note.RelayedBy);

        (string? node, string summary)? said = e.Data switch
        {
            PlanCreated => (null, "plan created"),
            PlanHeaderChanged => (null, "plan header changed"),
            PlanArchived => (null, "plan archived"),
            NodeAdded x => (x.Node.Id, $"added ({PlanWire.ToWire(x.Node.Kind)})"),
            NodeChanged x => (x.Node.Id, "changed"),
            NodeRemoved x => (x.NodeId, "removed"),
            DependencyAdded x => (x.NodeId, $"now depends on {x.DependsOn}"),
            DependencyRemoved x => (x.NodeId, $"no longer depends on {x.DependsOn}"),
            NodeBound { Realized: true } x => (x.NodeId, $"{x.Repo}#{x.Issue} created by {x.By} from the node a person approved"),
            NodeBound x => (x.NodeId, $"bound to {x.Repo}#{x.Issue ?? x.PullRequest}"),
            NodeApprovedForAgents x => (x.NodeId, "approved for agents"),
            NodeApprovalWithdrawn x => (x.NodeId, "go-ahead withdrawn"),
            NodeExpedited x => (x.NodeId, "expedited: runs next"),
            NodeMarkedDone x => (x.NodeId, "marked done by a person"),
            NodePartialAccepted x => (x.NodeId, "partial work accepted as enough"),
            NodePartialAcceptWithdrawn x => (x.NodeId, "partial work sent back"),
            NodeBumpPrRecorded x => (x.NodeId, $"pin rides the pin-bump PR {x.Repo}#{x.Number}"),
            NodePrLinked x => (x.NodeId, $"PR {x.Repo}#{x.Number} linked"),
            BaseFixProposed x => (x.NodeId, $"proposed to fix {x.Branch} in {x.Repo}, red since {x.Commit[..Math.Min(7, x.Commit.Length)]} after {x.BrokenBy}'s merge"
                                            + (x.By.StartsWith(BaseFixes.RunnerPrefix, StringComparison.Ordinal) ? "; it waits for a person's go-ahead" : "")),
            PlanRealizeIssuesSet x => (null, x.On ? "runners may create issues for approved nodes" : "runners no longer create issues"),
            NodeMarkedDoneWithdrawn x => (x.NodeId, "no longer marked done"),
            PlanAgentCapSet x => (null, x.Cap is { } cap ? $"agent cap set to {cap}" : "agent cap cleared"),
            NodeExpediteWithdrawn x => (x.NodeId, "no longer expedited"),
            NodeMarkedForCloud x => (x.NodeId, "marked for a cloud agent"),
            AgentAnswerRelayed x => (x.NodeId, $"answered its agent, which the runner resumes with it: {x.Answer}"),
            NodeQuestionRaised x => (x.NodeId, x.Asked ? $"its agent asked a person, then exited: {x.Text}" : $"its agent stopped with: {x.Text}"),
            NodeQuestionAnswered x => (x.NodeId, $"answered its agent's question{(x.ByLead ? " (the plan's lead)" : "")}: {x.Answer}"),
            NodeQuestionEscalated x => (x.NodeId, $"handed its agent's question to a person{(x.Reason is { Length: > 0 } why ? $": {why}" : "")}"),
            NodeQuestionDismissed x => (x.NodeId, "dismissed its agent's question"),
            NodeAnswerDelivered x => (x.NodeId, x.How switch
            {
                "resumed" => "resumed its agent with the answer",
                NodeQuestions.NodeDone => "closed the answer undelivered: the node was done",
                _ => "started a new attempt carrying the answer"
            }),
            NodeCloudMarkWithdrawn x => (x.NodeId, "no longer marked for a cloud agent"),
            GateAssertionsAllowed x => (x.NodeId, "asserted results allowed"),
            GateReverifyRequested x => (x.NodeId, "asked to be verified again"),
            GateStalePassAccepted x => (x.NodeId, x.Commit is { Length: > 0 } commit
                ? $"stale pass at {commit[..Math.Min(7, commit.Length)]} accepted as it stands"
                : "stale pass accepted as it stands"),
            GateStalePassAcceptWithdrawn x => (x.NodeId, "acceptance of its stale pass taken back"),
            PlanResourcesDeclared x => (null, x.Resources.Count == 0 ? "no shared resources"
                : $"shared resources: {string.Join(", ", x.Resources.Select(r => $"{r.Key} ×{r.Value}"))}"),
            PlanWorkersDeclared x => (null, $"workers: {x.Model ?? "the default model"}"
                + (x.Skills.Count > 0 ? $", skills {string.Join(", ", x.Skills)}" : "")),
            GateAssertionsWithdrawn x => (x.NodeId, "asserted results no longer allowed"),
            NodeMergePolicyChanged x => (x.NodeId, $"merge policy now {PlanWire.ToWire(x.Merge)}"),
            NodeMachineUseChanged x => (x.NodeId, x.Exclusive is not null ? "keeps the machine to itself"
                : x.Uses.Contains(Claims.MachineResources.Heavy) ? "heavy: one at a time on the machine" : "no longer heavy or exclusive"),
            PlanLeadTaken x => (null, $"{x.Agent} took the lead (session {x.Session})"),
            PlanLeadCleared x => (null, x.Reason is { Length: > 0 } why ? $"no lead now: {why}" : "no lead now"),
            _ => null
        };

        // A person's decision a lead relayed (stoat#244) names both: the person as the line's by, the lead in its words.
        var relayedBy = (e.Data as IRelayedDecision)?.RelayedBy;
        return said is { } line
            ? new TimelineEntry(e.At, "plan", "asserted", line.node, line.summary + relayedSuffix(relayedBy), PlanHistory.By(e.Data),
                Sequence: e.Sequence, RelayedBy: relayedBy)
            : null;
    }

    private static string relayedSuffix(string? relayedBy) => relayedBy is { Length: > 0 } lead ? $", relayed by {lead}" : "";

    // ------------------------------------------------------------------- claims

    private static IEnumerable<TimelineEntry> claimLines(string node, IReadOnlyList<TimelineEvent> events)
    {
        string? note = null;
        foreach (var e in events)
        {
            switch (e.Data)
            {
                case NodeClaimed x:
                    note = null;
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, $"claimed by {x.Agent}", x.Agent, x.Session, Sequence: e.Sequence);
                    break;

                // A renewal every few minutes is not news; a new note from the agent is.
                case ClaimRenewed { Note: { Length: > 0 } said } x when said != note:
                    note = said;
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, $"{x.Agent}: {said}", x.Agent, x.Session, Sequence: e.Sequence);
                    break;

                case ClaimReleased x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, $"released by {x.Agent}", x.Agent, Sequence: e.Sequence);
                    break;

                // stoat#200: what a worker says it left out, the line a person needs most.
                case ClaimScopeReported x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, x.LeftOut.Count == 0
                        ? "reported nothing left out"
                        : $"reported leaving out: {string.Join("; ", x.LeftOut)}", x.Agent, Sequence: e.Sequence);
                    break;

                // stoat#262: a resume on the node's own PR, and which budget it spent.
                case FixAttemptReported x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node,
                        $"resumed its agent on {x.PullRequest}: {(x.Cause == FixCauses.BaseMoved ? "rebase" : "fix")} {x.Attempt}/{x.Max}{(x.Cause == FixCauses.BaseMoved ? ", after another PR's merge moved the base" : "")}",
                        x.By, Sequence: e.Sequence);
                    break;

                // stoat#178: what the attempt cost, as its launcher reported it.
                case AttemptCostReported x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node,
                        $"an attempt cost ${x.CostUsd:0.00}{(x.Turns is { } turns ? $" over {turns} turn{(turns == 1 ? "" : "s")}" : "")}{(x.Model is { } m ? $" on {m}" : "")}{(x.FirstCallTokens is { } first ? $", first call {first:N0} tokens" : "")}",
                        x.Agent, x.Session, Sequence: e.Sequence);

                    // A model the launch did not ask for (stoat#183): a subagent on a bigger one, say. Only a known ask can be checked.
                    if (x.Model is { } asked && x.Usage?.Where(u => !u.Is(asked)).ToList() is { Count: > 0 } others)
                    {
                        yield return new TimelineEntry(e.At, "claim", "asserted", node,
                            $"the attempt was launched on {asked} and also used {string.Join(", ", others.Select(u => $"{u.Model} ({u.Total:N0} tokens)"))}",
                            x.Agent, x.Session, Sequence: e.Sequence);
                    }

                    break;

                // Questions and who answered them (stoat#114, #120): a lead's answer reads apart from a person's.
                case QuestionAsked x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node,
                        $"{x.Agent} asked{(x.Needs == QuestionNeeds.Agent ? " the lead" : " a person")}: {x.Text}", x.Agent, x.Session, Sequence: e.Sequence);
                    break;

                case QuestionEscalated x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node,
                        $"{x.By} handed the question to a person{(x.Reason is { Length: > 0 } why ? $": {why}" : "")}", x.By, Sequence: e.Sequence);
                    break;

                case QuestionAnswered x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node,
                        $"{x.By}{(x.ByLead ? " (lead)" : "")} answered: {x.Answer}", x.By, Sequence: e.Sequence);
                    break;

                // stoat#141: an agent that stopped waiting is said, so a question nobody is listening for reads so.
                case QuestionWaitTimedOut x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, $"{x.Agent} stopped waiting for an answer", x.Agent, Sequence: e.Sequence);
                    break;
            }
        }
    }

    // ------------------------------------------------------------------- gate runs

    private static IEnumerable<TimelineEntry> gateLines(string node, IReadOnlyList<TimelineEvent> events, IReadOnlyList<GateStep> steps)
    {
        var started = new Dictionary<Guid, GateRunStarted>();
        foreach (var e in events)
        {
            switch (e.Data)
            {
                case GateRunStarted x:
                    started[x.RunId] = x;
                    yield return new TimelineEntry(e.At, "gate", "observed", node,
                        $"{name(x.Step)} started{at(x.Commit, x.Dirty)}", Tone: "running", Sequence: e.Sequence);
                    break;

                case GateRunFinished x:
                    var run = started.GetValueOrDefault(x.RunId);
                    var span = x.Duration ?? (run is null ? null : x.At - run.At);
                    var took = span is { } t ? $" after {GateOutput.Duration(t)}" : "";
                    var reason = GateOutput.Reason(x.OutputTail) is { } why ? $": {why}" : "";
                    // A pass under another command than its step declares (stoat#122) never passed the step.
                    var declared = steps.FirstOrDefault(s => s.Id == run?.Step)?.Run;
                    if (x.ExitCode == 0 && run is not null && !GateCommands.Matches(declared, run.Command))
                    {
                        yield return new TimelineEntry(e.At, "gate", "observed", node,
                            $"{name(run.Step)} passed{took}, but ran `{run.Command}` where the step declares `{declared}` — it does not count",
                            Tone: "failed", Sequence: e.Sequence);
                        break;
                    }

                    yield return new TimelineEntry(e.At, "gate", "observed", node,
                        x.ExitCode == 0
                            ? $"{name(run?.Step)} passed{took}{at(run?.Commit, run?.Dirty ?? false)}"
                            : x.Timeout is { } limit
                                ? $"{name(run?.Step)} timed out (limit {Durations.Format(limit)}){took}{at(run?.Commit, run?.Dirty ?? false)}{reason}"
                                : $"{name(run?.Step)} failed (exit {x.ExitCode}){took}{at(run?.Commit, run?.Dirty ?? false)}{reason}",
                        Tone: x.ExitCode == 0 ? "passed" : "failed", Sequence: e.Sequence);
                    break;

                // An agent's word is never drawn like an observation.
                case GateResultAsserted x:
                    yield return new TimelineEntry(e.At, "gate", "asserted", node,
                        $"{x.By} asserted it {(x.Passed ? "passing" : "failing")}{(x.Note is { Length: > 0 } said ? $": {said}" : "")}",
                        x.By, Tone: x.Passed ? "passed" : "failed", Sequence: e.Sequence);
                    break;
            }
        }

        static string name(string? step) => step is null ? "run" : $"step {step}";

        static string at(string? commit, bool dirty)
            => (commit is { Length: > 0 } ? $" at {commit[..Math.Min(7, commit.Length)]}" : "") + (dirty ? " (uncommitted changes)" : "");
    }

    // ------------------------------------------------------------------- GitHub

    private static IEnumerable<TimelineEntry> gitHubLines(string node, IReadOnlyList<TimelineEvent> events)
    {
        GitHubObservation? previous = null;
        foreach (var e in events)
        {
            if (e.Data is not GitHubIssueObserved { Observation: var seen }) continue;

            var (repo, _) = split(seen.Ref);
            var self = $"https://github.com/{repo}/{(seen.Kind == "pr" ? "pull" : "issues")}/{seen.Ref.Split('#')[^1]}";
            TimelineEntry line(string summary, string? link = null, string? tone = null)
                => new(e.At, "github", "observed", node, summary, Link: link ?? self, Tone: tone, Sequence: e.Sequence);

            if (previous is null)
            {
                yield return line($"{seen.Kind} {seen.Ref} {seen.State}{(seen.Title is { Length: > 0 } title ? $": {title}" : "")}", tone: toneOf(seen.State));
            }
            else
            {
                if (seen.State != previous.State)
                    yield return line(seen.State == "open" ? "reopened" : seen.State, tone: toneOf(seen.State));
                if (seen.Checks != previous.Checks && seen.Checks is { } checks)
                    yield return line($"CI {checks}", tone: checksTone(checks));
                if (seen.Mergeable != previous.Mergeable && seen.State == "open")
                {
                    if (seen.Mergeable == "conflicting")
                        yield return line($"now conflicts with {seen.Base ?? "its base"}", tone: "failed");
                    else if (previous.Mergeable == "conflicting" && seen.Mergeable is not null)
                        yield return line("no longer conflicts", tone: "passed");
                }
            }

            foreach (var pr in seen.ClosingPrs)
            {
                var link = $"https://github.com/{repo}/pull/{pr.Number}";
                var before = previous?.ClosingPrs.FirstOrDefault(x => x.Number == pr.Number);
                if (before is null)
                {
                    if (previous is not null) yield return line($"PR #{pr.Number} opened", link);
                    continue;
                }

                if (pr.Merged && !before.Merged) yield return line($"PR #{pr.Number} merged", link, "passed");
                else if (pr.State != before.State) yield return line($"PR #{pr.Number} {pr.State}", link);

                if (pr.Checks != before.Checks && pr.Checks is { } prChecks)
                    yield return line($"PR #{pr.Number} CI {prChecks}", link, checksTone(prChecks));

                // Whether it can merge, and what a reviewer decided (stoat#130, #132): both are a person's to act on.
                if (pr.Mergeable != before.Mergeable && !pr.Merged)
                {
                    if (pr.Mergeable == "conflicting")
                        yield return line($"PR #{pr.Number} now conflicts with {pr.Base ?? "its base"}", link, "failed");
                    else if (before.Mergeable == "conflicting" && pr.Mergeable is not null)
                        yield return line($"PR #{pr.Number} no longer conflicts", link, "passed");
                }
                if (pr.Review != before.Review && pr.Review is { } review)
                    yield return line($"PR #{pr.Number} review: {review.Replace('_', ' ')}", link, reviewTone(review));
            }

            previous = seen;
        }

        static (string Repo, string Number) split(string @ref)
        {
            var at = @ref.LastIndexOf('#');
            return at < 0 ? (@ref, "") : (@ref[..at], @ref[(at + 1)..]);
        }

        static string? toneOf(string state) => state switch
        {
            "closed" or "merged" => "passed",
            "missing" => "failed",
            _ => null
        };

        static string? reviewTone(string review) => review switch
        {
            "approved" => "passed",
            "changes_requested" => "failed",
            _ => null
        };

        static string? checksTone(string checks) => checks switch
        {
            "success" => "passed",
            "failure" or "error" => "failed",
            "pending" or "expected" => "running",
            _ => null
        };
    }
}
