using System.Text.Json;

namespace CritterStack.Coordination.Repositories;

/// <summary>A file in a repository's tree, as GitHub's git trees API lists it.</summary>
public record TreeFile(string Path, string Sha, long Size);

/// <summary>
/// A repository's own icon, as a cue beside its name in the UI: the favicon a repository already ships (its docs site's,
/// usually). Pure: which file is the repository's icon, read from its tree, and the wire shapes around it.
/// </summary>
/// <remarks>
/// A tree has icons that are not the repository's: a sample web app's, a scratch folder's, an old front end's, and
/// ASP.NET's and Vue CLI's template icons, which a dozen unrelated repositories carry byte for byte. Those are left
/// out, so a repository with no icon of its own shows none rather than somebody else's.
/// </remarks>
public static class RepositoryIcons
{
    /// <summary>The file names that are a repository's icon, best first when two sit side by side.</summary>
    public static readonly string[] FileNames = ["favicon.ico", "favicon.svg", "favicon.png"];

    /// <summary>Bigger than this is a splash image, not an icon, and is never served.</summary>
    public const long MaxBytes = 512 * 1024;

    /// <summary>Template icons by git blob sha: ASP.NET Core's <c>wwwroot/favicon.ico</c> and Vue CLI's <c>public/favicon.ico</c>.</summary>
    public static readonly HashSet<string> TemplateIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        "63e859b476eff5055e0e557aaa151ca8223fbeef",
        "df36fcfb72584e00488330b560ebcf34a41c64c2",
    };

    private static readonly HashSet<string> notTheRepositorys = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "scratch", "sample", "samples", "test", "tests", "fixture", "fixtures", "testdata", "old",
    };

    /// <summary>The repository's icon among the files of its tree, or null when it has none of its own.</summary>
    public static TreeFile? Pick(IEnumerable<TreeFile> files)
        => files
            .Where(x => Array.IndexOf(FileNames, fileName(x.Path)) >= 0)
            .Where(x => x.Size is > 0 and <= MaxBytes && !TemplateIcons.Contains(x.Sha) && ownIcon(x.Path))
            .OrderBy(x => x.Path.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(x => x.Path.Count(c => c == '/'))
            .ThenBy(x => Array.IndexOf(FileNames, fileName(x.Path)))
            .ThenBy(x => x.Path, StringComparer.Ordinal)
            .FirstOrDefault();

    private static string fileName(string path) => path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant();

    private static bool ownIcon(string path)
    {
        var folders = path.Split('/')[..^1];
        return !folders.Any(x => notTheRepositorys.Contains(x)
                                 || x.EndsWith("_old", StringComparison.OrdinalIgnoreCase)
                                 || x.EndsWith(".old", StringComparison.OrdinalIgnoreCase)
                                 || x.EndsWith("Tests", StringComparison.Ordinal)
                                 || x.EndsWith(".Testing", StringComparison.Ordinal));
    }

    /// <summary>The blobs of a <c>git/trees/{ref}?recursive=1</c> answer.</summary>
    public static IReadOnlyList<TreeFile> TreeFiles(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("tree", out var tree) || tree.ValueKind != JsonValueKind.Array) return [];

        var files = new List<TreeFile>();
        foreach (var entry in tree.EnumerateArray())
        {
            if (entry.TryGetProperty("type", out var type) && type.GetString() == "blob"
                && entry.TryGetProperty("path", out var path) && entry.TryGetProperty("sha", out var sha))
            {
                var size = entry.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                files.Add(new TreeFile(path.GetString()!, sha.GetString()!, size));
            }
        }

        return files;
    }

    /// <summary>The bytes of a <c>git/blobs/{sha}</c> answer, or null when it is not base64 content.</summary>
    public static byte[]? BlobBytes(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("content", out var content) || content.GetString() is not { } text) return null;
        if (root.TryGetProperty("encoding", out var encoding) && encoding.GetString() != "base64") return null;

        try
        {
            return Convert.FromBase64String(text.Replace("\n", "").Replace("\r", ""));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The content type an icon is served as, from its file name.</summary>
    public static string ContentTypeOf(string path) => fileName(path) switch
    {
        "favicon.svg" => "image/svg+xml",
        "favicon.png" => "image/png",
        _ => "image/x-icon",
    };

    /// <summary>Every repository critterstack would show by name: the registered ones and every one a valid plan's nodes name.</summary>
    public static IReadOnlyList<string> Known(PlanRegistry plans, RepositoryRegistry repositories)
    {
        var slugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var repository in repositories.All().Where(x => !x.Archived)) slugs.Add(repository.Slug);
        foreach (var plan in plans.All())
        {
            if (plan.Document is not { } document) continue;
            foreach (var node in document.Nodes)
            {
                if ((RepositoryAttribution.For(node, repositories) ?? node.Repo) is { } slug && slug.Count(c => c == '/') == 1) slugs.Add(slug);
            }
        }

        return slugs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
