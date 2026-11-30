using System.Xml.Linq;

namespace Stoat.Coordination.NuGet;

/// <summary>
/// Whether a restore in a checkout can see a folder feed (stoat#218), read from the NuGet config files the way NuGet reads them, pure. The
/// feed is registered machine-wide by <c>critterstack setup</c>, never in a committed <c>nuget.config</c>; a repository whose own config clears the
/// inherited sources, or maps packages to sources, hides it, and a pin moved to a version nothing can restore is a broken build.
/// </summary>
/// <remarks>
/// A <c>packageSourceMapping</c> is exhaustive, and the nearest one wins whole: a source no pattern names is inert for every restore. This
/// box's own user config maps <c>*</c> to nuget.org, which is exactly why registering a source alone would have done nothing.
/// </remarks>
public static class NuGetSources
{
    /// <param name="user">The user's NuGet config text, or null when there is none.</param>
    /// <param name="userDirectory">Its directory, which a relative source path is read from.</param>
    /// <param name="repository">The checkout's own <c>nuget.config</c> text, or null.</param>
    /// <returns>Null when a restore can reach <paramref name="folder"/> for <paramref name="package"/>; otherwise why not.</returns>
    public static string? WhyNot(string? user, string userDirectory, string? repository, string repositoryDirectory, string folder, string package)
    {
        var target = normalize(folder, userDirectory);
        var userConfig = parse(user);
        var repoConfig = parse(repository);

        var sources = new List<(string Key, string Path)>();
        if (repoConfig?.Clears != true) sources.AddRange(userConfig?.Sources.Select(x => (x.Key, normalize(x.Value, userDirectory))) ?? []);
        sources.AddRange(repoConfig?.Sources.Select(x => (x.Key, normalize(x.Value, repositoryDirectory))) ?? []);

        var keys = sources.Where(x => x.Path == target).Select(x => x.Key).ToList();
        if (keys.Count == 0)
        {
            return repoConfig?.Clears == true
                ? $"the checkout's nuget.config clears the inherited sources and does not list {folder}"
                : $"{folder} is not a NuGet source on this machine: run `critterstack setup` to register it";
        }

        var mapping = repoConfig?.Mapping ?? userConfig?.Mapping;
        if (mapping is null) return null;

        return keys.Any(key => mapping.TryGetValue(key, out var patterns) && patterns.Any(p => matches(p, package)))
            ? null
            : $"the {(repoConfig?.Mapping is not null ? "checkout's nuget.config" : "machine's NuGet config")} maps packages to sources and maps no {package} to {string.Join(", ", keys)}";
    }

    private static bool matches(string pattern, string package)
        => pattern == "*"
           || (pattern.EndsWith('*') && package.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase))
           || string.Equals(pattern, package, StringComparison.OrdinalIgnoreCase);

    private sealed record Config(bool Clears, IReadOnlyList<KeyValuePair<string, string>> Sources, IReadOnlyDictionary<string, IReadOnlyList<string>>? Mapping);

    private static Config? parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        XDocument document;
        try
        {
            document = XDocument.Parse(text);
        }
        catch
        {
            return null;
        }

        var sources = document.Root?.Element("packageSources");
        var clears = sources?.Elements("clear").Any() == true;
        var added = sources?.Elements("add")
            .Select(x => new KeyValuePair<string, string>((string?)x.Attribute("key") ?? "", (string?)x.Attribute("value") ?? ""))
            .Where(x => x.Key.Length > 0 && x.Value.Length > 0)
            .ToList() ?? [];

        var mapping = document.Root?.Element("packageSourceMapping") is { } map
            ? map.Elements("packageSource").ToDictionary(
                x => (string?)x.Attribute("key") ?? "",
                x => (IReadOnlyList<string>)x.Elements("package").Select(p => (string?)p.Attribute("pattern") ?? "").Where(p => p.Length > 0).ToList(),
                StringComparer.OrdinalIgnoreCase)
            : null;

        return new Config(clears, added, mapping);
    }

    private static string normalize(string value, string relativeTo)
    {
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return value;

        var expanded = value.StartsWith('~') ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + value[1..] : value;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded, relativeTo));
    }

    /// <summary>The checkout's own NuGet config file, whatever its case, or null.</summary>
    public static string? RepositoryConfig(string root)
        => Directory.Exists(root)
            ? Directory.EnumerateFiles(root).FirstOrDefault(x => string.Equals(Path.GetFileName(x), "nuget.config", StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>The user's NuGet config, where <c>critterstack setup</c> registers a folder feed.</summary>
    public static string UserConfigPath()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "NuGet", "NuGet.Config");
}
