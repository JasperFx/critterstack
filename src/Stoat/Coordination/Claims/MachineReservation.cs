using Stoat.Coordination.Gates;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;

namespace Stoat.Coordination.Claims;

/// <summary>Something else at work on the machine, which an exclusive node waits for (stoat#221): a live claim, or a running
/// <c>stoat gate exec</c> on this host.</summary>
/// <param name="Kind"><c>claim</c> or <c>gate-run</c>.</param>
/// <param name="Who">The claim's agent, or the gate run's step.</param>
public record MachineActivity(string Plan, string Node, string Kind, string? Who)
{
    public const string Claim = "claim";
    public const string GateRun = "gate-run";

    public string Sentence => Kind == Claim
        ? $"{Who} on {Plan}/{Node}"
        : $"a gate run{(Who is { Length: > 0 } step ? $" of step {step}" : "")} on {Plan}/{Node}";
}

/// <summary>The machine kept for one exclusive node (stoat#221), and what it still waits for.</summary>
/// <param name="Running">The node holds a live claim: it is the only work being started on the machine.</param>
/// <param name="Waiting">What has to finish before it may start; empty once the machine has drained.</param>
public record MachineReservationView(string Plan, string Node, string Title, bool Running, IReadOnlyList<MachineActivity> Waiting)
{
    /// <summary>What every other node says, and the reason its claim is refused.</summary>
    public string HeldSentence => Running
        ? $"the machine is reserved for {Plan}/{Node}, which is running alone"
        : $"the machine is reserved for {Plan}/{Node}, which runs alone once {Waiting.Count} other piece{(Waiting.Count == 1 ? "" : "s")} of work finish{(Waiting.Count == 1 ? "es" : "")}";

    /// <summary>What the exclusive node says while the machine drains, and why its own claim is refused.</summary>
    public string DrainingSentence => Drain(Waiting);

    public static string Drain(IReadOnlyList<MachineActivity> waiting)
    {
        const int named = 5;
        var list = string.Join(", ", waiting.Take(named).Select(x => x.Sentence)) + (waiting.Count > named ? $" and {waiting.Count - named} more" : "");
        return $"ready, and waiting for the machine to drain: it runs alone, and {waiting.Count} other piece{(waiting.Count == 1 ? "" : "s")} of work {(waiting.Count == 1 ? "is" : "are")} still running ({list})";
    }
}

/// <summary>
/// An exclusive node (stoat#221, <see cref="PlanNode.Exclusive"/>) keeps the machine to itself: once a runner would launch it, no other claim is
/// taken in any plan, and it starts only when every other live claim and every running <c>stoat gate exec</c> on this host has finished.
/// Pure over every plan's statuses, so <see cref="PlanStatus.ForAll"/> stamps it and <see cref="ClaimHandler"/> refuses by the same answer.
/// </summary>
/// <remarks>
/// A node reserves the machine only while it holds a live claim, or while it is ready and a runner would launch it. Paused, with no runner,
/// waiting for a go-ahead, given up on or held for an answer, it reserves nothing: a stuck exclusive node must never freeze the box.
/// Running work is never stopped; the reservation only stops new claims, and the machine drains by itself.
/// </remarks>
public static class MachineReservation
{
    /// <summary>The launch reasons that mean a runner would start the node: it is free to go, or waits only on room.</summary>
    private static readonly HashSet<string> launching =
    [
        LaunchReasons.Next, LaunchReasons.Slot, LaunchReasons.Resource, LaunchReasons.AgentCap, LaunchReasons.SessionLimit, LaunchReasons.MachineResource
    ];

    /// <summary>Does any active plan declare an exclusive node? Only then does a claim need to collide on <see cref="MachineSlots"/>.</summary>
    public static bool Any(IEnumerable<RegisteredPlan> plans)
        => plans.Any(p => p.Document is { } document && document.Nodes.Any(n => n.Exclusive is not null));

