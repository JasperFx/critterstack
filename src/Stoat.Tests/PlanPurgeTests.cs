using JasperFx.Events.Documents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// Hard archive (stoat#96) against the real store: an archived plan is purged with its claims and
/// baselines, its YAML is written out first, and nothing brings it back that a person did not ask for.
/// Each refusal has a test named for the answer it refuses.
/// </summary>
public class PlanPurgeTests : IAsyncLifetime
{
    private StoatHost _host = null!;
    private string _purged = null!;
    private PlanPurger _purger = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("purge");

        // Never the default (~/.critterstack/purged): a test must not write into the box's own state.
        _purged = Path.Combine(Path.GetTempPath(), "stoat-tests", $"purged_{Guid.NewGuid():N}");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [PlanPurger.PurgedPathKey] = _purged })
            .Build();
        _purger = new PlanPurger(
            _host.Services.GetRequiredService<IDocumentSessionFactory>(),
            _host.Services.GetRequiredService<IStreamPurger>(),
            _host.Plans, configuration);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        if (Directory.Exists(_purged)) Directory.Delete(_purged, recursive: true);
    }

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);

    private const string Doomed =
        """
        schema: 1
        plan: doomed
        title: Doomed
        nodes:
          - id: build
            kind: test-run-gate
          - id: ship
            kind: publish
            package: Doomed
            bump: minor
            depends_on: [build]
        """;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    /// <summary>A plan with a claim and a baseline: everything a purge has to take with it.</summary>
    private async Task givenAWorkedPlanAsync(bool archive = true)
    {
        (await send(new ImportPlan("doomed", Doomed, "test"))).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode(NodeClaim.KeyFor("doomed", "build"), "doomed", "build", "agent-a", NodeClaim.DefaultLease), ct))
            .Succeeded.ShouldBeTrue();
        await _host.Recorder.CaptureBaselineAsync("doomed", "ship", "1.0.0", ct);
        if (archive) (await send(new ArchivePlan("doomed", "test"))).Succeeded.ShouldBeTrue();
    }

    private async Task<int> eventsOnAsync(string key)
    {
        await using var session = _host.Store.QuerySession();
        return (await session.Events.FetchStreamAsync(key, token: ct)).Count;
    }

    [Fact]
    public async Task purging_deletes_the_plan_its_claims_and_its_baselines_after_writing_its_yaml()
    {
        await givenAWorkedPlanAsync();

        var result = await _purger.PurgeAsync("doomed", "doomed", "jeremy", Noon, ct);

        result.Succeeded.ShouldBeTrue();
        result.StreamsDeleted.ShouldBe(3);
        (await eventsOnAsync(PlanRecord.KeyFor("doomed"))).ShouldBe(0);
        (await eventsOnAsync(NodeClaim.KeyFor("doomed", "build"))).ShouldBe(0);
        (await eventsOnAsync(PublishBaseline.KeyFor("doomed", "ship"))).ShouldBe(0);

        await using (var session = _host.Store.QuerySession())
        {
            (await session.LoadAsync<PlanRecord>(PlanRecord.KeyFor("doomed"), ct)).ShouldBeNull();
            (await session.LoadAsync<NodeClaim>(NodeClaim.KeyFor("doomed", "build"), ct)).ShouldBeNull();
            (await session.LoadAsync<PublishBaseline>(PublishBaseline.KeyFor("doomed", "ship"), ct)).ShouldBeNull();
            (await session.LoadAsync<PurgedPlan>("doomed", ct))!.ExportPath.ShouldBe(result.ExportPath);
        }

        // The export is the way back: importing it re-creates the plan as it was.
        File.Exists(result.ExportPath).ShouldBeTrue();
        (await send(new ImportPlan("doomed", await File.ReadAllTextAsync(result.ExportPath!, ct), "jeremy"))).Succeeded.ShouldBeTrue();
        (await _host.Plans.LoadAsync(ct)).Find("doomed")!.Document!.Nodes.Select(x => x.Id).ShouldBe(["build", "ship"]);
    }

    [Fact]
    public async Task a_purged_plan_is_never_brought_back_by_the_plans_directory()
    {
        await givenAWorkedPlanAsync();
        (await _purger.PurgeAsync("doomed", "doomed", "jeremy", Noon, ct)).Succeeded.ShouldBeTrue();

        // Its file is still in the directory, as it would be on the box.
        var directory = Path.Combine(Path.GetTempPath(), "stoat-tests", $"plans_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "doomed.yaml"), Doomed, ct);

        var report = await _host.ImportPlansAsync(directory);

        report.Entries.Single().Outcome.ShouldBe("purged");
        (await _host.Plans.LoadAsync(ct)).Find("doomed").ShouldBeNull();
        (await eventsOnAsync(PlanRecord.KeyFor("doomed"))).ShouldBe(0);
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task an_active_plan_is_never_purged()
    {
        await givenAWorkedPlanAsync(archive: false);

        var result = await _purger.PurgeAsync("doomed", "doomed", "jeremy", Noon, ct);

        result.Errors.Single().ShouldContain("Archive it first");
        (await eventsOnAsync(PlanRecord.KeyFor("doomed"))).ShouldBeGreaterThan(0);
        Directory.Exists(_purged).ShouldBeFalse(); // refused before anything was written
    }

    [Fact]
    public async Task a_purge_without_the_slug_typed_again_deletes_nothing()
    {
        await givenAWorkedPlanAsync();

        var result = await _purger.PurgeAsync("doomed", "doom", "jeremy", Noon, ct);

        result.Errors.Single().ShouldContain("type the plan's slug");
        (await eventsOnAsync(PlanRecord.KeyFor("doomed"))).ShouldBeGreaterThan(0);
        (await eventsOnAsync(NodeClaim.KeyFor("doomed", "build"))).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task a_plan_another_active_plan_depends_on_is_never_purged()
    {
        await givenAWorkedPlanAsync(archive: false);
        (await send(new ImportPlan("downstream",
            """
            schema: 1
            plan: downstream
            nodes:
              - id: consume
                kind: test-run-gate
                depends_on: [doomed/ship]
            """, "test"))).Succeeded.ShouldBeTrue();
        (await send(new ArchivePlan("doomed", "test"))).Succeeded.ShouldBeTrue();

        var result = await _purger.PurgeAsync("doomed", "doomed", "jeremy", Noon, ct);

        result.Errors.Single().ShouldBe("consume in active plan 'downstream' depends on doomed/ship");
        (await eventsOnAsync(PlanRecord.KeyFor("doomed"))).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task purging_twice_finds_nothing_the_second_time()
    {
        await givenAWorkedPlanAsync();
        (await _purger.PurgeAsync("doomed", "doomed", "jeremy", Noon, ct)).Succeeded.ShouldBeTrue();

        (await _purger.PurgeAsync("doomed", "doomed", "jeremy", Noon, ct)).NotFound.ShouldBeTrue();
    }
}
