using System.Diagnostics;

namespace CritterStack.Coordination.Merging;

/// <summary>What the merge command said.</summary>
public record MergeAttemptResult(bool Merged, string Output);

/// <summary>
/// The one thing merge-when-green does on GitHub: merge a pull request (critterstack#39). A seam, so no test merges anything.
/// </summary>
public interface IPullRequestMerger
{
    /// <summary>Merge <paramref name="pr"/> in <paramref name="repository"/> only if its head is still <paramref name="head"/>.</summary>
    Task<MergeAttemptResult> MergeAsync(string repository, int pr, string head, string method, CancellationToken ct);
}

/// <summary>
/// <c>gh pr merge</c> with the current user's own permissions (decided on critterstack#39): critterstack holds no token for writing and makes no
/// write call to GitHub's API itself. <c>--match-head-commit</c> merges exactly the head that went green, so a push between the check and
/// the merge makes GitHub refuse rather than merge something nobody checked.
/// </summary>
public sealed class GhPullRequestMerger : IPullRequestMerger
{
    /// <summary>How long the command may take before it is killed and the merge refused.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    public static IReadOnlyList<string> Arguments(string repository, int pr, string head, string method)
        => ["pr", "merge", pr.ToString(System.Globalization.CultureInfo.InvariantCulture), "--repo", repository, $"--{method}", "--match-head-commit", head];

    public async Task<MergeAttemptResult> MergeAsync(string repository, int pr, string head, string method, CancellationToken ct)
    {
        var start = new ProcessStartInfo("gh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in Arguments(repository, pr, head, method)) start.ArgumentList.Add(argument);
        // gh must never stop to ask: no prompt, no pager.
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_PAGER"] = "";

        try
        {
            using var gh = Process.Start(start);
            if (gh is null) return new MergeAttemptResult(false, "gh did not start");

            var stdout = gh.StandardOutput.ReadToEndAsync(ct);
            var stderr = gh.StandardError.ReadToEndAsync(ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            try
            {
                await gh.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                gh.Kill(entireProcessTree: true);
                return new MergeAttemptResult(false, $"gh pr merge took longer than {Limit.TotalMinutes:0} minutes and was stopped");
            }

            var output = $"{await stdout}{await stderr}".Trim();
            return new MergeAttemptResult(gh.ExitCode == 0, output.Length > 1000 ? output[^1000..] : output);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return new MergeAttemptResult(false, $"gh could not be run ({e.Message}): install the GitHub CLI and sign in with `gh auth login`");
        }
    }
}
