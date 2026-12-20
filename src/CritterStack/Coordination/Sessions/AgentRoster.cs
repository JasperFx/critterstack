using CritterStack.Coordination.Claims;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// What critterstack believes about a live claim once it can see the session behind it. The lease alone
/// answers "will this eventually let go"; this answers "is anyone working it RIGHT NOW", which is
/// the question the 2026-08-10 failures needed and nothing could answer.
/// </summary>
public static class ClaimHealth
{
    /// <summary>The session holding it is running.</summary>
    public const string Held = "held";

    /// <summary>
    /// The session is alive but idle — the WAIT-TRAP. The agent said it was working (or waiting)
    /// and then stopped between turns; the lease still stands, so the node looks taken and nothing
    /// is happening to it. Advisory only: critterstack marks, it never releases. Observe, never own.
    /// </summary>
    public const string Stalled = "stalled";

    /// <summary>The session is gone. The claim outlives it until the lease expires — this is what
    /// makes that expiry explainable instead of mysterious.</summary>
    public const string Orphaned = "orphaned";

    /// <summary>A session was correlated but we cannot tell what it is doing.</summary>
    public const string Unknown = "unknown";

    /// <summary>No session correlated — the claim behaves exactly as it did before this source
    /// existed, and says so rather than implying health it has not got.</summary>
    public const string Unlinked = "unlinked";

    /// <summary>
    /// Whether a live claim with this health is someone at work: anything but <see cref="Stalled"/> and <see cref="Orphaned"/>.
    /// A claim the probe cannot see (unlinked, a cloud agent's, unknown) counts by its lease, as it does with no probe at all.
    /// What makes a plan, a repository pill and the stalled banner read live; never what holds a machine resource, which every
    /// live claim does.
    /// </summary>
    public static bool IsWorking(string? health) => health is not (Stalled or Orphaned);
}

/// <summary>A claim as the roster sees it: which node, held by whom, and whether anyone is
/// actually there.</summary>
public record SessionClaimView(
    string Plan,
    string Node,
    string Agent,
    DateTimeOffset ClaimedAt,
    DateTimeOffset ExpiresAt,
    string? Note,
    string Health,
    string? Reason,
    string? SessionId,
    string? Link,
    // what the holder says it is doing on the node, step by step, and the latest run
    // tagged for the node — the difference between "the agent says so" and "something observed it".
    IReadOnlyList<ClaimStepView>? Steps = null,
    ClaimRunView? Run = null);

/// <summary>
/// One declared step, with the agent's word (<see cref="State"/>) kept apart from anything observed
/// (<see cref="Evidence"/>). The two are different claims, and a person reading the roster needs to
/// be able to tell them apart.
/// </summary>
/// <param name="Stalled">Reported running and not updated for <see cref="AgentRoster.StepStallAfter"/> —
/// the wait-trap at finer grain, so it shares the claim's word for it.</param>
public record ClaimStepView(
    string Id,
    string Title,
    string State,
    string? Note,
    int? ExitCode,
    string? Gate,
    StepEvidenceView? Evidence,
    DateTimeOffset? StartedAt,
    DateTimeOffset? UpdatedAt,
    bool Stalled);

/// <summary>
/// What an observable source says about a step — today, the latest run carrying its
/// <c>runTag</c>. <c>Verdict</c> is passed / failed / running / none (no run carries the tag yet).
/// </summary>
public record StepEvidenceView(string Source, string Tag, string Verdict, Guid? RunId);

/// <summary>The latest run tagged <c>{plan}/{node}</c> — the node's own evidence, beside the steps.</summary>
public record ClaimRunView(Guid RunId, string Suite, bool Finished, int? ExitCode, int? Passed, int? Failed, string Verdict);

/// <summary>One session and everything the coordination context knows to hang off it.</summary>
public record AgentSessionView(
    string SessionId,
    string? Name,
    string Cwd,
    string? Tree,
    string? Project,
    string? Branch,
    int Pid,
    string? Version,
    string? Entrypoint,
    string State,
    string? StopCause,
    DateTimeOffset? StartedAt,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset ObservedAt,
    IReadOnlyList<SubAgentObservation> SubAgents,
    IReadOnlyList<SessionClaimView> Claims,
    // which source the liveness came from, and what the agent said about itself.
    string Provenance = SessionProvenance.Observed,
    DeclarationView? Declaration = null,
    // the canonical owner/name, or null when it could not be read.
    string? Repository = null,
    // when the session last did anything, from the sweep's memory: the newer of its latest tool call and
    // LastActivityAt (the last TRANSITION), so never older than that. Memory only; after a restart it is LastActivityAt until
    // the first sweep.
    DateTimeOffset? ActiveAt = null,
    // The agent's last line of text and when (critterstack#66): memory only, never stored. Describes; nothing decides on it.
    SessionLine? LastSaid = null);

