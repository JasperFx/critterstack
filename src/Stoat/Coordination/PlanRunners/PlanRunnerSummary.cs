namespace Stoat.Coordination.PlanRunners;

/// <summary>
/// A plan's runner as its status carries it (stoat#176): whether one is attached, whether it is paused (by whom, when), and
/// how many of its slots are in use. Memory only, read from <see cref="PlanRunnerRegistry"/> once per load like the resource
/// waits, so <c>GET /api/plans/{slug}/status</c>, <c>plan_status</c> and <c>next_ready_nodes</c> say what the runner panel says.
/// </summary>
/// <param name="State"><c>none</c> when no runner is registered for the plan; otherwise what the runner reported
/// (<c>running</c>, <c>paused</c>, <c>waiting</c>, <c>limited</c>, <c>stopping</c>, <c>stopped</c>), or <c>gone</c> /
/// <c>disconnected</c> once its stream is closed (stoat#112).</param>
/// <param name="Paused">Who paused it and when, while it is paused.</param>
/// <param name="Parallel">Its <c>--parallel</c>; null from a runner that predates stoat#176.</param>
/// <param name="SlotsInUse">The nodes it has an agent (or a verification) on right now.</param>
/// <param name="Holds">Nodes it will not launch whatever their readiness, and why: one it gave up on, one whose agent asked
/// a person and waits for an answer.</param>
public record PlanRunnerSummary(
    string State, string? RunnerId = null, string? Host = null, string? Repository = null, PlanRunnerPause? Paused = null,
    int? Parallel = null, int SlotsInUse = 0, string? Detail = null, IReadOnlyDictionary<string, string>? Holds = null)
{
    public const string NoneState = "none";

    public static PlanRunnerSummary None { get; } = new(NoneState);

    /// <summary>A runner that is there to launch anything: registered, and neither gone nor disconnected.</summary>
    public bool Attached => State is not (NoneState or "gone" or "disconnected" or "stopped");

    public static PlanRunnerSummary From(PlanRunnerView view) => new(
        view.State, view.RunnerId, view.Host, view.Repository, view.Paused, view.Parallel, view.Running.Count, view.Detail,
        view.Callouts
            .Where(x => x.Node is not null && (x.Kind == "give-up" || x is { Kind: "question", Asked: true }))
            .GroupBy(x => x.Node!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Kind == "give-up"
                ? $"the runner gave up on it: {g.First().Detail}"
                : "its agent asked a person, and the runner holds it until someone answers or dismisses the question",
                StringComparer.Ordinal));
}

/// <summary>The plans' runners, once per load (stoat#176). Empty without a registry: every plan reads as having none.</summary>
public sealed class PlanRunnerStateCache
{
    private readonly IReadOnlyDictionary<string, PlanRunnerSummary> _byPlan;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<PlanRunnerView>> _all;

    public PlanRunnerStateCache(IReadOnlyDictionary<string, PlanRunnerView>? byPlan = null,
        IReadOnlyDictionary<string, IReadOnlyList<PlanRunnerView>>? all = null)
    {
        _all = all ?? new Dictionary<string, IReadOnlyList<PlanRunnerView>>();
        _byPlan = (byPlan ?? new Dictionary<string, PlanRunnerView>())
            .ToDictionary(x => x.Key, x => PlanRunnerSummary.From(x.Value), StringComparer.Ordinal);
    }

    public PlanRunnerSummary For(string plan) => _byPlan.GetValueOrDefault(plan) ?? PlanRunnerSummary.None;

    /// <summary>Every runner of a plan (stoat#198), connected first.</summary>
    public IReadOnlyList<PlanRunnerView> All(string plan) => _all.GetValueOrDefault(plan) ?? [];

    /// <summary>The runner a node's launch reads (stoat#198): the one in its repository when there is one. A plan across five repositories
    /// has five runners, and reading the plan's one told a Polecat node to start a runner while a Polecat runner was up.</summary>
    public PlanRunnerSummary For(string plan, string? repository)
        => repository is not null && All(plan).FirstOrDefault(x => x.Connected && string.Equals(x.Repository, repository, StringComparison.OrdinalIgnoreCase)) is { } here
            ? PlanRunnerSummary.From(here)
            : For(plan);
}
