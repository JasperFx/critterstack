using CritterStack.Coordination.Live;

namespace CritterStack.Coordination.Memories;

/// <summary>One event on a memory's stream — who, when, what.</summary>
public record MemoryHistoryEntry(long Version, string Type, string By, DateTimeOffset At, object Data);

/// <summary>
/// A memory's history, read straight off its stream through the store-agnostic
/// <see cref="IDocumentReadOperations.Events"/> contract — the twin of <see cref="Plans.PlanHistory"/>.
/// This is memorizer's version table, diff view and audit trail with no table: every revision is
/// an event, and "what did this say before agent-b changed it" is a read, not a reconstruction.
/// </summary>
public static class MemoryHistory
{
    public static async Task<IReadOnlyList<MemoryHistoryEntry>> LoadAsync(
        IDocumentSessionFactory store, string memoryId, CancellationToken ct)
    {
        await using var session = store.QuerySession();
        var events = await session.Events.FetchStreamAsync(MemoryRecord.KeyFor(memoryId), token: ct);

        return events.Select(e => new MemoryHistoryEntry(
                e.Version,
                SignalRBatchAccumulator.WireTypeName(e.Data.GetType()),
                by(e.Data),
                at(e.Data) ?? e.Timestamp,
                e.Data))
            .ToArray();
    }

    private static string by(object e) => e switch
    {
        MemoryRecorded x => x.By,
        MemoryRevised x => x.By,
        MemoryRefiled x => x.By,
        MemoryLinked x => x.By,
        MemoryArchived x => x.By,
        MemoryRestored x => x.By,
        _ => "?"
    };

    private static DateTimeOffset? at(object e) => e switch
    {
        MemoryRecorded x => x.At,
        MemoryRevised x => x.At,
        MemoryRefiled x => x.At,
        MemoryLinked x => x.At,
        MemoryArchived x => x.At,
        MemoryRestored x => x.At,
        _ => null
    };
}
