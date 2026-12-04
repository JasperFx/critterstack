using Bobcat.Ui.Repositories;

namespace CritterStack.ModelImport;

/// <summary>
/// Where an imported model was written, sent as the optional <c>root</c>, <c>repository</c> and <c>branch</c> query
/// parameters on <c>PUT /api/event-model</c>, so the console can tell a half from another checkout (the Event Model
/// guide's "The halves, and a stale one"). The same fields Bobcat's <c>CheckoutProvenance</c> sends, read here with
/// Bobcat.Ui's <see cref="GitRemotes"/> so the app takes no dependency on Bobcat core for one record.
/// </summary>
/// <remarks>
/// Every field but the root is optional, and an unreadable one is left off rather than guessed. Reads files only, no
/// <c>git</c> process, and never throws: provenance is decoration on a push that must not fail because of it.
/// </remarks>
public sealed record PushProvenance(string Root, string? Repository, string? Branch)
{
    /// <summary>The checkout holding <paramref name="directory"/>, or the directory itself when it is in none.</summary>
    public static PushProvenance? Discover(string directory)
    {
        try
        {
            var full = Path.GetFullPath(directory);
            var root = GitRemotes.FindRoot(full);
            return root is null
                ? new PushProvenance(full, null, null)
                : new PushProvenance(root, GitRemotes.SlugForRoot(root), BranchOf(root));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The query string these fields make, leading <c>?</c> included.</summary>
    public string ToQueryString()
    {
        var parts = new List<string> { $"root={Uri.EscapeDataString(Root)}" };
        if (Repository is { Length: > 0 }) parts.Add($"repository={Uri.EscapeDataString(Repository)}");
        if (Branch is { Length: > 0 }) parts.Add($"branch={Uri.EscapeDataString(Branch)}");

        return "?" + string.Join("&", parts);
    }

    /// <summary>
    /// The branch a checkout has out, from its <c>HEAD</c>: <c>.git/HEAD</c> in a clone, or the <c>HEAD</c> in the directory a
    /// worktree's <c>.git</c> file points at. Null for a detached head or anything unreadable.
    /// </summary>
    public static string? BranchOf(string root)
    {
        try
        {
            var dotGit = Path.Combine(root, ".git");
            string? gitDirectory = null;
            if (Directory.Exists(dotGit))
            {
                gitDirectory = dotGit;
            }
            else if (File.Exists(dotGit))
            {
                var line = File.ReadLines(dotGit).FirstOrDefault(x => x.StartsWith("gitdir:", StringComparison.Ordinal));
                if (line is not null)
                {
                    var path = line["gitdir:".Length..].Trim();
                    gitDirectory = Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(root, path));
                }
            }

            var head = gitDirectory is null ? null : Path.Combine(gitDirectory, "HEAD");
            if (head is null || !File.Exists(head)) return null;

            const string prefix = "ref: refs/heads/";
            var text = File.ReadAllText(head).Trim();
            return text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : null;
        }
        catch
        {
            return null;
        }
    }
}
