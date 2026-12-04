namespace CritterStack.Coordination.Sessions;

// The ASSERTED half of the roster. Everything else in Coordination/Sessions is OBSERVED:
// read from ~/.claude on this box, needing no cooperation from the agent, because a crashed agent
// cannot report its own death. That is also exactly why it can never see past this box — there is
// no file to read and no pid to probe for an agent somewhere else. A declaration is the push that
// gets an agent onto the roster wherever it runs: an agent that can POST is an agent critterstack can see.
//
// It is an agent's word about itself, so it lives by the rules every other assertion here lives by:
// leased (liveness is ExpiresAt > now at read time, never an event, so an agent that stops
// declaring ages out by construction), and it never overrules an observation (see
// AgentDeclarations.Merge).

/// <summary>An agent put itself on the roster, or re-declared what it is.</summary>
/// <param name="SessionId">The agent's own session id — <c>$CLAUDE_CODE_SESSION_ID</c> for a Claude
/// Code agent, which is what lets a declaration join the session the file source already sees and
/// the claims that name it. Any stable id for any other agent.</param>
/// <param name="Host">The machine it runs on. What makes a cwd on another box mean something, and
/// keeps <c>/code/critterstack</c> on two machines from reading as one contested tree.</param>
/// <param name="Repository">The <c>org/name</c> it is working in, when it says — how a claim that
/// names no session still finds it.</param>
/// <param name="Intent">What it set out to do, in its own words.</param>
/// <param name="Activity">What it is doing right now, in its own words.</param>
public record AgentDeclared(
    string SessionId,
    string Agent,
    string Host,
    string? Cwd,
    string? Repository,
    string? Branch,
    string? Intent,
    string? Activity,
    DateTimeOffset At,
    DateTimeOffset ExpiresAt);

/// <summary>The declared agent reported what it is doing, renewing its lease.</summary>
public record AgentActivityReported(string? Activity, DateTimeOffset At, DateTimeOffset ExpiresAt);

/// <summary>The declared agent said it is done — an orderly exit, rather than a lease running out.</summary>
public record AgentDeparted(string? Reason, DateTimeOffset At);

/// <summary>Which source a roster entry's LIVENESS came from.</summary>
public static class SessionProvenance
{
    /// <summary>The file source saw it: liveness is the process probe's.</summary>
    public const string Observed = "observed";

    /// <summary>Only a declaration: liveness is the declaration's lease, and nothing else.</summary>
    public const string Declared = "declared";
}

/// <summary>
/// One agent's declaration — the write model the declaration handlers decide against and the
/// inline snapshot the read side loads, self-aggregating like <see cref="Claims.NodeClaim"/>.
/// </summary>
public class AgentDeclaration
{
    /// <summary>
    /// Shorter than a claim's 30 minutes on purpose: a claim says "this node is mine", and holding
    /// it through a long build is the point; a declaration says "I am here", and a roster that keeps
    /// a vanished agent alive for half an hour is the stale board this exists to prevent.
    /// </summary>
    public static readonly TimeSpan DefaultLease = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MaxLease = TimeSpan.FromHours(1);

    public static string KeyFor(string sessionId) => $"declaration/{sessionId}";

    public static TimeSpan ClampLease(TimeSpan lease)
        => lease <= TimeSpan.Zero ? DefaultLease : lease > MaxLease ? MaxLease : lease;

    /// <summary>"declaration/{sessionId}" — the stream key.</summary>
    public string Id { get; set; } = null!;

    public string SessionId { get; set; } = null!;
    public string Agent { get; set; } = null!;
    public string Host { get; set; } = null!;
    public string? Cwd { get; set; }
    public string? Repository { get; set; }
    public string? Branch { get; set; }
    public string? Intent { get; set; }
    public string? Activity { get; set; }
    public DateTimeOffset DeclaredAt { get; set; }
    public DateTimeOffset LastReportedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Departed { get; set; }
    public string? DepartReason { get; set; }

    /// <summary>Live = not departed and not expired. Expiry IS the departure of an agent that died.</summary>
    public bool IsLiveAt(DateTimeOffset now) => !Departed && ExpiresAt > now;

    /// <summary>
    /// Whether a renewal is due: less than half the lease left. Until then an unchanged report
    /// appends NOTHING, so a heartbeating agent writes at most two events per lease instead of one
    /// per heartbeat — the discipline <see cref="AgentSessionObservation.SameAs"/> applies to a
    /// ticking transcript, applied to a ticking agent.
    /// </summary>
    public bool RenewalDueAt(DateTimeOffset now, TimeSpan lease) => ExpiresAt - now < lease / 2;

    public void Apply(AgentDeclared e)
    {
        Id = KeyFor(e.SessionId);
        SessionId = e.SessionId;
        Agent = e.Agent;
        Host = e.Host;
        Cwd = e.Cwd;
        Repository = e.Repository;
        Branch = e.Branch;
        Intent = e.Intent;
        Activity = e.Activity;
        // A re-declaration after a departure or a lapse is a new presence; one while live keeps the
        // time it first arrived.
        if (Departed || DeclaredAt == default || ExpiresAt <= e.At) DeclaredAt = e.At;
        LastReportedAt = e.At;
        ExpiresAt = e.ExpiresAt;
        Departed = false;
        DepartReason = null;
    }

