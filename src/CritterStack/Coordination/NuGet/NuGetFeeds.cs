using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CritterStack.Coordination.NuGet;

/// <summary>One feed's version listing. Empty means "package not published here (yet)" — a
/// brand-new package's first publish is the normal case, not an error. <c>null</c> means the feed
/// said nothing changed (HTTP 304 Not Modified): not a failure, and not an observation either, so
/// the caller keeps the last one it recorded.</summary>
public interface INuGetFeed
{
    Task<IReadOnlyList<string>?> GetVersionsAsync(string packageId, CancellationToken ct);
}

/// <summary>
/// Resolves feed NAMES to feeds. Plans reference feeds by name only; URLs, paths, and
/// credentials live here, in monitor configuration — a plan document never carries a secret
/// (docs/agent-coordination-design.md). Shapes under <c>CritterStack:Feeds:{name}:</c>
///
///  - <c>Url</c> — a V3 service index (https://.../index.json). Optional <c>Username</c> +
///    <c>Password</c> become basic auth (GitHub Packages style: any username + a PAT);
///    <c>Password</c> alone becomes a bearer token.
///  - <c>Path</c> — a local folder of .nupkg files, the "Publish Nuget Locally" step.
///
///  - <c>Registry</c> — an npm registry, e.g. a private one; <c>Password</c> becomes the
///    bearer token npm calls an auth token.
///
/// "nuget.org" resolves to the public service index and "npmjs.org" to the public npm registry,
/// unless configuration overrides either.
/// Unknown names resolve to null — the poller reports that as a wiring fault on the node,
/// because a plan naming a feed nobody configured must surface, not idle as unknown. A miss is
/// never remembered: configuration is read again on the next sweep, so a feed
/// configured after startup (<c>CritterStack__Feeds__local__Path</c> in the environment, a reloaded
/// settings file) resolves without a restart. Only a feed that DID resolve is kept, because a
/// <see cref="FlatContainerFeed"/> carries its resolved base address and an
/// <see cref="NpmRegistryFeed"/> the versions it has seen.
/// </summary>
public sealed class NuGetFeeds
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _http;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, INuGetFeed> _resolved = new();

    public const string DefaultFeedName = "nuget.org";
    public const string DefaultServiceIndex = "https://api.nuget.org/v3/index.json";

    /// <summary>The npm registry's feed name — what an npm publish node writes as its <c>feed</c>.</summary>
    public const string NpmFeedName = "npmjs.org";
    public const string DefaultNpmRegistry = "https://registry.npmjs.org/";

    public NuGetFeeds(IConfiguration configuration, IHttpClientFactory http)
    {
        _configuration = configuration;
        _http = http;
    }

    public INuGetFeed? Resolve(string name)
    {
        lock (_gate)
        {
            if (_resolved.TryGetValue(name, out var known)) return known;

            // A miss is not cached: the name may be configured before the next sweep.
            var feed = build(name);
            if (feed is not null) _resolved[name] = feed;
            return feed;
        }
    }

    /// <summary>The configured folder feeds by name: <c>CritterStack:Feeds:{name}:Path</c>, read now, so one configured after
    /// startup counts.</summary>
    public IReadOnlyDictionary<string, string> FolderFeeds()
        => _configuration.GetSection("CritterStack:Feeds").GetChildren()
            .Where(x => !string.IsNullOrWhiteSpace(x["Path"]))
            .ToDictionary(x => x.Key, x => Path.GetFullPath(Environment.ExpandEnvironmentVariables(x["Path"]!.Replace("~", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))),
                StringComparer.OrdinalIgnoreCase);

    private INuGetFeed? build(string name)
    {
        var section = _configuration.GetSection($"CritterStack:Feeds:{name}");

        if (section["Path"] is { } path) return new FolderFeed(path);

        var registry = section["Registry"] ?? (name == NpmFeedName && section["Url"] is null ? DefaultNpmRegistry : null);
        if (registry is not null) return new NpmRegistryFeed(_http.CreateClient("npm"), registry, section["Password"]);

        var url = section["Url"] ?? (name == DefaultFeedName ? DefaultServiceIndex : null);
        if (url is null) return null;

        return new FlatContainerFeed(_http.CreateClient("nuget"), url, section["Username"], section["Password"]);
    }
}

