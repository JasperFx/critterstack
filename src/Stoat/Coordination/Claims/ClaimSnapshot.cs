namespace Stoat.Coordination.Claims;

/// <summary>
/// The live claims as the status derivation sees them — a read-time snapshot of the
/// <see cref="NodeClaim"/> documents, with expiry applied at <see cref="Find"/> time so a dead
/// agent's claim evaporates by construction. The decisions (claim, report, release) live in
/// <see cref="ClaimHandler"/> against the event stream; this holds nothing but what was loaded.
/// </summary>
public sealed class ClaimSnapshot
{
    private readonly Dictionary<string, NodeClaim> _claims = new();

    public ClaimSnapshot() { }

    public ClaimSnapshot(IEnumerable<NodeClaim> claims)
    {
        foreach (var claim in claims) Add(claim);
    }

    public void Add(NodeClaim claim) => _claims[claim.Id] = claim;

    /// <summary>Every claim still live at <paramref name="now"/> — what the agent roster joins
    /// sessions against.</summary>
    public IEnumerable<NodeClaim> Live(DateTimeOffset now)
        => _claims.Values.Where(x => x.IsLiveAt(now));

    /// <summary>Every node's latest claim, released and expired included — a session's journal reads
    /// what it claimed from here (stoat#4).</summary>
    public IEnumerable<NodeClaim> All() => _claims.Values;

    /// <summary>The node's claim whatever state it is in — released and expired included. Only for
    /// asking when it last moved; <see cref="Find"/> is the answer to "who holds it".</summary>
    public NodeClaim? Latest(string plan, string nodeId)
        => _claims.GetValueOrDefault(NodeClaim.KeyFor(plan, nodeId));

    /// <summary>Null when unclaimed, released, or expired — expiry IS the release for a dead agent.</summary>
    public NodeClaim? Find(string plan, string nodeId)
        => _claims.TryGetValue(NodeClaim.KeyFor(plan, nodeId), out var claim)
           && claim.IsLiveAt(DateTimeOffset.UtcNow)
            ? claim
            : null;
}
