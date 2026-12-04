using CritterStack.Coordination.Live;

namespace CritterStack.Coordination.Supervisor;

/// <summary>A stored event on the supervisor stream: one document per event, numbered by <see cref="Seq"/>.</summary>
public class SupervisorEntry
{
    public static string KeyFor(long seq) => $"supervisor/{seq:D12}";

    public string Id { get; set; } = null!;
    public long Seq { get; set; }
    public DateTimeOffset At { get; set; }
    public SupervisorEvent Event { get; set; } = null!;
}

/// <summary>How long the stored half of the stream is kept: both limits apply, and whichever drops more wins.</summary>
public record SupervisorRetention(TimeSpan Age, int MaxEvents)
{
    public static SupervisorRetention Default { get; } = new(TimeSpan.FromDays(7), 20_000);

    public static SupervisorRetention From(IConfiguration configuration)
        => new(
            int.TryParse(configuration["CritterStack:EventRetentionDays"], out var days) && days > 0 ? TimeSpan.FromDays(days) : Default.Age,
            int.TryParse(configuration["CritterStack:EventRetentionCount"], out var count) && count > 0 ? count : Default.MaxEvents);
}

/// <summary>
/// The supervisor stream's one log (critterstack#8). STORED events (activity and needs derived from what the store holds) are
/// numbered from 1 in the store, so a cursor survives a restart with no gap and no duplicate. EPHEMERAL events (CI counts, run
/// progress, session activity: facts kept only in memory) are numbered in memory within one run of the server, its <see cref="Epoch"/>,
/// and are never stored. One cursor covers both: <c>{stored}.{ephemeral}.{epoch}</c>.
/// </summary>
/// <remarks>
/// A client whose ephemeral position cannot be served (another epoch, so the server restarted; a plain stored number; or a position
/// that has fallen out of the memory ring) gets ONE snapshot of the present in place of the ephemeral events it missed, then the stored
/// events after its stored position. A client with no cursor gets the snapshot with the open needs and starts at the end. Stored
/// events older than the retention floor are gone: a client behind it gets a <c>truncated</c> log event and a snapshot with the needs.
/// </remarks>
public sealed class SupervisorLog
{
    /// <summary>The event contract's version, on every event as <c>v</c>.</summary>
    public const int ContractVersion = 1;

    public const int MaxPage = 500;
    private const int RingSize = 2_000;

    private readonly IDocumentSessionFactory _store;
    private readonly SupervisorRetention _retention;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly Lock _gate = new();
    private readonly CoordinationChangeSignal _signal = new();
    private readonly LinkedList<RingEntry> _ring = new();
    private readonly Dictionary<string, SupervisorEvent> _present = new(StringComparer.Ordinal);
    private IReadOnlyList<SupervisorEvent> _needs = [];

    private bool _initialized;
    private long _lastStored;
    private long _floor;
    private long _ephemeral;
    private long _ringStoredFloor;
    private long _ringDroppedEphemeral;

    private record RingEntry(SupervisorEvent Event, long Stored, long Ephemeral, bool IsStored);

    public SupervisorLog(IDocumentSessionFactory store, SupervisorRetention? retention = null)
    {
        _store = store;
        _retention = retention ?? SupervisorRetention.Default;
    }

    /// <summary>This run of the server: the third part of every cursor it hands out.</summary>
    public string Epoch { get; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Completes on the next event, stored or ephemeral. Take it BEFORE a read.</summary>
    public Task Changed => _signal.Changed;

    public long LastStored
    {
        get { lock (_gate) return _lastStored; }
    }

    /// <summary>Stored events at or below this were dropped by retention.</summary>
    public long Floor
    {
        get { lock (_gate) return _floor; }
    }

    /// <summary>The end of the stream: what a client that has seen everything holds.</summary>
    public SupervisorCursor End
    {
        get { lock (_gate) return new SupervisorCursor(_lastStored, _ephemeral, Epoch); }
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        if (_initialized) return;
        await _write.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            await using var session = _store.QuerySession();
            var last = (await session.Query<SupervisorEntry>().OrderByDescending(x => x.Seq).Take(1).ToListAsync(ct)).FirstOrDefault()?.Seq ?? 0;
            var first = (await session.Query<SupervisorEntry>().OrderBy(x => x.Seq).Take(1).ToListAsync(ct)).FirstOrDefault()?.Seq;
            lock (_gate)
            {
                _lastStored = last;
                _floor = first is { } f ? f - 1 : last;
                _ringStoredFloor = last;
                _initialized = true;
            }
        }
        finally
        {
            _write.Release();
        }
    }

