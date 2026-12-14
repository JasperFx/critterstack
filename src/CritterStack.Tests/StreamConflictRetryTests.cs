using Shouldly;
using JasperFx.Events.Documents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using CritterStack.Coordination;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;
using Wolverine;
using Wolverine.Runtime;

namespace CritterStack.Tests;

/// <summary>
/// Two steps of one gate finishing in the same instant race on the gate's one evidence stream. The loser's append is retried by the
/// gate handlers' Wolverine error policy (<see cref="StreamConflicts.Retry"/>, critterstack#89, where a hand-rolled retry stood before),
/// each attempt a new handler invocation that fetches the stream again, so a step that passed is never left unrecorded; a race lost on
/// every attempt is a 409, never a 500.
/// </summary>
public class StreamConflictRetryTests : IAsyncLifetime
{
    private const string Plan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: suite-green
            kind: test-run-gate
            steps:
              - id: core
                run: dotnet test --project src/CoreTests
              - id: http
                run: dotnet test --project src/HttpTests
        """;

    /// <summary>
    /// Lands another step's start on the gate's stream when the handler reads the plans, which it does after its stream was fetched
    /// and before it appends: the very interleaving two finishing steps produce, forced, as many times as it is armed for.
    /// </summary>
    /// <remarks>Armed for the calling test's own async flow only: the host's status broadcaster reads the plans too, in
    /// the background, and must not set the interference off before the handler under test has fetched its stream. The competing
    /// start reads the plans in the same flow, and never interferes with itself.</remarks>
    private sealed class InterferingPlanReader(IDocumentSessionFactory store, Func<IMessageBus> bus) : IPlanReader
    {
        private sealed class Arming
        {
            public int Remaining;
            public bool Competing;
            public int HandlerLoads;
        }

        private readonly CritterStackPlanReader _inner = new(store);
        private readonly AsyncLocal<Arming?> _armed = new();

        public int Interfered;

        /// <summary>The loads the handler under test made in the armed flow: one per attempt, for a finish.</summary>
        public int HandlerLoads => _armed.Value?.HandlerLoads ?? 0;

        public void Arm(int times = 1) => _armed.Value = new Arming { Remaining = times };

        public async Task<PlanRegistry> LoadAsync(CancellationToken ct)
        {
            if (_armed.Value is { Competing: false } armed)
            {
                armed.HandlerLoads++;
                if (armed.Remaining > 0)
                {
                    armed.Remaining--;
                    armed.Competing = true;
                    try
                    {
                        Interlocked.Increment(ref Interfered);
                        var result = await bus().InvokeAsync<GateCommandResult>(
                            new RecordGateRunStarted("epic", "suite-green", Guid.NewGuid(), "http", "dotnet test --project src/HttpTests", null, false, "box"), ct);
                        result.Appended.ShouldBeTrue();
                    }
                    finally
                    {
                        armed.Competing = false;
                    }
                }
            }

            return await _inner.LoadAsync(ct);
        }
    }

    private CritterStackHost _host = null!;
    private InterferingPlanReader _reader = null!;

    private CancellationToken ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("stream-conflict-retry", opts =>
            opts.Services.AddSingleton<IPlanReader>(sp => _reader = new InterferingPlanReader(
                sp.GetRequiredService<IDocumentSessionFactory>(), () => new MessageBus(sp.GetRequiredService<Wolverine.Runtime.IWolverineRuntime>()))));
        _ = _host.Plans; // resolve it, so _reader is set
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("epic", Plan, "test"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private async Task<GateEvidence> evidenceAsync()
    {
        await using var session = _host.Services.GetRequiredService<IDocumentSessionFactory>().QuerySession();
        return (await session.LoadAsync<GateEvidence>(GateEvidence.KeyFor("epic", "suite-green"), ct))!;
    }

    // The 200 case of the endpoint's union, as the wire carries it.
    private static string ok(GateRunOutcome result)
        => System.Text.Json.JsonSerializer.Serialize(result.Value.ShouldBeOfType<GateRunRecorded>(),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

    private async Task<Guid> coreStartedAsync()
    {
        var core = Guid.NewGuid();
        (await _host.Bus.InvokeAsync<GateCommandResult>(
            new RecordGateRunStarted("epic", "suite-green", core, "core", "dotnet test --project src/CoreTests", null, false, "box"), ct)).Appended.ShouldBeTrue();
        return core;
    }

    [Fact]
    public async Task a_retried_attempt_fetches_the_stream_again_and_its_append_lands()
    {
        var core = await coreStartedAsync();

        // The http step's start lands between this finish's read of the stream and its append: the first attempt's save is a real
        // conflict from the store, and the second attempt reads the stream the start moved, so its append lands.
        _reader.Arm();
        var result = await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished("epic", "suite-green", core, 0, TimeSpan.FromSeconds(3)), ct);

        _reader.Interfered.ShouldBe(1, "the conflict was forced");
        _reader.HandlerLoads.ShouldBe(2, "the handler ran twice: the attempt that lost the race, and the retry");
        result.Appended.ShouldBeTrue();

        var evidence = await evidenceAsync();
        evidence.Runs["core"].ExitCode.ShouldBe(0, "the step that passed is recorded as passed");
        evidence.Runs["core"].Finished.ShouldBeTrue();
        evidence.Runs["http"].Finished.ShouldBeFalse("the racing start landed too");
    }

    [Fact]
    public async Task a_finish_that_races_another_steps_append_is_retried_and_recorded()
    {
        var core = await coreStartedAsync();

        _reader.Arm();
        var result = await GateEndpoints.FinishRun("epic", "suite-green", core, new GateRunFinishRequest(0, 3), _host.Bus, ct);

        _reader.Interfered.ShouldBe(1, "the conflict was forced");
        ok(result).ShouldBe($"{{\"runId\":\"{core}\",\"recorded\":true}}");
        (await evidenceAsync()).Runs["core"].Finished.ShouldBeTrue();
    }

    [Fact]
    public async Task a_start_that_races_another_steps_append_is_retried_and_recorded()
    {
        _reader.Arm();
        var run = Guid.NewGuid();
        var result = await GateEndpoints.StartRun("epic", "suite-green",
            new GateRunStartRequest(run, "core", "dotnet test --project src/CoreTests", null, false, "box"), _host.Bus, _host.Plans, _host.Reader, ct);

        _reader.Interfered.ShouldBe(1);
        ok(result).ShouldBe($"{{\"runId\":\"{run}\",\"recorded\":true}}");
        (await evidenceAsync()).Runs.Keys.ShouldBe(["core", "http"], ignoreOrder: true);
    }

    [Fact]
    public async Task a_race_lost_on_every_attempt_is_a_409_after_a_bounded_number_of_them()
    {
        var core = await coreStartedAsync();

        _reader.Arm(int.MaxValue);
        var result = await GateEndpoints.FinishRun("epic", "suite-green", core, new GateRunFinishRequest(0, 3), _host.Bus, ct);

        _reader.HandlerLoads.ShouldBe(StreamConflicts.Attempts, "every attempt ran the handler again, and no more than that");
        var problem = result.Value.ShouldBeOfType<ProblemDetails>();
        problem.Status.ShouldBe(409);
        Refusals.ErrorsOf(problem).ShouldHaveSingleItem().ShouldContain("kept moving under this append");
        (await evidenceAsync()).Runs["core"].Finished.ShouldBeFalse("nothing was recorded for the finish");
    }

    [Fact]
    public void only_a_store_conflict_is_retried()
    {
        StreamConflicts.IsConflict(new JasperFx.ConcurrencyException("stream moved", typeof(GateEvidence), "gate/epic/suite-green")).ShouldBeTrue();
        StreamConflicts.IsConflict(new AggregateException(new JasperFx.ConcurrencyException("stream moved", typeof(GateEvidence), "x"))).ShouldBeTrue();
        StreamConflicts.IsConflict(new InvalidOperationException("wrapped", new JasperFx.ConcurrencyException("moved", typeof(GateEvidence), "x"))).ShouldBeTrue();
        StreamConflicts.IsConflict(new InvalidOperationException("not a conflict")).ShouldBeFalse();
        StreamConflicts.Cooldowns.ShouldAllBe(x => x > TimeSpan.Zero && x < TimeSpan.FromSeconds(1));
    }
}
