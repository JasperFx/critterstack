using System.Text.Json.Serialization;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Progress;

/// <summary>How many leaf steps are in each state: "6 of 19 done, 12 queued".</summary>
public record ProgressCounts(int Total, int Done, int Running, int Failed, int Skipped, int Queued);

/// <summary>A linked step's Bobcat run, from the run console's memory: the latest run under its tag.</summary>
public record ProgressRunView(Guid RunId, string Verdict, int Done, int? Total, string Url);

/// <summary>One step as the contract reads it (version 1). A field with no value is left out.</summary>
public record ProgressStepView(
    string Id,
    string Title,
    string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Done,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Total,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExitCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RunTag,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProgressRunView? Run,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? StartedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? FinishedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProgressStepView>? Steps);

/// <summary>One progress as the contract reads it (version 1): <c>GET /api/progress/{id}</c>, and each item of the list.</summary>
public record ProgressView(
    int V,
    string Id,
    string Name,
    string State,
    string? Session,
    string? Plan,
    string? Node,
    string? Repository,
    string? By,
    DateTimeOffset StartedAt,
    DateTimeOffset ReportedAt,
    DateTimeOffset? FinishedAt,
    string? Message,
    int? ExitCode,
    bool Stalled,
    ProgressCounts Counts,
    IReadOnlyList<string> Current,
    IReadOnlyList<ProgressStepView> Steps,
    IReadOnlyList<ProgressLine> Lines);

/// <summary>
/// A progress as it is read (critterstack#51), pure over its snapshot and the run console's memory: each step nested under its parent,
/// a step with children taking its state from them unless reported itself, a linked step following its Bobcat run while nothing is
/// reported for it, and the leaf counts. Describes; decides nothing.
/// </summary>
public static class ProgressViews
{
    /// <summary>The contract version every answer carries.</summary>
    public const int ContractVersion = 1;

    /// <summary>How long a running progress may report nothing before it reads stalled: a label, never acted on.</summary>
    public static readonly TimeSpan DefaultStalledAfter = TimeSpan.FromMinutes(30);

    public static ProgressView For(ProgressRecord record, BobcatStatusCache? runs, LiveRunCache? live, DateTimeOffset now, TimeSpan? stalledAfter = null)
    {
        var children = record.Steps.ToLookup(x => x.Parent);
        var steps = nest(null, children, runs, live);
        var leaves = flatten(steps).Where(x => x.Steps is null).ToList();

        var counts = new ProgressCounts(
            leaves.Count,
            leaves.Count(x => x.State == ProgressStates.Done),
            leaves.Count(x => x.State == ProgressStates.Running),
            leaves.Count(x => x.State == ProgressStates.Failed),
            leaves.Count(x => x.State == ProgressStates.Skipped),
            leaves.Count(x => x.State == ProgressStates.Queued));

        var runInFlight = leaves.Any(x => x.Run is { Verdict: "running" });
        var stalled = !record.IsFinished && !runInFlight && now - record.ReportedAt > (stalledAfter ?? DefaultStalledAfter);

        return new ProgressView(ContractVersion, record.ProgressId, record.Name, record.State, record.Session, record.Plan, record.Node,
            record.Repository, record.By, record.StartedAt, record.ReportedAt, record.FinishedAt, record.Message, record.ExitCode, stalled,
            counts, leaves.Where(x => x.State == ProgressStates.Running).Select(x => x.Id).ToList(), steps, record.Lines);
    }

    /// <summary>"PushGate 6/19 · EventStoreExplorerTests 37/120": the line a page shows for a running progress.</summary>
    public static string Summary(ProgressView view)
    {
        var line = $"{view.Name} {view.Counts.Done + view.Counts.Skipped}/{view.Counts.Total}";
        var current = view.Current.Count > 0 ? find(view.Steps, view.Current[0]) : null;
        if (current is null) return line;
        var inner = current.Total is { } total ? $" {current.Done ?? 0}/{total}" : current.Done is { } done ? $" {done}" : "";
        return $"{line} · {current.Title}{inner}";
    }

    private static ProgressStepView? find(IReadOnlyList<ProgressStepView>? steps, string id)
    {
        foreach (var step in steps ?? [])
        {
            if (step.Id == id) return step;
            if (find(step.Steps, id) is { } found) return found;
        }

        return null;
    }

    private static IReadOnlyList<ProgressStepView> nest(string? parent, ILookup<string?, ProgressStep> children, BobcatStatusCache? runs, LiveRunCache? live)
        => children[parent].Select(step =>
        {
            var nested = children.Contains(step.Id) ? nest(step.Id, children, runs, live) : null;
            var run = step.RunTag is { } tag ? runOf(tag, runs, live) : null;

            var state = step.StateReported || (nested is null && run is null)
                ? step.State
                : nested is not null ? derived(nested) : stateOf(run!);
            var done = step.Done ?? (step.StateReported ? null : run?.Done);
            var total = step.Total ?? (step.StateReported ? null : run?.Total);

            return new ProgressStepView(step.Id, step.Title, state, done, total, step.Unit ?? (run is not null && step.Done is null ? "tests" : null),
                step.Note, step.ExitCode, step.RunTag, run, step.StartedAt, step.FinishedAt, nested);
        }).ToList();

    /// <summary>A parent's state from its children: failed when any failed, done when every one is done or skipped, running when some moved.</summary>
    private static string derived(IReadOnlyList<ProgressStepView> children)
    {
        if (children.Any(x => x.State == ProgressStates.Failed)) return ProgressStates.Failed;
        if (children.All(x => x.State is ProgressStates.Done or ProgressStates.Skipped)) return ProgressStates.Done;
        return children.Any(x => x.State != ProgressStates.Queued) ? ProgressStates.Running : ProgressStates.Queued;
    }

    private static string stateOf(ProgressRunView run) => run.Verdict switch
    {
        "running" => ProgressStates.Running,
        "passed" => ProgressStates.Done,
        _ => ProgressStates.Failed
    };

    private static ProgressRunView? runOf(string tag, BobcatStatusCache? runs, LiveRunCache? live)
    {
        if (runs?.LatestFor(tag) is not { } run) return null;
        var verdict = NodeRuns.StateOf(run);
        var progress = verdict == "running" ? live?.For(run.RunId) : null;
        return new ProgressRunView(run.RunId, verdict, progress?.Done ?? run.ScenariosFinished, progress?.Total ?? run.TotalScenarios,
            NodeRuns.Href(run.RunId));
    }

    private static IEnumerable<ProgressStepView> flatten(IReadOnlyList<ProgressStepView>? steps)
        => (steps ?? []).SelectMany(x => flatten(x.Steps).Prepend(x));
}