/// <summary>
/// What an agent declared about itself — ASSERTED, and shown as such. On an observed session this
/// is intent and activity only; the session's state is still the probe's.
/// </summary>
public record DeclarationView(
    string Agent,
    string Host,
    string? Repository,
    string? Intent,
    string? Activity,
    DateTimeOffset DeclaredAt,
    DateTimeOffset LastReportedAt,
    DateTimeOffset ExpiresAt,
    bool Live);

/// <summary>
/// Who holds a working tree. Resource locks were the coordination primitive the day this was
/// needed, and violating one was silent — two sessions in one tree simply overwrote each other.
/// </summary>
/// <param name="Owners">Sessions currently alive in the tree.</param>
/// <param name="Contested">More than one of the owners is at work: running, or active within <see cref="AgentRoster.ContestedWindow"/>.
/// Two sessions idle for days in one folder contest nothing (critterstack#50).</param>
/// <param name="Released">Sessions that held it and are gone.</param>
/// <param name="NeedsCleanup">Nobody is left, it is a <c>.claude/worktrees</c> tree, and it is
/// still on disk — a worktree an agent died inside.</param>
public record TreeOwnershipView(
    string Tree,
    string? Project,
    IReadOnlyList<string> Owners,
    IReadOnlyList<string> Released,
    bool Contested,
    bool NeedsCleanup);

/// <summary>The whole board: every session, every tree, and the claims nothing could be linked to.</summary>
/// <param name="Runs">Each session's latest Bobcat runs (at most <see cref="AgentRuns.OnTheBoard"/>), by session id, with live progress
/// for a run in flight (critterstack#17): what the Agents page shows under a session. Absent where nothing ran.</param>
/// <param name="MachineLock">The machine lock (critterstack#94): who holds the box for heavy work, and who waits. Absent where the read
/// did not ask for it.</param>
public record AgentRosterView(
    IReadOnlyList<AgentSessionView> Sessions,
    IReadOnlyList<TreeOwnershipView> Trees,
    IReadOnlyList<SessionClaimView> UnlinkedClaims,
    IReadOnlyDictionary<string, IReadOnlyList<AgentRunView>>? Runs = null,
    MachineLocks.MachineLockView? MachineLock = null);

/// <summary>
/// Folds sessions, claims and plans into the agent roster — a pure function over an
/// <see cref="ObservationStores"/> snapshot, exactly like <see cref="PlanStatus"/>, and for the
/// same reason: the derivation is the part worth testing and it must not need a store to run.
///
/// <para>
/// Everything interesting here is CROSS-SOURCE. A claim on its own cannot be stalled; a session on
/// its own cannot be orphaning anything. The value of the fourth source is entirely in the join.
/// </para>
/// </summary>
public static class AgentRoster
{
    public static AgentRosterView For(PlanRegistry registry, ObservationStores stores)
        => For(registry, stores, DateTimeOffset.UtcNow);

    public static AgentRosterView For(PlanRegistry registry, ObservationStores stores, DateTimeOffset now)
    {
        var repos = repoIndex(registry);

        var bySession = new Dictionary<string, List<SessionClaimView>>();
        var unlinked = new List<SessionClaimView>();

        foreach (var claim in stores.Claims.Live(now).OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            var repo = repos.GetValueOrDefault(NodeClaim.KeyFor(claim.Plan, claim.NodeId));
            var correlated = stores.Sessions.FindFor(claim, repo);

            if (correlated is not { } link)
            {
                unlinked.Add(view(claim, ClaimHealth.Unlinked,
                    "no session named this claim and no single session's repository matched",
                    null, null, stores, now));
                continue;
            }

            var (health, reason) = Assess(link.Session);
            var claimView = view(claim, health, reason, link.Session.SessionId, link.Link, stores, now);

            if (!bySession.TryGetValue(link.Session.SessionId, out var list))
            {
                bySession[link.Session.SessionId] = list = [];
            }

            list.Add(claimView);
        }

        var observed = stores.Sessions.All();
        var sessions = observed
            .Select(x => new AgentSessionView(
                x.SessionId, x.Name, x.Cwd, x.Tree, x.Project, x.Branch, x.Pid, x.Version, x.Entrypoint,
                x.State, x.StopCause, x.StartedAt, x.LastActivityAt, x.ObservedAt, x.SubAgents,
                bySession.GetValueOrDefault(x.SessionId, []),
                x.Provenance,
                stores.Declarations.Find(x.SessionId) is { } declared ? declarationView(declared, now) : null,
                x.Repository,
                stores.SessionActivity.ActiveAt(x),
                stores.SessionActivity.SaidBy(x.SessionId)))
            // Most-recent first: the agent working now is the one you came to see, and a roster
            // that grows a tail of long-dead sessions must not bury it. ActiveAt is the sweep's
            // latest reading, never older than the last transition; StartedAt and the
            // observation time are the fallbacks when a session never recorded activity.
            .OrderByDescending(x => x.ActiveAt ?? x.StartedAt ?? x.ObservedAt)
            .ToArray();

        var activeAt = sessions.ToDictionary(x => x.SessionId, x => x.ActiveAt, StringComparer.Ordinal);
        return new AgentRosterView(sessions, trees(observed, activeAt, now), unlinked);
    }

