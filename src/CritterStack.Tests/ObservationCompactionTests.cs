using System.Text.Json;
using JasperFx.Events;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Observations;

namespace CritterStack.Tests;

/// <summary>
/// Against the real store: compacting an observation stream leaves the snapshot the
/// derivation reads exactly as it was, leaves a stream that rebuilds to that snapshot, and keeps
/// folding whatever is recorded afterwards.
/// </summary>
public class ObservationCompactionTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("compaction");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    // The server's own, which tells the status reads' spec evidence memory when it adopts that document.
    private ObservationCompactor compactor => new(_host.Services.GetRequiredService<IDocumentSessionFactory>(),
        _host.Services.GetRequiredService<SpecEvidenceMemory>());

    // Waits for the critterstack-live subscription first: Fisher 2 will not compact what it has not processed.
    private async Task<IReadOnlyList<StreamCompaction>> compactAsync(int keep, int batch = ObservationCompactor.DefaultBatch)
    {
        await _host.WaitForProjectionsAsync();
        return await compactor.CompactAsync(keep, batch, ct: TestContext.Current.CancellationToken);
    }

    private static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);

    // Each call is a different finished run, so each one is news and appends one event.
    private async Task recordRunsAsync(int count, int offset = 0)
    {
        var ct = TestContext.Current.CancellationToken;
        for (var i = offset; i < offset + count; i++)
        {
            await _host.Recorder.RecordAsync(new BobcatObservation(
                [new BobcatRun(Guid.NewGuid(), "suite", true, false, i % 2, Noon.AddMinutes(i), $"epic/gate-{i % 3}", 1, 1, 1, 0, 0, 0)],
                null, Noon.AddMinutes(i)), ct);

            await _host.Recorder.RecordAsync(new SpecEvidenceObservation(
                [new SpecVerdict($"F/spec-{i}", i % 2 == 0 ? "CleanPass" : "Failed", Guid.NewGuid(), Noon.AddMinutes(i))],
                null, Noon.AddMinutes(i)), ct);
        }
    }

    private async Task<IReadOnlyList<IEvent>> streamAsync(string key)
    {
        await using var session = _host.Store.QuerySession();
        return await session.Events.FetchStreamAsync(key, token: TestContext.Current.CancellationToken);
    }

    private async Task<string> documentJsonAsync<T>(string key) where T : class
    {
        await using var session = _host.Store.QuerySession();
        return JsonSerializer.Serialize(await session.LoadAsync<T>(key, TestContext.Current.CancellationToken));
    }

    private async Task<string> rebuiltJsonAsync<T>(string key) where T : class
    {
        await using var session = _host.Store.QuerySession();
        return JsonSerializer.Serialize(await session.Events.AggregateStreamAsync<T>(key, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task compacting_in_batches_leaves_one_event_that_rebuilds_the_snapshot_untouched()
    {
        await recordRunsAsync(60);
        var runsBefore = await documentJsonAsync<BobcatRunsState>(BobcatRunsState.Key);
        var specsBefore = await documentJsonAsync<SpecEvidenceState>(SpecEvidenceState.Key);
        (await streamAsync(BobcatRunsState.Key)).Count.ShouldBe(60);

        var results = await compactAsync(keep: 0, batch: 25);

        var runs = results.Single(x => x.StreamKey == BobcatRunsState.Key);
        runs.Through.ShouldBe(60);
        runs.Steps.ShouldBe(3); // 25, 50, 60: never the whole stream in one fetch

        var stream = await streamAsync(BobcatRunsState.Key);
        stream.Count.ShouldBe(1);
        stream.Single().Data.ShouldBeOfType<Compacted<BobcatRunsState>>();
        stream.Single().Version.ShouldBe(60);

        (await documentJsonAsync<BobcatRunsState>(BobcatRunsState.Key)).ShouldBe(runsBefore);
        (await documentJsonAsync<SpecEvidenceState>(SpecEvidenceState.Key)).ShouldBe(specsBefore);
        (await rebuiltJsonAsync<BobcatRunsState>(BobcatRunsState.Key)).ShouldBe(runsBefore);
        (await rebuiltJsonAsync<SpecEvidenceState>(SpecEvidenceState.Key)).ShouldBe(specsBefore);
        (await compactor.MismatchesAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public async Task what_is_recorded_after_compacting_still_folds_and_the_next_pass_starts_from_the_mark()
    {
        await recordRunsAsync(30);
        await compactAsync(keep: 0);

        // Nothing new: nothing to do.
        (await compactAsync(keep: 0)).ShouldBeEmpty();

        await recordRunsAsync(10, offset: 30);
        var stores = await _host.Reader.LoadAsync(TestContext.Current.CancellationToken);
        stores.Specs.VerdictFor("F/spec-0")!.Outcome.ShouldBe("CleanPass");
        stores.Specs.VerdictFor("F/spec-39")!.Outcome.ShouldBe("Failed");

        var specsBefore = await documentJsonAsync<SpecEvidenceState>(SpecEvidenceState.Key);

        // Keep the newest four: the Compacted event moves to version 36 and 37..40 stay as they were.
        var results = await compactAsync(keep: 4);
        var specs = results.Single(x => x.StreamKey == SpecEvidenceState.Key);
        specs.Through.ShouldBe(36);
        specs.Steps.ShouldBe(1);

        var stream = await streamAsync(SpecEvidenceState.Key);
        stream.Select(x => x.Version).ShouldBe([36L, 37, 38, 39, 40]);
        stream[0].Data.ShouldBeOfType<Compacted<SpecEvidenceState>>();
        (await rebuiltJsonAsync<SpecEvidenceState>(SpecEvidenceState.Key)).ShouldBe(specsBefore);
    }

    [Fact]
    public async Task a_snapshot_that_already_disagreed_with_its_stream_is_reported_and_can_be_adopted()
    {
        // What the first real store had: a snapshot document that a projection rebuild would change.
        await recordRunsAsync(5);
        await using (var session = _host.Store.LightweightSession())
        {
            var drifted = await session.LoadAsync<SpecEvidenceState>(SpecEvidenceState.Key, TestContext.Current.CancellationToken);
            drifted!.Latest = drifted.Latest with { Verdicts = drifted.Latest.Verdicts.Skip(2).ToList() };
            session.Store(drifted);
            await session.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await compactAsync(keep: 0);
        (await compactor.MismatchesAsync(TestContext.Current.CancellationToken)).ShouldBe([SpecEvidenceState.Key]);

        (await compactor.AdoptRebuiltAsync([SpecEvidenceState.Key], TestContext.Current.CancellationToken)).ShouldBe(1);

        (await compactor.MismatchesAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
        var stores = await _host.Reader.LoadAsync(TestContext.Current.CancellationToken);
        stores.Specs.VerdictFor("F/spec-0")!.Outcome.ShouldBe("CleanPass");
    }

    [Fact]
    public async Task a_stream_too_short_to_gain_anything_is_left_alone()
    {
        await recordRunsAsync(1);

        (await compactAsync(keep: 0)).ShouldBeEmpty();
        (await streamAsync(BobcatRunsState.Key)).Single().Data.ShouldBeOfType<BobcatRunsChanged>();
    }
}
