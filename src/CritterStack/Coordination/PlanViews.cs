using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination;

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
    // The consume node's pin file; null for every other kind and for the default.
    string? Manifest = null,
    // A test-run gate's declared steps; null when it declares none.
    IReadOnlyList<GateStep>? Steps = null,
    // The author's instructions for the node, markdown; null when there are none.
    string? Brief = null,
    // When a done gate is checked again: on-branch-change, or null.
    string? Reverify = null,
    // The plan's shared resources this node holds while it runs; null for none.
    IReadOnlyList<string>? Uses = null,
    // A consume node's own branch to read its pin from; null when it defers to its repo's or the default.
    string? Branch = null,
    // person when the node is kept for a person; null otherwise.
    string? Assignee = null,
    // The real publish a local publish rehearses; null otherwise.
    string? Rehearses = null,
    // machine when the node runs alone on the machine; null otherwise.
    string? Exclusive = null,
    // The node that moves a consume's pin; null otherwise.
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
    // The plan's integration branch; null for none.
    string? Branch = null,
    // What a write found wrong with a gate step it kept: warnings, never refusals. Null on a read.
    IReadOnlyList<string>? Warnings = null,
    // The plan's shared resources and their capacities; null for none.
    IReadOnlyDictionary<string, int>? Resources = null,
    // The branch each repository's pins are read from, by "org/name"; null when every repo reads its default.
    IReadOnlyDictionary<string, string>? RepoBranches = null,
    // How many events a write recorded (0: nothing changed); null on a read.
    int? EventsRecorded = null);

/// <summary>
/// A plan's header without its nodes: what a plan-editing MCP tool answers with (critterstack#75), so an edit to a
/// 70-node plan does not hand the agent 125 KB back. <see cref="Version"/> is the stream's, a cheap "did anything move".
/// </summary>
public record PlanHeaderView(
    string Slug,
    string Title,
    int Version,
    string Color,
    string? Anchor,
    string? Branch,
    int Nodes,
    IReadOnlyDictionary<string, string>? Repos,
    IReadOnlyDictionary<string, string>? RepoBranches,
    IReadOnlyDictionary<string, int>? Resources);

public static class PlanViews
{
    /// <summary>The plan's header, nodes counted rather than listed.</summary>
    public static PlanHeaderView Header(PlanRecord plan)
        => new(
            plan.Slug,
            plan.Title,
            plan.Version,
            plan.EffectiveColor,
            plan.Anchor,
            plan.Branch,
            plan.Nodes.Count,
            plan.Repos.Count > 0 ? plan.Repos : null,
            plan.RepoBranches.Count > 0 ? plan.RepoBranches : null,
            plan.Resources.Count > 0 ? plan.Resources : null);

    /// <summary>One node's definition, the shape <see cref="Detail"/> lists.</summary>
    public static PlanNodeView Node(PlanNode node) => PlanViews.node(node);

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
            RepoBranches: plan.Document?.RepoBranches is { Count: > 0 } branches ? branches : null);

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
            x.Branch,
            x.Assignee,
            x.Rehearses,
            x.Exclusive,
            x.BumpedBy);

    private static string sourceName(PlanSource source)
        => source == PlanSource.File ? "file" : "store";
}
