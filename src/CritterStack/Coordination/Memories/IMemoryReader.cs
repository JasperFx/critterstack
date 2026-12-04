namespace CritterStack.Coordination.Memories;

/// <summary>What a listing asks for. Null means "any". Tags are AND-ed: every named tag must be
/// on the memory.</summary>
public record MemoryFilter(
    MemoryScope? Scope = null,
    MemoryKind? Kind = null,
    string[]? Tags = null,
    bool IncludeArchived = false,
    int Page = 1,
    int PageSize = 20);

/// <summary>One value a filter can take and how many memories carry it.</summary>
public record MemoryFacet(string Value, int Count);

/// <summary>What the memories screen can filter by: the scopes, kinds and tags in use.</summary>
public record MemoryFacets(IReadOnlyList<MemoryFacet> Scopes, IReadOnlyList<MemoryFacet> Kinds, IReadOnlyList<MemoryFacet> Tags);

/// <summary>
/// Loads memories by id or by filter — the same per-request shape as
/// <see cref="Repositories.IRepositoryReader"/>: the store is the record, this is a view of it.
/// Text search is <see cref="IMemorySearch"/>, a separate seam because it is the one read that
/// needs a store feature rather than the document contract.
/// </summary>
public interface IMemoryReader
{
    Task<MemoryRecord?> FindAsync(string memoryId, CancellationToken ct);

    Task<IReadOnlyList<MemoryRecord>> ListAsync(MemoryFilter filter, CancellationToken ct);

    /// <summary>Memories that link TO this one, so an edge recorded on one stream is readable
    /// from the other end too.</summary>
    Task<IReadOnlyList<MemoryRecord>> LinkedToAsync(string memoryId, CancellationToken ct);

    /// <summary>The scopes, kinds and tags in use, most common first.</summary>
    Task<MemoryFacets> FacetsAsync(bool includeArchived, CancellationToken ct);
}

/// <summary>The production reader, over the <see cref="MemoryRecord"/> snapshots. Written to the
/// JasperFx document contract only, so it is the same class on every store.</summary>
public sealed class CritterStackMemoryReader : IMemoryReader
{
    private readonly IDocumentSessionFactory _store;

    public CritterStackMemoryReader(IDocumentSessionFactory store)
    {
        _store = store;
    }

    public async Task<MemoryRecord?> FindAsync(string memoryId, CancellationToken ct)
    {
        await using var session = _store.QuerySession();
        return await session.LoadAsync<MemoryRecord>(MemoryRecord.KeyFor(memoryId), ct);
    }

    public async Task<IReadOnlyList<MemoryRecord>> ListAsync(MemoryFilter filter, CancellationToken ct)
    {
        await using var session = _store.QuerySession();

        var query = session.Query<MemoryRecord>().AsQueryable();
        if (!filter.IncludeArchived) query = query.Where(x => !x.Archived);
        if (filter.Scope is { } scope) query = query.Where(x => x.ScopePath == scope.Path);
        if (filter.Kind is { } kind) query = query.Where(x => x.Kind == kind);

        var records = await query.OrderByDescending(x => x.UpdatedAt).ToListAsync(ct);

        // Tags are AND-ed in memory: the set is small, and a per-tag Contains over a JSON array
        // is the one shape not every store's LINQ translates alike.
        if (filter.Tags is { Length: > 0 } tags)
        {
            var wanted = tags.Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).ToArray();
            records = records.Where(r => wanted.All(r.Tags.Contains)).ToList();
        }

        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 1, 100);
        return records.Skip((page - 1) * size).Take(size).ToList();
    }

    public async Task<IReadOnlyList<MemoryRecord>> LinkedToAsync(string memoryId, CancellationToken ct)
    {
        await using var session = _store.QuerySession();
        var all = await session.Query<MemoryRecord>().Where(x => !x.Archived).ToListAsync(ct);
        return all.Where(m => m.Links.Any(l => l.TargetId == memoryId)).OrderBy(m => m.MemoryId).ToList();
    }

    public async Task<MemoryFacets> FacetsAsync(bool includeArchived, CancellationToken ct)
    {
        await using var session = _store.QuerySession();
        var query = session.Query<MemoryRecord>().AsQueryable();
        if (!includeArchived) query = query.Where(x => !x.Archived);
        var records = await query.ToListAsync(ct);

        return new MemoryFacets(
            count(records.Select(r => r.ScopePath)),
            count(records.Select(r => MemoryWire.Kind(r.Kind))),
            count(records.SelectMany(r => r.Tags)));

        static IReadOnlyList<MemoryFacet> count(IEnumerable<string> values)
            => values.GroupBy(x => x)
                .Select(g => new MemoryFacet(g.Key, g.Count()))
                .OrderByDescending(x => x.Count).ThenBy(x => x.Value, StringComparer.Ordinal)
                .ToList();
    }
}

/// <summary>A memory kind as it crosses a wire: the vocabulary the tools accept ("how-to").</summary>
public static class MemoryWire
{
    public static string Kind(MemoryKind kind) => kind switch
    {
        MemoryKind.HowTo => "how-to",
        _ => kind.ToString().ToLowerInvariant()
    };
}