    /// <summary>One session's slice of the roster, or null when nothing has observed it.</summary>
    public static AgentSessionView? Find(PlanRegistry registry, ObservationStores stores, string sessionId)
        => For(registry, stores).Sessions.FirstOrDefault(x => x.SessionId == sessionId);

    /// <summary>What a claim's health is, given the state of the session holding it. Public because
    /// <see cref="PlanStatus"/> puts the same verdict on the node card, and two copies of this rule
    /// would drift.</summary>
    public static (string Health, string? Reason) Assess(AgentSessionObservation session) => session.State switch
    {
        SessionStates.Running => (ClaimHealth.Held, null),

        SessionStates.Idle => (ClaimHealth.Stalled,
            "the session holding this claim is idle — it is not working the node, and the lease will hold it until it expires"),

        SessionStates.AwaitingInput => (ClaimHealth.Stalled,
            session.WaitingFor is { } what
                ? $"the session holding this claim is waiting on a human: {what}"
                : "the session holding this claim is waiting on a human"),

        SessionStates.Stopped => (ClaimHealth.Orphaned, session.StopCause switch
        {
            StopCauses.UserInterrupted => "the session holding this claim was stopped by a user mid-turn",
            StopCauses.KilledMidTurn => "the session holding this claim died with work in flight",
            StopCauses.UserExited => "the session holding this claim was closed by its user — an orderly quit",
            StopCauses.Exited => "the session holding this claim exited on purpose, between turns",

            // Sharpened by #16: with a SessionEnd hook installed a deliberate quit says so above, so
            // what is left here really is "it went away between turns and nothing recorded why".
            // Without hooks it still covers both, which is exactly the ambiguity the hook removes.
            StopCauses.EndedIdle => "the session holding this claim went away between turns",

            StopCauses.Departed => "the agent holding this claim declared itself done",
            StopCauses.Lapsed => "the agent holding this claim stopped declaring itself — its lease ran out",

            _ => "the session holding this claim is gone"
        }),

        _ => (ClaimHealth.Unknown, "the session holding this claim cannot be read")
    };

    // ---------------------------------------------------------------------------------------------

    private static DeclarationView declarationView(AgentDeclaration x, DateTimeOffset now)
        => AgentDeclarationViews.View(x, now);

    /// <summary>
    /// How long a step may be reported running without a word before the roster calls it stalled —
    /// the claim's default lease, because an agent that has not touched a running step for as long as
    /// it would take its whole claim to lapse is not working that step.
    /// </summary>
    public static readonly TimeSpan StepStallAfter = NodeClaim.DefaultLease;

    private static SessionClaimView view(
        NodeClaim claim, string health, string? reason, string? sessionId, string? link,
        ObservationStores stores, DateTimeOffset now)
        => new(claim.Plan, claim.NodeId, claim.Agent, claim.ClaimedAt, claim.ExpiresAt, claim.Note,
            health, reason, sessionId, link,
            claim.Steps.Count == 0 ? null : claim.Steps.Select(step => stepView(step, stores, now)).ToList(),
            stores.Runs.LatestFor(NodeClaim.KeyFor(claim.Plan, claim.NodeId)) is { } run ? runView(run) : null);

