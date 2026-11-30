using System.Text.Json;
using Shouldly;
using Stoat.Console.Contracts;
using Stoat.Console.Runs;

namespace Stoat.Console.Tests;

/// <summary>
/// stoat#157: a record kind this console has no contract for never costs the batch it came in. Binding
/// the batch as <c>MonitorEvent[]</c> rejected all of it when one record's <c>type</c> was unknown — a
/// newer Bobcat's additive record (bobcat#771 found it) took run_started and run_finished down with it.
/// Beside it, the fields bobcat#771 adds to run_progress and run_finished, read from raw JSON: first because the
/// Bobcat package predated them, and since 1.0.0-rc.3 (which ContractRoundTripTests checks reflectively) to keep
/// pinning what an older publisher's record without them reads as.
/// </summary>
public class IngestionToleranceTests
{
    private static readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
    private static readonly Guid runId = Guid.Parse("9a1f1a1e-0000-0000-0000-000000000157");

    private static IngestedBatch? read(string json)
    {
        using var document = JsonDocument.Parse(json);
        return IngestBatchReader.Read(document.RootElement);
    }

    private static string batch(params string[] records) => $$"""{"events":[{{string.Join(",", records)}}]}""";

    private static string started() =>
        $$"""{"type":"run_started","runId":"{{runId}}","suite":"Orders","repository":"/repo","branch":"main","mode":"supervised","startedAt":"2026-10-22T10:00:00Z","totalScenarios":3}""";

    private static string heartbeat() => $$"""{"type":"run_heartbeat","runId":"{{runId}}","at":"2026-10-22T10:00:05Z"}""";

    [Fact]
    public void a_record_kind_this_console_does_not_know_is_skipped_and_counted_and_the_rest_of_the_batch_is_kept()
    {
        var ingested = read(batch(
            started(),
            $$"""{"type":"run_tempo","runId":"{{runId}}","beatsPerMinute":120}""",
            heartbeat())).ShouldNotBeNull();

        ingested.Events.Select(e => e.GetType()).ShouldBe([typeof(RunStarted), typeof(RunHeartbeat)]);
        ingested.Unknown.ShouldBe(["run_tempo"]);
        ingested.Malformed.ShouldBe(0);
        ingested.Skipped.ShouldBe(1);
    }

    [Fact]
    public void a_record_with_no_type_or_no_object_shape_is_counted_malformed_and_a_null_entry_says_nothing()
    {
        var ingested = read(batch(started(), "null", "42", $$"""{"runId":"{{runId}}"}""", $$"""{"type":"","runId":"{{runId}}"}""")).ShouldNotBeNull();

        ingested.Events.Length.ShouldBe(1);
        ingested.Unknown.ShouldBeEmpty();
        ingested.Malformed.ShouldBe(3);
    }

    [Fact]
    public void a_known_kind_whose_body_its_contract_cannot_read_is_counted_malformed_not_fatal()
    {
        // runId is the base record's one required shape; a string that is no Guid fails the contract.
        var ingested = read(batch(started(), """{"type":"run_heartbeat","runId":"not-a-guid","at":"2026-10-22T10:00:05Z"}""")).ShouldNotBeNull();

        ingested.Events.Length.ShouldBe(1);
        ingested.Malformed.ShouldBe(1);
    }

    [Fact]
    public void a_body_that_is_not_a_batch_is_the_senders_error()
    {
        read("{}").ShouldBeNull();
        read("""{"events":null}""").ShouldBeNull();
        read("""{"events":{}}""").ShouldBeNull();
        read("[]").ShouldBeNull();
        read("""{"Events":[]}""").ShouldNotBeNull().Events.ShouldBeEmpty();
    }

    [Fact]
    public void every_kind_the_contract_declares_is_a_known_kind()
    {
        IngestBatchReader.KnownKinds.ShouldBe(TypeScriptContracts.EventTypes.Select(x => x.WireName).ToHashSet());
        IngestBatchReader.KnownKinds.ShouldContain("run_progress");
    }

    [Fact]
    public void the_skip_counter_names_a_kind_once_and_counts_it_every_time()
    {
        var skips = new IngestionSkips();
        var first = new IngestedBatch([], ["run_tempo", "run_tempo"], 1);
        var second = new IngestedBatch([], ["run_tempo", "worker_paused"], 0);

        skips.Record(first).ShouldBe(["run_tempo"]);
        skips.Record(second).ShouldBe(["worker_paused"]);

        skips.Unknown.ShouldBe(new Dictionary<string, long> { ["run_tempo"] = 3, ["worker_paused"] = 1 });
        skips.Malformed.ShouldBe(1);
    }

