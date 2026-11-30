using Stoat.Coordination.PlanRunners;

namespace Stoat.Coordination.Plans;

/// <summary>The five classes a not-done card is in (stoat#233). A done node has none.</summary>
public static class Stances
{
    /// <summary>A person's action continues the plan: exactly <see cref="PlanNeeds.Of"/> being non-empty.</summary>
    public const string You = "you";

    /// <summary>Something failed and needs fixing.</summary>
    public const string Broken = "broken";

    /// <summary>A control is stopping it.</summary>
    public const string Held = "held";

    /// <summary>Being worked.</summary>
    public const string Moving = "moving";

    /// <summary>A healthy wait: on its dependencies, or on something outside Stoat that nobody here moves.</summary>
    public const string Waiting = "waiting";

    /// <summary>Most urgent first: the order a card's blockers are listed in.</summary>
    public static IReadOnlyList<string> All { get; } = [You, Broken, Held, Moving, Waiting];

    public static int Rank(string? stance) => stance is null ? All.Count : All.ToList().IndexOf(stance);
}

/// <summary>
/// What a waiting card is ultimately waiting on (stoat#233): a node upstream that is not done and either needs a person, is broken or held,
/// or has every one of its own dependencies done.
/// </summary>
/// <param name="Id">The node as the waiting card's plan spells a reference to it: a bare id at home, <c>plan/node</c> across plans.</param>
/// <param name="Why">A few words a card can put in brackets: "your go-ahead", "CI failing", "runner paused".</param>
/// <param name="Holds">How many not-done nodes, across every plan, wait on it.</param>
public record NodeBlocker(string Id, string Plan, string Stance, string Why, int Holds);

/// <summary>
/// Every card's class and, for a waiting one, its root blockers (stoat#233). On a 207-node plan a card that said "waiting" answered neither "why isn't
/// this moving" nor "what do I do". Pure over what the status already derived, stamped last in <see cref="PlanStatus.ForAll"/>, so the card, the
/// zoom, <c>plan_status</c>, <c>get_node</c> and a lead agent read one answer, and <c>you</c> can never disagree with the needs panel.
/// </summary>
public static class NodeStances
{
    /// <summary>How many root blockers a card carries; <see cref="NodeStatusView.BlockedByTotal"/> says how many there were.</summary>
    public const int MaxBlockers = 5;

    /// <summary>The runner callouts that mean a node is broken: given up on, a PR a person must fix, one that cannot merge.</summary>
    private static readonly HashSet<string> brokenCallouts = new(StringComparer.Ordinal) { "give-up", "fix", "unmergeable", "merge" };

    private static readonly HashSet<string> heldLaunches = new(StringComparer.Ordinal)
    {
        LaunchReasons.Paused, LaunchReasons.NoRunner, LaunchReasons.Stopping, LaunchReasons.Limited, LaunchReasons.Slot,
        LaunchReasons.SessionLimit, LaunchReasons.Exclusive, LaunchReasons.Draining, LaunchReasons.AgentCap, LaunchReasons.Resource,
        LaunchReasons.MachineResource, LaunchReasons.Held
    };

    /// <summary>
    /// A node's class and why, in that precedence: a person's need, a healthy agent on it, something broken, a control holding a ready node, work
    /// under way, else a healthy wait. Null for a done node that needs nothing.
    /// </summary>
    /// <param name="callouts">The kinds a connected runner calls out on this node.</param>
    /// <param name="gitHubUnreadable">The GitHub sweep is failing, so an <c>unknown</c> issue, pr or consume is one Stoat cannot see.</param>
    public static (string Stance, string Why)? Of(NodeStatusView node, IReadOnlyCollection<string> callouts, bool gitHubUnreadable)
    {
        // A need first, even on a done node: a done consume whose pin a diamond makes wrong still wants a person, and `you` is exactly Needs.
        if (node.Needs.Count > 0) return (Stances.You, youWhy(node.Needs[0]));

        // A landing node (stoat#261) is done on its card and not for its dependents: it keeps a class until its PR lands, so a waiting card's
        // blocker walk can stop on it and nothing reads it as nobody's (gotcha 11).
        if (node.Status == "done" && node.Landing is null) return null;

        // An agent still on it is moving, even with red CI: the card's "failing (agent still on it)" (lib/cardMotion.ts).
        if (node.ClaimedBy is not null && node.ClaimHealth is not (Sessions.ClaimHealth.Stalled or Sessions.ClaimHealth.Orphaned))
            return (Stances.Moving, node.Status == "running" ? "running" : "being worked");

        if (brokenWhy(node, callouts, gitHubUnreadable) is { } broken) return (Stances.Broken, broken);

        if (node.Ready && heldWhy(node, callouts) is { } held) return (Stances.Held, held);

        if (node.Status == "running") return (Stances.Moving, "running");
        if (node.Launch?.Reason == LaunchReasons.Next) return (Stances.Moving, "launching next");
        if (node.Prs?.Any(x => x.IsOpen && x.Checks == "pending") == true) return (Stances.Moving, "CI running");

        // Merge-on-green lands it once its CI is green and its dependencies are done; a manual-review one is already `you` (its merge).
        if (node.Landing is { } landing && node.Unmet is null) return (Stances.Moving, Landing.Words(landing));

        return (Stances.Waiting, node.Ready ? "waiting on an outside observation" : "waiting on its dependencies");
    }

