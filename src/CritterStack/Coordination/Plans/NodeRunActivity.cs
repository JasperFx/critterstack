using Bobcat.Ui.Runs;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Live;

namespace CritterStack.Coordination.Plans;

/// <summary>What happened to a run tagged for a node.</summary>
public static class NodeRunActivityKinds
{
    public const string Started = "run-started";
    public const string Progressed = "run-progressed";
    public const string Finished = "run-finished";
}

/// <summary>
/// A Bobcat run starting, progressing or finishing for a plan node, as activity on that node (critterstack#16). Ephemeral: never
/// stored. The start and the finish are on the record anyway, as <c>run</c> lines of the plan's Activity read off the observation
/// stream; progress lives only here and in the console's memory.
/// </summary>
/// <param name="Kind">One of <see cref="NodeRunActivityKinds"/>.</param>
public record NodeRunActivity(string Plan, string Node, string Kind, NodeRunView Run, DateTimeOffset At) : CritterStackEvent;

/// <summary>
/// Where a node's run activity goes out. ⚠️ THE HOOK POINT for the supervisor event stream (critterstack#8, not built yet): it
/// registers its own sink beside <see cref="PushedNodeActivity"/> and turns each <see cref="NodeRunActivity"/> into an ephemeral
/// <c>activity</c> event on its log. Every registered sink gets every activity; a sink must not throw or block.
/// </summary>
public interface INodeActivitySink
{
    void Publish(NodeRunActivity activity);
}

/// <summary>The push critterstack already makes: <c>node_run_activity</c> over SignalR, which the node view and the plan's Activity
/// read to fetch again when a node's run starts or finishes.</summary>
public sealed class PushedNodeActivity : INodeActivitySink
{
    private readonly CritterStack.SignalRBatchAccumulator _accumulator;

    public PushedNodeActivity(CritterStack.SignalRBatchAccumulator accumulator) => _accumulator = accumulator;

    public void Publish(NodeRunActivity activity) => _accumulator.Enqueue([activity]);
}

/// <summary>A run tagged for a node, as one look at the console saw it.</summary>
public record NodeRunSighting(string Plan, string Node, NodeRunView Run);

/// <summary>The pure half: what moved between two looks at the console's runs.</summary>
public static class NodeRunActivities
{
    /// <summary>
    /// What moved: a run not seen before started (and finished, when it is already over); a run that was in flight finished or was
    /// orphaned; a run still in flight whose count of finished scenarios moved progressed. Nothing else is activity, so a look that
    /// saw nothing new says nothing.
    /// </summary>
    public static IReadOnlyList<NodeRunActivity> Between(
        IReadOnlyDictionary<Guid, NodeRunSighting> before, IEnumerable<NodeRunSighting> now, DateTimeOffset at)
    {
        var moved = new List<NodeRunActivity>();
        foreach (var seen in now)
        {
            NodeRunActivity of(string kind) => new(seen.Plan, seen.Node, kind, seen.Run, at);
            var over = seen.Run.State != "running";

            if (!before.TryGetValue(seen.Run.RunId, out var was))
            {
                moved.Add(of(NodeRunActivityKinds.Started));
                if (over) moved.Add(of(NodeRunActivityKinds.Finished));
                continue;
            }

            if (was.Run.State == "running" && over) moved.Add(of(NodeRunActivityKinds.Finished));
            else if (!over && done(seen.Run) != done(was.Run)) moved.Add(of(NodeRunActivityKinds.Progressed));
        }

        return moved;

        static int done(NodeRunView run) => run.Progress?.Done ?? run.Finished;
    }

    /// <summary>Which of the console's runs speak for which active plan's node: the same tags a node's view lists.</summary>
    public static IReadOnlyList<NodeRunSighting> Sightings(PlanRegistry plans, ClaimSnapshot claims, IEnumerable<(BobcatRun Run, LiveRunProgress? Live)> runs)
    {
        var tags = plans.All().Where(x => x.IsValid)
            .SelectMany(p => p.Document!.Nodes.Select(n => (Plan: p.Slug, Node: n.Id, Tags: NodeRuns.TagsOf(p.Slug, n, claims.Latest(p.Slug, n.Id)))))
            .ToList();

        var sightings = new List<NodeRunSighting>();
        foreach (var (run, progress) in runs)
        {
            if (run.Tag is null) continue;
            foreach (var (plan, node, nodeTags) in tags)
            {
                if (nodeTags.Attribute(run.Tag) is not { } at) continue;
                var live = new LiveRunCache(progress is null ? [] : [progress]);
                sightings.Add(new NodeRunSighting(plan, node, NodeRuns.View(run, at.Step, at.Unit, live)));
                break;
            }
        }

        return sightings;
    }
}

/// <summary>
/// Watches the composed console's runs and sends what moved for a plan node to every <see cref="INodeActivitySink"/>. Woken by
/// the console's own <c>Changed</c>, at most once a second, with a slow backstop for an orphaned run (the absence of events, which
/// never pulses). Reads only; it starts nothing.
/// </summary>
public sealed class NodeRunActivityService : BackgroundService
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Backstop = TimeSpan.FromMinutes(1);

    private readonly MonitorRunRegistry _registry;
    private readonly IPlanReader _plans;
    private readonly IDocumentSessionFactory _store;
    private readonly IEnumerable<INodeActivitySink> _sinks;
    private readonly ILogger<NodeRunActivityService> _logger;
    private readonly CoordinationChangeSignal _changed = new();
    private Dictionary<Guid, NodeRunSighting> _before = [];
    private bool _looked;

    public NodeRunActivityService(MonitorRunRegistry registry, IPlanReader plans, IDocumentSessionFactory store,
        IEnumerable<INodeActivitySink> sinks, ILogger<NodeRunActivityService> logger)
    {
        _registry = registry;
        _plans = plans;
        _store = store;
        _sinks = sinks;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _registry.Changed += onChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var changed = _changed.Changed;
                try
                {
                    await LookAsync(stoppingToken);
                    await CoordinationChangeSignal.WaitAsync(changed, Backstop, stoppingToken);
                    await Task.Delay(Debounce, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Looking at the console's runs for node activity failed");
                }
            }
        }
        finally
        {
            _registry.Changed -= onChanged;
        }
    }

    /// <summary>One look: what moved since the last one goes to every sink. The first look only learns what is there.</summary>
    public async Task<IReadOnlyList<NodeRunActivity>> LookAsync(CancellationToken ct)
    {
        var runs = _registry.ReadAll(all => all
            .Select(r => (LocalRunsClient.ToRun(r), r.Finished || r.Orphaned ? null : LiveRunProgress.From(r)))
            .ToList());
        var plans = await _plans.LoadAsync(ct);
        ClaimSnapshot claims;
        await using (var session = _store.QuerySession())
        {
            claims = new ClaimSnapshot(await session.Query<NodeClaim>().ToListAsync(ct));
        }

        var now = NodeRunActivities.Sightings(plans, claims, runs);
        var moved = _looked ? NodeRunActivities.Between(_before, now, DateTimeOffset.UtcNow) : [];
        _looked = true;
        _before = now.ToDictionary(x => x.Run.RunId);

        foreach (var activity in moved)
        {
            foreach (var sink in _sinks)
            {
                try
                {
                    sink.Publish(activity);
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "A node activity sink failed");
                }
            }
        }

        return moved;
    }

    // Must not throw: this runs on the console's ingestion path.
    private void onChanged()
    {
        try
        {
            _changed.Pulse();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to pulse the node activity signal");
        }
    }
}
