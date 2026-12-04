using Fisher;
using CritterStack.Coordination.Plans;

namespace CritterStack.Persistence;

/// <summary>Fisher's half of <see cref="IStreamPurger"/>: <c>TombstoneStream</c>, which deletes the
/// stream row, its events and their tag rows, and keeps their sequence numbers reserved so no async
/// projection's high-water mark can hide a later event behind them.</summary>
public sealed class FisherStreamPurger : IStreamPurger
{
    private readonly IDocumentStore _store;

    public FisherStreamPurger(IDocumentStore store) => _store = store;

    public async Task PurgeAsync(IReadOnlyList<string> streamKeys, CancellationToken ct)
    {
        if (streamKeys.Count == 0) return;

        await using var session = _store.LightweightSession();
        foreach (var key in streamKeys) session.Events.TombstoneStream(key);
        await session.SaveChangesAsync(ct);
    }
}
