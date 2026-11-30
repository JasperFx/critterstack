using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Stoat.Coordination.GitHub;

/// <summary>A comment on an issue or a pull request: its author, its Markdown and when.</summary>
public record GitHubComment(string? Author, string Body, DateTimeOffset? At, string? Url);

/// <summary>
/// One check on a pull request's head (stoat#139): a check run or a status context, how it stands, where it lives, and
/// for a failing one what GitHub says about why — its summary, its first annotations and, for a GitHub Actions job, the
/// tail of its log, which is the line a person actually needs.
/// </summary>
/// <param name="State"><c>running</c>, <c>passed</c> or <c>failed</c> (<see cref="GitHubGraph.Bucket"/>), else GitHub's own word.</param>
public record GitHubCheckText(
    string Name, string State, string? Url, string? Summary, IReadOnlyList<string> Annotations, string? LogTail);

/// <summary>An issue's prose (stoat#139): title, body, labels, milestone and its most recent comments.</summary>
/// <param name="CommentCount">Every comment on it; <see cref="Comments"/> holds the most recent of them, oldest first.</param>
public record GitHubIssueText(
    int Number, string Title, string? Body, string Url, string State, IReadOnlyList<string> Labels, string? Milestone,
    string? Author, int CommentCount, IReadOnlyList<GitHubComment> Comments);

/// <summary>A pull request's prose (stoat#139): its description and recent comments, its diff stat, and every check on
/// its head with the failing ones explained.</summary>
public record GitHubPullRequestText(
    int Number, string Title, string? Body, string Url, string State, string? Review, string? Mergeable, string? MergeState,
    int Additions, int Deletions, int ChangedFiles, string? Base, string? Head, IReadOnlyList<GitHubCheckText> Checks,
    int CommentCount, IReadOnlyList<GitHubComment> Comments);

/// <summary>
/// The GitHub text a node is about (stoat#139): an issue node's issue and its closing PRs, a pr node's PR. Fetched on
/// demand and cached briefly, never stored in the plan: the sweep observes state, this fetches prose.
/// </summary>
/// <param name="Unavailable">Why there is no text, in words: no GitHub token, an unbound node, a kind with no GitHub
/// thing behind it, or GitHub's own refusal. Null when the fetch answered.</param>
public record NodeGitHubView(
    string? Ref, GitHubIssueText? Issue, IReadOnlyList<GitHubPullRequestText> PullRequests, DateTimeOffset? FetchedAt,
    string? Unavailable = null);

/// <summary>
/// The pure half of the on-demand GitHub read (stoat#139): one GraphQL query for an issue or a PR with its prose, its
/// parse, and the tail of a job log. Static and HTTP-free like <see cref="GitHubGraph"/>, so the wire shapes are testable
/// against canned payloads.
/// </summary>
public static partial class GitHubProse
{
    /// <summary>How many of the most recent comments come back.</summary>
    public const int RecentComments = 10;

    /// <summary>How many failing GitHub Actions jobs per PR have their log tail read: each one is a request.</summary>
    public const int LogTailsPerPullRequest = 3;

    /// <summary>The last lines of a failing job's log that come back.</summary>
    public const int LogTailLines = 40;

    /// <summary>
    /// The query for one issue or pull request. Owner and name come from a validated plan document and the number from a
    /// typed node field, so inlining them is safe, as in <see cref="GitHubGraph.BuildQuery"/>.
    /// </summary>
    public static string BuildQuery(string owner, string name, int number)
        => $"query {{ repository(owner: \"{owner}\", name: \"{name}\") {{ item: issueOrPullRequest(number: {number}) {{ __typename "
           + "... on Issue { number title body url state author { login } labels(first: 20) { nodes { name } } milestone { title } "
           + $"comments(last: {RecentComments}) {{ totalCount nodes {{ author {{ login }} body createdAt url }} }} "
           + "closedByPullRequestsReferences(first: 10) { nodes { ...Pr } } } "
           + "... on PullRequest { ...Pr } } } } "
           + "fragment Pr on PullRequest { number title body url state isDraft merged mergeable mergeStateStatus reviewDecision "
           + "additions deletions changedFiles baseRefName headRefName "
           + $"comments(last: {RecentComments}) {{ totalCount nodes {{ author {{ login }} body createdAt url }} }} "
           + "commits(last: 1) { nodes { commit { statusCheckRollup { contexts(first: 50) { nodes { __typename "
           + "... on CheckRun { name status conclusion detailsUrl databaseId title summary "
           + "annotations(first: 5) { nodes { message path annotationLevel location { start { line } } } } } "
           + "... on StatusContext { context state description targetUrl } } } } } } } }";

