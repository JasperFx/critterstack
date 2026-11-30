namespace Stoat.Coordination.Claims;

// The ASSERTED side of the coordination context, as events. A claim is an agent's word about
// itself — nothing a poll can observe — so it is the one thing in Stoat that is append-once by
// nature rather than idempotent by change-detection. One stream per plan node, keyed
// "{plan}/{nodeId}", so the stream's whole history is "who has ever worked this node, and what
// did they say" — the seed of the session-memory layer.

/// <summary>An agent took (or re-took, after a release or expiry) the node.</summary>
/// <param name="Session">The Claude Code session id the agent claimed from, when it said —
/// <c>CLAUDE_CODE_SESSION_ID</c>, passed through <c>claim_node</c>. Optional, and the reason the
/// session poller (issue #10) can say WHY a claim went quiet instead of only that its lease ran
/// out. Absent, correlation falls back to matching the session's repository, and says it inferred.</param>
/// <param name="Where"><c>cloud</c> for an agent running in the cloud (stoat#140), which no session probe on this box can
/// see; null for a local one.</param>
/// <param name="Link">Where a person watches the agent: a cloud session's page (stoat#140). Asserted, shown as a link.</param>
public record NodeClaimed(
    string Plan, string NodeId, string Agent, DateTimeOffset At, DateTimeOffset ExpiresAt, string? Session = null,
    string? Where = null, string? Link = null, string? Repository = null);

/// <summary>The holder renewed the lease, optionally replacing the note — report_node, or a
/// same-agent re-claim.</summary>
/// <param name="Link">A cloud agent's session page, said on a renewal once it knows it (stoat#140).</param>
public record ClaimRenewed(
    string Agent, DateTimeOffset At, DateTimeOffset ExpiresAt, string? Note, string? Session = null, string? Link = null);

/// <summary>
/// The holder declared the steps it means to take on the node (stoat#55) — its own checklist,
/// finer-grained than any node and visible to nothing external, so ASSERTED. Re-declaring replaces
/// the list; a step whose id survives keeps the state it had reached.
/// </summary>
public record ClaimStepsDeclared(string Agent, IReadOnlyList<ClaimStepSpec> Steps, DateTimeOffset At);

/// <summary>The holder reported where one of its steps stands (stoat#55).</summary>
/// <param name="ExitCode">For a step that ran a repository gate: what the gate returned, in the
/// agent's words. Stoat never runs a gate, so this is asserted like everything else on the step.</param>
public record ClaimStepReported(
    string Agent, string StepId, string State, string? Note, int? ExitCode, DateTimeOffset At);

/// <summary>
/// One step as declared. <paramref name="Gate"/> names a repository gate the step runs
/// (<c>declare_repository_gate</c>); <paramref name="RunTag"/> names a <c>BOBCAT_RUN_TAG</c> whose run
/// is the step's OBSERVABLE evidence — the one way a step's completion can be more than the agent's
/// word.
/// </summary>
public record ClaimStepSpec(string Id, string Title, string? Gate = null, string? RunTag = null);

/// <summary>Where a declared step stands — the agent's word, with what it last said.</summary>
public record ClaimStep(
    string Id,
    string Title,
    string? Gate,
    string? RunTag,
    string State,
    string? Note,
    int? ExitCode,
    DateTimeOffset? StartedAt,
    DateTimeOffset? UpdatedAt);

/// <summary>The vocabulary a step's state is reported in.</summary>
public static class ClaimStepStates
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Skipped = "skipped";

    public static readonly string[] All = [Pending, Running, Done, Failed, Skipped];
}

/// <summary>
/// The holder asked a question from inside its run (stoat#114): <c>ask_person</c>, which then parks until it is
/// answered. ASSERTED, holder-only and live-only, like its steps, and it dies with the claim.
/// </summary>
/// <param name="Needs">Who may answer it (stoat#120): <see cref="QuestionNeeds.Agent"/> (the plan's live lead may) or
/// <see cref="QuestionNeeds.Person"/>. Resolved when asked, never left open; null on a question asked before #120, which
/// was a person's.</param>
/// <param name="Recommended">What the agent would do if nobody answers (stoat#141): said up front, so a person sees the
/// default it goes with, and an agent that stops waiting goes with that rather than quietly with the smallest option.</param>
public record QuestionAsked(
    string QuestionId, string Text, IReadOnlyList<string>? Options, string Agent, string? Session, DateTimeOffset At,
    string? Needs = null, string? Recommended = null);

