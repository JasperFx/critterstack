using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Shouldly;
using CritterStack.Coordination.Supervisor;

namespace CritterStack.Tests;

/// <summary>
/// The supervisor stream's cursor (critterstack#8): stored events resume with no gap and no duplicate, across a reconnect and
/// across a restart; ephemeral events resume within one run of the server and give way to a snapshot of the present after it; a
/// read that finds nothing waits at most its cap and comes back empty.
/// </summary>
public class SupervisorLogTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("supervisor_log");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private static SupervisorEvent fact(string summary) => new() { Kind = SupervisorKinds.NodeStatus, At = DateTimeOffset.UtcNow, Summary = summary };

    private static SupervisorEvent progress(string summary) => new() { Kind = SupervisorKinds.CiProgress, At = DateTimeOffset.UtcNow, Summary = summary };

    private static SupervisorCursor? cursor(string text)
    {
        SupervisorCursor.TryParse(text, out var parsed).ShouldBeTrue();
        return parsed;
    }

    private static IEnumerable<string> said(SupervisorPage page) => page.Events.Where(x => x.Type != SupervisorTypes.Snapshot).Select(x => x.Summary);

    [Fact]
    public void a_cursor_is_a_stored_number_or_a_full_position()
    {
        SupervisorCursor.TryParse(null, out var none).ShouldBeTrue();
        none.ShouldBeNull();
        cursor("42")!.Value.ShouldBe(new SupervisorCursor(42));
        cursor("42.7.ab12cd34")!.Value.ShouldBe(new SupervisorCursor(42, 7, "ab12cd34"));
        new SupervisorCursor(42, 7, "ab12cd34").ToString().ShouldBe("42.7.ab12cd34");

        SupervisorCursor.TryParse("forty-two", out _).ShouldBeFalse();
        SupervisorCursor.TryParse("42.7", out _).ShouldBeFalse();
        SupervisorCursor.TryParse("-1", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task a_client_with_no_cursor_gets_the_present_and_the_end()
    {
        await _host.Events.AppendAsync([fact("one")], null, ct);
        _host.Events.SetNeeds([new SupervisorEvent { Type = SupervisorTypes.Need, Kind = SupervisorKinds.NeedAppeared, Need = "go-ahead", Summary = "a need" }]);
        _host.Events.Publish(progress("CI 3 of 6"), "ci/JasperFx/x#1");

        var page = await _host.Events.ReadAsync(null, 100, ct);

        var snapshot = page.Events.ShouldHaveSingleItem();
        snapshot.Type.ShouldBe(SupervisorTypes.Snapshot);
        snapshot.Snapshot!.Select(x => x.Summary).ShouldBe(["a need", "CI 3 of 6"]);
        page.Cursor.ShouldBe(_host.Events.End.ToString());
    }

    [Fact]
    public async Task resume_after_reconnect_gets_exactly_what_came_after_the_cursor()
    {
        var start = await _host.Events.ReadAsync(null, 100, ct);
        await _host.Events.AppendAsync([fact("one"), fact("two"), fact("three")], null, ct);

        var first = await _host.Events.ReadAsync(cursor(start.Cursor), 100, ct);
        said(first).ShouldBe(["one", "two", "three"]);

        // The client went after "two", and two more came while it was away.
        var lastSeen = first.Events.Single(x => x.Summary == "two").Id;
        await _host.Events.AppendAsync([fact("four"), fact("five")], null, ct);

        var resumed = await _host.Events.ReadAsync(cursor(lastSeen), 100, ct);
        resumed.Events.Select(x => x.Summary).ShouldBe(["three", "four", "five"]);

        // ...and nothing again from the end.
        (await _host.Events.ReadAsync(cursor(resumed.Cursor), 100, ct)).Events.ShouldBeEmpty();
    }

    [Fact]
    public async Task ephemeral_events_resume_in_order_between_the_stored_ones_within_a_run()
    {
        var start = await _host.Events.ReadAsync(null, 100, ct);
        await _host.Events.AppendAsync([fact("stored one")], null, ct);
        _host.Events.Publish(progress("ephemeral one"));
        await _host.Events.AppendAsync([fact("stored two")], null, ct);
        _host.Events.Publish(progress("ephemeral two"));

        var page = await _host.Events.ReadAsync(cursor(start.Cursor), 100, ct);
        page.Events.Select(x => x.Summary).ShouldBe(["stored one", "ephemeral one", "stored two", "ephemeral two"]);
        page.Events.Select(x => x.Ephemeral).ShouldBe([false, true, false, true]);

        // Resuming from the first ephemeral one gets the rest, once each.
        var resumed = await _host.Events.ReadAsync(cursor(page.Events[1].Id), 100, ct);
        resumed.Events.Select(x => x.Summary).ShouldBe(["stored two", "ephemeral two"]);
    }

    [Fact]
    public async Task stored_events_have_no_gap_or_duplicate_across_a_restart()
    {
        var start = await _host.Events.ReadAsync(null, 100, ct);
        await _host.Events.AppendAsync([fact("one"), fact("two"), fact("three")], null, ct);
        var before = await _host.Events.ReadAsync(cursor(start.Cursor), 100, ct);
        var lastSeen = before.Events.Single(x => x.Summary == "two").Id;
        _host.Events.Publish(progress("before the restart"), "ci/JasperFx/x#1");

        var dbPath = _host.DbPath;
        await _host.StopAsync();
        _host = await CritterStackHost.StartAsync("supervisor_log", dbPath: dbPath);

        await _host.Events.AppendAsync([fact("four")], null, ct);
        _host.Events.Publish(progress("after the restart"), "ci/JasperFx/x#2");

        var resumed = await _host.Events.ReadAsync(cursor(lastSeen), 100, ct);

        // The ephemeral events of the earlier run are gone: a snapshot of the present stands in for them.
        var snapshot = resumed.Events[0];
        snapshot.Type.ShouldBe(SupervisorTypes.Snapshot);
        snapshot.Snapshot!.Select(x => x.Summary).ShouldBe(["after the restart"]);

        // Every stored event after the cursor, once, numbered on from where the earlier run stopped.
        var stored = resumed.Events.Skip(1).ToList();
        stored.Select(x => x.Summary).ShouldBe(["three", "four"]);
        stored.Select(x => cursor(x.Id)!.Value.Stored).ShouldBe([3L, 4L]);
        stored.ShouldAllBe(x => !x.Ephemeral);
    }

    [Fact]
    public async Task a_plain_stored_number_gets_a_snapshot_in_place_of_the_ephemeral_events()
    {
        await _host.Events.AppendAsync([fact("one"), fact("two")], null, ct);
        _host.Events.Publish(progress("in memory"), "run/1");

        var page = await _host.Events.ReadAsync(cursor("1"), 100, ct);
        page.Events[0].Type.ShouldBe(SupervisorTypes.Snapshot);
        page.Events[0].Snapshot!.Single().Summary.ShouldBe("in memory");
        said(page).ShouldBe(["two"]);
        cursor(page.Cursor)!.Value.Epoch.ShouldBe(_host.Events.Epoch);
    }

    [Fact]
    public async Task a_present_fact_that_ended_leaves_the_snapshot()
    {
        _host.Events.Publish(progress("run in flight"), "run/1");
        _host.Events.Publish(progress("run over"), "run/1", ends: true);

        var page = await _host.Events.ReadAsync(null, 100, ct);
        page.Events.Single().Snapshot!.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_client_behind_the_retention_floor_is_told_and_given_the_needs()
    {
        var log = new SupervisorLog(_host.Store, new SupervisorRetention(TimeSpan.FromDays(7), 2));
        await log.AppendAsync([fact("one"), fact("two"), fact("three"), fact("four"), fact("five")], null, ct);
        log.SetNeeds([new SupervisorEvent { Type = SupervisorTypes.Need, Kind = SupervisorKinds.NeedAppeared, Summary = "still open" }]);

        (await log.TrimAsync(DateTimeOffset.UtcNow, ct)).ShouldBe(3);
        log.Floor.ShouldBe(3);

        var page = await log.ReadAsync(cursor("0"), 100, ct);
        page.Events[0].Kind.ShouldBe(SupervisorKinds.Truncated);
        page.Events[1].Type.ShouldBe(SupervisorTypes.Snapshot);
        page.Events[1].Snapshot!.Single().Summary.ShouldBe("still open");
        said(page).Skip(1).ShouldBe(["four", "five"]);

        // A log started over the same store knows the floor.
        var again = new SupervisorLog(_host.Store);
        await again.InitializeAsync(ct);
        again.Floor.ShouldBe(3);
        again.LastStored.ShouldBe(5);
    }

    [Fact]
    public async Task await_events_with_nothing_happening_comes_back_empty_at_its_cap()
    {
        var start = JsonDocument.Parse(await SupervisorTools.AwaitEvents(_host.Events, cancellationToken: ct)).RootElement;
        var since = start.GetProperty("cursor").GetString();

        var clock = Stopwatch.StartNew();
        // Asked for 240 seconds, capped (for the test) at 300ms.
        var json = await SupervisorTools.AwaitEvents(_host.Events, since, timeoutSeconds: 240, wait: new SupervisorWait(TimeSpan.FromMilliseconds(300)),
            cancellationToken: ct);
        clock.Stop();

        var answer = JsonDocument.Parse(json).RootElement;
        answer.GetProperty("events").GetArrayLength().ShouldBe(0);
        answer.GetProperty("timedOut").GetBoolean().ShouldBeTrue();
        answer.GetProperty("cursor").GetString().ShouldBe(since);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void one_call_never_parks_past_240_seconds()
    {
        SupervisorWait.Default.Limit.ShouldBe(TimeSpan.FromSeconds(240));
        SupervisorWait.Default.For(14_400).ShouldBe(TimeSpan.FromSeconds(240));
        SupervisorWait.Default.For(null).ShouldBe(TimeSpan.FromSeconds(240));
        SupervisorWait.Default.For(30).ShouldBe(TimeSpan.FromSeconds(30));

        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CritterStack:AwaitEventsSeconds"] = "100" }).Build();
        SupervisorWait.From(configured).Limit.ShouldBe(TimeSpan.FromSeconds(100));
    }

    [Fact]
    public async Task await_events_wakes_on_the_next_event()
    {
        var start = JsonDocument.Parse(await SupervisorTools.AwaitEvents(_host.Events, cancellationToken: ct)).RootElement;
        var waiting = SupervisorTools.AwaitEvents(_host.Events, start.GetProperty("cursor").GetString(), timeoutSeconds: 30, cancellationToken: ct);

        await Task.Delay(100, ct);
        waiting.IsCompleted.ShouldBeFalse();
        await _host.Events.AppendAsync([fact("it moved")], null, ct);

        var answer = JsonDocument.Parse(await waiting.WaitAsync(TimeSpan.FromSeconds(10), ct)).RootElement;
        answer.GetProperty("events")[0].GetProperty("summary").GetString().ShouldBe("it moved");
        answer.GetProperty("timedOut").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task a_filtered_wait_moves_past_what_it_does_not_keep()
    {
        var start = await _host.Events.ReadAsync(null, 100, ct);
        await _host.Events.AppendAsync([fact("someone else's") with { Nodes = [new SupervisorNode("other", "n")] }], null, ct);

        var page = await _host.Events.WaitAsync(cursor(start.Cursor), TimeSpan.FromMilliseconds(200), 100, SupervisorFilter.Of("mine", null), ct);
        page.Events.ShouldBeEmpty();
        page.TimedOut.ShouldBeTrue();
        cursor(page.Cursor)!.Value.Stored.ShouldBe(_host.Events.LastStored);
    }

    [Fact]
    public async Task await_events_refuses_what_is_not_a_cursor()
    {
        var answer = JsonDocument.Parse(await SupervisorTools.AwaitEvents(_host.Events, "yesterday", cancellationToken: ct)).RootElement;
        answer.GetProperty("error").GetString()!.ShouldContain("not a cursor");
    }

    [Fact]
    public async Task a_plan_filtered_snapshot_keeps_only_what_the_live_stream_under_that_filter_would()
    {
        // critterstack#37: the snapshot carried another plan's needs and every session's activity on the machine.
        _host.Events.SetNeeds([
            new SupervisorEvent { Type = SupervisorTypes.Need, Kind = SupervisorKinds.NeedAppeared, Summary = "ours", Nodes = [new("ours", "fix")] },
            new SupervisorEvent { Type = SupervisorTypes.Need, Kind = SupervisorKinds.NeedAppeared, Summary = "theirs", Nodes = [new("theirs", "fix")] }
        ]);
        _host.Events.Publish(session("a session on our node", nodes: [new("ours", "fix")]), "session/a");
        _host.Events.Publish(session("a session leading our plan", plans: ["ours"]), "session/b");
        _host.Events.Publish(session("a session nobody planned"), "session/c");
        _host.Events.Publish(progress("CI on a repository"), "ci/JasperFx/x#1");

        var page = await _host.Events.WaitAsync(null, TimeSpan.Zero, 100, SupervisorFilter.Of("ours", null), ct);

        var snapshot = page.Events.ShouldHaveSingleItem();
        snapshot.Snapshot!.Select(x => x.Summary).ShouldBe(["ours", "a session on our node", "a session leading our plan", "CI on a repository"]);
        snapshot.Summary.ShouldBe("the present: 1 open need and 3 facts kept in memory");

        // With no filter, the snapshot is the whole present, as before.
        (await _host.Events.WaitAsync(null, TimeSpan.Zero, 100, null, ct)).Events.Single().Snapshot!.Count.ShouldBe(6);
    }

    private static SupervisorEvent session(string summary, IReadOnlyList<SupervisorNode>? nodes = null, IReadOnlyList<string>? plans = null)
        => new()
        {
            Kind = SupervisorKinds.SessionActivity, At = DateTimeOffset.UtcNow, Source = SupervisorFilter.SessionSource, Summary = summary,
            Nodes = nodes ?? [], Plans = plans
        };
}
