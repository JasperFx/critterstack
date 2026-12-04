namespace CritterStack.Coordination.Claims;

/// <summary>
/// One step the holder declared on its claim, with the holder's word (<see cref="State"/>) kept apart from anything
/// observed (<see cref="Evidence"/>). The two are different claims, and a person reading them needs to be able to tell them apart.
/// </summary>
/// <param name="Stalled">Reported running and not updated for <see cref="ClaimStepViews.StepStallAfter"/>.</param>
public record ClaimStepView(
    string Id,
    string Title,
    string State,
    string? Note,
    int? ExitCode,
    string? Gate,
    StepEvidenceView? Evidence,
    DateTimeOffset? StartedAt,
    DateTimeOffset? UpdatedAt,
    bool Stalled);

/// <summary>
/// What an observable source says about a step: the latest run carrying its <c>runTag</c>. <c>Verdict</c> is passed / failed /
/// running / none (no run carries the tag yet).
/// </summary>
public record StepEvidenceView(string Source, string Tag, string Verdict, Guid? RunId);

/// <summary>A claim's declared steps as the repository lanes show them. Pure.</summary>
public static class ClaimStepViews
{
    /// <summary>A step reported running and untouched for a claim's default lease: an agent that has been on one step for as long as
    /// it would take its whole claim to lapse is not working that step.</summary>
    public static readonly TimeSpan StepStallAfter = NodeClaim.DefaultLease;

    /// <summary>The claim's steps, or null when it declared none.</summary>
    public static IReadOnlyList<ClaimStepView>? For(NodeClaim claim, ObservationStores stores, DateTimeOffset now)
        => claim.Steps.Count == 0 ? null : claim.Steps.Select(step => view(step, stores, now)).ToList();

    private static ClaimStepView view(ClaimStep step, ObservationStores stores, DateTimeOffset now)
    {
        StepEvidenceView? evidence = null;
        if (step.RunTag is { Length: > 0 } tag)
        {
            var run = stores.Runs.LatestFor(tag);
            evidence = new StepEvidenceView("run", tag, run is null ? "none" : verdictOf(run), run?.RunId);
        }

        var stalled = step.State == ClaimStepStates.Running
                      && step.UpdatedAt is { } updated && now - updated > StepStallAfter;

        return new ClaimStepView(step.Id, step.Title, step.State, step.Note, step.ExitCode, step.Gate, evidence,
            step.StartedAt, step.UpdatedAt, stalled);
    }

    /// <summary>A run's verdict in the step vocabulary. An orphaned run proved nothing, so it failed; one that ran no tests is
    /// <c>empty</c>, never passed (<see cref="Bobcat.RunVerdicts"/>).</summary>
    private static string verdictOf(Bobcat.BobcatRun run)
        => run.Orphaned ? "failed" : Bobcat.RunVerdicts.Of(run);
}
