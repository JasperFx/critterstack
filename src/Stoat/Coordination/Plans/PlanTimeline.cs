using System.Text.Json.Serialization;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;

namespace Stoat.Coordination.Plans;

/// <summary>One line of a plan's activity.</summary>
/// <param name="Source"><c>plan</c> (authoring), <c>note</c>, <c>claim</c>, <c>gate</c>, <c>run</c> (a Bobcat run tagged for the node) or <c>github</c>.</param>
/// <param name="Provenance"><c>asserted</c> (a person or an agent said so) or <c>observed</c> (a poll or
/// <c>critterstack gate exec</c> saw it): the line says which, the way every event does.</param>
/// <param name="Node">The node the line is about; null for the plan as a whole.</param>
/// <param name="Session">The Claude Code session behind a claim, for the agent page's deep link.</param>
/// <param name="Link">Where the thing lives, for an issue or a pull request.</param>
/// <param name="Tone"><c>passed</c>, <c>failed</c> or <c>running</c> when the line has one.</param>
/// <param name="Sequence">The store's sequence of the event behind the line: the order of two lines with one
/// <see cref="At"/>. Never on the wire.</param>
/// <param name="RelayedBy">The plan's lead that applied a person's decision over MCP; <see cref="By"/> is the person.</param>
/// <param name="Run">The Bobcat run a <c>run</c> line is about, so the page can lay its live progress beside the line.</param>
public record TimelineEntry(
    DateTimeOffset At, string Source, string Provenance, string? Node, string Summary,
    string? By = null, string? Session = null, string? Link = null, string? Tone = null,
    [property: JsonIgnore] long Sequence = 0, string? RelayedBy = null, Guid? Run = null);

/// <summary>An event off one of the streams the timeline reads, with when it happened and its store sequence.</summary>
public record TimelineEvent(object Data, DateTimeOffset At, long Sequence = 0);

/// <summary>The streams behind one plan's timeline, keyed by node id.</summary>
public record TimelineSources(
    IReadOnlyList<TimelineEvent> Plan,
    IReadOnlyDictionary<string, IReadOnlyList<TimelineEvent>> Claims,
    IReadOnlyDictionary<string, IReadOnlyList<TimelineEvent>> Gates,
    IReadOnlyDictionary<string, IReadOnlyList<TimelineEvent>> GitHub,
    // Each gate's declared steps, so a run under another command than its step's says so.
    IReadOnlyDictionary<string, IReadOnlyList<GateStep>>? Steps = null,
    // The plan's slug and the bobcat/runs observation stream: a run whose tag names one of the plan's nodes, one of its steps or a
    // run tag its holder declared is a line on that node (critterstack#16).
    string? Slug = null,
    IReadOnlyList<TimelineEvent>? Runs = null);

