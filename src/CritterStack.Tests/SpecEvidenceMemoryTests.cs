using JasperFx.Events;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Observations;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#18, fix 2: a status read no longer loads the spec evidence document. It is read once, and every read after
/// that folds only the events the stream gained, so a read that finds none loads no evidence at all.
/// </summary>
public class SpecEvidenceMemoryTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("spec-memory");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private SpecEvidenceMemory memory => _host.Services.GetRequiredService<SpecEvidenceMemory>();

    private Task<bool> recordAsync(string identity, string outcome, int minute, string? tag = null, string? parent = null)
        => _host.Recorder.RecordAsync(new SpecEvidenceObservation(
            [new SpecVerdict(identity, outcome, Guid.NewGuid(), Noon.AddMinutes(minute), tag, parent)], null, Noon.AddMinutes(minute)),
            TestContext.Current.CancellationToken);

    private async Task<SpecEvidenceCache> readAsync() => (await _host.Reader.LoadAsync(TestContext.Current.CancellationToken)).Specs;

    private async Task<SpecEvidenceObservation> documentAsync()
    {
        await using var session = _host.Store.QuerySession();
        return (await session.LoadAsync<SpecEvidenceState>(SpecEvidenceState.Key, TestContext.Current.CancellationToken))!.Latest;
    }

    [Fact]
    public async Task a_status_read_loads_no_evidence_once_the_first_has()
    {
        await recordAsync("Cart/adds", "CleanPass", 0);
        await recordAsync("Cart/removes", "Failed", 1);

        (await readAsync()).VerdictFor("Cart/adds")!.Outcome.ShouldBe("CleanPass");
        var (loads, folded) = (memory.DocumentLoads, memory.EventsFolded);
        loads.ShouldBe(1);

        for (var i = 0; i < 5; i++) (await readAsync()).VerdictFor("Cart/removes")!.Outcome.ShouldBe("Failed");

        memory.DocumentLoads.ShouldBe(loads);
        memory.EventsFolded.ShouldBe(folded);
    }

    [Fact]
    public async Task a_read_sees_a_change_the_moment_the_store_holds_it_by_folding_only_that_change()
    {
        await recordAsync("Cart/adds", "CleanPass", 0);
        (await readAsync()).VerdictFor("Cart/adds")!.Outcome.ShouldBe("CleanPass");
        var folded = memory.EventsFolded;

        (await recordAsync("Cart/adds", "Failed", 5)).ShouldBeTrue();

        (await readAsync()).VerdictFor("Cart/adds")!.Outcome.ShouldBe("Failed");
        memory.EventsFolded.ShouldBe(folded + 1);
        memory.DocumentLoads.ShouldBe(1);
    }

    [Fact]
    public async Task what_a_read_holds_is_what_the_document_holds()
    {
        const string method = "Discounts/Discount is applied";
        await readAsync(); // filled before any of it, so all of it is folded from the stream

        await recordAsync("Cart/adds", "CleanPass", 0, "shop/cart");
        await recordAsync($"{method} (Gold)", "CleanPass", 1, null, method);
        await recordAsync($"{method} (Silver)", "Failed", 2, null, method);
        await recordAsync("Cart/adds", "Failed", 3);
        await _host.Recorder.RecordAsync(new SpecEvidenceObservation([], "Bobcat unreachable", Noon.AddMinutes(4)), TestContext.Current.CancellationToken);

        var read = await readAsync();
        var document = await documentAsync();
        read.Error.ShouldBe(document.Error);
        read.Verdicts.ShouldBe(document.Verdicts);
        read.VerdictFor(method)!.Outcome.ShouldBe("Failed");
        read.VerdictFor("Cart/adds", "shop", "cart")!.Outcome.ShouldBe("CleanPass");
    }

    [Fact]
    public async Task a_document_the_compactor_adopts_is_read_again()
    {
        // Adopting stores what the stream rebuilds to as the document, with no event: the one write the stream cannot show.
        var ct = TestContext.Current.CancellationToken;
        await recordAsync("Cart/adds", "CleanPass", 0);
        await recordAsync("Cart/removes", "Failed", 1);
        await using (var session = _host.Store.LightweightSession())
        {
            var drifted = (await session.LoadAsync<SpecEvidenceState>(SpecEvidenceState.Key, ct))!;
            drifted.Latest = drifted.Latest with { Verdicts = drifted.Latest.Verdicts.Skip(1).ToList() };
            session.Store(drifted);
            await session.SaveChangesAsync(ct);
        }

        memory.Forget();
        (await readAsync()).VerdictFor("Cart/adds").ShouldBeNull();
        var loads = memory.DocumentLoads;

        var compactor = new ObservationCompactor(_host.Services.GetRequiredService<IDocumentSessionFactory>(), memory);
        (await compactor.AdoptRebuiltAsync([SpecEvidenceState.Key], ct)).ShouldBe(1);

        (await readAsync()).VerdictFor("Cart/adds")!.Outcome.ShouldBe("CleanPass");
        memory.DocumentLoads.ShouldBe(loads + 1);
    }

    // Its own memory, read through its own session: the host's derivations read the singleton on every change, so only a
    // memory nobody else reads can be left behind a compaction on purpose.
    private async Task<SpecEvidenceCache> readAsync(SpecEvidenceMemory own)
    {
        await using var session = _host.Store.QuerySession();
        return await own.ReadAsync(session, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task a_compaction_that_overtakes_what_a_read_holds_hands_it_the_compacted_evidence()
    {
        var ct = TestContext.Current.CancellationToken;
        var own = new SpecEvidenceMemory();
        await recordAsync("Cart/adds", "CleanPass", 0);
        await readAsync(own);

        for (var i = 1; i <= 10; i++) await recordAsync($"Cart/spec {i}", i % 2 == 0 ? "CleanPass" : "Failed", i);
        await _host.WaitForProjectionsAsync();
        await new ObservationCompactor(_host.Services.GetRequiredService<IDocumentSessionFactory>()).CompactAsync(keep: 0, ct: ct);
        await recordAsync("Cart/adds", "Failed", 20);

        var read = await readAsync(own);
        read.Verdicts.ShouldBe((await documentAsync()).Verdicts);
        read.VerdictFor("Cart/spec 10")!.Outcome.ShouldBe("CleanPass");
        read.VerdictFor("Cart/adds")!.Outcome.ShouldBe("Failed");
        own.DocumentLoads.ShouldBe(1);
        own.EventsFolded.ShouldBe(2); // the Compacted event and the change after it
    }

    [Fact]
    public async Task a_fill_that_races_an_append_holds_the_same_evidence_as_the_document()
    {
        // The first fill reads the stream's version, then the document. A change appended between the two is in the document
        // AND past the version, so it is folded again on the next read: folding changes again is no change.
        var ct = TestContext.Current.CancellationToken;
        await recordAsync("Cart/adds", "CleanPass", 0);
        await recordAsync("Cart/adds", "Failed", 1, "shop/cart");
        await recordAsync("Cart/adds", "Failed", 2);
        await _host.Recorder.RecordAsync(new SpecEvidenceObservation([], "Bobcat unreachable", Noon.AddMinutes(3)), ct);

        IReadOnlyList<IEvent> events;
        await using (var session = _host.Store.QuerySession())
        {
            events = await session.Events.FetchStreamAsync(SpecEvidenceState.Key, token: ct);
        }

        var state = new SpecEvidenceState();
        foreach (var e in events) state.Apply((SpecEvidenceChanged)e.Data);
        var document = System.Text.Json.JsonSerializer.Serialize(state);

        foreach (var e in events.Skip(1)) state.Apply((SpecEvidenceChanged)e.Data);

        System.Text.Json.JsonSerializer.Serialize(state).ShouldBe(document);
        System.Text.Json.JsonSerializer.Serialize(state.Latest).ShouldBe(System.Text.Json.JsonSerializer.Serialize(await documentAsync()));
    }
}