/// <summary>
/// The asker stopped waiting (stoat#141): <c>ask_person</c> reached its timeout with nothing answered. Recorded, so the
/// card and the chat say so instead of a question that looks parked while nobody is listening. The question stays open: a
/// person can still answer it, and the agent can park on it again.
/// </summary>
public record QuestionWaitTimedOut(string QuestionId, string Agent, DateTimeOffset At);

/// <summary>The asker parked on its open question again after a timeout (stoat#141): it is listening once more.</summary>
public record QuestionWaitResumed(string QuestionId, string Agent, DateTimeOffset At);

/// <summary>Answered (stoat#114). By a person, or by the plan's live lead for a question marked
/// <see cref="QuestionNeeds.Agent"/> (stoat#120), which <paramref name="ByLead"/> says.</summary>
public record QuestionAnswered(string QuestionId, string Answer, string By, DateTimeOffset At, bool ByLead = false);

/// <summary>The plan's lead handed a question on to a person (stoat#120): from here on only a person answers it.</summary>
public record QuestionEscalated(string QuestionId, string? Reason, string By, DateTimeOffset At);

/// <summary>Who may answer a question (stoat#120).</summary>
public static class QuestionNeeds
{
    /// <summary>The plan's live lead may answer it: a technical question, a wrong gate step, whether to retry.</summary>
    public const string Agent = "agent";

    /// <summary>Only a person answers it: a decision, a trade-off with a cost, anything a checkpoint guards.</summary>
    public const string Person = "person";

    public static readonly string[] All = [Agent, Person];
}

/// <summary>One question on a claim, and its answer once someone gave one.</summary>
public record ClaimQuestion(
    string Id, string Text, IReadOnlyList<string> Options, string Agent, string? Session, DateTimeOffset AskedAt,
    string? Answer = null, string? AnsweredBy = null, DateTimeOffset? AnsweredAt = null)
{
    public bool Open => Answer is null;

    /// <summary><see cref="QuestionNeeds.Agent"/> or <see cref="QuestionNeeds.Person"/> (stoat#120).</summary>
    public string Needs { get; init; } = QuestionNeeds.Person;

    /// <summary>The lead that handed it on to a person, and why (stoat#120).</summary>
    public string? EscalatedBy { get; init; }

    public string? EscalationReason { get; init; }

    /// <summary>The plan's lead answered it, not a person (stoat#120).</summary>
    public bool AnsweredByLead { get; init; }

    /// <summary>What the agent goes with if nobody answers (stoat#141), or null when it said nothing.</summary>
    public string? Recommended { get; init; }

    /// <summary>When the asker last stopped waiting with it unanswered (stoat#141); null while it is parked on it.</summary>
    public DateTimeOffset? TimedOutAt { get; init; }
}

/// <summary>The holder let go. Expiry is NOT an event: a dead agent emits nothing, which is the
/// entire reason claims are leased — liveness is derived from <see cref="NodeClaim.ExpiresAt"/>
/// at read time, never asserted.</summary>
public record ClaimReleased(string Agent, DateTimeOffset At);

/// <summary>
/// What a worker says it left out of its node (stoat#200). ASSERTED, and it only ever holds a node back: a worker's word never makes one
/// done, but its word that the work is unfinished is believed. An empty list clears an earlier report, once the rest is done.
/// </summary>
public record ClaimScopeReported(string Agent, IReadOnlyList<string> LeftOut, int? Done, int? Total, DateTimeOffset At);

/// <summary>What a node's worker left out (stoat#200).</summary>
public record ScopeReport(IReadOnlyList<string> LeftOut, int? Done, int? Total, string By, DateTimeOffset At)
{
    public string Label => Done is { } done && Total is { } total ? $"partial: {done} of {total}" : "partial";
}

