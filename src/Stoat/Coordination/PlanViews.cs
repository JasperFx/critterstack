namespace Stoat.Coordination;

/// <summary>
/// The JSON shapes for plans on the read side, shared by the HTTP API and the MCP tools so an
/// agent and the dashboard see the same plan the same way. Enum values are the
/// <see cref="PlanWire"/> strings — one vocabulary across YAML, HTTP, and MCP.
/// </summary>
public record PlanSummary(
    string Slug,
    string Title,
    string Color,
    string Source,
    string? SourcePath,
    bool Valid,
    int Nodes,
    IReadOnlyList<string> Errors,
    DateTimeOffset LoadedAt);

public record PlanNodeView(
    string Id,
    string Kind,
    string Title,
    string? Repo,
    int? Issue,
    int? Pr,
    string? Merge,
    string? Package,
    string? Feed,
    string? Bump,
    string? Version,
    string? Slice,
    string? Pattern,
    string? Domain,
    IReadOnlyList<string>? Specs,
    IReadOnlyList<string> DependsOn,
    // The consume node's pin file (stoat#12); null for every other kind and for the default.
    string? Manifest = null,
    // A test-run gate's declared steps (stoat#99); null when it declares none.
    IReadOnlyList<GateStep>? Steps = null,
    // The author's instructions for the node, markdown (stoat#123); null when there are none.
    string? Brief = null,
    // When a done gate is checked again (stoat#124): on-branch-change, or null.
    string? Reverify = null,
    // The plan's shared resources this node holds while it runs (stoat#101); null for none.
    IReadOnlyList<string>? Uses = null,
    // Where its agent runs, as the plan declares it (stoat#140): cloud, or null.
    string? Agent = null,
    // A consume node's own branch to read its pin from (stoat#156); null when it defers to its repo's or the default.
    string? Branch = null,
    // The model its worker asks for (stoat#178); null for the run's, the plan's or the launcher's default.
    string? Model = null,
    // The skills its work uses (stoat#185); null when it names none and takes the plan's or its kind's.
    IReadOnlyList<string>? Skills = null,
    // person when the node is kept for a person (stoat#199); null otherwise.
    string? Assignee = null,
    // The real publish a local publish rehearses (stoat#220); null otherwise.
    string? Rehearses = null,
    // machine when the node runs alone on the machine (stoat#221); null otherwise.
    string? Exclusive = null,
    // The node that moves a consume's pin (stoat#226); null otherwise.
    string? BumpedBy = null);

public record PlanDetail(
    string Slug,
    string Title,
    string? Anchor,
    string Color,
    string Source,
    string? SourcePath,
    bool Valid,
    IReadOnlyList<string> Errors,
    DateTimeOffset LoadedAt,
    IReadOnlyDictionary<string, string>? Repos,
    IReadOnlyList<PlanNodeView>? Nodes,
    IReadOnlyList<string>? DependencyOrder,
    // The integration branch run-plan lands finished nodes on (stoat#100); null for none.
    string? Branch = null,
    // What a write found wrong with a gate step it kept (stoat#122): warnings, never refusals. Null on a read.
    IReadOnlyList<string>? Warnings = null,
    // The plan's shared resources and their capacities (stoat#101); null for none.
    IReadOnlyDictionary<string, int>? Resources = null,
    // The branch each repository's pins are read from, by "org/name" (stoat#156); null when every repo reads its default.
    IReadOnlyDictionary<string, string>? RepoBranches = null,
    // The model the plan's workers ask for (stoat#178); null for the run's or the launcher's default.
    string? Model = null,
    // The user skills a lean worker gets (stoat#178); null for none beyond what the runner's prompt names.
    IReadOnlyList<string>? Skills = null);

public static class PlanViews
{
    public static PlanSummary Summarize(RegisteredPlan plan)
        => new(
            plan.Slug,
            plan.Document?.Title ?? plan.Slug,
            plan.Document?.Color ?? PlanColors.Fallback(plan.Slug),
            sourceName(plan.Source),
            plan.SourcePath,
            plan.IsValid,
            plan.Document?.Nodes.Count ?? 0,
            plan.Errors,
            plan.LoadedAt);

    public static PlanDetail Detail(RegisteredPlan plan)
        => new(
            plan.Slug,
            plan.Document?.Title ?? plan.Slug,
            plan.Document?.Anchor,
            plan.Document?.Color ?? PlanColors.Fallback(plan.Slug),
            sourceName(plan.Source),
            plan.SourcePath,
            plan.IsValid,
            plan.Errors,
            plan.LoadedAt,
            plan.Document?.Repos,
            plan.Document?.Nodes.Select(node).ToArray(),
            plan.Document?.InDependencyOrder.Select(x => x.Id).ToArray(),
            plan.Document?.Branch,
            Resources: plan.Document?.Resources is { Count: > 0 } resources ? resources : null,
            RepoBranches: plan.Document?.RepoBranches is { Count: > 0 } branches ? branches : null,
            Model: plan.Document?.Model,
            Skills: plan.Document?.Skills is { Count: > 0 } skills ? skills : null);

    private static PlanNodeView node(PlanNode x)
        => new(
            x.Id,
            PlanWire.ToWire(x.Kind),
            x.Title,
            x.Repo,
            x.Issue,
            x.PullRequest,
            x.Merge is { } merge ? PlanWire.ToWire(merge) : null,
            x.Package,
            x.Feed,
            x.Bump is { } bump ? PlanWire.ToWire(bump) : null,
            x.Version,
            x.Slice,
            x.Pattern is { } pattern ? PlanWire.ToWire(pattern) : null,
            x.Domain,
            x.Specs.Count > 0 ? x.Specs : null,
            x.DependsOn,
            x.Manifest,
            x.Steps.Count > 0 ? x.Steps : null,
            x.Brief,
            x.Reverify,
            x.Uses.Count > 0 ? x.Uses : null,
            x.Agent,
            x.Branch,
            x.Model,
            x.Skills.Count > 0 ? x.Skills : null,
            x.Assignee,
            x.Rehearses,
            x.Exclusive,
            x.BumpedBy);

    private static string sourceName(PlanSource source)
        => source == PlanSource.File ? "file" : "store";
}
