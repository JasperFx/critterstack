namespace Stoat.Coordination.Repositories;

/// <summary>
/// Loads the active repositories as a snapshot — the same per-request shape as
/// <see cref="Plans.IPlanReader"/>: the store is the record, this is a view of it.
/// </summary>
public interface IRepositoryReader
{
    Task<RepositoryRegistry> LoadAsync(CancellationToken ct);
}

/// <summary>The active repositories, keyed by slug.</summary>
public sealed class RepositoryRegistry
{
    private readonly IReadOnlyList<RepositoryRecord> _all;
    private readonly Dictionary<string, RepositoryRecord> _bySlug;

    /// <remarks>
    /// Looked up whatever the case (stoat#105): `owner/name` is the one key everything joins on (stoat#64), and
    /// GitHub itself treats `JasperFx/Marten` and `jasperfx/marten` as one repository. Registration refuses a
    /// spelling that differs only in case, so one stream per repository holds from here on; a store that
    /// already split one keeps both in <see cref="All"/>, and a lookup finds the one registered first.
    /// </remarks>
    public RepositoryRegistry(IEnumerable<RepositoryRecord> repositories)
    {
        _all = repositories.OrderBy(x => x.Slug, StringComparer.Ordinal).ToList();
        _bySlug = _all.GroupBy(x => x.Slug, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.OrderBy(r => r.CreatedAt).First(), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<RepositoryRecord> All() => _all;

    public RepositoryRecord? Find(string slug)
        => _bySlug.GetValueOrDefault(slug);

    /// <summary>The repository an issue/PR ref (`owner/name#123`) belongs to, when registered.</summary>
    public RepositoryRecord? FindByRef(string reference)
    {
        var hash = reference.IndexOf('#');
        return Find(hash < 0 ? reference : reference[..hash]);
    }
}

/// <summary>The production reader, over the <see cref="RepositoryRecord"/> snapshots.
/// Archived repositories are not active and do not load; their streams remain.</summary>
public sealed class StoatRepositoryReader : IRepositoryReader
{
    private readonly IDocumentSessionFactory _store;

    public StoatRepositoryReader(IDocumentSessionFactory store)
    {
        _store = store;
    }

    public async Task<RepositoryRegistry> LoadAsync(CancellationToken ct)
    {
        await using var session = _store.QuerySession();
        var records = await session.Query<RepositoryRecord>().ToListAsync(ct);
        return new RepositoryRegistry(records.Where(x => !x.Archived));
    }
}

/// <summary>Hands back a fixed registry — the test double.</summary>
public sealed class FixedRepositoryReader : IRepositoryReader
{
    private readonly RepositoryRegistry _repositories;

    public FixedRepositoryReader(RepositoryRegistry repositories)
    {
        _repositories = repositories;
    }

    public Task<RepositoryRegistry> LoadAsync(CancellationToken ct) => Task.FromResult(_repositories);
}