/// <summary>
/// What one agent attempt on the node cost, as its launcher reported it (stoat#178): <c>run-plan</c> reads Claude Code's
/// <c>total_cost_usd</c> from the attempt's JSON result and records it here. ASSERTED, by the runner, from the tool's own word;
/// it moves no status. A killed attempt reports nothing, so a total is a floor, never an invoice.
/// </summary>
/// <param name="Usage">Its tokens per model (stoat#183), subagents and background models included. Null on attempts recorded
/// before that, and from a launcher that reports none.</param>
/// <param name="FirstCallTokens">What the attempt carried into its first call (stoat#187), or null when no transcript said.</param>
public record AttemptCostReported(string Agent, string? Session, double CostUsd, int? Turns, string? Model, DateTimeOffset At,
    IReadOnlyList<ModelTokens>? Usage = null, int? FirstCallTokens = null);

/// <summary>
/// One model's tokens (stoat#183), from Claude Code's <c>modelUsage</c>. Cache reads and writes stand apart from fresh input
/// because for these workers they are most of the bill. <see cref="Thinking"/> is part of <see cref="Output"/>.
/// </summary>
public record ModelTokens(string Model, long Input, long Output, long CacheRead, long CacheWrite, long Thinking = 0, double? CostUsd = null)
{
    public long Total => Input + Output + CacheRead + CacheWrite;

    /// <summary>Per model, biggest first: an attempt's own, a node's over its attempts, a plan's over its nodes.</summary>
    public static IReadOnlyList<ModelTokens> Sum(IEnumerable<ModelTokens> usage)
        => usage.GroupBy(x => x.Model, StringComparer.Ordinal)
            .Select(g => new ModelTokens(g.Key, g.Sum(x => x.Input), g.Sum(x => x.Output), g.Sum(x => x.CacheRead), g.Sum(x => x.CacheWrite),
                g.Sum(x => x.Thinking), g.Any(x => x.CostUsd is not null) ? g.Sum(x => x.CostUsd ?? 0) : null))
            .OrderByDescending(x => x.Total)
            .ToList();

    /// <summary>The model an attempt was launched on, ignoring a suffix such as <c>[1m]</c> or a date on either side.</summary>
    public bool Is(string model)
        => Model.StartsWith(model, StringComparison.Ordinal) || model.StartsWith(Model, StringComparison.Ordinal);
}

/// <summary>
/// The leased claim on one plan node — both the write model the claim handlers decide against
/// and the inline snapshot the read side loads. Deliberately lease-based: the derivation-first
/// rule says a crashed agent's work must never render "in progress" forever, and for an
/// assertion nobody can observe, expiry is the only honest mechanism. The default lease is 30
/// minutes; report_node renews it, so a live agent holds its claim indefinitely and a dead one
/// loses it by construction.
///
/// <para>
/// Self-aggregating on purpose (the <c>Projections.Snapshot&lt;T&gt;</c> route): the document owns
/// its stream, so there is no projection class and nothing here names a store. Mutable with
/// <c>Apply</c> methods because that is the shape every JasperFx store's source generator
/// handles without a seam.
/// </para>
/// </summary>
public class NodeClaim
{
    public static readonly TimeSpan DefaultLease = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxLease = TimeSpan.FromHours(4);

    public static string KeyFor(string plan, string nodeId) => $"{plan}/{nodeId}";

    /// <summary>"{plan}/{nodeId}" — the stream key.</summary>
    public string Id { get; set; } = null!;

    public string Plan { get; set; } = null!;
    public string NodeId { get; set; } = null!;
    public string Agent { get; set; } = null!;
    public DateTimeOffset ClaimedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The latest report_node note — the agent's own word, clearly asserted.</summary>
    public string? Note { get; set; }

    /// <summary>The Claude Code session that claimed it, when the agent named one. What the
    /// roster's strong correlation joins on.</summary>
    public string? Session { get; set; }

    public bool Released { get; set; }