/// <summary>A directory of .nupkg files — the local-publish step's feed.</summary>
public sealed class FolderFeed : INuGetFeed
{
    private readonly string _path;

    public FolderFeed(string path) => _path = path;

    public Task<IReadOnlyList<string>?> GetVersionsAsync(string packageId, CancellationToken ct)
    {
        if (!Directory.Exists(_path)) return Task.FromResult<IReadOnlyList<string>?>([]);

        var prefix = packageId + ".";
        var versions = new List<string>();

        foreach (var file in Directory.EnumerateFiles(_path, "*.nupkg"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (stem.EndsWith(".symbols", StringComparison.OrdinalIgnoreCase)) continue;
            if (!stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

            // The remainder must BE a version — otherwise this is a longer package id that
            // happens to share the prefix (Foo.Bar.1.0.0 vs Foo.Bar.Baz.1.0.0).
            var rest = stem[prefix.Length..];
            if (PackageVersion.TryParse(rest) is not null) versions.Add(rest);
        }

        return Task.FromResult<IReadOnlyList<string>?>(versions);
    }
}

/// <summary>
/// The V3 protocol feed: resolves PackageBaseAddress from the service index once, then reads
/// <c>{base}/{id-lower}/index.json</c>. A 404 at the package level is "not published yet";
/// only the service index failing is an actual fault. A 304 Not Modified (a caching proxy in the
/// way) means nothing changed, so it answers <c>null</c>: the last observation stands.
/// </summary>
public sealed class FlatContainerFeed : INuGetFeed
{
    private readonly HttpClient _http;
    private readonly string _serviceIndexUrl;
    private Task<string?>? _baseAddress;

    public FlatContainerFeed(HttpClient http, string serviceIndexUrl, string? username, string? password)
    {
        _http = http;
        _serviceIndexUrl = serviceIndexUrl;

        if (password is not null)
        {
            _http.DefaultRequestHeaders.Authorization = username is not null
                ? new AuthenticationHeaderValue(
                    "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")))
                : new AuthenticationHeaderValue("Bearer", password);
        }
    }

    public async Task<IReadOnlyList<string>?> GetVersionsAsync(string packageId, CancellationToken ct)
    {
        var resolving = _baseAddress ??= resolveBaseAddress(ct);

        string? baseAddress;
        try
        {
            baseAddress = await resolving;
        }
        catch
        {
            // A failed resolution must not poison every later sweep with the cached failure. The reset is HERE,
            // after the task is stored: inside resolveBaseAddress it ran first when the failure was immediate.
            forget(resolving);
            throw;
        }

        if (baseAddress is null)
        {
            forget(resolving); // a 304 resolved nothing: ask again next sweep
            return null;
        }

        using var response = await _http.GetAsync(
            $"{baseAddress}{packageId.ToLowerInvariant()}/index.json", ct);

        if (response.StatusCode == HttpStatusCode.NotModified) return null;
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!document.RootElement.TryGetProperty("versions", out var versions)) return [];

