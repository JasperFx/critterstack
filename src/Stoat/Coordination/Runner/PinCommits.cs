using System.Diagnostics;

namespace Stoat.Coordination.Runner;

/// <summary>
/// The git half of moving a pin (stoat#218, #219, #220): read a manifest as a branch has it COMMITTED, commit an edit to a branch, push it.
/// The train's branches (<c>3.0</c>, <c>10.0</c>) are usually checked out nowhere, while a person's checkout sits on something else, so a
/// commit to a branch nobody has checked out is made with plumbing (a throwaway index, <c>commit-tree</c>, a compare-and-swap
/// <c>update-ref</c>) and touches no working copy. A branch that IS checked out somewhere is committed in that worktree, and only when the
/// manifest is clean there: anything else would move a branch under someone's feet.
/// </summary>
public static class PinCommits
{
    /// <summary>The branch's local ref, created from <c>origin/{branch}</c> when only the remote has it. Null when neither does.</summary>
    public static string? LocalBranch(string checkout, string branch)
    {
        if (run(checkout, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"]).Exit == 0) return $"refs/heads/{branch}";
        if (run(checkout, ["rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{branch}"]).Exit != 0) return null;

        // --no-track: the branch is the train's, and nothing here wants git's upstream bookkeeping deciding what a push means.
        return run(checkout, ["branch", "--no-track", branch, $"refs/remotes/origin/{branch}"]).Exit == 0 ? $"refs/heads/{branch}" : null;
    }

    /// <summary>A file as the branch has it committed, or null when it is not there. Never the working copy (stoat#219).</summary>
    public static string? ReadCommitted(string checkout, string branch, string path)
    {
        var shown = run(checkout, ["show", $"refs/heads/{branch}:{path}"]);
        return shown.Exit == 0 ? shown.Output : null;
    }

    /// <summary>The worktree that has <paramref name="branch"/> checked out, or null.</summary>
    public static string? CheckedOutIn(string checkout, string branch)
    {
        var list = run(checkout, ["worktree", "list", "--porcelain"]);
        if (list.Exit != 0) return null;

        string? worktree = null;
        foreach (var line in list.Output.Split('\n'))
        {
            if (line.StartsWith("worktree ", StringComparison.Ordinal)) worktree = line["worktree ".Length..].Trim();
            else if (line.Trim() == $"branch refs/heads/{branch}") return worktree;
        }

        return null;
    }

    /// <summary>
    /// Commit <paramref name="files"/> (repo-relative path to new text) to <paramref name="branch"/>. Returns the new commit, or null with the
    /// reason in <paramref name="errors"/>; nothing is left half done either way.
    /// </summary>
    public static string? Commit(string checkout, string branch, IReadOnlyDictionary<string, string> files, string message, List<string> errors)
    {
        if (LocalBranch(checkout, branch) is null)
        {
            errors.Add($"no branch '{branch}' here or on origin");
            return null;
        }

        if (CheckedOutIn(checkout, branch) is { } worktree) return commitInWorktree(worktree, branch, files, message, errors);

        var old = run(checkout, ["rev-parse", $"refs/heads/{branch}"]).Output.Trim();
        var index = Path.Combine(Path.GetTempPath(), $"stoat-pin-index-{Guid.NewGuid():N}");
        var withIndex = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = index };
        try
        {
            if (run(checkout, ["read-tree", old], withIndex) is { Exit: not 0 } read)
            {
                errors.Add($"git read-tree {branch} failed: {read.Error.Trim()}");
                return null;
            }

            foreach (var (path, text) in files)
            {
                var blob = run(checkout, ["hash-object", "-w", "--stdin"], input: text);
                var mode = run(checkout, ["ls-tree", old, "--", path]).Output.Split(' ', 2)[0] is { Length: 6 } m ? m : "100644";
                if (blob.Exit != 0 || run(checkout, ["update-index", "--add", "--cacheinfo", $"{mode},{blob.Output.Trim()},{path}"], withIndex).Exit != 0)
                {
                    errors.Add($"could not stage {path} for {branch}");
                    return null;
                }
            }

            var tree = run(checkout, ["write-tree"], withIndex).Output.Trim();
            var commit = run(checkout, ["commit-tree", tree, "-p", old, "-m", message]);
            if (commit.Exit != 0)
            {
                errors.Add($"git commit-tree failed: {commit.Error.Trim()}");
                return null;
            }

            var sha = commit.Output.Trim();
            // Compare-and-swap: a branch that moved while this was being built is not overwritten.
            if (run(checkout, ["update-ref", $"refs/heads/{branch}", sha, old]) is { Exit: not 0 } moved)
            {
                errors.Add($"'{branch}' moved while the pin commit was made ({moved.Error.Trim()}); it is tried again next poll");
                return null;
            }

            return sha;
        }
        finally
        {
            File.Delete(index);
        }
    }

    private static string? commitInWorktree(string worktree, string branch, IReadOnlyDictionary<string, string> files, string message, List<string> errors)
    {
        var dirty = run(worktree, ["status", "--porcelain", "--", .. files.Keys]).Output.Trim();
        if (dirty.Length > 0)
        {
            errors.Add($"'{branch}' is checked out in {worktree} with uncommitted changes to {string.Join(", ", files.Keys)}: commit or stash them, and the pin moves next poll");
            return null;
        }

        foreach (var (path, text) in files) File.WriteAllText(Path.Combine(worktree, path.Replace('/', Path.DirectorySeparatorChar)), text);

        var commit = run(worktree, ["commit", "--only", "-m", message, "--", .. files.Keys]);
        if (commit.Exit != 0)
        {
            run(worktree, ["checkout", "--", .. files.Keys]);
            errors.Add($"git commit in {worktree} failed: {commit.Error.Trim()}");
            return null;
        }

        return run(worktree, ["rev-parse", "HEAD"]).Output.Trim();
    }

    /// <summary>Commits on the local branch that origin's does not have; null when either is missing.</summary>
    public static int? Ahead(string checkout, string branch)
    {
        var counted = run(checkout, ["rev-list", "--count", $"refs/remotes/origin/{branch}..refs/heads/{branch}"]);
        return counted.Exit == 0 && int.TryParse(counted.Output.Trim(), out var ahead) ? ahead : null;
    }

    /// <summary>Push the branch to origin, never forced. The replay's only push (stoat#220).</summary>
    public static bool Push(string checkout, string branch, List<string> errors)
    {
        var pushed = run(checkout, ["push", "origin", $"refs/heads/{branch}:refs/heads/{branch}"]);
        if (pushed.Exit == 0) return true;

        errors.Add($"git push origin {branch} failed: {pushed.Error.Trim()}");
        return false;
    }

    internal static (int Exit, string Output, string Error) run(string directory, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null, string? input = null)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) start.Environment[key] = value;

        try
        {
            using var process = Process.Start(start)!;
            if (input is not null)
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }

            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output, error.Result);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return (-1, "", e.Message);
        }
    }
}