    private static string youWhy(string need) => need switch
    {
        NodeNeeds.Question => "your answer",
        NodeNeeds.GoAhead => "your go-ahead",
        NodeNeeds.FixBase => "its merge turned the base red",
        NodeNeeds.Merge => "your merge",
        NodeNeeds.Partial => "your call on partial work",
        NodeNeeds.Findings => "your call on findings",
        NodeNeeds.Person => "your step",
        NodeNeeds.Publish => "your publish",
        NodeNeeds.Bump => "your pin bump",
        NodeNeeds.Align => "a version to align",
        NodeNeeds.Bind => "an issue to bind",
        _ => need
    };

    private static string? brokenWhy(NodeStatusView node, IReadOnlyCollection<string> callouts, bool gitHubUnreadable)
    {
        if (callouts.Contains("give-up")) return "the runner gave up";
        if (callouts.Contains("fix")) return "its PR needs a fix";
        if (callouts.Contains("unmergeable") || callouts.Contains("merge")) return "its PR cannot merge";

        if (node.ClaimHealth == Sessions.ClaimHealth.Orphaned) return "its agent is gone";
        if (node.ClaimHealth == Sessions.ClaimHealth.Stalled) return "its agent stalled";

        switch (node.Status)
        {
            case "failed": return "failed";
            case "missing": return "missing";
            case "abandoned": return "its PR was closed unmerged";
            case "unknown" when gitHubUnreadable && node.Kind is "issue" or "pr" or "consume": return "GitHub cannot be read";
        }

        var open = node.Prs?.Where(x => x.IsOpen).ToList() ?? [];
        if (open.Any(x => x.Conflicts)) return "its PR conflicts";
        // Red only because the base is, and waiting on a dependency (the base fix the runner linked ahead of it, stoat#260): it waits, and
        // its blockers name the fix, where "broken" would name nothing a person can act on here.
        if (open.Any(x => x.RedOnBase) && node.Unmet is null) return "the base branch is red";
        if (open.Any(x => x.CiFailing && !(x.RedOnBase && node.Unmet is not null))) return "CI failing";

        return null;
    }

    private static string? heldWhy(NodeStatusView node, IReadOnlyCollection<string> callouts)
    {
        if (callouts.Contains("cloud")) return "kept for a cloud agent";
        if (node.WaitingOn is { Count: > 0 } waits) return $"waiting on {string.Join(", ", waits)}";

        return node.Launch?.Reason is { } reason && heldLaunches.Contains(reason)
            ? reason switch
            {
                LaunchReasons.Paused => "runner paused",
                LaunchReasons.NoRunner => "no runner",
                LaunchReasons.Stopping => "runner stopping",
                LaunchReasons.Limited => "usage limit",
                LaunchReasons.Slot => "no free slot",
                LaunchReasons.SessionLimit => "session limit",
                LaunchReasons.Exclusive => "machine reserved",
                LaunchReasons.Draining => "draining the machine",
                LaunchReasons.AgentCap => "agent cap",
                LaunchReasons.Resource => "a resource is full",
                LaunchReasons.MachineResource => "heavy work elsewhere on the machine",
                _ => "held by the runner"
            }
            : null;
    }