    /// <summary>
    /// Append stored events, numbered in order, and whatever else <paramref name="alongside"/> stores, in ONE commit: the feed's
    /// baseline rides it, so after a crash either both are there or neither is. One writer at a time.
    /// </summary>
    public async Task<IReadOnlyList<SupervisorEvent>> AppendAsync(IReadOnlyList<SupervisorEvent> drafts,
        Action<IDocumentSessionOperations>? alongside, CancellationToken ct)
    {
        await InitializeAsync(ct);
        await _write.WaitAsync(ct);
        try
        {
            long seq, ephemeral;
            lock (_gate)
            {
                seq = _lastStored;
                ephemeral = _ephemeral;
            }

            var appended = new List<SupervisorEvent>(drafts.Count);
            await using var session = _store.LightweightSession();
            foreach (var draft in drafts)
            {
                seq++;
                var stored = draft with { Id = new SupervisorCursor(seq, ephemeral, Epoch).ToString(), Ephemeral = false, V = ContractVersion };
                session.Store(new SupervisorEntry { Id = SupervisorEntry.KeyFor(seq), Seq = seq, At = stored.At, Event = stored });
                appended.Add(stored);
            }

            alongside?.Invoke(session);
            if (appended.Count == 0 && alongside is null) return appended;
            await session.SaveChangesAsync(ct);

            if (appended.Count == 0) return appended;
            lock (_gate)
            {
                _lastStored = seq;
                var first = seq - appended.Count + 1;
                for (var i = 0; i < appended.Count; i++) add(new RingEntry(appended[i], first + i, _ephemeral, true));
            }

            _signal.Pulse();
            return appended;
        }
        finally
        {
            _write.Release();
        }
    }

    /// <summary>
    /// Publish an ephemeral event. <paramref name="presentKey"/> names the fact it is the latest word on (a PR's CI, a run), which a
    /// snapshot carries until <paramref name="ends"/> says it is over. Never stored.
    /// </summary>
    public SupervisorEvent Publish(SupervisorEvent draft, string? presentKey = null, bool ends = false)
    {
        SupervisorEvent published;
        lock (_gate)
        {
            if (presentKey is not null)
            {
                if (ends) _present.Remove(presentKey);
                else _present[presentKey] = draft with { Id = "", Ephemeral = true };
            }

            // Before the stored count is known, an id would point a client at the start of the log: the snapshot carries it instead.
            if (!_initialized) return draft with { Ephemeral = true };

            var n = ++_ephemeral;
            published = draft with { Id = new SupervisorCursor(_lastStored, n, Epoch).ToString(), Ephemeral = true, V = ContractVersion };
            add(new RingEntry(published, _lastStored, n, false));
        }

        _signal.Pulse();
        return published;
    }

    /// <summary>The needs open now, as the feed last derived them: what a snapshot for a client starting fresh carries.</summary>
    public void SetNeeds(IReadOnlyList<SupervisorEvent> open)
    {
        lock (_gate) _needs = open.Select(x => x with { Id = "" }).ToList();
    }

    private void add(RingEntry entry)
    {
        _ring.AddLast(entry);
        while (_ring.Count > RingSize)
        {
            var dropped = _ring.First!.Value;
            _ring.RemoveFirst();
            if (dropped.IsStored) _ringStoredFloor = dropped.Stored;
            else _ringDroppedEphemeral = dropped.Ephemeral;
        }
    }

