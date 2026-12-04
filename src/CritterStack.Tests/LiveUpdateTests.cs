using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// Issue #3: the store is the coordination bus. An event appended to the store reaches the
/// Fisher → Wolverine subscription, pulses <see cref="CoordinationChangeSignal"/>, wakes an
/// awaiting MCP tool, and the broadcaster pushes the re-derived plan status. These tests wait
/// on the real async daemon, so the bounds are generous — what they assert is that it happens
/// at all, and well inside the old polling cadence.
/// </summary>
public class LiveUpdateTests : IAsyncLifetime
{
    private readonly string _plansPath =
        Path.Combine(Path.GetTempPath(), "critterstack-tests", $"live_plans_{Guid.NewGuid():N}");

    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "epic.yaml"),
            """
            schema: 1
            plan: epic
            nodes:
              - id: first
                kind: issue
                repo: JasperFx/bobcat
                issue: 1
              - id: second
                kind: issue
                repo: JasperFx/bobcat
                issue: 2
                depends_on: [first]
            """);

        _host = await CritterStackHost.StartAsync("live", plansPath: _plansPath);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_plansPath, recursive: true); }
        catch { }
    }

    private CancellationToken ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// How many coordination events this test's streams actually hold. Every one of them is in
    /// <see cref="CoordinationEvents.All"/>, so the subscription relays each as exactly one pulse —
    /// which makes this the exact number of pulses to expect, rather than a number to guess at.
    /// </summary>
    private async Task<long> relayedEventCountAsync()
    {
        await using var session = _host.Store.QuerySession();

        var plan = await session.Events.FetchStreamAsync(PlanRecord.KeyFor("epic"), token: ct);
        var issue = await session.Events.FetchStreamAsync(
            GitHubIssueState.KeyFor("JasperFx/bobcat#1"), token: ct);

        return plan.Count + issue.Count;
    }

    /// <summary>Wait for the relay to catch up to <paramref name="target"/> pulses, or give up.</summary>
    private async Task waitForPulsesAsync(long target)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);

        while (_host.Signal.Version < target && DateTimeOffset.UtcNow < deadline)
        {
            await CoordinationChangeSignal.WaitAsync(
                _host.Signal.Changed, TimeSpan.FromMilliseconds(250), ct);
        }
    }

    private Task observeIssue(int number, string state)
        => _host.Recorder.RecordAsync(new GitHubObservation(
            $"JasperFx/bobcat#{number}", "issue", state, "t", [], [], [], false, DateTimeOffset.UtcNow), ct);

    [Fact]
    public async Task an_event_in_the_store_pulses_the_change_signal()
    {
        var changed = _host.Signal.Changed;

        await observeIssue(1, "open");

        (await CoordinationChangeSignal.WaitAsync(changed, TimeSpan.FromSeconds(15), ct))
            .ShouldBeTrue("the subscription never relayed the event");
    }

    [Fact]
    public async Task a_claim_pulses_the_change_signal_too()
    {
        var changed = _host.Signal.Changed;

        await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode("epic/first", "epic", "first", "agent-a", TimeSpan.FromMinutes(5)), ct);

        (await CoordinationChangeSignal.WaitAsync(changed, TimeSpan.FromSeconds(15), ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task the_same_observation_twice_does_not_pulse_again()
    {
        // ⚠️ This asserts a NEGATIVE against a background relay, and no amount of waiting proves
        // one: the async daemon is still draining this class's plan import (PlanCreated and a
        // NodeAdded per node) while the test runs, so any Task.Delay is a guess about a worker's
        // pace. The delay that used to
        // stand here lost that guess about a third of the time under full-suite load, and it read
        // as a spurious pulse from the observation under test rather than as a straggler.
        //
        // The relay delivers IN ORDER, so a marker makes it exact instead. Everything below is
        // sequenced: the import, one observation, a repeat that appends nothing
        // (ObservationRecordingTests pins that), and finally a change that does. Once the relay has
        // delivered as many pulses as the store holds events, every earlier pulse has landed too —
        // and a pulse from the no-op would have been one of them.
        await observeIssue(1, "open");

        // Claim one, and it needs no clock at all: a repeat appends NOTHING. Counted either side
        // of the repeat rather than read once at the end — an expected count taken from the store
        // after the fact would include the very event this test exists to prove absent, and the
        // assertion would pass no matter what the handler did.
        var before = await relayedEventCountAsync();
        await observeIssue(1, "open");
        (await relayedEventCountAsync()).ShouldBe(before, "the repeat appended an event");

        // Claim two: nothing pulsed for it either. The relay delivers IN ORDER, so once it has
        // caught up with a LATER event every earlier pulse has landed — a pulse from the repeat
        // would be among them, and the count would overshoot.
        await observeIssue(1, "closed"); // the marker: news again

        var expected = await relayedEventCountAsync();
        await waitForPulsesAsync(expected);

        _host.Signal.Version.ShouldBe(expected);
    }

    [Fact]
    public async Task await_dependencies_wakes_on_the_upstream_closing_not_on_a_timer()
    {
        await observeIssue(1, "open");
        await observeIssue(2, "open");

        // A long timeout: if the await ever returned "ready" only because its backstop tick
        // fired, it would still be correct, but it would take ~5s per tick; push should make it
        // near-instant after the close.
        var pending = PlanTools.AwaitDependencies(
            _host.Plans, _host.Reader, _host.Signal, "epic", "second", timeoutSeconds: 120, cancellationToken: ct);

        await Task.Delay(300, ct);
        var clock = Stopwatch.StartNew();
        await observeIssue(1, "closed");

        var result = System.Text.Json.JsonDocument.Parse(await pending).RootElement;
        clock.Stop();

        result.GetProperty("outcome").GetString().ShouldBe("ready");
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(4.5), "the await waited out a backstop tick instead of waking on the event");
    }

    [Fact]
    public async Task the_broadcaster_pushes_the_re_derived_status_when_the_store_changes()
    {
        await observeIssue(1, "closed");

        // Drive the broadcaster rather than wait out its debounce. The host's own loop runs beside this call, so under
        // load it may push first, or queue a frame of its own (Single() saw two): whichever path pushed, the
        // NEWEST frame for the plan is the re-derived status.
        await _host.Services.GetRequiredService<PlanStatusBroadcaster>().BroadcastAsync(ct);

        var updates = drainAll().Where(x => x.Type == "plan_status_updated").Select(x => x.Data).OfType<PlanStatusUpdated>()
            .Where(x => x.Slug == "epic").ToList();
        updates.ShouldNotBeEmpty();
        updates.Last().Status.Nodes.Single(x => x.Id == "first").Status.ShouldBe("done");

        // Nothing changed since: nothing pushed.
        (await _host.Services.GetRequiredService<PlanStatusBroadcaster>().BroadcastAsync(ct)).ShouldBe(0);
        _host.Accumulator.DrainOnce().ShouldBeNull();
    }

    private List<BatchedWebSocketItem> drainAll()
    {
        var items = new List<BatchedWebSocketItem>();
        while (_host.Accumulator.DrainOnce() is { } batch) items.AddRange(batch.Items);
        return items;
    }

    [Fact]
    public async Task the_broadcaster_runs_on_its_own_when_the_store_changes()
    {
        await observeIssue(1, "open");

        // The hosted loop: wait for change → debounce → broadcast → enqueue. Poll the
        // accumulator until the frame shows up.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        BatchedWebSocketPayload? batch = null;
        while (batch is null && DateTime.UtcNow < deadline)
        {
            batch = _host.Accumulator.DrainOnce();
            if (batch is null) await Task.Delay(100, ct);
        }

        batch.ShouldNotBeNull("no plan_status_updated was pushed");
        batch.Items.Select(x => x.Type).ShouldContain("plan_status_updated");
    }
}
