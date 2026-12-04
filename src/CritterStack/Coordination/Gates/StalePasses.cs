using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Gates;

/// <summary>
/// What a person's acceptance of a stale gate pass would accept, read from the derived status so the REST control and the
/// lead's relay refuse alike: a gate whose pass is stale because it ran on a dirty tree or behind its release branch. The acceptance
/// records the commit that pass proved, which the Activity says.
/// </summary>
public static class StalePasses
{
    /// <returns>The stale pass's commit, or the reason there is nothing to accept. A plan or node the status does not know is left to
    /// the handler, which names it.</returns>
    public static async Task<(string? Commit, string? Refusal)> ForAsync(
        IPlanReader plans, IObservationReader observations, string slug, string id, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        if (registry.Find(slug) is not { IsValid: true }) return (null, null);

        var status = PlanStatus.ForAll(registry, await observations.LoadAsync(ct)).GetValueOrDefault(slug);
        if (status?.Nodes.FirstOrDefault(x => x.Id == id) is not { } node) return (null, null);

        return node.StalePass is null
            ? (null, node.StalePassAccepted is { } accepted
                ? $"'{id}''s stale pass is already accepted as it stands, by {accepted.By}"
                : $"'{id}' has no stale pass to accept: only a passed gate on a dirty tree, or behind its release branch, reads stale for that ({node.Status})")
            : (node.Proof?.Commit, null);
    }
}
