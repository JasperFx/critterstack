using JasperFx.Events;
using CritterStack.Coordination.Bobcat;

namespace CritterStack.Coordination.Observations;

/// <summary>
/// The spec evidence, folded in memory and kept level with the <c>bobcat/specs</c> stream (critterstack#18, fix 2):
/// what <see cref="CritterStackObservationReader"/> hands every status read in place of loading the whole document.
/// </summary>
/// <remarks>
/// <para>
/// Every status read (each request, each MCP tool that derives status, every broadcaster and supervisor-feed pass) used to
/// load and deserialise the one <see cref="SpecEvidenceState"/> document, 10.6 MB on a busy box, though only a slice reads
/// it and only for the identities it binds. Here the document is read ONCE, and each read after that asks the stream for
/// the events past the version this holds: none, on almost every read, so a read costs one small query, and a change costs
/// the events that made it, folded by <see cref="SpecEvidenceState"/>'s own <c>Apply</c>. A read sees exactly what the
/// store holds when it asks, as it did when it loaded the document, so nothing derived from it (the plan page, the
/// supervisor stream's stored events, both from <c>PlanStatusDerivations</c>' one derivation since critterstack#22) can say
/// anything the store does not.
/// </para>
/// <para>
/// Why memory rather than a document per identity, loading only what the active plans' slices bind: that would be a new
/// persisted shape, which an existing store does not have and would have to be rebuilt into, and the
/// sweep's change detection would still read every identity the board holds. This keeps every stored shape as it is, and the
/// memory holds Bobcat specs only (fix 1), a seventh of what the document used to.
/// </para>
/// <para>
/// Nothing persisted changes shape: the stream, its events and the inline snapshot are what earlier versions wrote and read.
/// A compaction that overtakes what this holds hands back its <c>Compacted&lt;SpecEvidenceState&gt;</c>, which replaces it.
/// </para>
/// <para>
/// The first fill reads the stream's version BEFORE the document, so a change appended between the two is folded twice
/// rather than missed; folding a change again leaves the evidence as it was (the newest verdict per identity and tag wins,
/// and the error and time are the last event's).
/// </para>
/// </remarks>
public sealed class SpecEvidenceMemory
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SpecEvidenceState? _state;
    private long _version = -1;
    private SpecEvidenceCache _cache = new();
    private int _forget;

    /// <summary>How many times the whole document was read: once, however many reads follow (the seam the tests count).</summary>
    public int DocumentLoads { get; private set; }

    /// <summary>How many stream events were folded after the document.</summary>
    public int EventsFolded { get; private set; }

    /// <summary>
    /// Read the document again on the next read. For a document written with no event, which the stream cannot show: only
    /// <see cref="ObservationCompactor.AdoptRebuiltAsync"/> does that, storing what the stream rebuilds to.
    /// </summary>
    public void Forget() => Interlocked.Exchange(ref _forget, 1);

    /// <summary>The evidence as the store holds it now. The cache is shared by every read until the stream moves.</summary>
    public async Task<SpecEvidenceCache> ReadAsync(IDocumentReadOperations session, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Interlocked.Exchange(ref _forget, 0) == 1) _version = -1;

            if (_version < 0)
            {
                var version = (await session.Events.FetchStreamStateAsync(SpecEvidenceState.Key, ct))?.Version ?? 0;
                var document = await session.LoadAsync<SpecEvidenceState>(SpecEvidenceState.Key, ct);
                DocumentLoads++;
                _state = document?.Pruned();
                _version = version;
                _cache = cacheOf(_state);
            }

            var events = await session.Events.FetchStreamAsync(SpecEvidenceState.Key, fromVersion: _version + 1, token: ct);
            if (events.Count == 0) return _cache;

            foreach (var @event in events)
            {
                _state = fold(_state, @event.Data);
                _version = @event.Version;
                EventsFolded++;
            }

            _cache = cacheOf(_state);
            return _cache;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static SpecEvidenceState? fold(SpecEvidenceState? state, object data)
    {
        switch (data)
        {
            case Compacted<SpecEvidenceState> compacted:
                return compacted.Snapshot.Pruned();
            case SpecEvidenceChanged changed:
                state = copy(state);
                state.Apply(changed);
                return state;
            case SpecEvidenceObserved observed:
                state = copy(state);
                state.Apply(observed);
                return state;
            default:
                return state;
        }
    }

    // A new document per change, so a read still holding the last cache never sees its evidence move under it.
    private static SpecEvidenceState copy(SpecEvidenceState? state) => new() { Latest = state?.Latest! };

    private static SpecEvidenceCache cacheOf(SpecEvidenceState? state)
    {
        var cache = new SpecEvidenceCache();
        if (state?.Latest is { } latest) cache.Upsert(latest);
        return cache;
    }
}
