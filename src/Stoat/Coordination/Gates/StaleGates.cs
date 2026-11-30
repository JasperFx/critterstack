using Stoat.Coordination.PlanRunners;

namespace Stoat.Coordination.Gates;

/// <summary>
/// The re-verifying gates the plans' runners see the branch has moved past (stoat#124), read from the runner registry
/// once per load like live progress: memory only, and empty without a connected runner.
/// </summary>
public sealed class StaleGateCache
{
    private readonly Dictionary<string, StaleGate> _byNode;

    public StaleGateCache(IEnumerable<(string Plan, StaleGate Gate)>? stale = null)
    {
        _byNode = new Dictionary<string, StaleGate>(StringComparer.Ordinal);
        foreach (var (plan, gate) in stale ?? []) _byNode[$"{plan}/{gate.Node}"] = gate;
    }

    public StaleGate? For(string plan, string nodeId) => _byNode.GetValueOrDefault($"{plan}/{nodeId}");
}

/// <summary>
/// How far each done gate's proof is behind the branch it releases from (stoat#228), read from the runner registry once per load:
/// memory only, and empty without a connected runner.
/// </summary>
public sealed class GateProofCache
{
    private readonly Dictionary<string, GateProofBehind> _byNode = new(StringComparer.Ordinal);

    public GateProofCache(IEnumerable<(string Plan, GateProofBehind Proof)>? proofs = null)
    {
        foreach (var (plan, proof) in proofs ?? []) _byNode[$"{plan}/{proof.Node}"] = proof;
    }

    public GateProofBehind? For(string plan, string nodeId) => _byNode.GetValueOrDefault($"{plan}/{nodeId}");
}

/// <summary>Which ready nodes connected runners hold back for a full resource (stoat#101), read once per load: memory only.</summary>
public sealed class ResourceWaitCache
{
    private readonly Dictionary<string, IReadOnlyList<string>> _byNode = new(StringComparer.Ordinal);

    public ResourceWaitCache(IEnumerable<(string Plan, string Node, IReadOnlyList<string> Resources)>? waits = null)
    {
        foreach (var (plan, node, resources) in waits ?? []) _byNode[$"{plan}/{node}"] = resources;
    }

    public IReadOnlyList<string>? For(string plan, string nodeId) => _byNode.GetValueOrDefault($"{plan}/{nodeId}");
}
