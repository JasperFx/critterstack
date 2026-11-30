using Stoat.Coordination.Repositories;

namespace Stoat.Coordination.PlanRunners;

/// <summary>The runner of one row, as much of it as a person reads there.</summary>
public record PlanRunnerRowRunner(string RunnerId, string Host, string ProjectDir, string State, DateTimeOffset RegisteredAt, int? Parallel, bool Connected);

/// <summary>One repository a plan touches, with or without a runner (stoat#198).</summary>
/// <param name="Repository">The repository, or null for work that names none, which any checkout can run.</param>
/// <param name="State">One of <see cref="PlanRunnerRows"/>' states: why nothing is happening here, or what is.</param>
/// <param name="Ready">Nodes ready here that a runner could launch once it had the go-ahead for them.</param>
/// <param name="AwaitingGoAhead">Of those, the ones waiting on a person's go-ahead.</param>
/// <param name="Duplicates">Every live runner sharing a checkout here, when there is more than one.</param>
/// <param name="CiOff">Set while the repository's CI is off on purpose (stoat#224), so the row says whether its PRs wait for checks.</param>
public record PlanRunnerRow(string? Repository, string State, string Detail, int Ready, int AwaitingGoAhead, IReadOnlyList<string> Working,
    PlanRunnerRowRunner? Runner, IReadOnlyList<string>? Duplicates, CiOffView? CiOff = null);

/// <summary>
/// The runners panel (stoat#198), pure over what the status already derived. Every state answers "why is nothing happening here", so a paused
/// runner, one with no approved work and a repository with no runner at all stop looking alike.
/// </summary>
public static class PlanRunnerRows
{
    public const string Running = "running";
    public const string Paused = "paused";
    public const string Stopping = "stopping";
    public const string Limited = "limited";
    public const string Waiting = "waiting";
    public const string Held = "held";
    public const string WaitingForGoAhead = "waiting-for-go-ahead";
    public const string WaitingOnDependency = "waiting-on-dependency";
    public const string NoWork = "no-work";
    public const string NoRunner = "no-runner";
    public const string RunnerGone = "runner-gone";

    public static IReadOnlyList<PlanRunnerRow> For(PlanDocument document, IReadOnlyList<NodeStatusView> own, IReadOnlyList<PlanRunnerView> runners,
        RepositoryRegistry repositories, IReadOnlyList<string>? order = null)
    {
        var byId = document.Nodes.ToDictionary(x => x.Id);
        string? owner(NodeStatusView view) => byId.TryGetValue(view.Id, out var node) ? RepositoryAttribution.For(node, repositories) ?? node.Repo : null;

        var work = own
            .Where(x => byId.TryGetValue(x.Id, out var node) && RunnerLaunch.Launches(node.Kind) && !x.ForPerson && x.Cloud is null)
            .ToList();

        var named = document.Repos.Values.Cast<string?>()
            .Concat(work.Select(owner))
            .Concat(runners.Select(x => x.Repository))
            .Where(x => x is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (order is not null) named = named.OrderBy(x => rank(order, x)).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

        var rows = named.Select(repository => row(repository,
            work.Where(x => same(owner(x), repository)).ToList(),
            runners.Where(x => same(x.Repository, repository)).ToList(), repositories)).ToList();

        // Slices and gates naming no repository can run from any checkout, so only a plan with such work gets this row.
        var anywhere = work.Where(x => owner(x) is null && x.Status != "done").ToList();
        if (anywhere.Count > 0) rows.Add(row(null, anywhere, runners.Where(x => x.Connected).ToList(), repositories));

        return rows;
    }

    private static bool same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static int rank(IReadOnlyList<string> order, string repository)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (same(order[i], repository)) return i;
        }