    private static ClaimStepView stepView(ClaimStep step, ObservationStores stores, DateTimeOffset now)
    {
        StepEvidenceView? evidence = null;
        if (step.RunTag is { Length: > 0 } tag)
        {
            var run = stores.Runs.LatestFor(tag);
            evidence = new StepEvidenceView("run", tag, run is null ? "none" : verdictOf(run), run?.RunId);
        }

        var stalled = step.State == ClaimStepStates.Running
                      && step.UpdatedAt is { } updated && now - updated > StepStallAfter;

        return new ClaimStepView(step.Id, step.Title, step.State, step.Note, step.ExitCode, step.Gate, evidence,
            step.StartedAt, step.UpdatedAt, stalled);
    }

    private static ClaimRunView runView(Bobcat.BobcatRun run)
        => new(run.RunId, run.Suite, run.Finished, run.ExitCode, run.Passed, run.Failed, verdictOf(run));

    /// <summary>A run's verdict in the step vocabulary. An orphaned run proved nothing, so it failed; one that ran no tests is
    /// <c>empty</c>, never passed (<see cref="Bobcat.RunVerdicts"/>).</summary>
    private static string verdictOf(Bobcat.BobcatRun run)
        => run.Orphaned ? "failed" : Bobcat.RunVerdicts.Of(run);

    /// <summary>Every node's alias-resolved repository, keyed the way claims are — the input the
    /// inferred half of correlation needs.</summary>
    private static Dictionary<string, string> repoIndex(PlanRegistry registry)
    {
        var repos = new Dictionary<string, string>();

        foreach (var plan in registry.All().Where(x => x.IsValid))
        {
            foreach (var node in plan.Document!.Nodes.Where(x => x.Repo is { Length: > 0 }))
            {
                repos[NodeClaim.KeyFor(plan.Slug, node.Id)] = node.Repo!;
            }
        }

        return repos;
    }

    /// <summary>How recently an alive session must have done something to count toward a contested tree, when it is not running.</summary>
    public static readonly TimeSpan ContestedWindow = TimeSpan.FromMinutes(30);

    /// <summary>How long an idle session holding nothing may go without doing anything before the pages fold it as quiet (critterstack#50, #55).</summary>
    public static readonly TimeSpan QuietAfter = TimeSpan.FromDays(1);

    /// <summary>
    /// An idle session holding nothing that has done nothing for <see cref="QuietAfter"/>: folded on the Agents page and left out of the
    /// repository lanes. Never a session waiting on a prompt (it needs a person), running, or holding a claim.
    /// </summary>
    public static bool IsQuiet(AgentSessionView session, DateTimeOffset now)
        => session.State == SessionStates.Idle && session.Claims.Count == 0
           && (session.ActiveAt ?? session.LastActivityAt) is { } at && now - at > QuietAfter;

    private static IReadOnlyList<TreeOwnershipView> trees(IReadOnlyList<AgentSessionObservation> sessions,
        IReadOnlyDictionary<string, DateTimeOffset?> activeAt, DateTimeOffset now)
        => sessions
            .Where(x => x.Tree is { Length: > 0 })
            .GroupBy(x => x.Tree!, StringComparer.Ordinal)
            .Select(group =>
            {
                var owners = group.Where(x => SessionStates.IsAlive(x.State)).Select(x => x.SessionId).Order(StringComparer.Ordinal).ToArray();
                var released = group.Where(x => !SessionStates.IsAlive(x.State)).Select(x => x.SessionId).Order(StringComparer.Ordinal).ToArray();

                var atWork = group.Count(x => SessionStates.IsAlive(x.State)
                                              && (x.State == SessionStates.Running
                                                  || (activeAt.GetValueOrDefault(x.SessionId) ?? x.LastActivityAt) is { } at && now - at <= ContestedWindow));

                return new TreeOwnershipView(
                    group.Key,
                    group.Select(x => x.Project).FirstOrDefault(x => x is { Length: > 0 }),
                    owners,
                    released,
                    atWork > 1,
                    owners.Length == 0 && released.Length > 0 && IsWorktree(group.Key) && group.Any(x => x.TreeExists));
            })
            .OrderBy(x => x.Tree, StringComparer.Ordinal)
            .ToArray();

    /// <summary>A <c>.claude/worktrees</c> tree — the disposable kind, and so the only kind whose
    /// survival past its agent is something to clean up rather than someone's checkout.</summary>
    public static bool IsWorktree(string tree)
    {
        var segments = tree.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i] == ".claude" && segments[i + 1] == "worktrees") return true;
        }

        return false;
    }
}