    // ------------------------------------------------------------------ bobcat#771's fields, on the mirror

    [Fact]
    public void run_progress_carries_the_verdict_split_and_the_busy_workers_when_the_publisher_says()
    {
        var wire = JsonSerializer.Deserialize<MonitorEvent>(
            $$"""{"type":"run_progress","runId":"{{runId}}","elapsedMs":252000,"completed":143,"total":275,"inFlight":4,"longestRunningUid":"Orders/a","longestRunningDisplayName":"Orders / a","longestRunningMs":94000,"peakWorkerRssBytes":null,"at":"2026-10-22T10:04:12Z","passed":140,"failed":3,"retried":2,"workersBusy":4}""",
            options).ShouldBeOfType<RunProgress>();

        wire.Passed.ShouldBe(140);
        wire.Failed.ShouldBe(3);
        wire.Retried.ShouldBe(2);
        wire.WorkersBusy.ShouldBe(4);
    }

    [Fact]
    public void an_older_publishers_run_progress_says_nothing_about_the_split()
    {
        var wire = JsonSerializer.Deserialize<MonitorEvent>(
            $$"""{"type":"run_progress","runId":"{{runId}}","elapsedMs":1000,"completed":0,"total":1,"inFlight":1,"longestRunningUid":null,"longestRunningDisplayName":null,"longestRunningMs":null,"peakWorkerRssBytes":null,"at":"2026-10-22T10:00:01Z"}""",
            options).ShouldBeOfType<RunProgress>();

        wire.Passed.ShouldBeNull();
        wire.Failed.ShouldBeNull();
        wire.Retried.ShouldBeNull();
        wire.WorkersBusy.ShouldBeNull();
    }

    [Fact]
    public void run_finished_carries_the_events_the_publisher_dropped_and_null_when_it_dropped_none()
    {
        JsonSerializer.Deserialize<MonitorEvent>(
                $$"""{"type":"run_finished","runId":"{{runId}}","exitCode":1,"passed":10,"failed":2,"passedOnRetry":3,"indeterminate":1,"finishedAt":"2026-10-22T10:05:00Z","droppedEvents":37}""", options)
            .ShouldBeOfType<RunFinished>().DroppedEvents.ShouldBe(37);

        JsonSerializer.Deserialize<MonitorEvent>(
                $$"""{"type":"run_finished","runId":"{{runId}}","exitCode":0,"passed":10,"failed":0,"passedOnRetry":0,"indeterminate":0,"finishedAt":"2026-10-22T10:05:00Z"}""", options)
            .ShouldBeOfType<RunFinished>().DroppedEvents.ShouldBeNull();
    }

    // ------------------------------------------------------------------ and through the projection

    private static RunProjection fold(params MonitorEvent[] events)
    {
        var projection = new RunProjection(runId);
        foreach (var @event in events) projection.Apply(@event);
        return projection;
    }

    private static DateTimeOffset at(string iso) => DateTimeOffset.Parse(iso);

    [Fact]
    public void the_projection_keeps_the_split_and_the_dropped_count_for_the_run_detail()
    {
        var projection = fold(
            new RunStarted(runId, "Orders", "/repo", "main", "supervised", at("2026-10-22T10:00:00Z"), 275),
            new RunProgress(runId, 252_000, 143, 275, 4, "Orders/a", "Orders / a", 94_000, null, at("2026-10-22T10:04:12Z"),
                Passed: 140, Failed: 3, Retried: 2, WorkersBusy: 4));

        var progress = projection.Progress.ShouldNotBeNull();
        progress.Passed.ShouldBe(140);
        progress.Failed.ShouldBe(3);
        progress.Retried.ShouldBe(2);
        progress.WorkersBusy.ShouldBe(4);
        projection.DroppedEvents.ShouldBeNull();

        projection.Apply(new RunFinished(runId, 1, 270, 5, 2, 0, at("2026-10-22T10:06:00Z"), DroppedEvents: 37));
        projection.DroppedEvents.ShouldBe(37);
    }

    [Fact]
    public void an_older_heartbeat_never_overwrites_a_newer_split()
    {
        var projection = fold(
            new RunStarted(runId, "Orders", "/repo", "main", "supervised", at("2026-10-22T10:00:00Z"), 275),
            new RunProgress(runId, 2000, 20, 275, 4, null, null, null, null, at("2026-10-22T10:00:02Z"), Passed: 19, Failed: 1),
            new RunProgress(runId, 1000, 10, 275, 4, null, null, null, null, at("2026-10-22T10:00:01Z"), Passed: 10, Failed: 0));

        projection.Progress!.Completed.ShouldBe(20);
        projection.Progress.Passed.ShouldBe(19);
    }
}
