namespace Stoat.Coordination.Plans;

/// <summary>
/// Which skills a node's work uses (stoat#185), the one place that is decided: the node's own, else the plan's, else a default
/// for its kind. <see cref="PlanStatus"/> stamps the answer on <see cref="NodeStatusView.Skills"/>, so <c>claim_node</c>,
/// <c>next_ready_nodes</c>, <c>get_node</c> and the runner all read one answer. A worker is TOLD, never forced: Claude Code can force
/// only one skill per launch, and only by giving up the prompt to it.
/// </summary>
public static class WorkerSkills
{
    public const string CodeFromSpecs = "critterstack-sdd-code-from-specs";

    /// <summary>What a kind of work uses when nobody said. Kept small on purpose: the prompt is thin, and the pack's taxonomy is the
    /// pack's. A slice is the one kind Stoat itself knows the method for.</summary>
    public static IReadOnlyList<string> DefaultFor(PlanNodeKind kind) => kind == PlanNodeKind.Slice ? [CodeFromSpecs] : [];

    public static IReadOnlyList<string> For(PlanNode node, IReadOnlyList<string> planSkills)
    {
        if (!CloudAgent.Takes(node.Kind)) return [];
        if (node.Skills.Count > 0) return node.Skills;
        return planSkills.Count > 0 ? planSkills : DefaultFor(node.Kind);
    }

    /// <summary>Which of a node's skills a session can load. A <c>plugin:skill</c> name can't be looked for on disk, so it is named
    /// and left to the tool. Pure: the caller says what is installed.</summary>
    public static (IReadOnlyList<string> Named, IReadOnlyList<string> Missing) Installed(IReadOnlyList<string> skills, Func<string, bool> installed)
    {
        var missing = skills.Where(x => !x.Contains(':') && !installed(x)).ToList();
        return (skills.Except(missing, StringComparer.Ordinal).ToList(), missing);
    }

    /// <summary>The prompt's sentence, or empty for a node that uses none.</summary>
    public static string Instruction(IReadOnlyList<string> skills)
        => skills.Count == 0 ? ""
            : skills.Count == 1 ? $"Load the {skills[0]} skill before you start, and follow it."
            : $"Load these skills before you start, and follow them: {string.Join(", ", skills)}.";
}
