using CritterStack.Hosting;
using System.Text.Json;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Repositories;

/// <summary>What critterstack last found for one repository's icon: its path and blob sha, or none, and when it looked.</summary>
public record RepositoryIconEntry(string? Path, string? Sha, DateTimeOffset CheckedAt);

/// <summary>
/// Repository icons on disk (<c>CritterStack:IconsPath</c>, else <c>~/.critterstack/icons</c>): one file per repository and an index
/// of what each look found, so a restart asks GitHub nothing until an entry is a day old. Never the store: an icon is a
/// cue, not an observation anything derives from.
/// </summary>
public sealed class RepositoryIconStore
{
    private readonly string _folder;
    private readonly Lock _gate = new();
    private Dictionary<string, RepositoryIconEntry>? _entries;

    public RepositoryIconStore(IConfiguration configuration)
        : this(configuration[IconsPathKey] ?? CritterStackHome.PathTo(configuration, "icons"))
    {
    }

    public RepositoryIconStore(string folder) => _folder = folder;

    public const string IconsPathKey = "CritterStack:IconsPath";

    private string indexPath => Path.Combine(_folder, "icons.json");

    private string fileFor(string slug) => Path.Combine(_folder, slug.ToLowerInvariant().Replace("/", "--") + ".icon");

    /// <summary>True when the repository has never been looked at, or not for <paramref name="refresh"/>.</summary>
    public bool Due(string slug, DateTimeOffset now, TimeSpan refresh)
    {
        lock (_gate) return !entries().TryGetValue(slug, out var entry) || entry.CheckedAt + refresh <= now;
    }

    /// <summary>The sha already on disk for the repository, so an unchanged icon is not downloaded again.</summary>
    public string? ShaOf(string slug)
    {
        lock (_gate) return entries().TryGetValue(slug, out var entry) && File.Exists(fileFor(slug)) ? entry.Sha : null;
    }

    public void Found(string slug, TreeFile icon, byte[]? bytes, DateTimeOffset now)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_folder);
            if (bytes is not null) File.WriteAllBytes(fileFor(slug), bytes);
            entries()[slug] = new RepositoryIconEntry(icon.Path, icon.Sha, now);
            save();
        }
    }

    public void None(string slug, DateTimeOffset now)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_folder);
            File.Delete(fileFor(slug));
            entries()[slug] = new RepositoryIconEntry(null, null, now);
            save();
        }
    }

    /// <summary>Every repository with an icon, its slug to the URL the SPA loads it from (the sha in it, so a new icon is a new URL).</summary>
    public IReadOnlyDictionary<string, string> Manifest()
    {
        lock (_gate)
        {
            return entries()
                .Where(x => x.Value.Sha is not null && File.Exists(fileFor(x.Key)))
                .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => $"/api/repositories/{x.Key}/icon?v={x.Value.Sha![..Math.Min(12, x.Value.Sha.Length)]}");
        }
    }

    /// <summary>The icon's bytes and content type, or null.</summary>
    public (byte[] Bytes, string ContentType)? Read(string slug)
    {
        lock (_gate)
        {
            if (!entries().TryGetValue(slug, out var entry) || entry.Path is null) return null;
            var file = fileFor(slug);
            return File.Exists(file) ? (File.ReadAllBytes(file), RepositoryIcons.ContentTypeOf(entry.Path)) : null;
        }
    }

    private Dictionary<string, RepositoryIconEntry> entries()
    {
        if (_entries is not null) return _entries;
        _entries = new Dictionary<string, RepositoryIconEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(indexPath)
                && JsonSerializer.Deserialize<Dictionary<string, RepositoryIconEntry>>(File.ReadAllText(indexPath)) is { } stored)
            {
                foreach (var (slug, entry) in stored) _entries[slug] = entry;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // An unreadable index is a fresh one: every repository is looked at again.
        }

        return _entries;
    }

    private void save()
    {
        var temp = indexPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_entries));
        File.Move(temp, indexPath, true);
    }
}

/// <summary>
/// Looks for each known repository's icon (<see cref="RepositoryIcons.Known"/>) through the GitHub sweep's token: one
/// recursive tree read per repository a day (<c>CritterStack:RepositoryIconRefreshHours</c>, default 24), and the blob only when
/// its sha changed. REST, so it spends nothing of the GraphQL budget the sweep lives on, and it stands down while the
/// sweep's rate limit is spent. No token, no icons.
/// </summary>
public sealed class RepositoryIconService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly RepositoryIconStore _store;
    private readonly ILogger<RepositoryIconService> _logger;
    private readonly TimeSpan _refresh;

    public RepositoryIconService(IServiceProvider services, RepositoryIconStore store, IConfiguration configuration, ILogger<RepositoryIconService> logger)
    {
        _services = services;
        _store = store;
        _logger = logger;
        _refresh = TimeSpan.FromHours(configuration.GetValue("CritterStack:RepositoryIconRefreshHours", 24d));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_services.GetService<IGitHubQueryClient>() is not { } github) return;

        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(github, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Repository icon sweep stopped early");
            }

            try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task<int> SweepAsync(IGitHubQueryClient github, CancellationToken ct)
    {
        using var scope = _services.CreateScope();
        var plans = await scope.ServiceProvider.GetRequiredService<IPlanReader>().LoadAsync(ct);
        var repositories = await scope.ServiceProvider.GetRequiredService<IRepositoryReader>().LoadAsync(ct);
        var health = _services.GetService<GitHubSweepHealth>();

        var found = 0;
        foreach (var slug in RepositoryIcons.Known(plans, repositories))
        {
            var now = DateTimeOffset.UtcNow;
            if (health?.PausedAt(now) == true) break;
            if (!_store.Due(slug, now, _refresh)) continue;

            try
            {
                var tree = await github.GetTextAsync($"repos/{slug}/git/trees/HEAD?recursive=1", ct);
                if (tree is null || RepositoryIcons.Pick(RepositoryIcons.TreeFiles(tree)) is not { } icon)
                {
                    _store.None(slug, now);
                    continue;
                }

                byte[]? bytes = null;
                if (!string.Equals(_store.ShaOf(slug), icon.Sha, StringComparison.OrdinalIgnoreCase))
                {
                    bytes = await github.GetTextAsync($"repos/{slug}/git/blobs/{icon.Sha}", ct) is { } blob ? RepositoryIcons.BlobBytes(blob) : null;
                    if (bytes is null)
                    {
                        _store.None(slug, now);
                        continue;
                    }
                }

                _store.Found(slug, icon, bytes, now);
                found++;
            }
            catch (HttpRequestException e)
            {
                // A repository the token cannot read, or GitHub refusing: looked at, no icon, asked again in a day.
                _logger.LogDebug(e, "No icon for {Repository}", slug);
                _store.None(slug, now);
            }
        }

        return found;
    }
}
