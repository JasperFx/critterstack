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

/// <summary>Why a ready node is not being launched, or when it will be (stoat#176).</summary>
/// <param name="Reason">One of <see cref="LaunchReasons"/>: what the card badges and an agent switches on.</param>
/// <param name="Detail">The sentence: "runner paused by stoat-ui at 2026-10-26 14:12Z — no new claims; resume it on the plan page".</param>
public record NodeLaunch(string Reason, string Detail);

public static class LaunchReasons
{
    /// <summary>The runner is paused by a person; nothing new is launched until it is resumed.</summary>
    public const string Paused = "paused";

    /// <summary>No runner is attached that could launch it: none registered, it is gone, or it works another checkout.</summary>
    public const string NoRunner = "no-runner";

    /// <summary>The runner is stopping (a stop file, a limit it hit): it claims nothing new.</summary>
    public const string Stopping = "stopping";

    /// <summary>The account's usage limit: nothing is launched until it resets.</summary>
    public const string Limited = "limited";

    /// <summary>Every slot (<c>--parallel</c>) has an agent on it.</summary>
    public const string Slot = "waiting-for-slot";

    /// <summary>A session limit for its repository or the machine is full, or holding at zero (stoat#197).</summary>
    public const string SessionLimit = "session-limit";

    /// <summary>An exclusive node elsewhere keeps the machine to itself (stoat#221): nothing else is claimed until it has run.</summary>
    public const string Exclusive = "exclusive";

    /// <summary>An exclusive node waiting for the machine to drain (stoat#221): it starts once nothing else is running.</summary>
    public const string Draining = "draining";

    /// <summary>The plan's agent cap is full (stoat#181).</summary>
    public const string AgentCap = "agent-cap";

    /// <summary>A shared resource it uses is full (stoat#101).</summary>
    public const string Resource = "resource";

    /// <summary>A resource the whole machine shares is full (stoat#191): another plan's or repository's node holds it, a running gate included.
    /// The server says it, so every runner skips it, whichever plan it runs.</summary>
    public const string MachineResource = "machine-resource";

    /// <summary>An issue still waiting for a person's go-ahead (stoat#68).</summary>
    public const string GoAhead = "go-ahead";

    /// <summary>The runner holds it: given up on, or waiting on a person's answer.</summary>
    public const string Held = "held";

    /// <summary>Nothing holds it: the runner launches it on its next poll.</summary>
    public const string Next = "next";
}

/// <summary>
/// Why a ready node is or is not being launched (stoat#176), as a pure function over its status and the plan's runner, so
/// <c>plan_status</c>, <c>next_ready_nodes</c>, the node detail and the card read one answer. Before it, a ready gate under a
/// paused runner read "waiting · no run observed" for thirty minutes while a supervising session waited on a launch that could
/// not happen. Only a ready node of a kind the runner launches, with nobody on it and nothing a person kept for a cloud agent,
/// gets one: everything else is explained by its own status.
/// </summary>
public static class RunnerLaunch
{
    /// <summary>The kinds <c>run-plan</c> launches an agent for.</summary>
    public static bool Launches(PlanNodeKind kind)
        => kind is PlanNodeKind.Slice or PlanNodeKind.TestRunGate or PlanNodeKind.Issue or PlanNodeKind.Review;

    public static string StartCommand(string plan) => $"stoat run-plan {plan} <checkout> --watch";

    public static NodeLaunch? For(string plan, PlanNode node, NodeStatusView view, PlanRunnerSummary runner)
    {
        if (!view.Ready || view.Status == "done" || !Launches(node.Kind)) return null;
        if (view.ClaimedBy is not null || view.Cloud is not null || view.ForPerson) return null;

        if (node.Kind == PlanNodeKind.Issue && view.ApprovedForAgents is null)
            return new NodeLaunch(LaunchReasons.GoAhead, "ready, and waiting for a person's go-ahead before the runner may claim it");

        if (!runner.Attached)
        {
            return new NodeLaunch(LaunchReasons.NoRunner, runner.State == PlanRunnerSummary.NoneState
                ? $"ready, and no plan runner is attached — an agent can claim it, or start one with `{StartCommand(plan)}`"
                : $"ready, and the plan's runner on {runner.Host} is {runner.State} — start a new one with `{StartCommand(plan)}`");
        }

        // An issue (and a gate naming its repo) is launched only from a checkout of its own repository (ChapterRun.NotThisCheckout).
        if (node.Kind is PlanNodeKind.Issue or PlanNodeKind.TestRunGate && runner.Repository is { } works && node.Repo is { } lives
            && !string.Equals(works, lives, StringComparison.OrdinalIgnoreCase))
        {
            return new NodeLaunch(LaunchReasons.NoRunner,
                $"ready, but the plan's runner works {works} and this node is in {lives} — start one from a checkout of {lives}");
        }

        if (runner.State == "paused")
        {
            var by = runner.Paused is { } pause ? $" by {pause.By} at {pause.At.UtcDateTime:yyyy-MM-dd HH:mm}Z" : "";
            return new NodeLaunch(LaunchReasons.Paused, $"ready, and held by the pause: runner paused{by} — no new claims until it is resumed on the plan page");
        }

        if (runner.State == "stopping")
            return new NodeLaunch(LaunchReasons.Stopping, $"ready, but the runner is stopping{(runner.Detail is { } why ? $" ({why})" : "")} and claims nothing new");

        if (runner.State == "limited")
            return new NodeLaunch(LaunchReasons.Limited, $"ready, but the runner is {runner.Detail ?? "paused for a usage limit"}");

        if (runner.Holds?.GetValueOrDefault(node.Id) is { } held) return new NodeLaunch(LaunchReasons.Held, $"ready, but {held}");

        if (view.WaitingOn is { Count: > 0 } resources)
            return new NodeLaunch(LaunchReasons.Resource, $"ready, held back until {string.Join(", ", resources)} has room");

        if (runner.Parallel is { } parallel && runner.SlotsInUse >= parallel)
            return new NodeLaunch(LaunchReasons.Slot, $"ready, waiting for a slot ({runner.SlotsInUse}/{parallel} in use)");

        return new NodeLaunch(LaunchReasons.Next, "ready — the runner launches it on its next poll");
    }
}