    public static MachineReservationView? For(IReadOnlyList<RegisteredPlan> plans, IReadOnlyDictionary<string, NodeStatusView> views,
        GateEvidenceCache gates, string? machine = null)
    {
        var candidates = plans
            .SelectMany(plan => plan.Document!.Nodes.Select((node, order) => (Plan: plan.Slug, Node: node, Order: order)))
            .Where(x => x.Node.Exclusive is not null)
            .Select(x => (x.Plan, x.Node, x.Order, View: views[PlanRefs.Qualify(x.Plan, x.Node.Id)]))
            .Where(x => x.View.Status != "done")
            .Select(x => (x.Plan, x.Node, x.Order, x.View, Running: holds(x.View)))
            .Where(x => x.Running || x.View.Ready && x.View.Launch is { } launch && launching.Contains(launch.Reason))
            // One holds the machine at a time: the one already running, then the one a person expedited, then the plans' own order.
            .OrderByDescending(x => x.Running)
            .ThenByDescending(x => x.View.Expedited is not null)
            .ThenBy(x => x.Plan, StringComparer.Ordinal)
            .ThenBy(x => x.Order)
            .ToList();

        if (candidates.Count == 0) return null;

        var holder = candidates[0];
        return new MachineReservationView(holder.Plan, holder.Node.Id, holder.Node.Title, holder.Running,
            Activity(plans, views, gates, holder.Plan, holder.Node.Id, machine));
    }

    /// <summary>
    /// Everything at work on the machine except the one node: every live claim in every plan (a stalled one too, since its agent is alive; an
    /// orphaned one not, since its agent is gone), and every <c>stoat gate exec</c> run on this host that has not finished and is not gone.
    /// A gate run by hand counts: it is the load an exclusive node exists to keep away.
    /// </summary>
    public static IReadOnlyList<MachineActivity> Activity(IReadOnlyList<RegisteredPlan> plans, IReadOnlyDictionary<string, NodeStatusView> views,
        GateEvidenceCache gates, string exceptPlan, string exceptNode, string? machine = null)
    {
        machine ??= Environment.MachineName;
        var activity = new List<MachineActivity>();

        foreach (var plan in plans)
        {
            foreach (var node in plan.Document!.Nodes)
            {
                if (plan.Slug == exceptPlan && node.Id == exceptNode) continue;

                if (views.GetValueOrDefault(PlanRefs.Qualify(plan.Slug, node.Id)) is { } view && holds(view))
                    activity.Add(new MachineActivity(plan.Slug, node.Id, MachineActivity.Claim, view.ClaimedBy));

                if (node.Kind != PlanNodeKind.TestRunGate || gates.For(plan.Slug, node.Id) is not { } evidence) continue;

                activity.AddRange(evidence.Runs.Values
                    .Where(run => !run.Finished && !run.AbandonedAsOf(gates.AsOf)
                                  && string.Equals(run.Host, machine, StringComparison.OrdinalIgnoreCase))
                    .Select(run => new MachineActivity(plan.Slug, node.Id, MachineActivity.GateRun, run.Step)));
            }
        }

        return activity;
    }

    /// <summary>The launch a node says under a reservation: the holder waits for the machine to drain, everything else waits for the holder.</summary>
    public static NodeStatusView Stamp(NodeStatusView view, string plan, MachineReservationView reservation)
    {
        if (view.Launch is not { } launch || !launching.Contains(launch.Reason)) return view;

        if (reservation.Plan == plan && reservation.Node == view.Id)
        {
            // Its own room comes first: a session limit or the plan's cap still says what it says.
            return reservation.Waiting.Count > 0 && launch.Reason is LaunchReasons.Next or LaunchReasons.Slot or LaunchReasons.Resource
                ? view with { Launch = new NodeLaunch(LaunchReasons.Draining, reservation.DrainingSentence) }
                : view;
        }

        return view with { Launch = new NodeLaunch(LaunchReasons.Exclusive, $"ready, but {reservation.HeldSentence}") };
    }

    private static bool holds(NodeStatusView view) => view.ClaimedBy is not null && view.ClaimHealth != Sessions.ClaimHealth.Orphaned;
}
