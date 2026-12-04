using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Gates;

namespace CritterStack.Coordination.Plans;

/// <summary>
/// One Bobcat run tagged for a node, as the node's view lists it beside its claim, steps and reports (critterstack#16).
/// </summary>
/// <param name="Tag">The run's <c>BOBCAT_RUN_TAG</c>: <c>{plan}/{node}</c>, a step's <c>{plan}/{node}/{step}</c>, a unit under either,
/// or a run tag the holder declared on one of its claim's steps.</param>
/// <param name="Step">The gate step or claim step the tag names, or null for the node's own tag.</param>
/// <param name="Unit">What follows the node's or the step's tag: a Bobcat <c>Gate</c>'s <c>{project}.{framework}</c>, or a step nobody
/// declared. Null for a run under the node's or a step's own tag.</param>
/// <param name="State"><c>running</c>, <c>passed</c>, <c>failed</c> or <c>orphaned</c> (its publisher stopped without finishing).</param>
/// <param name="Progress">How far a run still in flight has got, from the run console's memory: never stored.</param>
/// <param name="Href">The run on the composed console, on this origin.</param>
/// <param name="Session">The agent session that started the run (bobcat#389), whose page the run links back to (critterstack#17).</param>
public record NodeRunView(
    Guid RunId, string Tag, string? Step, string? Unit, string Suite, string State, int? ExitCode, DateTimeOffset? StartedAt,
    int? Total, int Finished, int? Passed, int? Failed, int? AcceptanceFailing, LiveRunProgress? Progress, string Href,
    string? Session = null);

/// <summary>
/// Which of the runs the console holds speak for one node, and where each stands: the node's own tag, a declared gate step's tag,
/// a unit under either, and a run tag the holder put on one of its claim's steps. Pure over the snapshot; reads nothing that decides a
/// status (the gate's verdict is <see cref="GateEvidence"/>'s), and starts nothing.
/// </summary>
public static class NodeRuns
{
    /// <summary>The most a node's view lists, newest first; the run board has the rest.</summary>
    public const int Limit = 25;

    /// <summary>The run on the composed console's page.</summary>
    public static string Href(Guid runId) => $"/runs/{runId}";

    public static IReadOnlyList<NodeRunView> For(string plan, PlanNode node, NodeClaim? claim, BobcatStatusCache runs, LiveRunCache live)
    {
        var tags = TagsOf(plan, node, claim);
        return runs.All()
            .Select(run => (run, at: tags.Attribute(run.Tag)))
            .Where(x => x.at is not null)
            .Take(Limit)
            .Select(x => View(x.run, x.at!.Value.Step, x.at!.Value.Unit, live))
            .ToList();
    }

    /// <summary>A run as a node lists it. The live count is the console's, for a run still in flight.</summary>
    public static NodeRunView View(BobcatRun run, string? step, string? unit, LiveRunCache live)
        => new(run.RunId, run.Tag ?? "", step, unit, run.Suite, StateOf(run), run.ExitCode, run.StartedAt,
            run.TotalScenarios, run.ScenariosFinished, run.Passed, run.Failed, run.AcceptanceFailing,
            run.Finished || run.Orphaned ? null : live.For(run.RunId), Href(run.RunId), run.Session);

    /// <summary><c>running</c>, <c>passed</c>, <c>failed</c>, <c>orphaned</c> or <c>empty</c> (no tests ran): <see cref="RunVerdicts"/>.</summary>
    public static string StateOf(BobcatRun run) => RunVerdicts.Of(run);

    /// <summary>Every tag that speaks for the node, with the step each names.</summary>
    public static NodeRunTags TagsOf(string plan, PlanNode node, NodeClaim? claim)
    {
        var steps = new List<(string Tag, string Step)>();
        foreach (var step in node.Steps) steps.Add((RunTag.ForStep(plan, node.Id, step.Id), step.Id));
        foreach (var step in claim?.Steps ?? [])
        {
            steps.Add((RunTag.ForStep(plan, node.Id, step.Id), step.Id));
            if (step.RunTag is { Length: > 0 } declared) steps.Add((declared, step.Id));
        }

        return new NodeRunTags(RunTag.For(plan, node.Id), steps.DistinctBy(x => x.Tag).ToList());
    }
}

/// <summary>The node's own tag and its steps' tags: which step, and which unit under it, a run's tag names.</summary>
public sealed record NodeRunTags(string Node, IReadOnlyList<(string Tag, string Step)> Steps)
{
    /// <summary>The step and unit a run under one of these tags speaks for; null for a run that is not the node's.</summary>
    public (string? Step, string? Unit)? Attribute(string? tag)
    {
        if (tag is null) return null;

        // The longest step tag first: a declared run tag may sit under the node's own.
        foreach (var (stepTag, step) in Steps.OrderByDescending(x => x.Tag.Length))
        {
            if (tag == stepTag) return (step, null);
            if (tag.StartsWith(stepTag + "/", StringComparison.Ordinal)) return (step, tag[(stepTag.Length + 1)..]);
        }

        if (tag == Node) return (null, null);
        if (tag.StartsWith(Node + "/", StringComparison.Ordinal)) return (null, tag[(Node.Length + 1)..]);
        return null;
    }
}