        return versions.EnumerateArray()
            .Select(x => x.GetString())
            .Where(x => x is not null)
            .Select(x => x!)
            .ToArray();
    }

    /// <summary>The base address, or null when the service index answered 304 Not Modified: nothing is
    /// known to compare against, so this sweep reads nothing and the next asks again.</summary>
    private async Task<string?> resolveBaseAddress(CancellationToken ct)
    {
        using var response = await _http.GetAsync(_serviceIndexUrl, ct);
        if (response.StatusCode == HttpStatusCode.NotModified) return null;

        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        foreach (var resource in document.RootElement.GetProperty("resources").EnumerateArray())
        {
            if (resource.TryGetProperty("@type", out var type)
                && type.GetString()?.StartsWith("PackageBaseAddress/3.0.0") == true
                && resource.TryGetProperty("@id", out var id)
                && id.GetString() is { } address)
            {
                return address.EndsWith('/') ? address : address + "/";
            }
        }

        throw new InvalidOperationException(
            $"service index {_serviceIndexUrl} exposes no PackageBaseAddress resource");
    }

    private void forget(Task<string?> resolved) => Interlocked.CompareExchange(ref _baseAddress, null, resolved);
}

/// <summary>
/// An npm registry: <c>GET {registry}/{name}</c>, with a scoped name's slash
/// URL-encoded (<c>@jasperfx%2fevent-model-vue</c>), read through the abbreviated metadata
/// document — the one <c>npm install</c> uses, a fraction of the full packument. Its
/// <c>versions</c> is an object keyed by version. A 404 is "not published yet", exactly like a
/// NuGet flat container, and a 304 Not Modified is <c>null</c>: nothing changed, the last observation stands.
/// </summary>
/// <remarks>
/// <b>Versions seen are remembered for the life of the process.</b> Registry metadata is
/// CDN-fronted, so one read can be stale on a freshly published version — and the read that
/// hurts is not the first one, which only delays a publish by a sweep, but a stale read AFTER a
/// fresh one: the publish node would fall from done back to waiting and re-block every node it
/// had released. A published version does not un-publish (npm refuses that after 72 hours, and
/// a consumer already released has moved on), so a read is unioned with what this feed has
/// already been told, and one negative read is never taken as a retraction.
/// </remarks>
public sealed class NpmRegistryFeed : INuGetFeed
{
    private const string abbreviatedMetadata = "application/vnd.npm.install-v1+json";

    private readonly HttpClient _http;
    private readonly string _registry;
    private readonly string? _token;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, SortedSet<string>> _seen = new(StringComparer.Ordinal);

    public NpmRegistryFeed(HttpClient http, string registry, string? token)
    {
        _http = http;
        _registry = registry.EndsWith('/') ? registry : registry + "/";
        _token = token;
    }

    /// <summary><c>@scope/name</c> → <c>@scope%2fname</c>, the form the registry routes on.</summary>
    public static string PathFor(string package) => package.Replace("/", "%2f");

    public async Task<IReadOnlyList<string>?> GetVersionsAsync(string packageId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _registry + PathFor(packageId));
        request.Headers.Accept.ParseAdd(abbreviatedMetadata);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        if (_token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

        using var response = await _http.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.NotModified) return null;

        IReadOnlyList<string> read = [];
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
            read = ParseVersions(await response.Content.ReadAsStringAsync(ct));
        }

        lock (_gate)
        {
            if (!_seen.TryGetValue(packageId, out var seen)) _seen[packageId] = seen = new SortedSet<string>(StringComparer.Ordinal);
            seen.UnionWith(read);
            return seen.ToArray();
        }
    }

    /// <summary>
    /// The versions a registry document lists: the keys of <c>versions</c>, plus
    /// <c>dist-tags.latest</c> — which is always among them on a consistent read, and is the one
    /// a partially stale document is most likely to carry first.
    /// </summary>
    public static IReadOnlyList<string> ParseVersions(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var versions = new SortedSet<string>(StringComparer.Ordinal);

        if (root.TryGetProperty("versions", out var listed) && listed.ValueKind == JsonValueKind.Object)
        {
            foreach (var version in listed.EnumerateObject()) versions.Add(version.Name);
        }

        if (root.TryGetProperty("dist-tags", out var tags)
            && tags.ValueKind == JsonValueKind.Object
            && tags.TryGetProperty("latest", out var latest)
            && latest.GetString() is { Length: > 0 } tagged)
        {
            versions.Add(tagged);
        }

        return versions.ToArray();
    }
}