    /// <summary>The events after <paramref name="cursor"/>, at most <paramref name="max"/>, and the cursor to pass next. A null cursor
    /// is "now": a snapshot of the present, needs included.</summary>
    public async Task<SupervisorPage> ReadAsync(SupervisorCursor? cursor, int max, CancellationToken ct)
    {
        await InitializeAsync(ct);
        max = Math.Clamp(max, 1, MaxPage);

        long last, floor, ringFloor, ephemeral, dropped;
        List<RingEntry> ring;
        lock (_gate)
        {
            last = _lastStored;
            floor = _floor;
            ringFloor = _ringStoredFloor;
            ephemeral = _ephemeral;
            dropped = _ringDroppedEphemeral;
            ring = _ring.ToList();
        }

        var now = DateTimeOffset.UtcNow;
        var output = new List<SupervisorEvent>();

        // No cursor, or one from a store this log never wrote: the present, then the end.
        if (cursor is null || cursor.Value.Stored > last)
        {
            output.Add(snapshot(now, withNeeds: true) with { Id = new SupervisorCursor(last, ephemeral, Epoch).ToString() });
            return new SupervisorPage(output, new SupervisorCursor(last, ephemeral, Epoch).ToString());
        }

        var s = cursor.Value.Stored;
        var served = cursor.Value.Epoch == Epoch && cursor.Value.Ephemeral is { } given && given >= dropped && given <= ephemeral;
        var e = served ? cursor.Value.Ephemeral!.Value : ephemeral;

        string id() => new SupervisorCursor(s, e, Epoch).ToString();

        var truncated = s < floor;
        if (truncated)
        {
            var behind = s;
            s = floor;
            output.Add(new SupervisorEvent
            {
                Id = id(), Type = SupervisorTypes.Log, Kind = SupervisorKinds.Truncated, At = now, Source = "stream",
                Summary = $"stored events {behind + 1} to {floor} were dropped by retention before this client read them",
                Detail = $"resumed at {floor}; the snapshot that follows carries the needs open now"
            });
        }

        if (!served || truncated) output.Add(snapshot(now, withNeeds: truncated) with { Id = id() });

        if (s < ringFloor)
        {
            // Older than the ring holds: from the store, never past the ring's floor, so the ring's own order takes over after.
            await using var session = _store.QuerySession();
            var take = max - output.Count;
            var upTo = ringFloor;
            var entries = take <= 0
                ? []
                : await session.Query<SupervisorEntry>().Where(x => x.Seq > s && x.Seq <= upTo).OrderBy(x => x.Seq).Take(take).ToListAsync(ct);
            foreach (var entry in entries)
            {
                s = entry.Seq;
                output.Add(entry.Event with { Id = id() });
            }

            // Nothing stored between here and the ring: the ring's floor is where this client stands.
            if (take > 0 && entries.Count == 0) s = upTo;

            // Caught up to the ring: carry on from it in the same page.
            if (s < ringFloor || output.Count >= max) return new SupervisorPage(output, id());
        }

        foreach (var entry in ring)
        {
            if (output.Count >= max) break;
            if (entry.IsStored)
            {
                if (entry.Stored <= s) continue;
                s = entry.Stored;
            }
            else
            {
                if (!served || entry.Ephemeral <= e) continue;
                e = entry.Ephemeral;
            }

            output.Add(entry.Event with { Id = id() });
        }

        return new SupervisorPage(output, id());
    }