    /// <summary>What every reported attempt on this node has cost, across claims (stoat#178). A fresh claim does NOT reset it:
    /// the stream is the node's, and the plan page's total is the sum over its nodes.</summary>
    public double SpentUsd { get; set; }

    /// <summary>How many attempts reported a cost (stoat#178).</summary>
    public int CostedAttempts { get; set; }

    /// <summary>The repository the claim was made from (stoat#197), for a node that names none: a gate or a slice counts against the limit of the checkout it runs in.</summary>
    public string? Repository { get; set; }

    /// <summary>The latest attempt's first-call context, in tokens (stoat#187), or null.</summary>
    public int? FirstCallTokens { get; set; }

    /// <summary>What the node's worker reported leaving out (stoat#200), or null. Like <see cref="SpentUsd"/>, it outlives the claim.</summary>
    public ScopeReport? Scope { get; set; }

    /// <summary>What every reported attempt on this node has used, per model (stoat#183). Like <see cref="SpentUsd"/>, a fresh claim keeps it.</summary>
    public IReadOnlyList<ModelTokens> Usage { get; set; } = [];

    /// <summary>Every resume the runner spent a fix budget on (stoat#262), less those given back, since the node last started over. Like
    /// <see cref="SpentUsd"/>, a fresh claim keeps it: the runner re-claims the node to resume its agent, and the budget is the node's.</summary>
    public List<FixAttemptReported> FixAttempts { get; set; } = new();

    /// <summary><c>cloud</c> when the holder is a cloud agent (stoat#140), else null.</summary>
    public string? Where { get; set; }

    /// <summary>Where a person watches the holder: a cloud session's page (stoat#140), or null.</summary>
    public string? Link { get; set; }

    /// <summary>
    /// When anything last happened on this claim — taken, renewed, a step declared or reported,
    /// released (stoat#71). Null on a snapshot written before the field existed;
    /// <see cref="ActivityAt"/> falls back to <see cref="ClaimedAt"/> for those.
    /// </summary>
    public DateTimeOffset? LastActivityAt { get; set; }

    /// <summary>The claim's latest activity, released or not — what orders a plan by recency.</summary>
    public DateTimeOffset ActivityAt() => LastActivityAt ?? ClaimedAt;

    /// <summary>
    /// The holder's declared steps (stoat#55), in its order. They live and die with the claim: a
    /// fresh claim starts with none, so a lapsed agent's half-done checklist is never inherited by
    /// the next agent to take the node.
    /// </summary>
    public List<ClaimStep> Steps { get; set; } = new();

    /// <summary>
    /// What the holder asked a person (stoat#114), oldest first. Like the steps, they die with the claim: a fresh claim
    /// starts with none, so a lapsed agent's unanswered question is never inherited by the next agent on the node.
    /// </summary>
    public List<ClaimQuestion> Questions { get; set; } = new();

    /// <summary>The question still waiting on a person, when the claim is live (stoat#114).</summary>
    public ClaimQuestion? OpenQuestionAt(DateTimeOffset now) => IsLiveAt(now) ? Questions.LastOrDefault(x => x.Open) : null;

    /// <summary>Live = not released and not expired. Expiry IS the release for a dead agent.</summary>
    public bool IsLiveAt(DateTimeOffset now) => !Released && ExpiresAt > now;

    public void Apply(NodeClaimed e)
    {
        Id = KeyFor(e.Plan, e.NodeId);
        Plan = e.Plan;
        NodeId = e.NodeId;
        Agent = e.Agent;
        ClaimedAt = e.At;
        ExpiresAt = e.ExpiresAt;
        Note = null;
        Session = e.Session;
        Where = e.Where;
        Link = e.Link;
        Repository = e.Repository;
        Released = false;
        Steps = new();
        Questions = new();
        LastActivityAt = e.At;
    }

    public void Apply(ClaimRenewed e)
    {
        ExpiresAt = e.ExpiresAt;
        if (e.Note is not null) Note = e.Note;

        // A session named on a renewal fills in a claim that did not name one — an agent that
        // learned the convention mid-flight, or a report_node from a resumed session.
        if (e.Session is not null) Session = e.Session;
        if (e.Link is not null) Link = e.Link;
        LastActivityAt = e.At;
    }

