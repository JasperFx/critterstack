using CritterStack.Coordination.Live;
using CritterStack.Coordination.Plans;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wolverine;
using Wolverine.Runtime;

namespace CritterStack.Coordination.Merging;

/// <summary>
/// Merge-when-green as a service an agent requests (critterstack#39). On every derivation the plan page is pushed from (and every
/// <see cref="Interval"/> with none, since a check that may be cancelled is the sweep's memory), each open request is decided by
/// <see cref="MergeWhenGreen.Decide"/> over the same status the card shows. A request whose PR is green, mergeable and first in the merge
/// order is merged, exactly its green head, with the repository's method, through <see cref="IPullRequestMerger"/>: one at a time, the attempt
/// recorded before the command runs. A refusal is recorded and handed to a person; nothing is retried. It starts nothing and merges nothing
/// no agent asked for.
/// </summary>
public sealed class MergeWhenGreenService : BackgroundService
{
    private readonly PlanStatusDerivations _derivations;
    private readonly IWolverineRuntime _runtime;
    private readonly IPullRequestMerger _merger;
    private readonly ILogger<MergeWhenGreenService> _logger;
    private readonly TimeProvider _clock;
    private readonly IServiceProvider? _services;
    private long _passedSequence = -1;

    /// <summary>The merges this process started: a request found merging that is not one of them was cut off by a restart.</summary>
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);

    public MergeWhenGreenService(PlanStatusDerivations derivations, IWolverineRuntime runtime, IPullRequestMerger merger,
        ILogger<MergeWhenGreenService> logger, TimeProvider? clock = null, IServiceProvider? services = null)
    {
        _services = services;
        _derivations = derivations;
        _runtime = runtime;
        _merger = merger;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The longest it goes without a pass when no derivation arrives.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Only a server that binds with Kestrel merges: an in-process test host never runs gh against GitHub.
        if (_services is not null && !Hosting.DefaultAddress.BindsSockets(_services)) return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var next = _derivations.Next;
                if (_derivations.Latest is { } latest && latest.Sequence > Interlocked.Read(ref _passedSequence))
                {
                    await PassAsync(latest, stoppingToken);
                    continue;
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var first = await Task.WhenAny(next, Task.Delay(Interval, _clock, timeout.Token));
                stoppingToken.ThrowIfCancellationRequested();
                timeout.Cancel();
                if (first != next) await PassAsync(await _derivations.DeriveAsync(stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "A merge-when-green pass failed");
                try { await Task.Delay(Interval, _clock, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>One pass over a derivation: what it did, one line per request it acted on. Public so tests drive it.</summary>
    public async Task<IReadOnlyList<string>> PassAsync(PlanDerivation derivation, CancellationToken ct)
    {
        Interlocked.Exchange(ref _passedSequence, Math.Max(Interlocked.Read(ref _passedSequence), derivation.Sequence));

        var open = derivation.Stores.MergeRequests.Where(x => MergeRequestStates.IsOpen(x.State)).ToList();
        if (open.Count == 0) return [];

        var views = derivation.Statuses.Values
            .SelectMany(p => p.Nodes.Select(n => (Key: PlanRefs.Qualify(p.Slug, n.Id), View: n)))
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().View, StringComparer.Ordinal);
        var deps = derivation.Registry.All().Where(x => x.IsValid)
            .SelectMany(p => p.Document!.Nodes.Select(n => (Key: PlanRefs.Qualify(p.Slug, n.Id), Deps: n.DependsOn.Select(d => PlanRefs.Resolve(p.Slug, d)).ToArray())))
            .ToDictionary(x => x.Key, x => x.Deps, StringComparer.Ordinal);

        var did = new List<string>();
        foreach (var request in open.OrderBy(x => x.RequestedAt))
        {
            var key = PlanRefs.Qualify(request.Plan, request.Node);
            if (_inFlight.Contains(key)) continue;

            if (!views.TryGetValue(key, out var view))
            {
                did.Add(await outcomeAsync(request, false, null, null, $"{key} is no longer in an active plan", ct));
                continue;
            }

            var decision = MergeWhenGreen.Decide(request, view, PlanStatus.MergeUpstreamOf(key, views, deps),
                PlanStatus.MergeMethodOf(view, derivation.Stores.Repositories));

            if (request.State == MergeRequestStates.Merging && decision.Step != MergeStep.Merged)
            {
                // This process never started it: a restart cut it off, and nobody can say whether gh got as far as GitHub. Never retried.
                did.Add(await outcomeAsync(request, false, request.AttemptedPr, request.Head,
                    $"critterstack stopped while merging #{request.AttemptedPr} at {MergeWhenGreen.Short(request.Head ?? "")}: look at the PR, then ask again", ct));
                continue;
            }

            switch (decision.Step)
            {
                case MergeStep.Merged:
                    did.Add(await outcomeAsync(request, true, decision.Pr, decision.Head, null, ct));
                    break;
                case MergeStep.Refuse:
                    did.Add(await outcomeAsync(request, false, decision.Pr, decision.Head, decision.Why, ct));
                    break;
                case MergeStep.Merge:
                    did.Add(await mergeAsync(request, decision, ct));
                    break;
            }
        }

        return did;
    }

    private async Task<string> mergeAsync(MergeRequestRecord request, MergeDecision decision, CancellationToken ct)
    {
        var key = PlanRefs.Qualify(request.Plan, request.Node);
        var bus = new MessageBus(_runtime);
        var attempt = await bus.InvokeAsync<MergeRequestResult>(
            new RecordMergeAttempt(request.Plan, request.Node, decision.Repository!, decision.Pr!.Value, decision.Head!, decision.Method!), ct);
        if (!attempt.Succeeded) return $"{key}: {string.Join("; ", attempt.Errors)}";

        _inFlight.Add(key);
        try
        {
            _logger.LogInformation("Merging {Repository}#{Pr} at {Head} ({Method}) for {Node}, as {By} asked", decision.Repository, decision.Pr,
                decision.Head, decision.Method, key, request.By);
            var result = await _merger.MergeAsync(decision.Repository!, decision.Pr.Value, decision.Head!, decision.Method!, ct);
            return await outcomeAsync(request, result.Merged, decision.Pr, decision.Head,
                result.Merged ? null : $"gh pr merge refused: {(result.Output.Length > 0 ? result.Output : "no reason given")}", ct);
        }
        finally
        {
            _inFlight.Remove(key);
        }
    }

    private async Task<string> outcomeAsync(MergeRequestRecord request, bool merged, int? pr, string? head, string? reason, CancellationToken ct)
    {
        var key = PlanRefs.Qualify(request.Plan, request.Node);
        await new MessageBus(_runtime).InvokeAsync<MergeRequestResult>(new RecordMergeOutcome(request.Plan, request.Node, merged, pr, head, reason), ct);
        if (!merged) _logger.LogWarning("Did not merge for {Node}: {Reason}", key, reason);
        return merged ? $"{key}: merged #{pr}" : $"{key}: refused: {reason}";
    }
}