    /// <summary>Parse the query's answer. Throws when GitHub gave no repository data, with GitHub's own errors.</summary>
    public static (GitHubIssueText? Issue, IReadOnlyList<GitHubPullRequestText> PullRequests) ParseResponse(string responseJson)
    {
        using var document = JsonDocument.Parse(responseJson);
        if (!document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("repository", out var repository)
            || repository.ValueKind != JsonValueKind.Object)
        {
            var reason = document.RootElement.TryGetProperty("errors", out var errors) ? errors.ToString() : "no data in response";
            throw new InvalidOperationException($"GitHub gave no repository data: {reason}");
        }

        if (!repository.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("GitHub has no issue or pull request with that number");
        }

        if (text(item, "__typename") == "PullRequest") return (null, [pullRequest(item)]);

        var issue = new GitHubIssueText(
            number(item), text(item, "title") ?? "", text(item, "body"), text(item, "url") ?? "",
            text(item, "state")?.ToLowerInvariant() ?? "open",
            names(item, "labels", "name"),
            item.TryGetProperty("milestone", out var milestone) && milestone.ValueKind == JsonValueKind.Object ? text(milestone, "title") : null,
            login(item), total(item, "comments"), comments(item));

        var pullRequests = new List<GitHubPullRequestText>();
        if (item.TryGetProperty("closedByPullRequestsReferences", out var closing) && closing.ValueKind == JsonValueKind.Object
            && closing.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
        {
            pullRequests.AddRange(nodes.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(pullRequest));
        }

        return (issue, pullRequests);
    }

    /// <summary>
    /// The GitHub Actions job id behind a failing check run, when there is one: its <c>databaseId</c> IS the job id, and
    /// a <c>detailsUrl</c> under <c>/actions/runs/</c> says it is an Actions job rather than another app's check.
    /// </summary>
    public static long? ActionsJobOf(string? detailsUrl, long? databaseId)
        => databaseId is { } id && detailsUrl is not null && detailsUrl.Contains("/actions/runs/", StringComparison.Ordinal) ? id : null;

    /// <summary>
    /// The last <paramref name="lines"/> non-blank lines of a job log, without the timestamp GitHub puts on every line or
    /// the terminal colour codes, and at most 4 KB, so a minified line cannot flood the modal.
    /// </summary>
    public static string? Tail(string? log, int lines = LogTailLines)
    {
        if (string.IsNullOrWhiteSpace(log)) return null;

        var kept = log.Split('\n')
            .Select(x => Ansi().Replace(Timestamp().Replace(x.TrimEnd('\r'), ""), ""))
            .Where(x => x.Trim().Length > 0)
            .TakeLast(lines)
            .ToList();
        var tail = string.Join('\n', kept);
        return tail.Length > 4096 ? "…" + tail[^4095..] : tail;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z ?")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex Ansi();

    /// <summary>The failing Actions jobs of a parsed PR whose log tail is worth a request, at most <see cref="LogTailsPerPullRequest"/>.</summary>
    internal static IReadOnlyList<(int Index, long Job)> LogTailsWanted(IReadOnlyList<(GitHubCheckText Check, long? Job)> checks)
        => checks.Select((x, i) => (Index: i, x.Check.State, x.Job))
            .Where(x => x.State == "failed" && x.Job is not null)
            .Take(LogTailsPerPullRequest)
            .Select(x => (x.Index, x.Job!.Value))
            .ToList();

    private static GitHubPullRequestText pullRequest(JsonElement pr)
    {
        var merged = pr.TryGetProperty("merged", out var m) && m.ValueKind == JsonValueKind.True;
        var draft = pr.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True;
        var state = merged ? "merged" : text(pr, "state")?.ToLowerInvariant() ?? "open";
        if (state == "open" && draft) state = "draft";

        return new GitHubPullRequestText(
            number(pr), text(pr, "title") ?? "", text(pr, "body"), text(pr, "url") ?? "", state,
            text(pr, "reviewDecision")?.ToLowerInvariant(),
            text(pr, "mergeable")?.ToLowerInvariant() is { } mergeable && mergeable != "unknown" ? mergeable : null,
            text(pr, "mergeStateStatus")?.ToLowerInvariant(),
            integer(pr, "additions"), integer(pr, "deletions"), integer(pr, "changedFiles"),
            text(pr, "baseRefName"), text(pr, "headRefName"),
            ChecksOf(pr).Select(x => x.Check).ToList(),
            total(pr, "comments"), comments(pr));
    }

    /// <summary>Every check on the PR's head, failing ones first, each with the Actions job behind it when there is one.</summary>
    internal static IReadOnlyList<(GitHubCheckText Check, long? Job)> ChecksOf(JsonElement pr)
    {
        var checks = new List<(GitHubCheckText, long?)>();
        if (!pr.TryGetProperty("commits", out var commits) || commits.ValueKind != JsonValueKind.Object
            || !commits.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            return checks;
        }

        foreach (var entry in nodes.EnumerateArray())
        {
            if (!entry.TryGetProperty("commit", out var commit)
                || !commit.TryGetProperty("statusCheckRollup", out var rollup) || rollup.ValueKind != JsonValueKind.Object
                || !rollup.TryGetProperty("contexts", out var contexts) || contexts.ValueKind != JsonValueKind.Object
                || !contexts.TryGetProperty("nodes", out var contextNodes) || contextNodes.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var context in contextNodes.EnumerateArray())
            {
                if (text(context, "__typename") == "StatusContext" || context.TryGetProperty("context", out _))
                {
                    var raw = text(context, "state") ?? "";
                    checks.Add((new GitHubCheckText(text(context, "context") ?? "status", GitHubGraph.Bucket(raw) ?? raw.ToLowerInvariant(),
                        text(context, "targetUrl"), text(context, "description"), [], null), null));
                    continue;
                }

                // A check run that has not finished has no conclusion: its status says where it is.
                var stateWord = text(context, "conclusion") ?? text(context, "status") ?? "";
                var url = text(context, "detailsUrl");
                long? databaseId = context.TryGetProperty("databaseId", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt64() : null;
                checks.Add((new GitHubCheckText(
                    text(context, "name") ?? "check", GitHubGraph.Bucket(stateWord) ?? stateWord.ToLowerInvariant(), url,
                    summaryOf(context), annotations(context), null), ActionsJobOf(url, databaseId)));
            }
        }

        return checks.OrderBy(x => x.Item1.State == "failed" ? 0 : x.Item1.State == "running" ? 1 : 2).ToList();
    }

    private static string? summaryOf(JsonElement run)
    {
        var title = text(run, "title");
        var summary = text(run, "summary");
        return (title, summary) switch
        {
            (null or "", null or "") => null,
            (null or "", _) => summary,
            (_, null or "") => title,
            _ => $"{title}\n\n{summary}"
        };
    }

    private static IReadOnlyList<string> annotations(JsonElement run)
    {
        if (!run.TryGetProperty("annotations", out var outer) || outer.ValueKind != JsonValueKind.Object
            || !outer.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return nodes.EnumerateArray().Select(x =>
        {
            var path = text(x, "path");
            var line = x.TryGetProperty("location", out var location) && location.ValueKind == JsonValueKind.Object
                       && location.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Object
                       && start.TryGetProperty("line", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : (int?)null;
            var where = path is { Length: > 0 } ? line is { } n ? $"{path}:{n}: " : $"{path}: " : "";
            return $"{where}{text(x, "message")}";
        }).Where(x => x.Trim().Length > 0).ToList();
    }

    private static IReadOnlyList<GitHubComment> comments(JsonElement node)
    {
        if (!node.TryGetProperty("comments", out var outer) || outer.ValueKind != JsonValueKind.Object
            || !outer.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return nodes.EnumerateArray()
            .Select(x => new GitHubComment(login(x), text(x, "body") ?? "",
                text(x, "createdAt") is { } at && DateTimeOffset.TryParse(at, out var parsed) ? parsed : null, text(x, "url")))
            .ToList();
    }

    private static string? login(JsonElement node)
        => node.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.Object ? text(author, "login") : null;

    private static int total(JsonElement node, string connection)
        => node.TryGetProperty(connection, out var outer) && outer.ValueKind == JsonValueKind.Object ? integer(outer, "totalCount") : 0;

    private static int number(JsonElement node) => integer(node, "number");

    private static int integer(JsonElement node, string property)
        => node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

    private static string? text(JsonElement node, string property)
        => node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IReadOnlyList<string> names(JsonElement node, string collection, string field)
    {
        if (!node.TryGetProperty(collection, out var outer) || outer.ValueKind != JsonValueKind.Object
            || !outer.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return nodes.EnumerateArray().Select(x => text(x, field)).OfType<string>().ToList();
    }
}

/// <summary>
/// Reads a node's GitHub text on demand (stoat#139), through the sweep's own <see cref="IGitHubQueryClient"/> and token,
/// and keeps each answer for <see cref="CacheFor"/>: opening the same card twice in a minute asks GitHub once. Memory
/// only. A failure is an answer too (<see cref="NodeGitHubView.Unavailable"/>), cached for less time, never thrown.
/// </summary>
public sealed class NodeGitHubReader
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FailureCacheFor = TimeSpan.FromSeconds(10);

    public const string NoToken =
        "no GitHub token (CritterStack:GitHubToken, GITHUB_TOKEN or GH_TOKEN), so critterstack cannot read the issue or PR text";

    private readonly Func<IGitHubQueryClient?> _client;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, NodeGitHubView View)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="client">Resolved per read: the client is only registered with a token.</param>
    public NodeGitHubReader(Func<IGitHubQueryClient?> client, TimeProvider? time = null)
    {
        _client = client;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The text behind <c>owner/name#number</c>; <paramref name="refresh"/> skips the cache.</summary>
    public async Task<NodeGitHubView> ReadAsync(string repository, int number, bool refresh, CancellationToken ct)
    {
        var reference = $"{repository}#{number}";
        var now = _time.GetUtcNow();
        if (!refresh && _cache.TryGetValue(reference, out var cached)
            && now - cached.At < (cached.View.Unavailable is null ? CacheFor : FailureCacheFor))
        {
            return cached.View;
        }

        var view = await fetch(repository, number, reference, now, ct);
        _cache[reference] = (now, view);
        return view;
    }

    private async Task<NodeGitHubView> fetch(string repository, int number, string reference, DateTimeOffset now, CancellationToken ct)
    {
        if (_client() is not { } client) return new NodeGitHubView(reference, null, [], null, NoToken);

        var parts = repository.Split('/');
        if (parts.Length != 2) return new NodeGitHubView(reference, null, [], null, $"'{repository}' is not owner/name");

        try
        {
            var response = await client.PostQueryAsync(GitHubProse.BuildQuery(parts[0], parts[1], number), ct);
            var (issue, pullRequests) = GitHubProse.ParseResponse(response);
            var withLogs = new List<GitHubPullRequestText>();
            foreach (var pr in pullRequests) withLogs.Add(await withLogTails(client, parts[0], parts[1], pr, response, ct));
            return new NodeGitHubView(reference, issue, withLogs, now);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return new NodeGitHubView(reference, null, [], now, $"GitHub did not answer: {e.Message}");
        }
    }

    /// <summary>The PR with the log tail of its first failing Actions jobs read in. A log that cannot be read leaves the
    /// check as it was: the summary and annotations still say something.</summary>
    private static async Task<GitHubPullRequestText> withLogTails(
        IGitHubQueryClient client, string owner, string name, GitHubPullRequestText pr, string response, CancellationToken ct)
    {
        var checks = checksWithJobs(response, pr.Number);
        var wanted = GitHubProse.LogTailsWanted(checks);
        if (wanted.Count == 0) return pr;

        var updated = checks.Select(x => x.Check).ToList();
        foreach (var (index, job) in wanted)
        {
            try
            {
                var log = await client.GetTextAsync($"repos/{owner}/{name}/actions/jobs/{job}/logs", ct);
                if (GitHubProse.Tail(log) is { } tail) updated[index] = updated[index] with { LogTail = tail };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // An expired log, or a token without actions:read: the check still says what it can.
            }
        }

        return pr with { Checks = updated };
    }

    /// <summary>The checks of one PR in a response, with their Actions jobs, in the order <see cref="GitHubProse.ParseResponse"/> gives them.</summary>
    private static IReadOnlyList<(GitHubCheckText Check, long? Job)> checksWithJobs(string response, int number)
    {
        using var document = JsonDocument.Parse(response);
        var item = document.RootElement.GetProperty("data").GetProperty("repository").GetProperty("item");
        if (item.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number && n.GetInt32() == number
            && item.TryGetProperty("__typename", out var t) && t.GetString() == "PullRequest")
        {
            return GitHubProse.ChecksOf(item);
        }

        if (item.TryGetProperty("closedByPullRequestsReferences", out var closing) && closing.TryGetProperty("nodes", out var nodes))
        {
            foreach (var pr in nodes.EnumerateArray())
            {
                if (pr.TryGetProperty("number", out var prNumber) && prNumber.ValueKind == JsonValueKind.Number && prNumber.GetInt32() == number)
                {
                    return GitHubProse.ChecksOf(pr);
                }
            }
        }

        return [];
    }
}
