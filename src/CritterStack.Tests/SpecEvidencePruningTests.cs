using System.Net;
using System.Text;
using System.Text.Json;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using JasperFx.Events;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Observations;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#18, fixes 1 and 3: spec evidence keeps what a slice can read, Bobcat specs, and never a plain test the
/// supervisor forwarded; and a store written before sheds the forwarded verdicts it holds without losing one a slice binds.
/// </summary>
public class SpecEvidencePruningTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Method = "Discounts/Discount is applied";

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-prune-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    // A supervised run, as Bobcat puts it on the wire: the worker's own scenarios, the supervisor's forwarded copy of one
    // of them (keyed by xUnit's hash of the method), and plain tests only the supervisor saw.
    private static MonitorEvent[] supervised(Guid run, string? tag, bool forwarded)
    {
        var events = new List<MonitorEvent>
        {
            new RunStarted(run, "Shop.Tests", "/repo", "main", "supervised", Noon, 6) { Tag = tag },
            new ScenarioStarted(run, "Orders/a refund", "Orders", "a refund", 1, Noon),
            new ScenarioFinished(run, "Orders/a refund", "Failed", 1, 30, "Expected 6", At: Noon.AddSeconds(1)),
            new ScenarioStarted(run, $"{Method} (Gold)", "Discounts", "Discount is applied (Gold)", 1, Noon, ParentSpecId: Method),
            new ScenarioFinished(run, $"{Method} (Gold)", "CleanPass", 1, 5, null, At: Noon.AddSeconds(2), ParentSpecId: Method),
            new ScenarioStarted(run, $"{Method} (Silver)", "Discounts", "Discount is applied (Silver)", 1, Noon, ParentSpecId: Method),
            new ScenarioFinished(run, $"{Method} (Silver)", "CleanPass", 1, 5, null, At: Noon.AddSeconds(3), ParentSpecId: Method)
        };

        if (forwarded)
        {
            events.AddRange(
            [
                new TestStarted(run, "cbdeeef1d7f2", "Shop.Tests.Orders.a_refund", 1, Noon),
                new TestFinished(run, "cbdeeef1d7f2", "Shop.Tests.Orders.a_refund", "Failed", 30, 1, Noon.AddSeconds(1)),
                new TestStarted(run, "9f00aa11", "Shop.Tests.CartTests.an_empty_cart_totals_zero", 2, Noon),
                new TestFinished(run, "9f00aa11", "Shop.Tests.CartTests.an_empty_cart_totals_zero", "Passed", 3, 2, Noon.AddSeconds(4)),
                new TestStarted(run, "Shop.Tests.CartTests.adds(qty: 2)", "Shop.Tests.CartTests.adds(qty: 2)", 2, Noon),
                new TestFinished(run, "Shop.Tests.CartTests.adds(qty: 2)", "Shop.Tests.CartTests.adds(qty: 2)", "Failed", 3, 2, Noon.AddSeconds(5))
            ]);
        }

        events.Add(new RunFinished(run, 1, 2, 1, 0, 0, Noon.AddMinutes(1)));
        return events.ToArray();
    }

    private async Task<SpecEvidenceObservation> evidenceOf(params MonitorEvent[][] runs)
    {
        using var registry = new MonitorRunRegistry(Path.Combine(_dataPath, Guid.NewGuid().ToString("N")));
        foreach (var run in runs) registry.Record(run);
        return BobcatPoller.Evidence(await new LocalRunsClient(registry).FetchBoardAsync(CancellationToken.None));
    }

    private static SpecEvidenceCache cacheOf(SpecEvidenceObservation evidence)
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(evidence);
        return cache;
    }

    [Fact]
    public async Task a_forwarded_plain_test_is_never_spec_evidence()
    {
        var evidence = await evidenceOf(supervised(Guid.NewGuid(), "shop/orders", forwarded: true));

        evidence.Verdicts.Select(x => x.Identity).ShouldBe(["Discounts/Discount is applied (Gold)", "Discounts/Discount is applied (Silver)", "Orders/a refund"]);
    }

    [Fact]
    public async Task a_slices_verdicts_are_the_same_whatever_the_supervisor_forwarded_beside_them()
    {
        var run = Guid.NewGuid();
        var with = await evidenceOf(supervised(run, "shop/orders", forwarded: true));
        var without = await evidenceOf(supervised(run, "shop/orders", forwarded: false));

        with.Verdicts.ShouldBe(without.Verdicts);
        foreach (var identity in new[] { "Orders/a refund", Method })
        {
            cacheOf(with).VerdictFor(identity, "shop", "orders").ShouldBe(cacheOf(without).VerdictFor(identity, "shop", "orders"));
        }
    }

    [Fact]
    public async Task a_theory_row_still_folds_to_its_method()
    {
        var evidence = await evidenceOf(supervised(Guid.NewGuid(), null, forwarded: true));

        evidence.Verdicts.Where(x => x.Parent == Method).Select(x => x.Identity)
            .ShouldBe([$"{Method} (Gold)", $"{Method} (Silver)"]);
        var verdict = cacheOf(evidence).VerdictFor(Method).ShouldNotBeNull();
        verdict.Identity.ShouldBe(Method);
        verdict.Outcome.ShouldBe("CleanPass");
    }

    [Fact]
    public async Task a_worker_scenario_wins_a_uid_the_supervisor_forwarded_first()
    {
        // The Gherkin runner's MTP uid WAS the spec identity, so both streams named one uid. Bobcat.Ui hands it to the
        // worker whichever arrived first; the worker's feature is what says so, whatever state the forwarded copy left.
        var run = Guid.NewGuid();
        var evidence = await evidenceOf(
        [
            new RunStarted(run, "Shop.Specs", "/repo", "main", "supervised", Noon, 1),
            new TestFinished(run, "Orders/a refund", "Orders/a refund", "Failed", 30, 1, Noon),
            new ScenarioStarted(run, "Orders/a refund", "Orders", "a refund", 1, Noon),
            new ScenarioFinished(run, "Orders/a refund", "CleanPass", 1, 30, null, At: Noon.AddSeconds(1))
        ]);

        evidence.Verdicts.ShouldHaveSingleItem().Outcome.ShouldBe("CleanPass");
    }

    [Fact]
    public async Task a_remote_console_marks_a_forwarded_test_on_the_wire_too()
    {
        var run = Guid.NewGuid();
        var detail = $$"""
            {"runId":"{{run}}","scenarios":[
              {"uid":"Orders/a refund","feature":"Orders","scenario":"a refund","outcome":"Failed","finishedAt":"2026-11-30T12:00:01Z","state":null},
              {"uid":"9f00aa11","feature":"","scenario":"Shop.Tests.CartTests.an_empty_cart_totals_zero","outcome":"CleanPass","finishedAt":"2026-11-30T12:00:04Z","state":"Passed"}
            ]}
            """;
        var client = new BobcatRunsClient(new HttpClient(new oneAnswer(detail)), "http://console.test");

        var scenarios = await client.FetchScenariosAsync(run, CancellationToken.None);

        scenarios.Select(x => (x.Uid, x.Forwarded)).ShouldBe([("Orders/a refund", false), ("9f00aa11", true)]);
    }

    [Fact]
    public void the_fold_drops_a_verdict_recorded_before_for_a_forwarded_test()
    {
        // A store written before the sweep left them out holds forwarded tests' verdicts with no mark of where they came
        // from; their uids have no feature. Every spec identity a slice binds is {Feature}/{Scenario}.
        var run = Guid.NewGuid();
        var before = new SpecEvidenceObservation(
        [
            new SpecVerdict("9f00aa11", "CleanPass", run, Noon),
            new SpecVerdict("Shop.Tests.CartTests.an_empty_cart_totals_zero", "Failed", run, Noon),
            new SpecVerdict("Orders/a refund", "Failed", run, Noon, "shop/orders"),
            new SpecVerdict($"{Method} (Gold)", "CleanPass", run, Noon, null, Method)
        ], null, Noon);

        var folded = SpecEvidenceObservation.None.MergedWith(before);

        folded.Verdicts.Select(x => x.Identity).ShouldBe([$"{Method} (Gold)", "Orders/a refund"]);
        SpecVerdict.IsSpecIdentity("/leading").ShouldBeFalse();
        SpecVerdict.IsSpecIdentity("Feature/Scenario").ShouldBeTrue();
    }

    private sealed class oneAnswer(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }
}

