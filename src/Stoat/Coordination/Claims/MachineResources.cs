using Stoat.Coordination.Gates;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;

namespace Stoat.Coordination.Claims;

/// <summary>Something holding a machine resource (stoat#191): a node with a live claim, or with a <c>stoat gate exec</c> still running on this host.</summary>
/// <param name="Kind"><see cref="MachineActivity.Claim"/> or <see cref="MachineActivity.GateRun"/>: a gate run holds even after its claim is gone (stoat#204).</param>
/// <param name="Who">The claim's agent, or the gate run's step.</param>
public record MachineResourceHolder(string Plan, string Node, string Kind, string? Who, DateTimeOffset Since)
{
    public string Sentence(DateTimeOffset now) => $"{Plan}/{Node} for {MachineResources.Took(now - Since)}";
}

/// <summary>One machine resource (stoat#191): how many nodes may hold it at once, and who does.</summary>
public record MachineResourceView(string Name, int Capacity, IReadOnlyList<MachineResourceHolder> Holders)
{
    public bool Full => Holders.Count >= Capacity;
}

/// <summary>
/// Resources every plan on the machine shares (stoat#191): a docker fleet, fixed ports, a suite heavy enough that two at once overload the box.
/// A plan declares one with <c>scope: machine</c>; <see cref="Heavy"/> is built in. Pure over every plan's statuses, so
/// <see cref="PlanStatus.ForAll"/> stamps the wait and <see cref="ClaimHandler"/> and <see cref="GateHandler"/> refuse by the same answer.
/// </summary>
/// <remarks>
/// A node holds a resource while it has a live claim (an orphaned one not: its agent is gone), or while a <c>stoat gate exec</c> of it is still
/// running on this host, whoever started it and whether or not a claim is left (stoat#204): a worker that exited with its gate still running
/// must not hand the fleet to the next one. A gate run that is gone or abandoned holds nothing, by the probe the gate already uses.
/// </remarks>
public static class MachineResources
{
    /// <summary>The built-in machine resource: no plan has to declare it, and it is one at a time unless a plan declares another capacity.</summary>
    public const string Heavy = "heavy";

    public const string MachineScope = "machine";

    /// <summary>The machine resources a node of this plan uses: what it names that the plan declares machine-scoped, and <see cref="Heavy"/>.</summary>
    public static IReadOnlyList<string> UsedBy(PlanDocument document, PlanNode node)
        => node.Uses.Where(x => x == Heavy || document.MachineResources.Contains(x)).ToList();

    /// <summary>Does any active plan have a node using a machine resource? Only then does a claim or a gate start need to count.</summary>
    public static bool Any(IEnumerable<RegisteredPlan> plans)
        => plans.Any(p => p.Document is { } document && document.Nodes.Any(n => UsedBy(document, n).Count > 0));

    /// <summary>
    /// Each machine resource some active plan uses, with its capacity and who holds it now. A capacity two plans declare differently is the
    /// smaller: the resource is one thing, and the stricter word is the safe one.
    /// </summary>
    public static IReadOnlyList<MachineResourceView> For(IReadOnlyList<RegisteredPlan> plans, IReadOnlyDictionary<string, NodeStatusView> views,
        ClaimSnapshot claims, GateEvidenceCache gates, string? machine = null)
    {
        machine ??= Environment.MachineName;
        var capacities = new Dictionary<string, int>(StringComparer.Ordinal);
        var holders = new Dictionary<string, List<MachineResourceHolder>>(StringComparer.Ordinal);

        foreach (var plan in plans)
        {
            var document = plan.Document!;
            foreach (var name in document.MachineResources)
            {
                if (document.Resources.TryGetValue(name, out var capacity))
                    capacities[name] = capacities.TryGetValue(name, out var other) ? Math.Min(other, capacity) : capacity;
            }

            foreach (var node in document.Nodes)
            {
                var used = UsedBy(document, node);
                if (used.Count == 0) continue;

                var holder = holderOf(plan.Slug, node.Id, views.GetValueOrDefault(PlanRefs.Qualify(plan.Slug, node.Id)), claims, gates, machine);
                foreach (var name in used)
                {
                    if (!holders.TryGetValue(name, out var list)) holders[name] = list = [];
                    if (holder is not null) list.Add(holder);
                }
            }
        }

        return holders.Keys
            .Order(StringComparer.Ordinal)
            .Select(name => new MachineResourceView(name, capacities.GetValueOrDefault(name, 1),
                holders[name].OrderBy(x => x.Since).ToList()))
            .ToList();
    }

    /// <summary>The resources a node would have to wait for: those it uses that are full with OTHER nodes holding them. Empty when it has room.</summary>
    public static IReadOnlyList<MachineResourceView> Blocking(IReadOnlyList<MachineResourceView> resources, IReadOnlyList<string> used, string plan, string node)
        => resources
            .Where(x => used.Contains(x.Name))
            .Select(x => x with { Holders = x.Holders.Where(h => h.Plan != plan || h.Node != node).ToList() })
            .Where(x => x.Full)
            .ToList();

    /// <summary>What a node held back by a machine resource says: "waiting on heavy, held by marten/take-jasperfx for 41 minutes".</summary>
    public static string Waiting(IReadOnlyList<MachineResourceView> blocking, DateTimeOffset now)
        => "waiting on " + string.Join("; ", blocking.Select(x =>
            $"{x.Name}, held by {string.Join(", ", x.Holders.Select(h => h.Sentence(now)))}"
            + (x.Capacity > 1 ? $" (capacity {x.Capacity})" : "")));

    /// <summary>The launch a ready node says while a machine resource it uses is full: it waits, and the runner skips it with this sentence.</summary>
    public static NodeStatusView Stamp(NodeStatusView view, IReadOnlyList<MachineResourceView> blocking, DateTimeOffset now)
    {
        if (blocking.Count == 0 || view.Launch is not { Reason: LaunchReasons.Next or LaunchReasons.Slot or LaunchReasons.Resource }) return view;

        return view with
        {
            Launch = new NodeLaunch(LaunchReasons.MachineResource, $"ready, and {Waiting(blocking, now)}"),
            WaitingOn = (view.WaitingOn ?? []).Concat(blocking.Select(x => x.Name)).Distinct().ToList()
        };
    }

    public static string Took(TimeSpan took)
        => took.TotalMinutes < 1 ? "under a minute"
            : took.TotalHours < 2 ? $"{(int)took.TotalMinutes} minute{((int)took.TotalMinutes == 1 ? "" : "s")}"
            : $"{(int)took.TotalHours} hours";

    private static MachineResourceHolder? holderOf(string plan, string node, NodeStatusView? view, ClaimSnapshot claims, GateEvidenceCache gates, string machine)
    {
        var running = gates.For(plan, node)?.Runs.Values
            .Where(run => !run.Finished && !run.AbandonedAsOf(gates.AsOf) && string.Equals(run.Host, machine, StringComparison.OrdinalIgnoreCase))
            .OrderBy(run => run.StartedAt)
            .FirstOrDefault();

        if (view is { ClaimedBy: { } agent } && view.ClaimHealth != Sessions.ClaimHealth.Orphaned)
        {
            var since = claims.Latest(plan, node)?.ClaimedAt ?? gates.AsOf;
            if (running is not null && running.StartedAt < since) since = running.StartedAt;
            return new MachineResourceHolder(plan, node, MachineActivity.Claim, agent, since);
        }

        return running is null ? null : new MachineResourceHolder(plan, node, MachineActivity.GateRun, running.Step, running.StartedAt);
    }
}