    /// <summary>
    /// Wait for events after <paramref name="cursor"/> that <paramref name="keep"/> keeps, at most <paramref name="wait"/>. A page
    /// that times out is empty, with the cursor moved past whatever was read and not kept. A snapshot or log event is always kept.
    /// </summary>
    public async Task<SupervisorPage> WaitAsync(SupervisorCursor? cursor, TimeSpan wait, int max, Func<SupervisorEvent, bool>? keep,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + wait;
        var position = cursor;
        while (true)
        {
            var changed = Changed;
            var page = await ReadAsync(position, max, ct);
            var kept = keep is null
                ? page.Events
                : page.Events
                    .Where(x => x.Type is SupervisorTypes.Snapshot or SupervisorTypes.Log || keep(x))
                    .Select(x => x.Type == SupervisorTypes.Snapshot ? narrowed(x, keep) : x)
                    .ToList();
            if (kept.Count > 0) return page with { Events = kept };

            SupervisorCursor.TryParse(page.Cursor, out position);
            if (page.Events.Count >= Math.Clamp(max, 1, MaxPage)) continue;

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) return new SupervisorPage([], page.Cursor, TimedOut: true);
            await CoordinationChangeSignal.WaitAsync(changed, remaining, ct);
        }
    }

    private SupervisorEvent snapshot(DateTimeOffset now, bool withNeeds)
    {
        List<SupervisorEvent> present;
        lock (_gate)
        {
            present = (withNeeds ? _needs : []).Concat(_present.Values.OrderBy(x => x.At)).ToList();
        }

        return new SupervisorEvent
        {
            Type = SupervisorTypes.Snapshot, Kind = SupervisorKinds.Snapshot, Ephemeral = true, At = now, Source = "stream",
            Summary = summaryOf(present, withNeeds), Snapshot = present
        };
    }

    /// <summary>
    /// A snapshot under a filter keeps what the live stream under that filter would (critterstack#37): a plan's needs, and the
    /// activity of the sessions tied to the plan (<see cref="SupervisorFilter.About"/>), never another plan's needs or every
    /// session on the machine.
    /// </summary>
    private static SupervisorEvent narrowed(SupervisorEvent snapshot, Func<SupervisorEvent, bool> keep)
    {
        if (snapshot.Snapshot is not { } present) return snapshot;

        var kept = present.Where(keep).ToList();
        var withNeeds = snapshot.Summary?.StartsWith(PresentWithNeeds, StringComparison.Ordinal) == true;
        return snapshot with { Snapshot = kept, Summary = summaryOf(kept, withNeeds) };
    }

    private const string PresentWithNeeds = "the present: ";

    private static string summaryOf(IReadOnlyList<SupervisorEvent> present, bool withNeeds)
    {
        var needs = withNeeds ? present.Count(x => x.Type == SupervisorTypes.Need) : 0;
        return withNeeds
            ? $"{PresentWithNeeds}{needs} open need{(needs == 1 ? "" : "s")} and {present.Count - needs} fact{(present.Count - needs == 1 ? "" : "s")} kept in memory"
            : $"the present in memory: {present.Count} fact{(present.Count == 1 ? "" : "s")} in place of the ephemeral events missed";
    }

    /// <summary>Drop stored events older than the retention allows. Returns how many went.</summary>
    public async Task<int> TrimAsync(DateTimeOffset now, CancellationToken ct)
    {
        await InitializeAsync(ct);
        await _write.WaitAsync(ct);
        try
        {
            long last, floor;
            lock (_gate)
            {
                last = _lastStored;
                floor = _floor;
            }

            var cutoff = now - _retention.Age;
            long byAge;
            await using (var query = _store.QuerySession())
            {
                byAge = (await query.Query<SupervisorEntry>().Where(x => x.At < cutoff).OrderByDescending(x => x.Seq).Take(1).ToListAsync(ct))
                    .FirstOrDefault()?.Seq ?? floor;
            }

            var target = Math.Max(byAge, last - _retention.MaxEvents);
            if (target <= floor) return 0;

            var removed = 0;
            while (true)
            {
                await using var session = _store.LightweightSession();
                var ids = (await session.Query<SupervisorEntry>().Where(x => x.Seq <= target).OrderBy(x => x.Seq).Take(500).ToListAsync(ct))
                    .Select(x => x.Id).ToList();
                if (ids.Count == 0) break;
                foreach (var key in ids) session.Delete<SupervisorEntry>(key);
                await session.SaveChangesAsync(ct);
                removed += ids.Count;
            }

            lock (_gate) _floor = target;
            return removed;
        }
        finally
        {
            _write.Release();
        }
    }
}
