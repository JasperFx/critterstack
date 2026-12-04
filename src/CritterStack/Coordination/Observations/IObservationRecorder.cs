using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Sessions;
using Wolverine;
using Wolverine.Runtime;

namespace CritterStack.Coordination.Observations;

/// <summary>
/// Where a poller puts what it saw. The one seam between "fetch and parse the wire" (the
/// pollers, unit-testable against fakes) and "decide whether it is news and record it" (the
/// handlers, against a real store). Each call returns whether the observation changed anything,
/// which is all a sweep ever wanted to know.
/// </summary>
public interface IObservationRecorder
{
    Task<bool> RecordAsync(GitHubObservation observation, CancellationToken ct);
    Task<bool> RecordAsync(PackagePin pin, CancellationToken ct);
    Task<bool> RecordAsync(NuGetObservation observation, CancellationToken ct);
    Task<bool> RecordAsync(BobcatObservation observation, CancellationToken ct);
    Task<bool> RecordAsync(SpecEvidenceObservation observation, CancellationToken ct);
    Task<bool> RecordAsync(AgentSessionObservation observation, CancellationToken ct);

    /// <summary>First capture wins; a later call for the same plan node is a no-op.</summary>
    Task CaptureBaselineAsync(string plan, string nodeId, string baselineVersion, CancellationToken ct);
}

/// <summary>
/// The production recorder: every observation is a command invoked inline through Wolverine,
/// so the store-agnostic handlers in <see cref="ObservationHandler"/> do the deciding and the
/// committing. Built on the runtime rather than an injected <c>IMessageBus</c> because the
/// pollers are singletons and the bus is scoped.
/// </summary>
public sealed class WolverineObservationRecorder : IObservationRecorder
{
    private readonly IWolverineRuntime _runtime;
    private readonly Supervisor.ObservationReads? _reads;

    /// <param name="reads">When each subject was last read, news or not: the clock an asserted observation is judged by
    /// (critterstack#8). Absent, nothing is judged.</param>
    public WolverineObservationRecorder(IWolverineRuntime runtime, Supervisor.ObservationReads? reads = null)
    {
        _runtime = runtime;
        _reads = reads;
    }

    private IMessageBus bus() => new MessageBus(_runtime);

    public async Task<bool> RecordAsync(GitHubObservation observation, CancellationToken ct)
    {
        var changed = (await bus().InvokeAsync<ObservationOutcome>(new RecordGitHubObservation(observation), ct)).Changed;
        // After the record, so a judge that sees the read also sees what it observed.
        _reads?.Read(Supervisor.ObservationReads.GitHub(observation.Ref), observation.ObservedAt);
        return changed;
    }

    public async Task<bool> RecordAsync(PackagePin pin, CancellationToken ct)
        => (await bus().InvokeAsync<ObservationOutcome>(new RecordPackagePinObservation(pin), ct)).Changed;

    public async Task<bool> RecordAsync(NuGetObservation observation, CancellationToken ct)
    {
        var changed = (await bus().InvokeAsync<ObservationOutcome>(new RecordPackageFeedObservation(observation), ct)).Changed;
        // A feed that could not be asked read nothing.
        if (observation.Error is null) _reads?.Read(Supervisor.ObservationReads.Feed(observation.Feed, observation.Package), observation.ObservedAt);
        return changed;
    }

    public async Task<bool> RecordAsync(BobcatObservation observation, CancellationToken ct)
        => (await bus().InvokeAsync<ObservationOutcome>(new RecordBobcatRunsObservation(observation), ct)).Changed;

    public async Task<bool> RecordAsync(SpecEvidenceObservation observation, CancellationToken ct)
        => (await bus().InvokeAsync<ObservationOutcome>(new RecordSpecEvidenceObservation(observation), ct)).Changed;

    public async Task<bool> RecordAsync(AgentSessionObservation observation, CancellationToken ct)
        => (await bus().InvokeAsync<ObservationOutcome>(new RecordAgentSessionObservation(observation), ct)).Changed;

    public Task CaptureBaselineAsync(string plan, string nodeId, string baselineVersion, CancellationToken ct)
        => bus().InvokeAsync<ObservationOutcome>(new CapturePublishBaseline(plan, nodeId, baselineVersion), ct);
}

/// <summary>
/// The in-memory recorder: folds straight into an <see cref="ObservationStores"/> snapshot,
/// using the same change detection the caches always had. For tests that drive a poller and
/// read the status derivation without standing up a store — the handler path is covered
/// separately against the real one.
/// </summary>
public sealed class InMemoryObservationRecorder : IObservationRecorder
{
    private readonly ObservationStores _stores;

    public InMemoryObservationRecorder(ObservationStores stores)
    {
        _stores = stores;
    }

    public Task<bool> RecordAsync(GitHubObservation observation, CancellationToken ct)
        => Task.FromResult(_stores.GitHub.Upsert(observation));

    public Task<bool> RecordAsync(PackagePin pin, CancellationToken ct)
        => Task.FromResult(_stores.Pins.Upsert(pin));

    public Task<bool> RecordAsync(NuGetObservation observation, CancellationToken ct)
        => Task.FromResult(_stores.NuGet.Upsert(observation));

    public Task<bool> RecordAsync(BobcatObservation observation, CancellationToken ct)
        => Task.FromResult(_stores.Runs.Upsert(observation));

    public Task<bool> RecordAsync(SpecEvidenceObservation observation, CancellationToken ct)
        => Task.FromResult(_stores.Specs.Upsert(observation));

    public Task<bool> RecordAsync(AgentSessionObservation observation, CancellationToken ct)
        => Task.FromResult(_stores.Sessions.Upsert(observation));

    public Task CaptureBaselineAsync(string plan, string nodeId, string baselineVersion, CancellationToken ct)
    {
        _stores.Baselines.Capture(plan, nodeId, baselineVersion);
        return Task.CompletedTask;
    }
}