        return int.MaxValue;
    }

    /// <summary>
    /// Every repository the plan's cards name, upstream first (stoat#240): a repository everything depends on (JasperFx) above the ones that take it (Marten), and those
    /// above theirs (Wolverine), so the bands read in the order work flows. The plan-level band (no repository) is not in the list: it always comes last.
    /// </summary>
    /// <remarks>
    /// An edge is a card in one repository depending on a card in another, the plan's own or a borrowed one, weighted by how many such dependencies there are, plus a
    /// registered repository's declared dependency or a package one publishes and another consumes. A real release plan has edges both ways (a JasperFx card
    /// waiting on a Wolverine verification), which put ten of <c>critter-stack-net11</c>'s twelve repositories in one cycle, so each pair is netted to its
    /// stronger direction and an exact tie says nothing. Then Kahn's algorithm, the repository with more repositories downstream first (so one nothing depends on
    /// sinks), then alphabetical. A cycle that survives netting is broken at the repository most upstream by weight among those left, so it never throws or
    /// drops a repository.
    /// </remarks>
    public static IReadOnlyList<string> Order(IReadOnlyList<NodeStatusView> own, IReadOnlyList<NodeStatusView> borrowed, string plan, RepositoryRegistry repositories)
    {
        var repositoryOf = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var view in own) repositoryOf[PlanRefs.Qualify(plan, view.Id)] = view.Repository;
        foreach (var view in borrowed) repositoryOf[PlanRefs.Qualify(view.Plan is { Length: > 0 } home ? home : plan, view.Id)] = view.Repository;

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var repository in repositoryOf.Values)
        {
            if (repository is not null) names.TryAdd(repository, repository);
        }

        var weight = new Dictionary<(string Up, string Down), int>();
        void edge(string? upstream, string? downstream)
        {
            if (upstream is null || downstream is null || same(upstream, downstream)) return;
            if (!names.TryGetValue(upstream, out var up) || !names.TryGetValue(downstream, out var down)) return;
            weight[(up, down)] = weight.GetValueOrDefault((up, down)) + 1;
        }

        foreach (var view in own)
        {
            foreach (var dependency in view.DependsOn)
                edge(repositoryOf.GetValueOrDefault(PlanRefs.Resolve(plan, dependency)), view.Repository);
        }

        foreach (var record in names.Keys.Select(repositories.Find).Where(x => x is not null).Select(x => x!))
        {
            foreach (var upstream in record.DependsOn.Keys) edge(upstream, record.Slug);
            foreach (var other in repositories.All().Where(x => !same(x.Slug, record.Slug)))
            {
                if (record.Consumes.Any(p => other.Publishes.Contains(p, StringComparer.OrdinalIgnoreCase))) edge(other.Slug, record.Slug);
            }
        }

        // Each pair netted to its stronger direction.
        var above = names.Values.ToDictionary(x => x, x => weight
            .Where(w => w.Key.Down == x && w.Value > weight.GetValueOrDefault((x, w.Key.Up)))
            .Select(w => w.Key.Up).ToHashSet(), StringComparer.OrdinalIgnoreCase);

        int downstream(string repository)
        {
            var seen = new HashSet<string>();
            var todo = new Stack<string>([repository]);
            while (todo.TryPop(out var at))
            {
                foreach (var (below, ups) in above)
                {
                    if (ups.Contains(at) && seen.Add(below)) todo.Push(below);
                }
            }

            return seen.Count;
        }

        var reach = names.Values.ToDictionary(x => x, downstream);
        var placed = new List<string>();
        var left = new HashSet<string>(names.Values);
        while (left.Count > 0)
        {
            var free = left.Where(x => !above[x].Overlaps(left)).OrderByDescending(x => reach[x]).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

            // Only a cycle netting left is still holding: break it at the one most upstream by weight among those left.
            free ??= left.OrderByDescending(x => weight.Where(w => w.Key.Up == x && left.Contains(w.Key.Down)).Sum(w => w.Value)
                                                - weight.Where(w => w.Key.Down == x && left.Contains(w.Key.Up)).Sum(w => w.Value))
                .ThenBy(x => x, StringComparer.OrdinalIgnoreCase).First();

            placed.Add(free);
            left.Remove(free);
        }

        return placed;
    }

    private static PlanRunnerRow row(string? repository, IReadOnlyList<NodeStatusView> work, IReadOnlyList<PlanRunnerView> runners, RepositoryRegistry repositories)
    {
        var primary = runners.OrderByDescending(x => x.Connected).ThenByDescending(x => x.RegisteredAt).FirstOrDefault();
        var ready = work.Where(x => x is { Ready: true, ClaimedBy: null } && x.Status != "done").ToList();
        var goAhead = ready.Count(x => x.Launch?.Reason == LaunchReasons.GoAhead);
        var launchable = ready.Count - goAhead;

        var duplicates = runners.Where(x => x.Connected).GroupBy(x => x.ProjectDir, StringComparer.Ordinal).Where(x => x.Count() > 1)
            .SelectMany(x => x.Select(r => r.RunnerId)).ToList();

        var (state, detail) = stateOf(primary, work, ready, goAhead, launchable);
        return new PlanRunnerRow(repository, state, detail, ready.Count, goAhead, primary?.Running ?? [],
            primary is null ? null : new PlanRunnerRowRunner(primary.RunnerId, primary.Host, primary.ProjectDir, primary.State, primary.RegisteredAt, primary.Parallel, primary.Connected),
            duplicates.Count > 0 ? duplicates : null,
            repository is null ? null : CiOffView.Of(repositories.Find(repository)));
    }

    private static (string State, string Detail) stateOf(PlanRunnerView? runner, IReadOnlyList<NodeStatusView> work, IReadOnlyList<NodeStatusView> ready, int goAhead, int launchable)
    {
        var count = $"{launchable} ready here";
        if (runner is not { Connected: true })
        {
            if (runner is not null && runner.State is "gone" or "disconnected") return (RunnerGone, launchable > 0 ? $"{count}, and its runner is {runner!.State}" : $"its runner is {runner!.State}");
            if (launchable > 0) return (NoRunner, $"{count}, and no runner");
            if (goAhead > 0) return (WaitingForGoAhead, $"{goAhead} waiting for a go-ahead, and no runner yet");
            return (NoWork, "nothing ready, and no runner");
        }

        if (runner.State == "paused") return (Paused, launchable > 0 ? $"{count}: press Start to launch" : "nothing ready yet");
        if (runner.State is "stopping" or "stopped") return (Stopping, "stopping: it claims nothing new");
        if (runner.State == "limited") return (Limited, runner.Detail ?? "held by a usage limit");
        if (runner.Running.Count > 0) return (Running, $"working on {string.Join(", ", runner.Running)}");

        if (launchable > 0)
        {
            // What the ready nodes themselves say holds them, when every one is held: a resource, a slot, the plan's cap.
            var held = ready.Where(x => x.Launch?.Reason is not (null or LaunchReasons.GoAhead)).Select(x => x.Launch!).ToList();
            return held.Count > 0 && held.All(x => x.Reason != LaunchReasons.Next) ? (Held, held[0].Detail) : (Waiting, $"{count}: launching on its next poll");
        }

        if (goAhead > 0) return (WaitingForGoAhead, $"{goAhead} waiting for a go-ahead");
        return work.Any(x => x.Status != "done") ? (WaitingOnDependency, "nothing ready: its work waits on something upstream") : (NoWork, "no work left here");
    }
}
