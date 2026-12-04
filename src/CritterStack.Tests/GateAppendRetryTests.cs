using Shouldly;
using JasperFx.Events.Documents;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using CritterStack.Coordination;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;
using Wolverine;
using Wolverine.Runtime;

namespace CritterStack.Tests;

/// <summary>
/// Two steps of one gate finishing in the same instant race on the gate's one evidence stream. The loser's
/// append is retried, never refused, so a step that passed is never left unrecorded.
/// </summary>
public class GateAppendRetryTests : IAsyncLifetime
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
    /// Lands another step's start on the gate's stream the FIRST time the handler reads the plans, which it does after
    /// its stream was fetched and before it appends: the very interleaving two finishing steps produce, forced.
    /// </summary>
    /// <remarks>Armed for the calling test's own async flow only: the host's status broadcaster reads the plans too, in
    /// the background, and must not set the interference off before the handler under test has fetched its stream.</remarks>
    private sealed class InterferingPlanReader(IDocumentSessionFactory store, Func<IMessageBus> bus) : IPlanReader
    {
        private readonly CritterStackPlanReader _inner = new(store);
        private readonly AsyncLocal<System.Runtime.CompilerServices.StrongBox<bool>?> _armed = new();

        public int Interfered;

        public void Arm() => _armed.Value = new System.Runtime.CompilerServices.StrongBox<bool>(true);

        public async Task<PlanRegistry> LoadAsync(CancellationToken ct)
        {
            if (_armed.Value is { Value: true } armed)
            {
                // Once: the competing start below reads the plans too, in this same flow.
                armed.Value = false;
                Interlocked.Increment(ref Interfered);
                var result = await bus().InvokeAsync<GateCommandResult>(
                    new RecordGateRunStarted("epic", "suite-green", Guid.NewGuid(), "http", "dotnet test --project src/HttpTests", null, false, "box"), ct);
                result.Appended.ShouldBeTrue();
            }

            return await _inner.LoadAsync(ct);
        }
    }

    private CritterStackHost _host = null!;
    private InterferingPlanReader _reader = null!;

    private CancellationToken ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("gate-append-retry", opts =>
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

    /// <summary>The 200's body as the route writes it.</summary>
    private static string ok(IResult result)
    {
        result.ShouldBeAssignableTo<IStatusCodeHttpResult>()!.StatusCode.ShouldBe(StatusCodes.Status200OK);
        return System.Text.Json.JsonSerializer.Serialize(result.ShouldBeAssignableTo<IValueHttpResult>()!.Value,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
    }

    [Fact]
    public async Task an_append_that_lost_the_race_is_a_real_conflict_from_the_store()
    {
        var core = Guid.NewGuid();
        (await _host.Bus.InvokeAsync<GateCommandResult>(
            new RecordGateRunStarted("epic", "suite-green", core, "core", "dotnet test --project src/CoreTests", null, false, "box"), ct)).Appended.ShouldBeTrue();

        // Without the retry: the store refuses the loser, and says it was a conflict.
        _reader.Arm();
        var refused = await Should.ThrowAsync<Exception>(() =>
            _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished("epic", "suite-green", core, 0, TimeSpan.FromSeconds(3)), ct));

        GateAppendRetry.IsConflict(refused).ShouldBeTrue($"{refused.GetType().FullName}: {refused.Message}");
        _reader.Interfered.ShouldBe(1);
    }

    [Fact]
    public async Task a_finish_that_races_another_steps_append_is_retried_and_recorded()
    {
        var core = Guid.NewGuid();
        (await _host.Bus.InvokeAsync<GateCommandResult>(
            new RecordGateRunStarted("epic", "suite-green", core, "core", "dotnet test --project src/CoreTests", null, false, "box"), ct)).Appended.ShouldBeTrue();

        // The http step's start lands between this finish's read of the stream and its append.
        _reader.Arm();
        var result = await GateEndpoints.FinishRun("epic", "suite-green", core, new GateRunFinishRequest(0, 3), _host.Bus, ct);

        _reader.Interfered.ShouldBe(1, "the conflict was forced");
        ok(result).ShouldBe($"{{\"runId\":\"{core}\",\"recorded\":true}}");

        var evidence = await evidenceAsync();
        evidence.Runs["core"].ExitCode.ShouldBe(0, "the step that passed is recorded as passed");
        evidence.Runs["core"].Finished.ShouldBeTrue();
        evidence.Runs["http"].Finished.ShouldBeFalse("the racing start landed too");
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
    public async Task the_retry_is_bounded_and_backs_off_between_attempts()
    {
        var attempts = 0;
        var waits = new List<TimeSpan>();

        await Should.ThrowAsync<JasperFx.ConcurrencyException>(() => GateAppendRetry.RunAsync<int>(() =>
        {
            attempts++;
            throw new JasperFx.ConcurrencyException("stream moved", typeof(GateEvidence), "gate/epic/suite-green");
        }, ct, backoff: attempt =>
        {
            waits.Add(GateAppendRetry.Backoff(attempt));
            return TimeSpan.Zero;
        }));

        attempts.ShouldBe(GateAppendRetry.MaxAttempts);
        waits.Count.ShouldBe(GateAppendRetry.MaxAttempts - 1);
        waits.ShouldAllBe(x => x > TimeSpan.Zero && x < TimeSpan.FromSeconds(1));

        // Anything that is not a conflict is not retried.
        attempts = 0;
        await Should.ThrowAsync<InvalidOperationException>(() => GateAppendRetry.RunAsync<int>(() =>
        {
            attempts++;
            throw new InvalidOperationException("not a conflict");
        }, ct));
        attempts.ShouldBe(1);
    }
}