/// <summary>
/// The plan page's Activity (2026-10-15): one timeline, newest first, over the plan's own stream, its
/// nodes' claims and their steps, their <c>critterstack gate exec</c> runs, the Bobcat runs tagged for them (critterstack#16) and the
/// GitHub observations of their issues and PRs.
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
        return Build(new TimelineSources(await read(PlanRecord.KeyFor(slug), ownTime: true), claims, gates, gitHub, steps,
            slug, await read(BobcatRunsState.Key))).Take(limit).ToList();
    }

    public static IReadOnlyList<TimelineEntry> Build(TimelineSources sources)
    {
        var entries = new List<TimelineEntry>();
        entries.AddRange(sources.Plan.Select(planLine).OfType<TimelineEntry>());
        foreach (var (node, events) in sources.Claims) entries.AddRange(claimLines(node, events));
        foreach (var (node, events) in sources.Gates) entries.AddRange(gateLines(node, events, sources.Steps?.GetValueOrDefault(node) ?? []));
        foreach (var (node, events) in sources.GitHub) entries.AddRange(gitHubLines(node, events));
        if (sources is { Slug: { } slug, Runs: { Count: > 0 } runs }) entries.AddRange(runLines(slug, sources, runs));

        // Two lines in one millisecond go by the store's sequence, newest first, or a gate step's start could read
        // above its own finish. Stable, so lines from one event keep the order they were said in.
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
        // A person's word: its own source, so the page can draw it as a person's and not as a plan edit.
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
            NodeMarkedDone x => (x.NodeId, "marked done by a person"),
            NodePartialAccepted x => (x.NodeId, "partial work accepted as enough"),
            NodePartialAcceptWithdrawn x => (x.NodeId, "partial work sent back"),
            NodeBumpPrRecorded x => (x.NodeId, $"pin rides the pin-bump PR {x.Repo}#{x.Number}"),
            NodePrLinked x => (x.NodeId, $"PR {x.Repo}#{x.Number} linked"),
            BaseFixProposed x => (x.NodeId, $"proposed to fix {x.Branch} in {x.Repo}, red since {x.Commit[..Math.Min(7, x.Commit.Length)]} after {x.BrokenBy}'s merge"),
            NodeMarkedDoneWithdrawn x => (x.NodeId, "no longer marked done"),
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

        // A person's decision a lead relayed names both: the person as the line's by, the lead in its words.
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
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            switch (e.Data)
            {
                case NodeClaimed x:
                    note = null;
                    titles.Clear();
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, $"claimed by {x.Agent}", x.Agent, x.Session, Sequence: e.Sequence);
                    break;

                // The holder's checklist, and each step it reports: its word, never a status (ClaimStepsDerivationTests).
                case ClaimStepsDeclared x:
                    foreach (var step in x.Steps) titles[step.Id] = step.Title;
                    yield return new TimelineEntry(e.At, "claim", "asserted", node,
                        $"{x.Agent} declared {(x.Steps.Count == 1 ? "a step" : $"{x.Steps.Count} steps")}: {string.Join(", ", x.Steps.Select(st => st.Title))}",
                        x.Agent, Sequence: e.Sequence);
                    break;

                case ClaimStepReported x:
                    var title = titles.GetValueOrDefault(x.StepId) ?? x.StepId;
                    var exit = x.ExitCode is { } code ? $" (exit {code})" : "";
                    yield return new TimelineEntry(e.At, "claim", "asserted", node,
                        $"{x.Agent}: step {title} {x.State}{exit}{(x.Note is { Length: > 0 } stepNote ? $": {stepNote}" : "")}", x.Agent,
                        Tone: x.State switch
                        {
                            ClaimStepStates.Done => "passed",
                            ClaimStepStates.Failed => "failed",
                            ClaimStepStates.Running => "running",
                            _ => null
                        },
                        Sequence: e.Sequence);
                    break;

                // A renewal every few minutes is not news; a new note from the agent is.
                case ClaimRenewed { Note: { Length: > 0 } said } x when said != note:
                    note = said;
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, $"{x.Agent}: {said}", x.Agent, x.Session, Sequence: e.Sequence);
                    break;

                case ClaimReleased x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, $"released by {x.Agent}", x.Agent, Sequence: e.Sequence);
                    break;

                // What a worker says it left out, the line a person needs most.
                case ClaimScopeReported x:
                    yield return new TimelineEntry(e.At, "claim", "asserted", node, x.LeftOut.Count == 0
                        ? "reported nothing left out"
                        : $"reported leaving out: {string.Join("; ", x.LeftOut)}", x.Agent, Sequence: e.Sequence);
                    break;

                // Questions and who answered them: a lead's answer reads apart from a person's.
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

                // An agent that stopped waiting is said, so a question nobody is listening for reads so.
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
                    // A pass under another command than its step declares never passed the step.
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

    // ------------------------------------------------------------------- Bobcat runs

    /// <summary>
    /// A Bobcat run tagged for one of the plan's nodes: a line when it starts and one when it finishes (or is orphaned), read off the
    /// observation stream, so the lines outlive the console's window. Progress is memory and never a line: the page lays the live count
    /// beside a running run's line by <see cref="TimelineEntry.Run"/>.
    /// </summary>
    private static IEnumerable<TimelineEntry> runLines(string slug, TimelineSources sources, IReadOnlyList<TimelineEvent> events)
    {
        // Every node's tags: its own, its declared gate steps', and the run tags its claims' holders declared on their steps.
        var tags = new List<(string Node, NodeRunTags Tags)>();
        var nodes = sources.Claims.Keys.Concat(sources.Gates.Keys).Concat(sources.GitHub.Keys).Distinct(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            var steps = new List<(string Tag, string Step)>();
            foreach (var step in sources.Steps?.GetValueOrDefault(node) ?? []) steps.Add((RunTag.ForStep(slug, node, step.Id), step.Id));
            foreach (var declared in (sources.Claims.GetValueOrDefault(node) ?? []).Select(x => x.Data).OfType<ClaimStepsDeclared>())
            {
                foreach (var step in declared.Steps)
                {
                    steps.Add((RunTag.ForStep(slug, node, step.Id), step.Id));
                    if (step.RunTag is { Length: > 0 } runTag) steps.Add((runTag, step.Id));
                }
            }

            tags.Add((node, new NodeRunTags(RunTag.For(slug, node), steps.DistinctBy(x => x.Tag).ToList())));
        }

        (string Node, string? Step, string? Unit)? attribute(string? tag)
        {
            foreach (var (node, nodeTags) in tags)
            {
                if (nodeTags.Attribute(tag) is { } at) return (node, at.Step, at.Unit);
            }

            return null;
        }

        var known = new Dictionary<Guid, BobcatRun>();
        foreach (var e in events)
        {
            IEnumerable<BobcatRun> changed;
            switch (e.Data)
            {
                // A compacted stream starts from its snapshot: what it held is known, and says nothing new.
                case JasperFx.Events.Compacted<BobcatRunsState> { Snapshot.Latest: { } snapshot }:
                    foreach (var run in snapshot.Runs) known[run.RunId] = run;
                    continue;
                case BobcatRunsChanged x:
                    changed = x.Changed;
                    break;
                case BobcatRunsObserved x:
                    changed = x.Observation.Runs.Select(r => r.Settled()).Where(r => !known.TryGetValue(r.RunId, out var was) || was != r).ToList();
                    break;
                default:
                    continue;
            }

            foreach (var run in changed)
            {
                var before = known.GetValueOrDefault(run.RunId);
                known[run.RunId] = run;
                if (attribute(run.Tag) is not { } at) continue;

                var what = $"{run.Suite}{(at.Step is { } step ? $" (step {step}{(at.Unit is { } unit ? $", {unit}" : "")})" : at.Unit is { } part ? $" ({part})" : "")}";
                TimelineEntry line(DateTimeOffset when, string summary, string? tone, long sequence)
                    => new(when, "run", "observed", at.Node, summary, Session: run.Session, Link: NodeRuns.Href(run.RunId), Tone: tone,
                        Sequence: sequence, Run: run.RunId);

                // First seen: it started, whenever it is first observed. Its own start stamp places the line. No tone: the line stays
                // on the record after the run is over, and the page lays the live count beside it while the run is in flight.
                if (before is null)
                    yield return line(run.StartedAt ?? e.At, $"run {what} started", null, e.Sequence - 1);

                if (before is { Orphaned: false, Finished: false } or null && (run.Finished || run.Orphaned))
                    yield return line(e.At, finished(what, run), run.Orphaned ? "failed" : run.ExitCode == 0 ? "passed" : "failed", e.Sequence);
            }
        }

        static string finished(string what, BobcatRun run)
        {
            if (run.Orphaned) return $"run {what} orphaned: its publisher stopped without finishing";
            var counts = run.Passed is { } passed
                ? $": {passed} passed{(run.Failed is > 0 ? $", {run.Failed} failed" : "")}{(run.PassedOnRetry is > 0 ? $", {run.PassedOnRetry} on retry" : "")}"
                  + (run.TotalScenarios is { } total ? $" of {total}" : "")
                  + (run.AcceptanceFailing is > 0 ? $"; acceptance: failing {run.AcceptanceFailing}" : "")
                : "";
            return run.ExitCode == 0 ? $"run {what} passed{counts}" : $"run {what} failed (exit {run.ExitCode?.ToString() ?? "?"}){counts}";
        }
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

                // Whether it can merge, and what a reviewer decided: both are a person's to act on.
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