    public void Apply(AgentActivityReported e)
    {
        if (e.Activity is not null) Activity = e.Activity;
        LastReportedAt = e.At;
        ExpiresAt = e.ExpiresAt;
    }

    public void Apply(AgentDeparted e)
    {
        Departed = true;
        DepartReason = e.Reason;
        LastReportedAt = e.At;
        ExpiresAt = e.At;
    }
}

/// <summary>Every declaration, by session id — the read-time view of the documents.</summary>
public sealed class AgentDeclarationCache
{
    private readonly Dictionary<string, AgentDeclaration> _declarations = new(StringComparer.Ordinal);

    public AgentDeclarationCache() { }

    public AgentDeclarationCache(IEnumerable<AgentDeclaration> declarations)
    {
        foreach (var declaration in declarations) _declarations[declaration.SessionId] = declaration;
    }

    public AgentDeclaration? Find(string sessionId) => _declarations.GetValueOrDefault(sessionId);

    public IReadOnlyList<AgentDeclaration> All()
        => _declarations.Values.OrderBy(x => x.SessionId, StringComparer.Ordinal).ToArray();
}

/// <summary>
/// The one place declarations meet observations — a pure function, so the rules are tested
/// without a store, and applied once, when the snapshot loads, so the roster, a plan's claim
/// health and claim correlation all see the same sessions.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>A declaration can never revive or sustain a session the probe has found gone.</b> That is
/// the rule <c>HookAwareSessionSource</c> already enforces for a <c>Notification</c> sidecar, and for
/// the same reason: a killed agent fires nothing, so its last word outlives it, and letting that
/// word overrule the probe would render a dead agent as working — the exact failure the roster
/// exists to catch, reached from the other direction. So where both exist, the observation is kept
/// <b>whole</b>: its state, its stop cause, its tree. The declaration contributes only what no file
/// can know — intent and activity — and the view carries those beside it.
/// </para>
/// <para>
/// <b>Only a declaration nothing observes becomes a roster entry of its own</b>: an agent on another
/// box, or a non-Claude agent on this one. Its liveness is its lease and nothing else — running
/// while live, stopped once it departs or lapses — so an agent that stops declaring ages out by
/// construction instead of lingering.
/// </para>
/// </remarks>
public static class AgentDeclarations
{
    /// <summary>A declared agent that said it was done.</summary>
    public const string Departed = "departed";

    /// <summary>A declared agent whose lease ran out without a word — the remote twin of a killed process.</summary>
    public const string Lapsed = "lapsed";

    public static AgentSessionCache Merge(
        AgentSessionCache observed, AgentDeclarationCache declarations, DateTimeOffset now, string localHost)
    {
        var merged = new AgentSessionCache(observed.All());

        foreach (var declaration in declarations.All())
        {
            if (observed.Find(declaration.SessionId) is not null) continue;
            merged.Upsert(asSession(declaration, now, localHost));
        }

        return merged;
    }

    /// <summary>
    /// The working tree a declared agent holds, qualified by host when it is not this box: a path is
    /// only an identity on the machine it names, and two agents in <c>/code/critterstack</c> on two
    /// machines are not contesting anything.
    /// </summary>
    public static string? TreeFor(AgentDeclaration declaration, string localHost)
    {
        if (declaration.Cwd is not { Length: > 0 } cwd) return null;
        return string.Equals(declaration.Host, localHost, StringComparison.OrdinalIgnoreCase)
            ? cwd
            : $"{declaration.Host}:{cwd}";
    }

    private static AgentSessionObservation asSession(AgentDeclaration declaration, DateTimeOffset now, string localHost)
    {
        var live = declaration.IsLiveAt(now);

        return new AgentSessionObservation(
            SessionId: declaration.SessionId,
            Name: declaration.Agent,
            Cwd: declaration.Cwd ?? "",
            Tree: TreeFor(declaration, localHost),
            // The repository's NAME, as the file source records it from a tree — the key a claim
            // that names no session is correlated on.
            Project: declaration.Repository?.Split('/').Last(),
            // Nothing on this box can be checked for a remote agent's tree, so it is never one to
            // clean up here.
            TreeExists: false,
            Branch: declaration.Branch,
            Pid: 0,
            Version: null,
            Entrypoint: SessionProvenance.Declared,
            State: live ? SessionStates.Running : SessionStates.Stopped,
            StopCause: live ? null : declaration.Departed ? Departed : Lapsed,
            StartedAt: declaration.DeclaredAt,
            LastActivityAt: declaration.LastReportedAt,
            SubAgents: [],
            ObservedAt: declaration.LastReportedAt,
            Provenance: SessionProvenance.Declared,
            // The agent said which repository it is in (validated as owner/name), which is already
            // the canonical key — no remote to read for a checkout on another box.
            Repository: declaration.Repository);
    }
}
