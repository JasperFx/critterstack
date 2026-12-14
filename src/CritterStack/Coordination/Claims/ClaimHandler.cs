using JasperFx.Events;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Leads;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine.Persistence;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Claims;

// Commands. NodeClaimId is the stream key ("{plan}/{nodeId}") — named so by convention so that
// [WriteModel] finds the identity on the command without being told ({modelTypeName}Id).

/// <param name="Where"><c>cloud</c> for a cloud agent; null for a local one.</param>
/// <param name="Link">A cloud agent's session page.</param>
public record ClaimNode(string NodeClaimId, string Plan, string NodeId, string Agent, TimeSpan Lease, string? Session = null,
    string? Where = null, string? Link = null, string? Repository = null)
{
    /// <summary>The stream a fresh claim that needs the machine's word collides on.</summary>
    public string MachineSlotsId => MachineSlots.Key;
}

/// <param name="LeftOut">What the holder left out: null says nothing, and an empty list clears an earlier report.</param>
public record ReportNode(string NodeClaimId, string Agent, string? Note, TimeSpan Lease, string? Session = null, string? Link = null,
    IReadOnlyList<string>? LeftOut = null, int? ScopeDone = null, int? ScopeTotal = null)
{
    /// <summary>The node's gate runs, to say when one is still going.</summary>
    public string GateEvidenceId => "gate/" + NodeClaimId;
}

/// <summary>Where a claim's holder runs: the one rule every wire checks a <c>where</c> and a <c>link</c> by.</summary>
public static class ClaimPlacement
{
    /// <summary>A claim whose holder is a cloud agent (Claude Code's remote agents): it says where the holder runs, nothing more.</summary>
    public const string Cloud = "cloud";