    public void Apply(ClaimReleased e)
    {
        Released = true;
        LastActivityAt = e.At;
    }

    public void Apply(ClaimScopeReported e)
        => Scope = e.LeftOut.Count == 0 ? null : new ScopeReport(e.LeftOut, e.Done, e.Total, e.Agent, e.At);

    public void Apply(AttemptCostReported e)
    {
        SpentUsd += e.CostUsd;
        CostedAttempts++;
        if (e.Usage is { Count: > 0 } usage) Usage = ModelTokens.Sum(Usage.Concat(usage));
        if (e.FirstCallTokens is { } firstCall) FirstCallTokens = firstCall;
    }

    public void Apply(FixAttemptReported e) => FixAttempts.Add(e);

    public void Apply(FixAttemptGivenBack e)
    {
        var index = FixAttempts.FindLastIndex(x => x.Key == e.Key);
        if (index >= 0) FixAttempts.RemoveAt(index);
    }

    public void Apply(FixAttemptsCleared e) => FixAttempts = new();

    public void Apply(ClaimStepsDeclared e)
    {
        var reached = Steps.ToDictionary(x => x.Id);
        Steps = e.Steps.Select(spec => reached.TryGetValue(spec.Id, out var known)
                ? known with { Title = spec.Title, Gate = spec.Gate, RunTag = spec.RunTag }
                : new ClaimStep(spec.Id, spec.Title, spec.Gate, spec.RunTag, ClaimStepStates.Pending, null, null, null, null))
            .ToList();
        LastActivityAt = e.At;
    }

    public void Apply(ClaimStepReported e)
    {
        var index = Steps.FindIndex(x => x.Id == e.StepId);
        if (index < 0) return;

        var step = Steps[index];
        Steps[index] = step with
        {
            State = e.State,
            Note = e.Note ?? step.Note,
            ExitCode = e.ExitCode ?? step.ExitCode,
            // When it first started running; a step reported done without ever running started then.
            StartedAt = step.StartedAt ?? e.At,
            UpdatedAt = e.At
        };
        LastActivityAt = e.At;
    }

    public void Apply(QuestionAsked e)
    {
        Questions.Add(new ClaimQuestion(e.QuestionId, e.Text, e.Options ?? [], e.Agent, e.Session, e.At)
        {
            Needs = e.Needs ?? QuestionNeeds.Person,
            Recommended = e.Recommended
        });
        LastActivityAt = e.At;
    }

    public void Apply(QuestionWaitTimedOut e)
    {
        var index = Questions.FindIndex(x => x.Id == e.QuestionId);
        if (index >= 0) Questions[index] = Questions[index] with { TimedOutAt = e.At };
        LastActivityAt = e.At;
    }

    public void Apply(QuestionWaitResumed e)
    {
        var index = Questions.FindIndex(x => x.Id == e.QuestionId);
        if (index >= 0) Questions[index] = Questions[index] with { TimedOutAt = null };
        LastActivityAt = e.At;
    }

    public void Apply(QuestionAnswered e)
    {
        var index = Questions.FindIndex(x => x.Id == e.QuestionId);
        if (index >= 0)
        {
            Questions[index] = Questions[index] with { Answer = e.Answer, AnsweredBy = e.By, AnsweredAt = e.At, AnsweredByLead = e.ByLead };
        }
        LastActivityAt = e.At;
    }

    public void Apply(QuestionEscalated e)
    {
        var index = Questions.FindIndex(x => x.Id == e.QuestionId);
        if (index >= 0)
        {
            Questions[index] = Questions[index] with { Needs = QuestionNeeds.Person, EscalatedBy = e.By, EscalationReason = e.Reason };
        }
        LastActivityAt = e.At;
    }

    public static TimeSpan ClampLease(TimeSpan lease)
        => lease <= TimeSpan.Zero ? DefaultLease : lease > MaxLease ? MaxLease : lease;
}
