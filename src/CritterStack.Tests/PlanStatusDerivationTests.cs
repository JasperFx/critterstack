using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Supervisor;

namespace CritterStack.Tests;

/// <summary>
/// Plan status is derived ONCE per change and the same derivation serves the page's broadcaster and the supervisor stream's feed
/// (critterstack#22), which each loaded every plan and every observation and ran <see cref="PlanStatus.ForAll"/> on their own before.
/// Derivations are counted through <see cref="PlanStatusDerivations.Count"/>. The rig has its own change signal and a clock the test
/// advances, over a real host's store, so nothing here waits out a debounce or an interval: the host's own live layer runs beside it
/// on the host's signal and touches neither the rig's count nor its consumers.
/// </summary>
public class PlanStatusDerivationTests : IAsyncLifetime
{
    private const string Plan = "stream";

    private const string Document = """
        schema: 1
        plan: stream
        nodes:
          - id: fix
            kind: issue
            repo: JasperFx/bobcat
            issue: 1
          - id: after
            kind: issue
            repo: JasperFx/bobcat
            issue: 2
            depends_on: [fix]
        """;

    private CritterStackHost _host = null!;
    private readonly CoordinationChangeSignal _signal = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private PlanStatusDerivations _derivations = null!;
    private SignalRBatchAccumulator _accumulator = null!;
    private PlanStatusBroadcaster _broadcaster = null!;
    private SupervisorFeed _feed = null!;
    private readonly List<BackgroundService> _started = [];
    private readonly List<PlanStatusUpdated> _pushed = [];

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("plan_status_derivation");
        _derivations = new PlanStatusDerivations(_signal, _host.Plans, _host.Reader, NullLogger<PlanStatusDerivations>.Instance, _clock);
        _accumulator = new SignalRBatchAccumulator(_host.Services, NullLogger<SignalRBatchAccumulator>.Instance);
        _broadcaster = new PlanStatusBroadcaster(_derivations, _accumulator, NullLogger<PlanStatusBroadcaster>.Instance);
        _feed = new SupervisorFeed(_host.Events, _derivations, _host.Store, NullLogger<SupervisorFeed>.Instance, clock: _clock);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var service in _started) await service.StopAsync(CancellationToken.None);
        await _host.DisposeAsync();
    }

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private async Task start(params BackgroundService[] services)
    {
        foreach (var service in services)
        {
            await service.StartAsync(ct);
            _started.Add(service);
        }
    }

    private async Task seed()
        => (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();

    private Task observeIssue(int number, string state, params ClosingPr[] prs)
        => _host.Recorder.RecordAsync(new GitHubObservation($"JasperFx/bobcat#{number}", "issue", state, $"issue {number}", [], [], prs, false,
            DateTimeOffset.UtcNow), ct);

    /// <summary>Everything the broadcaster has pushed for the plan so far, oldest first.</summary>
    private List<PlanStatusUpdated> pushed()
    {
        while (_accumulator.DrainOnce() is { } batch)
            _pushed.AddRange(batch.Items.Select(x => x.Data).OfType<PlanStatusUpdated>().Where(x => x.Slug == Plan));
        return _pushed;
    }

    /// <summary>Wait for a consumer running on its own loop to have done something. A condition, not a time: the test fails only
    /// if the condition never holds.</summary>
    private static void until(Func<bool> condition, string because)
        => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(30)).ShouldBeTrue(because);

    private static string? statusOf(PlanStatusUpdated update, string node) => update.Status.Nodes.Single(x => x.Id == node).Status;

    [Fact]
    public async Task one_derivation_per_change_serves_both_the_page_and_the_stream()
    {
        _derivations.Debounce = TimeSpan.Zero;
        await start(_derivations, _broadcaster, _feed);

        // The feed's first pass derives on its own (nothing was derived yet) and records the stream's baseline.
        until(() => _derivations.Count == 1 && _derivations.Latest is not null, "the feed's first pass derives");

        await seed();
        await observeIssue(1, "open");
        await observeIssue(2, "open");
        var before = _host.Events.LastStored;
        var from = _host.Events.End;
        _signal.Pulse();

        until(() => pushed().Count > 0, "the page was pushed the change");
        until(() => _host.Events.LastStored > before, "the stream said the change");

        _derivations.Count.ShouldBe(2, "one derivation for the feed's first pass and ONE for the change, not one per consumer");
        var derivation = _derivations.Latest!;
        derivation.Sequence.ShouldBe(2);

        // The page was pushed that derivation's own status, not one it made for itself...
        pushed().Last().Status.ShouldBeSameAs(derivation.Statuses[Plan]);

        // ...and the stream said what that derivation shows.
        var said = (await _host.Events.ReadAsync(from, 100, ct)).Events;
        said.ShouldContain(x => x.Kind == SupervisorKinds.NeedAppeared && x.Need == "claim" && x.Nodes.Single().Node == "fix");
    }

    [Fact]
    public async Task the_interval_pass_reuses_a_fresh_derivation_and_derives_alone_when_none_is()
    {
        await seed();
        await observeIssue(1, "open");
        await observeIssue(2, "open");

        // A change's derivation, handed to the feed as the derivation loop hands it.
        await _feed.PassAsync(await _derivations.DeriveAsync(ct), ct);
        _derivations.Count.ShouldBe(1);

        // Nothing changed and it is young: the interval pass takes it.
        (await _feed.IntervalPassAsync(ct)).ShouldBeEmpty();
        (await _feed.IntervalPassAsync(ct)).ShouldBeEmpty();
        _derivations.Count.ShouldBe(1, "the interval pass reused the fresh derivation");

        // Older than FreshFor: what moves with no event may have moved, so it derives alone.
        _clock.Advance(_feed.FreshFor);
        await _feed.IntervalPassAsync(ct);
        _derivations.Count.ShouldBe(2, "a derivation as old as FreshFor is not fresh");

        // ...and the one it made is fresh for the next.
        await _feed.IntervalPassAsync(ct);
        _derivations.Count.ShouldBe(2);

        // A change since the latest derivation began: not fresh, however young. The pass derives and says the change.
        await observeIssue(1, "closed");
        _signal.Pulse();
        var closed = await _feed.IntervalPassAsync(ct);
        _derivations.Count.ShouldBe(3, "the store changed since the latest derivation");
        closed.ShouldContain(x => x.Kind == SupervisorKinds.NodeStatus && x.Nodes.Single().Node == "fix" && x.State == "done");
    }

    [Fact]
    public async Task a_burst_of_changes_is_derived_once_and_ends_in_the_right_page_and_stream()
    {
        await seed();
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "pending", HeadSha: "aaa1111aaa"));
        await observeIssue(2, "open");

        // What the page and the stream know before the burst.
        var first = await _derivations.DeriveAsync(ct);
        _broadcaster.Push(first).ShouldBe(1);
        await _feed.PassAsync(first, ct);
        pushed().Count.ShouldBe(1);
        var before = _host.Events.LastStored;
        var from = _host.Events.End;

        // The interval pass never fires here (the clock moves only by the debounce), so every derivation counted is a change's.
        _feed.Interval = TimeSpan.FromDays(1);
        _feed.FreshFor = TimeSpan.FromDays(1);
        await start(_derivations, _broadcaster, _feed);

        // A burst: red, a push that went green, merged and closed, each change pulsing the signal, all inside one debounce.
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "failure", HeadSha: "aaa1111aaa"));
        _signal.Pulse();
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "success", HeadSha: "ccc2222ccc"));
        _signal.Pulse();
        await observeIssue(1, "closed", new ClosingPr(5, "merged", true, "success", HeadSha: "ccc2222ccc", MergeCommit: "ddd3333ddd",
            MergedAt: DateTimeOffset.UtcNow, Base: "main"));
        _signal.Pulse();

        // The debounce runs out on the test's clock. The derivation loop may not have reached its delay yet, so step the clock
        // until it has derived; nothing else here waits on this clock.
        until(() =>
        {
            _clock.Advance(_derivations.Debounce);
            return _derivations.Count == 2;
        }, "the burst was derived");
        until(() => pushed().Count == 2, "the page was pushed the burst");
        until(() => _host.Events.LastStored > before, "the stream said the burst");

        _derivations.Count.ShouldBe(2, "three changes in one debounce are one derivation");

        // The page ends where the store does.
        statusOf(pushed().Last(), "fix").ShouldBe("done");
        pushed().Last().Status.ShouldBeSameAs(_derivations.Latest!.Statuses[Plan]);

        // The stream says the burst's net change, once.
        var said = (await _host.Events.ReadAsync(from, 100, ct)).Events;
        said.Single(x => x.Kind == SupervisorKinds.PrMerged).Sha.ShouldBe("ddd3333ddd");
        said.Single(x => x.Kind == SupervisorKinds.IssueClosed).Issue.ShouldBe(1);
        said.Single(x => x.Kind == SupervisorKinds.NodeStatus && x.Nodes.Single().Node == "fix").State.ShouldBe("done");
        // An issue with an open PR waits on the PR, never on a claim (critterstack#61): its merge is what clears.
        said.ShouldContain(x => x.Kind == SupervisorKinds.NeedCleared && x.Need == NodeNeeds.Merge && x.Nodes.Single().Node == "fix");

        // Nothing changed since: another pass over the same derivation says nothing, and the page is pushed nothing.
        (await _feed.IntervalPassAsync(ct)).ShouldBeEmpty();
        _broadcaster.Push(_derivations.Latest!).ShouldBe(0);
    }

    [Fact]
    public async Task an_older_derivation_never_steps_the_page_or_the_stream_back()
    {
        await seed();
        await observeIssue(1, "open");
        await observeIssue(2, "open");
        var older = await _derivations.DeriveAsync(ct);

        await observeIssue(1, "closed");
        var newer = await _derivations.DeriveAsync(ct);
        _broadcaster.Push(newer).ShouldBe(1);
        await _feed.PassAsync(newer, ct);

        _broadcaster.Push(older).ShouldBe(0);
        (await _feed.PassAsync(older, ct)).ShouldBeEmpty();
        statusOf(pushed().Last(), "fix").ShouldBe("done");
    }
}