    /// <summary>
    /// Stamps every node's <see cref="NodeStatusView.Stance"/>, a stopping node's <see cref="NodeStatusView.Holds"/>, and a waiting card's root
    /// blockers, across every plan. Keyed by qualified node key, as <see cref="PlanStatus.ForAll"/> keeps them.
    /// </summary>
    /// <param name="deps">Each node's dependencies, resolved to qualified keys.</param>
    /// <param name="dependents">Each node's direct dependents.</param>
    /// <param name="callouts">The kinds connected runners call out, by qualified node key.</param>
    public static Dictionary<string, NodeStatusView> Stamp(IReadOnlyDictionary<string, NodeStatusView> views,
        IReadOnlyDictionary<string, string[]> deps, IReadOnlyDictionary<string, List<string>> dependents,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>> callouts, bool gitHubUnreadable)
    {
        bool done(string key) => views.TryGetValue(key, out var view) && Landing.Done(view);

        var stances = new Dictionary<string, (string Stance, string Why)?>();
        foreach (var (key, view) in views)
            stances[key] = Of(view, callouts.GetValueOrDefault(key) ?? [], gitHubUnreadable);

        var holds = new Dictionary<string, int>();
        int holdsOf(string key)
        {
            if (holds.TryGetValue(key, out var known)) return known;

            var reach = new HashSet<string>();
            var stack = new Stack<string>(dependents.GetValueOrDefault(key) ?? []);
            while (stack.Count > 0)
            {
                var next = stack.Pop();
                if (!reach.Add(next)) continue;
                foreach (var further in dependents.GetValueOrDefault(next) ?? []) stack.Push(further);
            }

            return holds[key] = reach.Count(x => !done(x));
        }

        // A frontier is a not-done node that stops here: a person's, broken or held, or one whose own dependencies are all done.
        var frontiers = new Dictionary<string, IReadOnlyList<string>>();
        IReadOnlyList<string> frontierOf(string key)
        {
            if (frontiers.TryGetValue(key, out var known)) return known;
            frontiers[key] = []; // a cycle guard: the handler refuses cycles, so this only covers a stale snapshot

            var found = new List<string>();
            foreach (var dep in deps.GetValueOrDefault(key) ?? [])
            {
                if (done(dep)) continue;
                if (!views.ContainsKey(dep) || stopsHere(dep)) found.Add(dep);
                else found.AddRange(frontierOf(dep));
            }

            return frontiers[key] = found.Distinct(StringComparer.Ordinal).ToList();
        }

        bool stopsHere(string key)
            => stances[key]?.Stance is Stances.You or Stances.Broken or Stances.Held
               || (deps.GetValueOrDefault(key) ?? []).All(done);

        var stamped = new Dictionary<string, NodeStatusView>(views.Count);
        foreach (var (key, view) in views)
        {
            if (stances[key] is not { } stance)
            {
                stamped[key] = view;
                continue;
            }

            var next = view with
            {
                Stance = stance.Stance,
                StanceWhy = stance.Why,
                Holds = stance.Stance is Stances.You or Stances.Broken or Stances.Held ? holdsOf(key) : null
            };

            if (stance.Stance == Stances.Waiting && !view.Ready)
            {
                var plan = view.Plan;
                var blockers = frontierOf(key)
                    .Select(b => views.TryGetValue(b, out var upstream) && stances[b] is { } upstreamStance
                        ? new NodeBlocker(spell(plan, b), upstream.Plan, upstreamStance.Stance, upstreamStance.Why, holdsOf(b))
                        : new NodeBlocker(spell(plan, b), PlanRefs.Split(b).Plan, Stances.Broken, "not in any loaded plan", 0))
                    .OrderBy(x => Stances.Rank(x.Stance))
                    .ThenByDescending(x => x.Holds)
                    .ThenBy(x => x.Id, StringComparer.Ordinal)
                    .ToList();
                if (blockers.Count > 0)
                    next = next with { BlockedBy = blockers.Take(MaxBlockers).ToList(), BlockedByTotal = blockers.Count };
            }

            stamped[key] = next;
        }

        return stamped;
    }

    /// <summary>A key as the waiting card's plan would write it: bare at home, qualified elsewhere.</summary>
    private static string spell(string plan, string key)
        => PlanRefs.Split(key) is var (owner, node) && owner == plan ? node : key;
}