    /// <summary>Why this placement is refused, or null.</summary>
    public static string? Problem(string? where, string? link)
    {
        if (where is not null && where != Cloud) return $"where '{where}' is not one of: {Cloud} (leave it out for a local agent)";
        if (link is not null && !(Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"))
            return $"link '{link}' is not an http(s) URL";
        return null;
    }
}

public record ReleaseNode(string NodeClaimId, string Agent)
{
    /// <summary>The node's gate runs, to say when one is still going.</summary>
    public string GateEvidenceId => "gate/" + NodeClaimId;
}

public record ClaimResult(NodeClaim? Claim, NodeClaim? Conflict, string? Held = null)
{
    public bool Succeeded => Claim is not null;
}

/// <param name="GateRunning">The node's gate is still running: the report renews the lease and finishes nothing, and this says so.</param>
public record ReportResult(NodeClaim? Claim, string? GateRunning = null)
{
    public bool Succeeded => Claim is not null;
}

/// <param name="GateRunning">The node's gate is still running. The release stands, and the
/// gate keeps any machine resource it holds until it finishes; this says the gate has no result yet.</param>
public record ReleaseResult(bool Released, string? GateRunning = null);

/// <summary>Declare (or replace) the holder's steps on its claim.</summary>
public record DeclareClaimSteps(string NodeClaimId, string Agent, IReadOnlyList<ClaimStepSpec> Steps);

/// <summary>Report where one declared step stands.</summary>
public record ReportClaimStep(
    string NodeClaimId, string Agent, string StepId, string State, string? Note = null, int? ExitCode = null);

/// <summary>The holder asks a question. <paramref name="Needs"/> says who may answer it: null takes
/// the plan's live lead if it has one, else a person.</summary>
/// <param name="Recommended">What the agent goes with if nobody answers.</param>
public record AskPerson(
    string NodeClaimId, string Agent, string Text, IReadOnlyList<string>? Options = null, string? Session = null, string? Needs = null,
    string? Recommended = null);

/// <summary>The asker stopped waiting on its open question. Holder-only; the question stays open.</summary>
public record NoteQuestionTimeout(string NodeClaimId, string QuestionId, string Agent);

/// <summary>The asker parks on its open question again: clears the timeout the card shows. Holder-only.</summary>
public record ResumeQuestionWait(string NodeClaimId, string QuestionId, string Agent);

/// <summary>An answer to a question. From a person (the plan page), or, with <paramref name="LeadSession"/>,
/// from the plan's live lead over MCP, and then only for a question marked for an agent.</summary>
public record AnswerQuestion(string NodeClaimId, string QuestionId, string Answer, string By, string? LeadSession = null);

/// <summary>The plan's lead hands a question on to a person.</summary>
public record EscalateQuestion(string NodeClaimId, string QuestionId, string Agent, string LeadSession, string? Reason = null);

/// <summary>A question command's answer: the question as it now stands, or why not.</summary>
public record ClaimQuestionResult(ClaimQuestion? Question, IReadOnlyList<string> Errors, bool Appended)
{
    public bool Succeeded => Errors.Count == 0;

    public static ClaimQuestionResult Refused(params string[] errors) => new(null, errors, false);
}

/// <summary>A step command's answer: the claim's steps as they now stand, or why not.</summary>
public record ClaimStepsResult(NodeClaim? Claim, IReadOnlyList<string> Errors, bool Appended)
{
    public bool Succeeded => Errors.Count == 0;

    public static ClaimStepsResult Refused(params string[] errors) => new(null, errors, false);
}

/// <summary>
/// The claim decisions, as store-agnostic Wolverine handlers. Nothing here names a store:
/// <c>[WriteModel]</c> resolves the owning event store from the registered persistence strategies
/// and hands over the stream under optimistic concurrency, and the commit is Wolverine's — no
/// SaveChangesAsync in sight.
///
/// <para>
/// The handlers take the <c>IEventStream</c> itself rather than the bare aggregate because every
/// one of them returns a RESULT for the MCP tool that invoked it, and under [WriteModel] "every
/// unrecognised return value is an event" — unless the method holds the stream, in which case it
/// appends explicitly and the return value is just the response. Explicit beats clever here.
/// </para>
/// </summary>
public static class ClaimHandler
{
    /// <summary>A claim that lost the race for the machine's slots, or for its own stream, is retried (<see cref="Gates.StreamConflicts"/>).</summary>
    public static void Configure(Wolverine.Runtime.Handlers.HandlerChain chain) => Gates.StreamConflicts.Retry(chain);

    /// <summary>Claim or renew. Refused when another agent holds an unexpired lease — the
    /// conflict is returned so the caller can say WHO to the agent.</summary>
    /// <remarks>A fresh claim on a test-run gate that declares steps starts with those steps as its own, each
    /// with its step's run tag, so the agent view shows the checklist before the agent says a word; the agent can still
    /// re-declare, and a step whose id survives keeps its state.</remarks>
    public static async Task<ClaimResult> Handle(
        ClaimNode command,
        [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        [WriteModel(Required = false)] IEventStream<MachineSlots> machine,
        IPlanReader plans,
        IObservationReader observations,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var existing = stream.Aggregate;
        var live = existing is not null && existing.IsLiveAt(now);
        var expiresAt = now + NodeClaim.ClampLease(command.Lease);

        if (live && existing!.Agent != command.Agent)
        {
            return new ClaimResult(null, existing);
        }

        if (live)
        {
            // Same agent re-claiming: a renewal, keeping the original ClaimedAt and the note.
            stream.AppendOne(new ClaimRenewed(command.Agent, now, expiresAt, null, command.Session, command.Link));
            existing!.ExpiresAt = expiresAt;
            if (command.Session is not null) existing.Session = command.Session;
            if (command.Link is not null) existing.Link = command.Link;
            return new ClaimResult(existing, null);
        }

        var registry = await plans.LoadAsync(ct);

        // What the machine says, read AFTER the slots stream was fetched, so a claim that landed since then is either in this
        // reading or makes the append below a conflict: the store refuses it, and the retry policy (Configure) reads again.
        var document = registry.Find(command.Plan)?.Document;
        var active = registry.All().Where(x => x.IsValid).ToList();
        var exclusive = MachineReservation.Any(active);
        var node = document?.FindNode(command.NodeId);
        var machineUsed = document is not null && node is not null ? MachineResources.UsedBy(document, node) : [];
        if (exclusive || machineUsed.Count > 0)
        {
            var stores = await observations.LoadAsync(ct);
            var statuses = PlanStatus.ForAll(registry, stores);
            var status = statuses.GetValueOrDefault(command.Plan);

            // An exclusive node keeps the machine: every other claim waits for the one that holds it, and its own claim waits for
            // the machine to drain.
            if (exclusive)
            {
                if ((status ?? statuses.Values.FirstOrDefault())?.Reservation is { } reserved && (reserved.Plan != command.Plan || reserved.Node != command.NodeId))
                    return new ClaimResult(null, null, Held: reserved.HeldSentence);

                if (node?.Exclusive is not null)
                {
                    var views = statuses.Values.SelectMany(x => x.Nodes.Select(n => (Key: PlanRefs.Qualify(x.Slug, n.Id), View: n)))
                        .ToDictionary(x => x.Key, x => x.View);
                    var waiting = MachineReservation.Activity(active, views, stores.Gates, command.Plan, command.NodeId);
                    if (waiting.Count > 0) return new ClaimResult(null, null, Held: MachineReservationView.Drain(waiting));
                }
            }

            // A resource the whole machine shares, held by another node of any plan, a running gate included: the claim waits for it.
            if (machineUsed.Count > 0
                && MachineResources.Blocking(status?.MachineResources ?? [], machineUsed, command.Plan, command.NodeId) is { Count: > 0 } blocking)
                return new ClaimResult(null, null, Held: MachineResources.Waiting(blocking, now));

            // Two claims at once cannot both read an empty machine.
            machine.AppendOne(new PlanAgentSlotTaken(command.NodeId, command.Agent, now));
        }

        var claimed = new NodeClaimed(command.Plan, command.NodeId, command.Agent, now, expiresAt, command.Session, command.Where, command.Link, command.Repository);
        stream.AppendOne(claimed);
        var claim = new NodeClaim();
        claim.Apply(claimed);

        if (registry.Find(command.Plan)?.Document?.FindNode(command.NodeId) is { Kind: PlanNodeKind.TestRunGate, Steps.Count: > 0 } gate)
        {
            var seeded = new ClaimStepsDeclared(command.Agent,
                gate.Steps.Select(x => new ClaimStepSpec(x.Id, x.Title ?? x.Id, RunTag: RunTag.ForStep(command.Plan, command.NodeId, x.Id))).ToList(),
                now);
            stream.AppendOne(seeded);
            claim.Apply(seeded);
        }

        return new ClaimResult(claim, null);
    }

    /// <summary>Attach/replace the claim's note and renew the lease. Only the holder can.</summary>
    public static ReportResult Handle(
        ReportNode command,
        [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        [Entity(Required = false)] Gates.GateEvidence? gate,
        DateTimeOffset now)
    {
        var existing = stream.Aggregate;
        if (existing is null || !existing.IsLiveAt(now) || existing.Agent != command.Agent)
        {
            return new ReportResult(null);
        }

        var expiresAt = now + NodeClaim.ClampLease(command.Lease);
        stream.AppendOne(new ClaimRenewed(command.Agent, now, expiresAt, command.Note, command.Session, command.Link));

        if (command.LeftOut is { } leftOut)
        {
            var reported = new ClaimScopeReported(command.Agent, leftOut, command.ScopeDone, command.ScopeTotal, now);
            stream.AppendOne(reported);
            existing.Apply(reported);
        }

        existing.ExpiresAt = expiresAt;
        if (command.Note is not null) existing.Note = command.Note;
        if (command.Session is not null) existing.Session = command.Session;
        if (command.Link is not null) existing.Link = command.Link;
        return new ReportResult(existing, gate?.StillRunning(now));
    }

    /// <summary>Only the holder can release; anyone else's stale claim expires on its own.</summary>
    public static ReleaseResult Handle(
        ReleaseNode command,
        [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        [Entity(Required = false)] Gates.GateEvidence? gate,
        DateTimeOffset now)
    {
        var existing = stream.Aggregate;
        if (existing is null || !existing.IsLiveAt(now) || existing.Agent != command.Agent)
        {
            return new ReleaseResult(false);
        }

        stream.AppendOne(new ClaimReleased(command.Agent, now));
        return new ReleaseResult(true, gate?.StillRunning(now));
    }

    /// <summary>
    /// The holder's checklist. Holder-only and live-only, like a report: a step is a
    /// statement about work IN FLIGHT on a claim, and a claim nobody holds has no work in flight.
    /// </summary>
    /// <remarks>
    /// ⚠️ Nothing here moves a node's derived status, and nothing ever should: "an agent saying 'built
    /// it' moves no status; green specs do". Steps are a progress indicator for a person watching the
    /// roster, never a second, softer definition of done competing with the evidence.
    /// </remarks>
    public static ClaimStepsResult Handle(
        DeclareClaimSteps command,
        [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        DateTimeOffset now)
    {
        if (holderProblem(stream.Aggregate, command.Agent, now) is { } problem) return ClaimStepsResult.Refused(problem);

        var errors = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in command.Steps)
        {
            if (string.IsNullOrWhiteSpace(step.Id)) errors.Add("every step needs an id");
            else if (!ids.Add(step.Id)) errors.Add($"step id '{step.Id}' appears more than once");
            if (string.IsNullOrWhiteSpace(step.Title)) errors.Add($"step '{step.Id}' needs a title");
        }
        if (errors.Count > 0) return ClaimStepsResult.Refused([.. errors]);

        var claim = stream.Aggregate!;
        var unchanged = claim.Steps.Count == command.Steps.Count
                        && claim.Steps.Zip(command.Steps).All(x =>
                            x.First.Id == x.Second.Id && x.First.Title == x.Second.Title
                            && x.First.Gate == x.Second.Gate && x.First.RunTag == x.Second.RunTag);
        if (unchanged) return new ClaimStepsResult(claim, [], false);

        var declared = new ClaimStepsDeclared(command.Agent, command.Steps, now);
        stream.AppendOne(declared);
        claim.Apply(declared);
        return new ClaimStepsResult(claim, [], true);
    }

    public static ClaimStepsResult Handle(
        ReportClaimStep command,
        [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        DateTimeOffset now)
    {
        if (holderProblem(stream.Aggregate, command.Agent, now) is { } problem) return ClaimStepsResult.Refused(problem);

        if (!ClaimStepStates.All.Contains(command.State))
        {
            return ClaimStepsResult.Refused(
                $"state '{command.State}' is not one of {string.Join(" | ", ClaimStepStates.All)}");
        }

        var claim = stream.Aggregate!;
        var step = claim.Steps.FirstOrDefault(x => x.Id == command.StepId);
        if (step is null)
        {
            return ClaimStepsResult.Refused(
                $"no step '{command.StepId}' is declared on this claim — declare_node_steps first");
        }

        if (step.State == command.State && (command.Note is null || command.Note == step.Note)
            && (command.ExitCode is null || command.ExitCode == step.ExitCode))
        {
            return new ClaimStepsResult(claim, [], false);
        }

        var reported = new ClaimStepReported(command.Agent, command.StepId, command.State, command.Note, command.ExitCode, now);
        stream.AppendOne(reported);
        claim.Apply(reported);
        return new ClaimStepsResult(claim, [], true);
    }

    /// <summary>Holder-only and live-only, like the steps. A question asked again while one is open is the
    /// same question, not a second one, so a retried tool call never stacks them.</summary>
    /// <remarks>Who may answer it is settled HERE, when it is asked, so the record says what the asker was
    /// told: a question that does not say goes to the plan's lead while one is alive, and to a person otherwise.</remarks>
    public static async Task<ClaimQuestionResult> Handle(
        AskPerson command, [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        IPlanReader plans, IObservationReader observations, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is null || !stream.Aggregate.IsLiveAt(now)) return ClaimQuestionResult.Refused("nobody holds this node — claim_node first");
        if (stream.Aggregate.Agent != command.Agent)
            return ClaimQuestionResult.Refused($"the node is held by '{stream.Aggregate.Agent}' — only the holder asks on it");
        if (string.IsNullOrWhiteSpace(command.Text)) return ClaimQuestionResult.Refused("a question needs some text");
        if (command.Needs is { } said && !QuestionNeeds.All.Contains(said))
            return ClaimQuestionResult.Refused($"needs '{said}' is not one of {string.Join(" | ", QuestionNeeds.All)}");

        var claim = stream.Aggregate;
        var options = (command.Options ?? []).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
        if (claim.OpenQuestionAt(now) is { } open)
        {
            return open.Text == command.Text.Trim()
                ? new ClaimQuestionResult(open, [], false)
                : ClaimQuestionResult.Refused($"question '{open.Id}' is still waiting for an answer — one at a time");
        }

        var needs = command.Needs ?? QuestionRouting.DefaultNeeds(
            (await plans.LoadAsync(ct)).Find(claim.Plan)?.Document?.Lead, await observations.LoadAsync(ct));
        var asked = new QuestionAsked(Guid.NewGuid().ToString("N")[..12], command.Text.Trim(), options.Count > 0 ? options : null,
            command.Agent, command.Session, now, needs, string.IsNullOrWhiteSpace(command.Recommended) ? null : command.Recommended.Trim());
        stream.AppendOne(asked);
        claim.Apply(asked);
        return new ClaimQuestionResult(claim.Questions[^1], [], true);
    }

    /// <summary>An answer. Only on the live claim it was asked under: a question dies with its claim.</summary>
    /// <remarks>
    /// ⚠️ Over MCP only the plan's live lead answers, and only a question marked for an agent. A question
    /// marked for a person is never answerable from there (<c>a_question_marked_person_is_never_answerable_over_mcp</c>):
    /// it is a decision only a person makes, and an agent answering it would be an agent passing its own checkpoint.
    /// </remarks>
    public static async Task<ClaimQuestionResult> Handle(
        AnswerQuestion command, [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        IPlanReader plans, IObservationReader observations, DateTimeOffset now, CancellationToken ct)
    {
        var claim = stream.Aggregate;
        var question = claim?.Questions.FirstOrDefault(x => x.Id == command.QuestionId);
        if (claim is null || question is null)
            return ClaimQuestionResult.Refused($"no question '{command.QuestionId}' on this node's current claim — it died with the claim it was asked under");
        if (!claim.IsLiveAt(now)) return ClaimQuestionResult.Refused("the claim it was asked under is gone, and the question with it");
        if (string.IsNullOrWhiteSpace(command.Answer)) return ClaimQuestionResult.Refused("an answer needs some text");
        if (string.IsNullOrWhiteSpace(command.By)) return ClaimQuestionResult.Refused("'by' (who is answering) is required");

        if (command.LeadSession is { } session)
        {
            if (question.Needs != QuestionNeeds.Agent)
                return ClaimQuestionResult.Refused("this question is a person's to answer — only a person answers it, from the plan page");
            if (await leadProblem(claim.Plan, session, plans, observations, ct) is { } problem) return ClaimQuestionResult.Refused(problem);
        }

        if (!question.Open)
        {
            return question.Answer == command.Answer.Trim()
                ? new ClaimQuestionResult(question, [], false)
                : ClaimQuestionResult.Refused($"already answered by {question.AnsweredBy}: {question.Answer}");
        }

        var answered = new QuestionAnswered(question.Id, command.Answer.Trim(), command.By.Trim(), now, command.LeadSession is not null);
        stream.AppendOne(answered);
        claim.Apply(answered);
        return new ClaimQuestionResult(claim.Questions.First(x => x.Id == question.Id), [], true);
    }

    /// <summary>The asker stopped waiting. Only on its own open question; said once per wait.</summary>
    public static ClaimQuestionResult Handle(
        NoteQuestionTimeout command, [WriteModel(Required = false)] IEventStream<NodeClaim> stream, DateTimeOffset now)
    {
        var claim = stream.Aggregate;
        var question = claim?.Questions.FirstOrDefault(x => x.Id == command.QuestionId);
        if (claim is null || question is null || !claim.IsLiveAt(now)) return ClaimQuestionResult.Refused($"no open question '{command.QuestionId}' on this node's current claim");
        if (claim.Agent != command.Agent) return ClaimQuestionResult.Refused($"the node is held by '{claim.Agent}' — only the asker stops waiting");
        if (!question.Open || question.TimedOutAt is not null) return new ClaimQuestionResult(question, [], false);

        var timedOut = new QuestionWaitTimedOut(question.Id, command.Agent, now);
        stream.AppendOne(timedOut);
        claim.Apply(timedOut);
        return new ClaimQuestionResult(claim.Questions.First(x => x.Id == question.Id), [], true);
    }

    /// <summary>The asker parks on its own open question again. Records only when it had stopped waiting: then
    /// the card stops saying nobody is listening.</summary>
    public static ClaimQuestionResult Handle(
        ResumeQuestionWait command, [WriteModel(Required = false)] IEventStream<NodeClaim> stream, DateTimeOffset now)
    {
        var claim = stream.Aggregate;
        var question = claim?.Questions.FirstOrDefault(x => x.Id == command.QuestionId);
        if (claim is null || question is null || !claim.IsLiveAt(now)) return ClaimQuestionResult.Refused($"no open question '{command.QuestionId}' on this node's current claim — ask again");
        if (claim.Agent != command.Agent) return ClaimQuestionResult.Refused($"the node is held by '{claim.Agent}' — only the asker waits on its question");
        if (question.TimedOutAt is null || !question.Open) return new ClaimQuestionResult(question, [], false);

        var resumed = new QuestionWaitResumed(question.Id, command.Agent, now);
        stream.AppendOne(resumed);
        claim.Apply(resumed);
        return new ClaimQuestionResult(claim.Questions.First(x => x.Id == question.Id), [], true);
    }

    /// <summary>The lead hands a question to a person. Escalating one a person already has records nothing.</summary>
    public static async Task<ClaimQuestionResult> Handle(
        EscalateQuestion command, [WriteModel(Required = false)] IEventStream<NodeClaim> stream,
        IPlanReader plans, IObservationReader observations, DateTimeOffset now, CancellationToken ct)
    {
        var claim = stream.Aggregate;
        var question = claim?.Questions.FirstOrDefault(x => x.Id == command.QuestionId);
        if (claim is null || question is null || !claim.IsLiveAt(now))
            return ClaimQuestionResult.Refused($"no open question '{command.QuestionId}' on this node's current claim");
        if (await leadProblem(claim.Plan, command.LeadSession, plans, observations, ct) is { } problem) return ClaimQuestionResult.Refused(problem);
        if (!question.Open) return ClaimQuestionResult.Refused($"already answered by {question.AnsweredBy}: {question.Answer}");
        if (question.Needs == QuestionNeeds.Person) return new ClaimQuestionResult(question, [], false);

        var escalated = new QuestionEscalated(question.Id, string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim(), command.Agent, now);
        stream.AppendOne(escalated);
        claim.Apply(escalated);
        return new ClaimQuestionResult(claim.Questions.First(x => x.Id == question.Id), [], true);
    }

    /// <summary>Why <paramref name="session"/> may not act as the plan's lead, or null when it may: it must BE the plan's
    /// lead, and alive: the probe sees its session alive, or it was heard from lately.</summary>
    private static async Task<string?> leadProblem(
        string plan, string session, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var lead = (await plans.LoadAsync(ct)).Find(plan)?.Document?.Lead;
        if (lead is null) return $"plan '{plan}' has no lead — only its lead answers over MCP (lead_plan)";
        if (lead.Session != session) return $"plan '{plan}' is led by {lead.Agent} (session {lead.Session}) — only its lead answers over MCP";
        return QuestionRouting.IsLive(lead, await observations.LoadAsync(ct))
            ? null
            : $"critterstack neither sees the lead's session {session} alive nor has heard from it lately, so its questions are a person's now";
    }

    private static string? holderProblem(NodeClaim? claim, string agent, DateTimeOffset now)
    {
        if (claim is null || !claim.IsLiveAt(now)) return "nobody holds this node — claim_node first";
        return claim.Agent == agent ? null : $"the node is held by '{claim.Agent}' — only the holder declares its steps";
    }
}