/// <summary>
/// Against the real store: a <c>bobcat/specs</c> stream written in today's shape before critterstack#18, holding forwarded
/// plain tests, compacts to a <c>Compacted&lt;SpecEvidenceState&gt;</c> that keeps every verdict a slice binds and none of them.
/// </summary>
public class SpecEvidenceCompactionTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Method = "Discounts/Discount is applied";

    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("spec-prune");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private ObservationCompactor compactor => new(_host.Services.GetRequiredService<IDocumentSessionFactory>());

    // What a store written before this change holds: the whole-window event of the earliest stores, then the change events,
    // with forwarded tests' verdicts among the specs' and a document that folded them all.
    private async Task writeEarlierStoreAsync(IReadOnlyList<SpecVerdict> bound)
    {
        var ct = TestContext.Current.CancellationToken;
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

        var window = new SpecEvidenceObservation(
        [
            .. bound.Take(2),
            new SpecVerdict("0a1b2c3d4e5f", "CleanPass", first, Noon),
            new SpecVerdict("Shop.Tests.CartTests.an_empty_cart_totals_zero", "CleanPass", first, Noon)
        ], null, Noon);
        var changes = Enumerable.Range(0, 30)
            .Select(i => (object)new SpecEvidenceChanged(
                [new SpecVerdict($"Shop.Tests.Plain.test_{i:D4}", i % 3 == 0 ? "Failed" : "CleanPass", second, Noon.AddMinutes(i))],
                null, Noon.AddMinutes(i)))
            .Append(new SpecEvidenceChanged([.. bound.Skip(2)], null, Noon.AddHours(1)))
            .ToArray();

        await using (var session = _host.Store.LightweightSession())
        {
            session.Events.Append(SpecEvidenceState.Key, [new SpecEvidenceObserved(window), .. changes]);
            await session.SaveChangesAsync(ct);
        }

        // The document as the earlier fold left it: every verdict, forwarded tests included.
        var all = window.Verdicts
            .Concat(changes.Cast<SpecEvidenceChanged>().SelectMany(x => x.Changed))
            .OrderBy(x => x.Identity, StringComparer.Ordinal).ThenBy(x => x.Tag, StringComparer.Ordinal)
            .ToList();
        await using (var session = _host.Store.LightweightSession())
        {
            session.Store(new SpecEvidenceState { Latest = new SpecEvidenceObservation(all, null, Noon.AddHours(1)) });
            await session.SaveChangesAsync(ct);
        }
    }

    private static IReadOnlyList<SpecVerdict> Bound(Guid run) =>
    [
        new SpecVerdict("Orders/a refund", "CleanPass", run, Noon, "shop/orders"),
        new SpecVerdict($"{Method} (Gold)", "CleanPass", run, Noon, null, Method),
        new SpecVerdict($"{Method} (Silver)", "Failed", run, Noon.AddHours(1), null, Method),
        new SpecVerdict("Orders/a refund", "Failed", run, Noon.AddHours(1))
    ];

    private async Task<SpecEvidenceState> documentAsync()
    {
        await using var session = _host.Store.QuerySession();
        return (await session.LoadAsync<SpecEvidenceState>(SpecEvidenceState.Key, TestContext.Current.CancellationToken))!;
    }

    [Fact]
    public async Task compacting_a_store_written_before_keeps_every_bound_verdict_and_no_forwarded_test()
    {
        var ct = TestContext.Current.CancellationToken;
        var bound = Bound(Guid.NewGuid());
        await writeEarlierStoreAsync(bound);
        (await documentAsync()).Latest.Verdicts.Count.ShouldBe(36);

        // The prune is not a disagreement between the document and its stream.
        (await compactor.MismatchesAsync(ct)).ShouldBeEmpty();

        await _host.WaitForProjectionsAsync();
        (await compactor.CompactAsync(keep: 0, ct: ct)).ShouldContain(x => x.StreamKey == SpecEvidenceState.Key);

        await using (var session = _host.Store.QuerySession())
        {
            var stream = await session.Events.FetchStreamAsync(SpecEvidenceState.Key, token: ct);
            var compacted = stream.ShouldHaveSingleItem().Data.ShouldBeOfType<Compacted<SpecEvidenceState>>();
            compacted.Snapshot.Latest.Verdicts.ShouldBe(bound
                .OrderBy(x => x.Identity, StringComparer.Ordinal).ThenBy(x => x.Tag, StringComparer.Ordinal));
        }

        // What a slice reads is what it read before.
        var cache = (await _host.Reader.LoadAsync(ct)).Specs;
        cache.VerdictFor("Orders/a refund", "shop", "orders")!.Outcome.ShouldBe("CleanPass");
        cache.VerdictFor("Orders/a refund")!.Outcome.ShouldBe("Failed");
        cache.VerdictFor(Method)!.Outcome.ShouldBe("Failed");

        // The next change the store folds rewrites the document without them, and the slice still reads the same.
        (await _host.Recorder.RecordAsync(new SpecEvidenceObservation([], null, Noon.AddHours(2)), ct)).ShouldBeTrue();
        (await documentAsync()).Latest.Verdicts.ShouldBe(bound
            .OrderBy(x => x.Identity, StringComparer.Ordinal).ThenBy(x => x.Tag, StringComparer.Ordinal));
        (await _host.Recorder.RecordAsync(new SpecEvidenceObservation([], null, Noon.AddHours(3)), ct)).ShouldBeFalse();
        (await _host.Reader.LoadAsync(ct)).Specs.VerdictFor(Method)!.Outcome.ShouldBe("Failed");
        (await compactor.MismatchesAsync(ct)).ShouldBeEmpty();
    }
}
