using Bobcat.Ui.Runs;

namespace CritterStack.Coordination.Runs;

/// <summary>
/// The scenario outcome vocabulary Bobcat publishes, read in one place: what counts as green, what
/// counts as a failure, and how a data-driven specification's rows fold into one verdict for the
/// method they belong to.
/// </summary>
/// <remarks>
/// <para>
/// <c>AcceptanceFailing</c> (bobcat#545) is neither green nor a failure. It is an
/// Acceptance spec that is not passing yet: recorded in full, not failing the build. A run whose only
/// non-passing scenarios carry it exits 0, and every gate reading the run's exit code reads it green.
/// It is not green for a slice, though: a slice whose spec is not yet passing is not built yet.
/// </para>
/// <para>
/// Rows (bobcat#569) are each their own specification, with their own identity, and name
/// the method's identity in <c>ParentSpecId</c>. The Event Model binds the method, so anything that
/// joins on an identity reads the parent as satisfied when every row passed and failed when any row
/// failed. Rows are grouped by that field, never by parsing an identity.
/// </para>
/// </remarks>
public static class SpecOutcomes
{
    public const string CleanPass = "CleanPass";
    public const string PassOnRetry = "PassOnRetry";
    public const string Failed = "Failed";
    public const string Aborted = "Aborted";
    public const string AcceptanceFailing = "AcceptanceFailing";

    /// <summary>The scenario proved its behaviour. A pass on retry counts, and is never collapsed into a clean pass.</summary>
    public static bool IsGreen(string? outcome) => outcome is CleanPass or PassOnRetry;

    /// <summary>A red scenario: it failed or aborted. An Acceptance spec not yet passing is not one.</summary>
    public static bool IsFailure(string? outcome) => outcome is Failed or Aborted;

    /// <summary>An Acceptance spec that is not passing yet (bobcat#545).</summary>
    public static bool IsAcceptanceFailing(string? outcome) => outcome == AcceptanceFailing;

    /// <summary>
    /// One verdict for a parent from its rows' outcomes, or null while any row is still running (or
    /// there are none). Worst first: any failed or aborted row makes the parent <c>Failed</c> (or
    /// <c>Aborted</c> when that is all that went wrong); then any not-yet-passing Acceptance row; then
    /// any other word the vocabulary does not know, verbatim; then a pass on retry; else a clean pass.
    /// </summary>
    public static string? Fold(IEnumerable<string?> rows)
    {
        var outcomes = rows.ToList();
        if (outcomes.Count == 0 || outcomes.Any(x => x is null)) return null;

        if (outcomes.Contains(Failed)) return Failed;
        if (outcomes.Contains(Aborted)) return Aborted;
        if (outcomes.Contains(AcceptanceFailing)) return AcceptanceFailing;
        if (outcomes.FirstOrDefault(x => !IsGreen(x)) is { } unknown) return unknown;
        return outcomes.Contains(PassOnRetry) ? PassOnRetry : CleanPass;
    }

    /// <summary>
    /// Acceptance specs not yet passing: the publisher's own count when its <c>run_finished</c> carried one, else the
    /// scenarios the console saw (a supervisor's <c>run_finished</c> carries no count, while its workers' scenarios do).
    /// Null when neither says anything, so an older run does not read as "0 acceptance failing".
    /// </summary>
    /// <remarks>Read from <see cref="RunProjection.Outcomes"/>, which a settled run keeps (critterstack#60).</remarks>
    public static int? AcceptanceFailingCount(RunProjection run)
        => run.AcceptanceFailing ?? (run.Outcomes.Counts.AcceptanceFailing is var seen and > 0 ? seen : null);

    /// <summary>
    /// A run's specification verdicts, grouped as <see cref="Group"/> groups scenarios: a row under its <c>ParentSpecId</c>, any
    /// other under its own uid, in uid order. Read from <see cref="RunProjection.Outcomes"/>, so a settled run reads exactly as a
    /// live one (critterstack#60). Forwarded tests have no row there: they are not specifications.
    /// </summary>
    public static IReadOnlyList<OutcomeGroup> GroupOutcomes(IEnumerable<ScenarioOutcome> specifications)
        => specifications
            .GroupBy(s => s.ParentSpecId ?? s.Uid, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var rows = g.Where(s => s.ParentSpecId is not null).OrderBy(s => s.Uid, StringComparer.Ordinal).ToList();
                var self = g.Where(s => s.ParentSpecId is null).Select(s => (ScenarioOutcome?)s).FirstOrDefault();
                return new OutcomeGroup(g.Key, self, rows);
            })
            .ToList();

    /// <summary>
    /// A run's scenarios grouped by the specification they belong to: a row under its
    /// <c>ParentSpecId</c>, any other scenario under its own uid. In uid order, rows in uid order
    /// within their parent.
    /// </summary>
    public static IReadOnlyList<SpecGroup> Group(IEnumerable<ScenarioProjection> scenarios)
        => scenarios
            .GroupBy(s => s.ParentSpecId ?? s.Uid, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var rows = g.Where(s => s.ParentSpecId is not null).OrderBy(s => s.Uid, StringComparer.Ordinal).ToList();
                var self = g.FirstOrDefault(s => s.ParentSpecId is null);
                return new SpecGroup(g.Key, self, rows);
            })
            .ToList();
}

/// <summary>One specification's verdicts in a run, from <see cref="RunProjection.Outcomes"/>: <see cref="SpecGroup"/>'s shape over the
/// compact rows a settled run keeps.</summary>
public sealed record OutcomeGroup(string Identity, ScenarioOutcome? Self, IReadOnlyList<ScenarioOutcome> Rows)
{
    public bool HasRows => Rows.Count > 0;

    public string? Outcome => HasRows ? SpecOutcomes.Fold(Rows.Select(r => r.Outcome)) : Self?.Outcome;
}

/// <summary>
/// One specification in a run: the scenario published under its identity (<see cref="Self"/>, null for
/// a theory whose only results are rows) and the rows published under it.
/// </summary>
public sealed record SpecGroup(string Identity, ScenarioProjection? Self, IReadOnlyList<ScenarioProjection> Rows)
{
    /// <summary>Whether this specification ran as rows.</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>The verdict: the rows folded when there are any, else the scenario's own.</summary>
    public string? Outcome => HasRows ? SpecOutcomes.Fold(Rows.Select(r => r.Outcome)) : Self?.Outcome;
}
