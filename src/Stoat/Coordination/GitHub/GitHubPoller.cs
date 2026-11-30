using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;

namespace Stoat.Coordination.GitHub;

/// <summary>The one HTTP seam: POST a GraphQL query, return the raw response JSON.</summary>
public interface IGitHubQueryClient
{
    Task<string> PostQueryAsync(string query, CancellationToken ct);

    /// <summary>
    /// GET a REST path (relative to <c>https://api.github.com/</c>) as text, following a redirect: what a failing job's
    /// log tail needs (stoat#139), which GraphQL does not serve. Null when the path has nothing; a client that cannot
    /// make the request answers null, so the node detail shows the check without its log.
    /// </summary>
    Task<string?> GetTextAsync(string path, CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>
/// One sweep: collect every bound issue/pr reference from the valid registered plans, query
/// each repository once, hand the observations to the recorder — which appends an event for
/// each one that is news. Orchestration only — the wire shapes live in <see cref="GitHubGraph"/>,
/// the HTTP in <see cref="IGitHubQueryClient"/>, the deciding and committing in
/// <see cref="ObservationHandler"/>.
/// </summary>
public class GitHubPoller
{
    private readonly IPlanReader _plans;
    private readonly IObservationRecorder _recorder;
    private readonly IGitHubQueryClient _client;
    private readonly ILogger<GitHubPoller> _logger;
    private readonly CheckCountsCache? _checkCounts;
    private readonly PlanRunners.PlanRunnerRegistry? _runners;
    private readonly GitHubSweepHealth? _health;
    private readonly TimeProvider _time;

    // A failing check run's annotations, by its id (stoat#169). A completed run never changes, so each is asked for once;
    // what one sweep did not see again is dropped at the next, which keeps this to the runs failing now.
    private Dictionary<string, System.Text.Json.Nodes.JsonNode> _annotations = new(StringComparer.Ordinal);
    private Dictionary<string, System.Text.Json.Nodes.JsonNode> _annotationsSeen = new(StringComparer.Ordinal);

    // What each reference was last seen as (stoat#169): a settled one is read only on a full sweep.
    private readonly Dictionary<string, bool> _settled = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastFullSweep = DateTimeOffset.MinValue;

    /// <summary>
    /// How often a SETTLED reference (a closed issue, a merged or closed PR, one GitHub says is missing) is read again
    /// (stoat#169). Open ones are read every sweep. A plan keeps its done issues for good, and reading 109 closed issues a
    /// minute was most of a repository's cost; a reopen is seen within this long.
    /// </summary>
    public TimeSpan SettledEvery { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>A single sweep query costing more than this is said in the log (stoat#169): one repository's once cost 594.</summary>
    public const int CostlyQuery = 100;

    /// <param name="checkCounts">Where each sweep leaves every open PR's CI counts, in memory only.
    /// Absent, the counts are simply not kept.</param>
    /// <param name="runners">The resident plan runners (stoat#156): one on this machine owning an integration worktree
    /// for the branch a consume node reads is where that pin is read, instead of GitHub. Absent, every pin comes from
    /// GitHub.</param>
    /// <param name="health">Where a spent rate limit is kept (stoat#168): the sweep asks nothing until it resets, and a
    /// never-observed node says why. Absent, a rate-limited sweep is only logged.</param>
    public GitHubPoller(
        IPlanReader plans,
        IObservationRecorder recorder,
        IGitHubQueryClient client,
        ILogger<GitHubPoller> logger,
        CheckCountsCache? checkCounts = null,
        PlanRunners.PlanRunnerRegistry? runners = null,
        GitHubSweepHealth? health = null,
        TimeProvider? time = null)
    {
        _health = health;
        _time = time ?? TimeProvider.System;
        _plans = plans;
        _recorder = recorder;
        _client = client;
        _logger = logger;
        _checkCounts = checkCounts;
        _runners = runners;
    }

    /// <summary>Every "org/repo" → bound numbers pair the current plans reference.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<int>> CollectReferences(IEnumerable<RegisteredPlan> plans)
    {
        var byRepo = new Dictionary<string, SortedSet<int>>();

        foreach (var plan in plans)
        {
            if (plan.Document is not { } document) continue;

            foreach (var node in document.Nodes)
            {
                var number = node.Kind switch
                {
                    PlanNodeKind.Issue => node.Issue,
                    PlanNodeKind.PullRequest => node.PullRequest,
                    _ => null
                };

                if (number is null || node.Repo is null) continue;

                if (!byRepo.TryGetValue(node.Repo, out var numbers))
                {
                    byRepo[node.Repo] = numbers = [];
                }

                numbers.Add(number.Value);
            }

            // The pin-bump PRs consume nodes ride (stoat#226): observed like a pr node's, so the node's merge policy can act on one.
            foreach (var bump in document.BumpPrs.Values)
            {
                if (!byRepo.TryGetValue(bump.Repo, out var numbers)) byRepo[bump.Repo] = numbers = [];
                numbers.Add(bump.Number);
            }

            // The PRs linked to issue nodes (stoat#265), however their bodies are worded: observed like a pr node's too.
            foreach (var linked in document.LinkedPrs.Values.SelectMany(x => x))
            {
                if (!byRepo.TryGetValue(linked.Repo, out var numbers)) byRepo[linked.Repo] = numbers = [];
                numbers.Add(linked.Number);
            }
        }

        return byRepo.ToDictionary(x => x.Key, x => (IReadOnlyCollection<int>)x.Value);
    }

    /// <summary>Every "org/repo" → package set the consume nodes want pin observations for.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> CollectConsumeReferences(
        IEnumerable<RegisteredPlan> plans)
    {
        var byRepo = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var plan in plans)
        {
            if (plan.Document is not { } document) continue;

            foreach (var node in document.Nodes)
            {
                if (node.Kind != PlanNodeKind.Consume || node.Repo is null || node.Package is null) continue;

                if (!byRepo.TryGetValue(node.Repo, out var packages))
                {
                    byRepo[node.Repo] = packages = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                packages.Add(node.Package);
            }
        }

        return byRepo.ToDictionary(x => x.Key, x => (IReadOnlyCollection<string>)x.Value);
    }

    /// <summary>
    /// Every (package, manifest) a consume node pins, grouped by repository and the branch it reads
    /// (stoat#12, stoat#156): one query per group. The manifest is null for the conventional
    /// <c>Directory.Packages.props</c> locations; the branch is null for the remote's default. <c>Implied</c> is
    /// whether any node in the group reads it as a plan's integration branch, and so may fall back to the default
    /// branch while the repository does not have it yet.
    /// </summary>
    public static IReadOnlyDictionary<(string Repo, string? Branch), (IReadOnlyList<(string Package, string? Manifest)> References, bool Implied)>
        CollectPinReferences(IEnumerable<RegisteredPlan> plans)
    {
        var byRepo = new Dictionary<(string, string?), (List<(string, string?)> References, bool Implied)>();

        foreach (var plan in plans)
        {
            if (plan.Document is not { } document) continue;

            foreach (var node in document.Nodes)
            {
                if (node.Kind != PlanNodeKind.Consume || node.Repo is null || node.Package is null) continue;

                var branch = document.PinBranchFor(node);
                var key = (node.Repo, branch.Name);
                var group = byRepo.TryGetValue(key, out var found) ? found : ([], false);
                if (!group.References.Contains((node.Package, node.Manifest))) group.References.Add((node.Package, node.Manifest));
                byRepo[key] = (group.References, group.Implied || branch.Implied);
            }
        }

        return byRepo.ToDictionary(x => x.Key, x => ((IReadOnlyList<(string, string?)>)x.Value.References, x.Value.Implied));
    }

    /// <summary>
    /// The integration worktree a pin for <paramref name="repo"/> on <paramref name="branch"/> can be read from
    /// (stoat#156): a connected plan runner on this machine, checked out from that repository, whose integration
    /// branch is the one the node reads. Null otherwise, and the pin comes from GitHub. The runner's word on the
    /// branch is taken as it is for stale gates (stoat#124): it owns the worktree, so it is the one that can see it.
    /// </summary>
    public static string? IntegrationWorktreeFor(PlanRunners.PlanRunnerRegistry? runners, string repo, string? branch)
    {
        if (runners is null || branch is null) return null;

        return runners.All()
            .Where(x => x.Connected && x.Integration is { } integration && integration.Branch == branch
                        && string.Equals(x.Repository, repo, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(integration.Worktree))
            .OrderByDescending(x => x.RegisteredAt)
            .Select(x => x.Integration!.Worktree)
            .FirstOrDefault();
    }

    /// <summary>
    /// Returns how many observations changed. A repository that fails to answer keeps its
    /// last observations — a poll failure is absence of NEW evidence, not evidence that the
    /// old state went away (the same stance as a crashed worker's Indeterminate).
    /// </summary>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        // A spent rate limit answers nothing until it resets (stoat#168): asking anyway only fills the log.
        if (_health?.PausedAt(_time.GetUtcNow()) == true) return 0;

        var plans = (await _plans.LoadAsync(ct)).All();
        _annotationsSeen = new Dictionary<string, System.Text.Json.Nodes.JsonNode>(StringComparer.Ordinal);
        var changed = await sweepIssues(plans, ct);
        _annotations = _annotationsSeen;
        return _health?.PausedAt(_time.GetUtcNow()) == true ? changed : changed + await sweepPins(plans, ct);
    }

    /// <summary>
    /// The response with its failing check runs' annotations put back (stoat#143, #169): the ones already known from the
    /// cache, the rest in one query per hundred. Without them a failing check is still named, just not its failing tests,
    /// so anything but a spent rate limit leaves the response as it was.
    /// </summary>
    private async Task<string> withAnnotations(string response, CancellationToken ct)
    {
        var failing = GitHubGraph.FailingCheckRunIds(response);
        if (failing.Count == 0) return response;

        var missing = failing.Where(x => !_annotations.ContainsKey(x) && !_annotationsSeen.ContainsKey(x)).ToList();
        foreach (var batch in missing.Chunk(GitHubGraph.AnnotationBatch))
        {
            try
            {
                foreach (var (id, found) in GitHubGraph.ParseAnnotations(await _client.PostQueryAsync(GitHubGraph.AnnotationsQuery(batch), ct)))
                    _annotationsSeen[id] = found;
            }
            catch (Exception e) when (e is not (GitHubRateLimitedException or OperationCanceledException))
            {
                _logger.LogDebug(e, "Could not read the annotations of {Count} failing check run(s)", batch.Length);
            }
        }

        var known = new Dictionary<string, System.Text.Json.Nodes.JsonNode>(StringComparer.Ordinal);
        foreach (var id in failing)
        {
            if (_annotationsSeen.TryGetValue(id, out var seen) || _annotations.TryGetValue(id, out seen))
            {
                _annotationsSeen[id] = seen;
                known[id] = seen;
            }
        }

        return GitHubGraph.WithAnnotations(response, known);
    }

    /// <summary>The limit is spent: pause every sweep until it resets, and say so once rather than once per repository.</summary>
    private void rateLimited(GitHubRateLimitedException e)
    {
        if (_health?.RateLimited(e.ResetAt, _time.GetUtcNow()) != false)
            _logger.LogWarning("GitHub's rate limit is spent; the GitHub sweep pauses until {ResetAt:u}", e.ResetAt);
    }

    private async Task<int> sweepIssues(IReadOnlyList<RegisteredPlan> plans, CancellationToken ct)
    {
        var changed = 0;

        var now = _time.GetUtcNow();
        var references = CollectReferences(plans);
        _health?.Referenced(references.Keys);
        var full = now - _lastFullSweep >= SettledEvery;
        if (full) _lastFullSweep = now;

        foreach (var (repo, all) in references)
        {
            var parts = repo.Split('/');
            var (owner, name) = (parts[0], parts[1]);

            // A reference never seen yet is not settled, so a new node is read on the next sweep, full or not.
            var numbers = full ? all : all.Where(x => !_settled.GetValueOrDefault($"{repo}#{x}")).ToList();
            if (numbers.Count == 0) continue;

            try
            {
                var query = GitHubGraph.BuildQuery(owner, name, numbers);
                var response = await _client.PostQueryAsync(query, ct);
                _health?.Answered(repo);
                if (GitHubGraph.CostOf(response) is { Cost: > CostlyQuery } costly)
                {
                    _logger.LogWarning("GitHub sweep of {Repo} cost {Cost} GraphQL points ({Remaining} left this hour)",
                        repo, costly.Cost, costly.Remaining);
                }

                response = await withAnnotations(response, ct);

                foreach (var observation in GitHubGraph.ParseResponse(owner, name, response, DateTimeOffset.UtcNow))
                {
                    _settled[observation.Ref] = observation.State is "closed" or "merged" or "missing"
                                                && observation.ClosingPrs.All(x => x.State != "open");
                    if (await _recorder.RecordAsync(observation, ct)) changed++;
                }

                // Never recorded: a count, a failing check's name or a merge state that moves with every finished
                // check is progress, not news.
                if (_checkCounts is not null)
                {
                    foreach (var (pullRequest, live) in GitHubGraph.ParseLive(owner, name, response))
                        _checkCounts.Record(pullRequest, live);

                    // The default branch's CI, memory only like the rest (stoat#143): red there is red in every PR cut from it.
                    if (GitHubGraph.ParseDefaultBranch(owner, name, response) is { } health) _checkCounts.RecordBase(health, DateTimeOffset.UtcNow);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GitHubRateLimitedException e)
            {
                rateLimited(e);
                return changed;
            }
            catch (Exception e)
            {
                _health?.Failed(repo, e.Message, _time.GetUtcNow());
                _logger.LogWarning(e, "GitHub sweep failed for {Repo} ({Count} references)", repo, numbers.Count);
            }
        }

        return changed;
    }

    private async Task<int> sweepPins(IReadOnlyList<RegisteredPlan> plans, CancellationToken ct)
    {
        var changed = 0;

        foreach (var ((repo, branch), (references, implied)) in CollectPinReferences(plans))
        {
            var parts = repo.Split('/');
            var (owner, name) = (parts[0], parts[1]);
            var manifests = references.Where(r => r.Manifest is not null).Select(r => r.Manifest!).Distinct().ToList();

            try
            {
                // A branch a run-plan on this machine owns the integration worktree for is read there (stoat#156):
                // that is where the branch IS until somebody pushes it. Anything else comes from GitHub, at the
                // named branch's head or the default branch's.
                var worktree = IntegrationWorktreeFor(_runners, repo, branch);
                string? fellBackTo = null;
                IReadOnlyList<(string Path, string Xml)> files;
                if (worktree is not null)
                {
                    files = PackagePins.ReadFiles(worktree, manifests);
                }
                else
                {
                    var response = await _client.PostQueryAsync(PackagePins.BuildQuery(owner, name, manifests, branch), ct);
                    files = PackagePins.ParseResponse(response, manifests);

                    // A plan's integration branch that this repository does not have yet (run-plan cuts it lazily) is read
                    // from the default branch instead, and the pin says so (decided 2026-10-22). Asked only for a group a
                    // node reads by implication: a branch somebody named reads as not there, as it always did.
                    if (branch is not null && implied && PackagePins.ParseBranch(response) is { Exists: false } facts)
                    {
                        fellBackTo = facts.DefaultBranch ?? "the default branch";
                        files = PackagePins.ParseResponse(await _client.PostQueryAsync(PackagePins.BuildQuery(owner, name, manifests), ct), manifests);
                    }
                }
                // The conventional lookup reads only the conventional files: a manifest some other
                // node named must not quietly start answering for a node that named none.
                var conventional = files.Where(f => PackagePins.ConfigPaths.Contains(f.Path)).ToList();
                var observedAt = DateTimeOffset.UtcNow;

                foreach (var (package, manifest) in references)
                {
                    var (version, source) = manifest is null
                        ? PackagePins.FindPin(conventional, package)
                        : PackagePins.FindPinIn(files, manifest, package);
                    if (await _recorder.RecordAsync(new PackagePin(repo, package, version, source, observedAt, branch, worktree, fellBackTo), ct)) changed++;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GitHubRateLimitedException e)
            {
                rateLimited(e);
                return changed;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Package pin sweep failed for {Repo} on {Branch}", repo, branch ?? "the default branch");
            }
        }

        return changed;
    }
}
