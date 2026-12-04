using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.NuGet;

/// <summary>
/// One sweep: every (feed, package) pair the plans' publish nodes reference gets queried
/// once, observations go to the recorder, and every publish node offers a baseline captured
/// from what its feed just answered — the recorder keeps the FIRST one and ignores the rest.
/// Baseline capture lives HERE, not in the status derivation — <see cref="PlanStatus"/> stays
/// a pure function of plan + observations.
/// </summary>
public class NuGetPoller
{
    private readonly IPlanReader _plans;
    private readonly NuGetFeeds _feeds;
    private readonly IObservationRecorder _recorder;
    private readonly ILogger<NuGetPoller> _logger;

    public NuGetPoller(
        IPlanReader plans,
        NuGetFeeds feeds,
        IObservationRecorder recorder,
        ILogger<NuGetPoller> logger)
    {
        _plans = plans;
        _feeds = feeds;
        _recorder = recorder;
        _logger = logger;
    }

    private record PublishRef(string Plan, string NodeId, string Feed, string Package);

    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var references = collectPublishNodes((await _plans.LoadAsync(ct)).All());
        var changed = 0;

        foreach (var group in references.GroupBy(x => NuGetObservation.KeyFor(x.Feed, x.Package)))
        {
            var first = group.First();
            var observation = await observe(first.Feed, first.Package, ct);
            if (observation is null) continue; // transient failure or 304 Not Modified — last observation stands

            if (await _recorder.RecordAsync(observation, ct)) changed++;

            if (observation.Error is not null) continue;

            // Highest version on the feed right now — or empty for a package that does not
            // exist yet, the first-ever-publish case where any version will satisfy. Offered
            // every sweep; the recorder's first-capture-wins rule makes that idempotent.
            var baseline = observation.Versions
                .Select(PackageVersion.TryParse)
                .Where(x => x is not null)
                .Max();

            foreach (var reference in group)
            {
                await _recorder.CaptureBaselineAsync(reference.Plan, reference.NodeId, baseline?.Text ?? "", ct);
            }
        }

        return changed;
    }

    private static IReadOnlyList<PublishRef> collectPublishNodes(IReadOnlyList<RegisteredPlan> plans)
    {
        var references = new List<PublishRef>();

        foreach (var plan in plans)
        {
            if (plan.Document is not { } document) continue;

            foreach (var node in document.Nodes)
            {
                if (node.Kind != PlanNodeKind.Publish) continue;
                references.Add(new PublishRef(plan.Slug, node.Id, node.Feed!, node.Package!));
            }
        }

        return references;
    }

    private async Task<NuGetObservation?> observe(string feedName, string package, CancellationToken ct)
    {
        var feed = _feeds.Resolve(feedName);
        if (feed is null)
        {
            // Not transient — a plan naming a feed nobody configured is a wiring fault the
            // status view must surface.
            return new NuGetObservation(
                feedName, package, [],
                $"feed '{feedName}' is not configured (CritterStack:Feeds:{feedName})",
                DateTimeOffset.UtcNow);
        }

        try
        {
            var versions = await feed.GetVersionsAsync(package, ct);

            // 304 Not Modified: nothing changed, so this is neither a failure nor news. The last observation
            // stands, and nothing is logged above debug.
            if (versions is null)
            {
                _logger.LogDebug("NuGet feed {Feed} reports {Package} not modified", feedName, package);
                return null;
            }

            return new NuGetObservation(feedName, package, versions, null, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "NuGet sweep failed for {Package} on feed {Feed}", package, feedName);
            return null;
        }
    }
}

/// <summary>Periodic sweeps, default 60s (<c>CritterStack:NuGetPollSeconds</c>). Always on — the
/// default nuget.org feed needs no credentials, and a sweep with no publish nodes is free.</summary>
public class NuGetPollingService : BackgroundService
{
    private readonly NuGetPoller _poller;
    private readonly TimeSpan _interval;
    private readonly ILogger<NuGetPollingService> _logger;

    public NuGetPollingService(NuGetPoller poller, IConfiguration configuration, ILogger<NuGetPollingService> logger)
    {
        _poller = poller;
        _logger = logger;
        _interval = TimeSpan.FromSeconds(configuration.GetValue("CritterStack:NuGetPollSeconds", 60d));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var changed = await _poller.SweepAsync(stoppingToken);
                if (changed > 0) _logger.LogInformation("NuGet sweep observed {Count} change(s)", changed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "NuGet sweep failed");
            }

            try { await Task.Delay(_interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
