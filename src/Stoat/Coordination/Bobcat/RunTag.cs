namespace Stoat.Coordination.Bobcat;

/// <summary>
/// The string that says which plan node a Bobcat run belongs to — stamped on a run through Bobcat's
/// <c>BOBCAT_RUN_TAG</c>, by <c>critterstack gate exec</c> or by the session itself, and read back by a slice node's gate to
/// decide whose evidence it may believe (issue #29).
/// </summary>
/// <remarks>
/// One place, because the writer and the reader must agree exactly and there is no test that would
/// notice them drifting apart — a mistyped tag does not fail, it silently makes every agent's
/// evidence look like somebody else's, which is the bug this exists to fix. Same lesson the
/// scaffolder learned twice over in bobcat #222 and #231: a name shared between two artifacts gets
/// computed once.
/// </remarks>
public static class RunTag
{
    /// <summary>Bobcat's own variable, honoured by its publishers with no configuration.</summary>
    public const string Variable = "BOBCAT_RUN_TAG";

    public static string For(string plan, string nodeId) => $"{plan}/{nodeId}";

    /// <summary>One declared step of a test-run gate (stoat#99): <c>{plan}/{node}/{step}</c>. A run under
    /// it proves that step only, never the whole gate (whose tag it does not match exactly), and never a
    /// slice (<see cref="Matches"/> is exact too).</summary>
    public static string ForStep(string plan, string nodeId, string stepId) => $"{plan}/{nodeId}/{stepId}";

    /// <summary>The run speaks for this node: its own tag, or one of its steps' tags.</summary>
    public static bool IsForNode(string? tag, string plan, string nodeId)
        => tag is not null
           && (string.Equals(tag, For(plan, nodeId), StringComparison.Ordinal)
               || tag.StartsWith(For(plan, nodeId) + "/", StringComparison.Ordinal));

    /// <summary>
    /// Does this run's tag name that node? The canonical form <c>{plan}/{node}</c>, plus the bare
    /// node id — because an agent that sets the variable itself reaches for the node id first.
    /// </summary>
    /// <remarks>
    /// An agent's own spec run inherits a <c>BOBCAT_RUN_TAG</c> it was started with — but only if the agent
    /// leaves it alone, and observed agents do not. A first
    /// real chapter run produced five tag shapes across ten slices: the canonical one, bare node
    /// ids, a truncated node id (<c>propose-foster-handover</c> for
    /// <c>propose-foster-handover-appointment</c>), and one with a timestamp appended
    /// (<c>propose-home-check-1788801326</c>). Every non-canonical one made a slice's genuinely
    /// passing run invisible to its own gate, so the agent finished the work and the slice ran to
    /// give-up.
    ///
    /// Matching stops at the bare node id on purpose. Fuzzy matching is the dangerous direction
    /// here: a tag attributed to the WRONG node marks a slice done off another slice's run, which
    /// is the exact failure this whole mechanism exists to prevent, and these ids share long
    /// prefixes (<c>reschedule-appointment</c> / <c>request-reschedule</c>,
    /// <c>propose-*-appointment</c>). An unrecognized tag stays ignored — losing evidence is
    /// recoverable, inventing it is not — and the prompt now tells agents not to set the variable
    /// at all, which is the actual fix.
    /// </remarks>
    public static bool Matches(string? tag, string plan, string nodeId)
        => tag is not null
           && (string.Equals(tag, For(plan, nodeId), StringComparison.Ordinal)
               || string.Equals(tag, nodeId, StringComparison.Ordinal));
}
