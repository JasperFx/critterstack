using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#42: a plan no longer says how to start a session. A document written for an earlier version, with <c>model:</c>,
/// <c>skills:</c> and <c>agent: cloud</c>, still imports: the keys are ignored, each with a warning, the export writes none of them,
/// and a stream holding the earlier <see cref="PlanWorkersDeclared"/> still folds.
/// </summary>
public class PlanWorkersTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("workers");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private const string Document =
        """
        schema: 1
        plan: ui
        model: claude-sonnet-5-5
        skills: [wolverine-handlers-fundamentals]
        nodes:
          - id: hard
            kind: test-run-gate
            model: claude-opus-5-5
            agent: cloud
          - id: easy
            kind: test-run-gate
            skills: [critterstack-sdd-code-from-specs]
        """;

    [Fact]
    public async Task an_earlier_documents_session_keys_import_ignored_and_each_is_said()
    {
        var result = await send(new ImportPlan("ui", Document, "seed"));

        result.Succeeded.ShouldBeTrue();
        result.Warnings.Count.ShouldBe(5);
        result.Warnings.ShouldContain(x => x.StartsWith("the plan's 'model' is ignored"));
        result.Warnings.ShouldContain(x => x.StartsWith("node 'hard': 'agent' is ignored"));
        result.Warnings.ShouldContain(x => x.StartsWith("node 'easy': 'skills' is ignored"));

        // The export writes none of them, and imports back as nothing.
        var exported = PlanParser.Export((await _host.Plans.LoadAsync(ct)).Find("ui")!.Document!);
        exported.ShouldNotContain("model:");
        exported.ShouldNotContain("skills:");
        exported.ShouldNotContain("agent:");
        (await send(new ImportPlan("ui", exported, "seed"))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public async Task a_stream_holding_the_earlier_workers_event_still_loads()
    {
        (await send(new ImportPlan("ui", "schema: 1\nplan: ui\nnodes:\n  - id: easy\n    kind: test-run-gate\n", "seed"))).Succeeded.ShouldBeTrue();
        await using (var session = _host.Store.LightweightSession())
        {
            session.Events.Append(PlanRecord.KeyFor("ui"), new PlanWorkersDeclared("claude-opus-5-5", ["wolverine-handlers-fundamentals"], "jeremy",
                DateTimeOffset.UtcNow));
            await session.SaveChangesAsync(ct);
        }

        var plan = (await _host.Plans.LoadAsync(ct)).Find("ui").ShouldNotBeNull();
        plan.IsValid.ShouldBeTrue();
        PlanParser.Export(plan.Document!).ShouldNotContain("model:");
    }
}
