using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CritterStack.Coordination.GitHub;

/// <summary>
/// The pure half of the GitHub poller: builds one GraphQL query per repository covering every
/// issue/PR the plans reference there, and parses the response into observations. GraphQL
/// over REST on purpose — one request per repo per sweep instead of one per issue, and
/// <c>closedByPullRequestsReferences</c> gives the issue→PR closes-linkage (the "addressed by
/// a pull request" status) that REST only surfaces through heavyweight timeline reads.
/// Static and HTTP-free so the wire shapes are testable against canned payloads.
/// </summary>
public static partial class GitHubGraph
{
    /// <summary>
    /// One repository's worth of references to observe. Owner/name come from parsed plan
    /// documents (validated org/name), numbers from typed node fields — safe to inline.
    /// </summary>
    public static string BuildQuery(string owner, string name, IReadOnlyCollection<int> numbers)
    {
        var query = new StringBuilder();
        // What the query cost, so a sweep that creeps back toward the budget says so.
        query.Append($"query {{ rateLimit {{ cost remaining resetAt }} repository(owner: \"{owner}\", name: \"{name}\") {{ ");

        foreach (var number in numbers)
        {
            query.Append($"i{number}: issueOrPullRequest(number: {number}) {{ __typename ...IssueBits ...PrBits }} ");
        }

        // The default branch's latest commit and its CI: a check red there is red in every PR cut from it, and
        // no agent can fix that in its own PR. Same request, no extra cost per PR.
        query.Append("defaultBranch: defaultBranchRef { name target { ... on Commit { oid messageHeadline statusCheckRollup { state ");
        query.Append("contexts(first: 50) { nodes { ...ContextBits } } } } } } ");
        query.Append("} } ");
        query.Append("fragment IssueBits on Issue { state title ");
        query.Append("assignees(first: 10) { nodes { login } } ");
        query.Append("labels(first: 20) { nodes { name } } ");
        query.Append("closedByPullRequestsReferences(first: 10) { nodes { number title state merged ...Checks ...PrFacts } } } ");
        query.Append("fragment PrBits on PullRequest { state title isDraft merged ...Checks ...PrFacts ");
        query.Append("labels(first: 20) { nodes { name } } } ");
        // The head commit's CI verdict, folded by GitHub itself across every workflow and
        // status context — the at-a-glance answer without one request per check.
        // The counts by state ride the same field at no extra request: GitHub tallies them itself,
        // so no context node is read (first: 1 only because a connection wants a page size).
        // What a PR line on the card reads: whether it can merge,
        // the review decision, its head commit and when it merged.
        // The commit its merge made: a scalar under a single object, so it costs nothing (a dry run said 16 points
        // for 60 references with it and without), and a red default branch is attributed to the node whose merge it went red on.
        query.Append("fragment PrFacts on PullRequest { isDraft mergeable mergeStateStatus reviewDecision mergedAt baseRefName headRefOid mergeCommit { oid } } ");
        // The contexts' own nodes name the failing checks; GitHub's tallies still count them (first: 50 is a page,
        // and a check past it is counted but not named).
        query.Append("fragment Checks on PullRequest { commits(last: 1) { nodes { commit { statusCheckRollup { state ");
        query.Append("contexts(first: 50) { totalCount checkRunCountsByState { state count } statusContextCountsByState { state count } ");
        query.Append("nodes { ...ContextBits } } } } } } } ");
        // No annotations here: GitHub charges for every call a query COULD need, and 10 closing PRs × 50
        // contexts × annotations is ~500 a reference whether anything failed or not. That made one repository's sweep cost
        // 594 points (27 without), a minute. A failing run's annotations come from AnnotationsQuery, by its id.
        query.Append("fragment ContextBits on StatusCheckRollupContext { __typename ... on CheckRun { id name conclusion status } ");
        query.Append("... on StatusContext { context state } }");

        return query.ToString();
    }

    /// <summary>What a query cost and what is left, from its <c>rateLimit</c>; null when the response has none.</summary>
    public static (int Cost, int Remaining)? CostOf(string responseJson)
    {
        try
        {
            using var document = JsonDocument.Parse(responseJson);
            return document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                   && data.TryGetProperty("rateLimit", out var limit) && limit.ValueKind == JsonValueKind.Object
                   && limit.TryGetProperty("cost", out var cost) && cost.TryGetInt32(out var spent)
                   && limit.TryGetProperty("remaining", out var remaining) && remaining.TryGetInt32(out var left)
                ? (spent, left)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The ids of every check run in a response that FAILED: the only ones whose annotations name anything
    ///. In GitHub's order, once each.
    /// </summary>
    public static IReadOnlyList<string> FailingCheckRunIds(string responseJson)
    {
        var ids = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(responseJson);
            visit(document.RootElement);
        }
        catch (JsonException)
        {
        }

        return ids;

        void visit(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    if (textOf(element, "__typename") == "CheckRun" && textOf(element, "id") is { } id && NodeIdRegex().IsMatch(id)
                        && textOf(element, "conclusion") is { } conclusion && Bucket(conclusion) == "failed" && !ids.Contains(id))
                    {
                        ids.Add(id);
                    }

                    foreach (var property in element.EnumerateObject()) visit(property.Value);
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray()) visit(item);
                    break;
            }
        }
    }

    /// <summary>At most this many ids per <see cref="AnnotationsQuery"/>: GitHub's own limit on <c>nodes(ids:)</c>.</summary>
    public const int AnnotationBatch = 100;

    /// <summary>The annotations of these check runs: about a point per hundred runs. The ids came from
    /// GitHub and passed <see cref="FailingCheckRunIds"/>' shape check, so they are safe to inline.</summary>
    public static string AnnotationsQuery(IEnumerable<string> ids)
        => "query { nodes(ids: [" + string.Join(", ", ids.Select(x => $"\"{x}\"")) + "]) { ... on CheckRun { id "
           + "annotations(first: 5) { nodes { title message annotationLevel } } } } }";

    /// <summary>Each check run's <c>annotations</c> object from an <see cref="AnnotationsQuery"/> response, by id.</summary>
    public static IReadOnlyDictionary<string, JsonNode> ParseAnnotations(string responseJson)
    {
        var found = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        if (JsonNode.Parse(responseJson)?["data"]?["nodes"] is not JsonArray nodes) return found;

        foreach (var node in nodes)
        {
            if (node?["id"]?.GetValue<string>() is { } id && node["annotations"] is JsonObject annotations)
                found[id] = annotations.DeepClone();
        }

        return found;
    }

    /// <summary>
    /// The sweep's response with each failing check run's annotations put back where the query used to read them
    ///, so <see cref="ParseLive"/> and <see cref="ParseDefaultBranch"/> read one shape whichever way they came.
    /// </summary>
    public static string WithAnnotations(string responseJson, IReadOnlyDictionary<string, JsonNode> annotations)
    {
        if (annotations.Count == 0) return responseJson;

        var root = JsonNode.Parse(responseJson);
        visit(root);
        return root?.ToJsonString() ?? responseJson;

        void visit(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject item:
                    if (item["__typename"]?.GetValue<string>() == "CheckRun" && item["id"]?.GetValue<string>() is { } id
                        && annotations.TryGetValue(id, out var found) && item["annotations"] is null)
                    {
                        item["annotations"] = found.DeepClone();
                    }

                    foreach (var (_, value) in item.ToList()) visit(value);
                    break;
                case JsonArray list:
                    foreach (var value in list) visit(value);
                    break;
            }
        }
    }

    // A GraphQL global node id: base64-ish letters, digits, '_', '-', '='.
    [GeneratedRegex("^[A-Za-z0-9_=-]{1,200}$")]
    private static partial Regex NodeIdRegex();

    /// <summary>
    /// Parse one repository's response into observations. A null alias (the number matches
    /// nothing in the repo) becomes a "missing" observation rather than silence — the
    /// dashboard owes the user "this plan points at an issue that doesn't exist".
    /// </summary>
    public static IReadOnlyList<GitHubObservation> ParseResponse(
        string owner, string name, string responseJson, DateTimeOffset observedAt)
    {
        using var document = JsonDocument.Parse(responseJson);

        if (!document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("repository", out var repository)
            || repository.ValueKind != JsonValueKind.Object)
        {
            // Token without access, repo gone, or a GraphQL-level refusal. The errors array
            // is the only explanation GitHub gives; surface it instead of guessing.
            var reason = document.RootElement.TryGetProperty("errors", out var errors)
                ? errors.ToString()
                : "no data in response";
            throw new InvalidOperationException($"GitHub gave no repository data for {owner}/{name}: {reason}");
        }

        var observations = new List<GitHubObservation>();

        foreach (var property in repository.EnumerateObject())
        {
            if (!property.Name.StartsWith('i') || !int.TryParse(property.Name.AsSpan(1), out var number)) continue;

            var @ref = $"{owner}/{name}#{number}";

            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                observations.Add(new GitHubObservation(
                    @ref, "unknown", "missing", null, [], [], [], Draft: false, observedAt));
                continue;
            }

            observations.Add(parseNode(@ref, property.Value, observedAt));
        }

        return observations;
    }

    private static GitHubObservation parseNode(string @ref, JsonElement node, DateTimeOffset observedAt)
    {
        var typeName = node.TryGetProperty("__typename", out var t) ? t.GetString() : null;
        var title = node.TryGetProperty("title", out var titleElement) ? titleElement.GetString() : null;
        var labels = names(node, "labels", "name");

        if (typeName == "PullRequest")
        {
            var merged = node.TryGetProperty("merged", out var m) && m.GetBoolean();
            // GraphQL PR state is OPEN/CLOSED/MERGED; merged also arrives as CLOSED+merged
            // through some fields, so the boolean wins.
            var state = merged ? "merged" : stateOf(node);

            return new GitHubObservation(
                @ref, "pr", state, title, labels, [], [],
                Draft: node.TryGetProperty("isDraft", out var draft) && draft.GetBoolean(),
                observedAt,
                Checks: checksOf(node),
                Mergeable: mergeableOf(node),
                Review: lower(node, "reviewDecision"),
                HeadSha: textOf(node, "headRefOid"),
                MergedAt: mergedAtOf(node),
                Base: textOf(node, "baseRefName"),
                MergeCommit: merged ? mergeCommitOf(node) : null);
        }

        var closingPrs = new List<ClosingPr>();
        if (node.TryGetProperty("closedByPullRequestsReferences", out var closing)
            && closing.ValueKind == JsonValueKind.Object
            && closing.TryGetProperty("nodes", out var closingNodes))
        {
            foreach (var pr in closingNodes.EnumerateArray())
            {
                if (!pr.TryGetProperty("number", out var n)) continue;
                var prMerged = pr.TryGetProperty("merged", out var pm) && pm.ValueKind == JsonValueKind.True;
                closingPrs.Add(new ClosingPr(
                    n.GetInt32(),
                    pr.TryGetProperty("state", out var s) ? s.GetString()?.ToLowerInvariant() ?? "open" : "open",
                    prMerged,
                    checksOf(pr),
                    Draft: pr.TryGetProperty("isDraft", out var prDraft) && prDraft.ValueKind == JsonValueKind.True,
                    Mergeable: mergeableOf(pr),
                    Review: lower(pr, "reviewDecision"),
                    HeadSha: textOf(pr, "headRefOid"),
                    MergedAt: mergedAtOf(pr),
                    Base: textOf(pr, "baseRefName"),
                    MergeCommit: prMerged ? mergeCommitOf(pr) : null));
            }
        }

        return new GitHubObservation(
            @ref, "issue", stateOf(node), title, labels,
            names(node, "assignees", "login"), closingPrs, Draft: false, observedAt);
    }

    /// <summary>
    /// Every pull request's <see cref="CheckCounts"/> in one repository's response, keyed
    /// "org/repo#n": a pr node's own, and each closing PR of an issue node. A PR with no checks has
    /// no entry. Never throws: counts are a nicety, and the observations parsed from the same
    /// response are what the sweep must not lose.
    /// </summary>
    public static IReadOnlyDictionary<string, CheckCounts> ParseCheckCounts(string owner, string name, string responseJson)
        => ParseLive(owner, name, responseJson)
            .Where(x => x.Value.Counts is not null)
            .ToDictionary(x => x.Key, x => x.Value.Counts!, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every pull request's <see cref="PullRequestLive"/> in one repository's response, keyed "org/repo#n": its counts,
    /// the checks failing on its head by name, and its merge state. Never throws, like the counts:
    /// the observations parsed from the same response are what the sweep must not lose.
    /// </summary>
    public static IReadOnlyDictionary<string, PullRequestLive> ParseLive(string owner, string name, string responseJson)
    {
        var live = new Dictionary<string, PullRequestLive>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var document = JsonDocument.Parse(responseJson);
            if (!document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("repository", out var repository)
                || repository.ValueKind != JsonValueKind.Object)
            {
                return live;
            }

            void add(int number, JsonElement pr)
            {
                var counts = countsOf(pr);
                var failed = FailedChecksOf(contextsOf(pr));
                var mergeState = lower(pr, "mergeStateStatus");
                var title = textOf(pr, "title");
                if (counts is null && failed.Count == 0 && mergeState is null && title is null) return;
                live[$"{owner}/{name}#{number}"] = new PullRequestLive(counts, failed.Select(x => x.Name).ToList(), mergeState,
                    failingTestsOf(contextsOf(pr)), failed, title);
            }

            foreach (var property in repository.EnumerateObject())
            {
                if (!property.Name.StartsWith('i') || !int.TryParse(property.Name.AsSpan(1), out var number)) continue;
                if (property.Value.ValueKind != JsonValueKind.Object) continue;

                var node = property.Value;
                if (node.TryGetProperty("__typename", out var t) && t.GetString() == "PullRequest")
                {
                    add(number, node);
                    continue;
                }

                if (node.TryGetProperty("closedByPullRequestsReferences", out var closing)
                    && closing.ValueKind == JsonValueKind.Object
                    && closing.TryGetProperty("nodes", out var closingNodes))
                {
                    foreach (var pr in closingNodes.EnumerateArray())
                    {
                        if (pr.TryGetProperty("number", out var n)) add(n.GetInt32(), pr);
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return live;
    }

    /// <summary>The names of the checks and status contexts failing on the head commit, in GitHub's order, once each.</summary>

    /// <summary>The check run and status context nodes of a PR's head commit.</summary>
    private static IReadOnlyList<JsonElement> contextsOf(JsonElement pr)
    {
        var found = new List<JsonElement>();
        if (!pr.TryGetProperty("commits", out var commits)
            || !commits.TryGetProperty("nodes", out var nodes)
            || nodes.ValueKind != JsonValueKind.Array)
        {
            return found;
        }

        foreach (var entry in nodes.EnumerateArray())
        {
            if (entry.TryGetProperty("commit", out var commit)) found.AddRange(rollupContexts(commit));
        }

        return found;
    }

    private static IReadOnlyList<JsonElement> rollupContexts(JsonElement commit)
    {
        if (!commit.TryGetProperty("statusCheckRollup", out var rollup)
            || rollup.ValueKind != JsonValueKind.Object
            || !rollup.TryGetProperty("contexts", out var contexts)
            || contexts.ValueKind != JsonValueKind.Object
            || !contexts.TryGetProperty("nodes", out var contextNodes)
            || contextNodes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return contextNodes.EnumerateArray().ToList();
    }

    private static IReadOnlyList<string> failingOf(IEnumerable<JsonElement> contexts) => FailedChecksOf(contexts).Select(x => x.Name).ToList();

    /// <summary>
    /// The checks that failed, each with how it ended, lower-case (critterstack#38): <c>failure</c>, <c>cancelled</c>,
    /// <c>timed_out</c>, <c>error</c>, … A job cancelled at its workflow's time cap and a test failure both count as failed,
    /// and only the conclusion tells them apart. Read from what the query already asks, so it costs nothing. Once per name.
    /// </summary>
    internal static IReadOnlyList<FailedCheck> FailedChecksOf(IEnumerable<JsonElement> contexts)
    {
        var failed = new List<FailedCheck>();
        foreach (var context in contexts)
        {
            // A check run says how it ended in its conclusion; a status context in its state.
            var (label, state) = context.TryGetProperty("context", out _)
                ? (textOf(context, "context"), textOf(context, "state"))
                : (textOf(context, "name"), textOf(context, "conclusion"));
            if (label is null || state is null || Bucket(state) != "failed" || failed.Any(x => x.Name == label)) continue;
            failed.Add(new FailedCheck(label, state.ToLowerInvariant()));
        }

        return failed;
    }

    /// <summary>
    /// What a failing check run's annotations name: a test reporter or a test logger annotates each failing test,
    /// so its title (else its message's first line) is the failing test. A runner's own "Process completed with exit code 1"
    /// names nothing and is left out. At most five, once each.
    /// </summary>
    private static IReadOnlyList<string> failingTestsOf(IEnumerable<JsonElement> contexts)
    {
        var tests = new List<string>();
        foreach (var context in contexts)
        {
            if (context.TryGetProperty("context", out _) || textOf(context, "conclusion") is not { } conclusion || Bucket(conclusion) != "failed") continue;
            if (!context.TryGetProperty("annotations", out var annotations) || annotations.ValueKind != JsonValueKind.Object
                || !annotations.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array) continue;

            foreach (var annotation in nodes.EnumerateArray())
            {
                if (textOf(annotation, "annotationLevel") is { } level && level != "FAILURE") continue;
                var said = textOf(annotation, "title") is { Length: > 0 } title ? title
                    : textOf(annotation, "message")?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                if (said is null || said.StartsWith("Process completed with exit code", StringComparison.OrdinalIgnoreCase)) continue;
                if (said.Length > 120) said = said[..119] + "…";
                if (!tests.Contains(said)) tests.Add(said);
                if (tests.Count == 5) return tests;
            }
        }

        return tests;
    }

    /// <summary>
    /// The repository's default branch and the CI on its latest commit, or null when the response has none. Never
    /// throws, like the live facts: the observations parsed from the same response are what the sweep must not lose.
    /// </summary>
    public static DefaultBranchHealth? ParseDefaultBranch(string owner, string name, string responseJson)
    {
        try
        {
            using var document = JsonDocument.Parse(responseJson);
            if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("repository", out var repository) || repository.ValueKind != JsonValueKind.Object
                || !repository.TryGetProperty("defaultBranch", out var branch) || branch.ValueKind != JsonValueKind.Object
                || textOf(branch, "name") is not { } branchName
                || !branch.TryGetProperty("target", out var commit) || commit.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var state = commit.TryGetProperty("statusCheckRollup", out var rollup) && rollup.ValueKind == JsonValueKind.Object
                ? lower(rollup, "state")
                : null;
            var contexts = rollupContexts(commit);
            return new DefaultBranchHealth($"{owner}/{name}", branchName, textOf(commit, "oid"), textOf(commit, "messageHeadline"), state,
                failingOf(contexts), failingTestsOf(contexts));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A check run's or status context's state, as running / passed / failed. A check run that
    /// finished neutral or skipped passed (GitHub's own rollup treats them so); cancelled, timed out,
    /// stale, startup failure and action required all need a person's look, so they count as failed.
    /// </summary>
    internal static string? Bucket(string state) => state switch
    {
        "QUEUED" or "IN_PROGRESS" or "PENDING" or "WAITING" or "REQUESTED" or "EXPECTED" => "running",
        "SUCCESS" or "NEUTRAL" or "SKIPPED" or "COMPLETED" => "passed",
        "FAILURE" or "ERROR" or "CANCELLED" or "TIMED_OUT" or "STALE" or "STARTUP_FAILURE" or "ACTION_REQUIRED" => "failed",
        _ => null
    };

    private static CheckCounts? countsOf(JsonElement pr)
    {
        if (!pr.TryGetProperty("commits", out var commits)
            || !commits.TryGetProperty("nodes", out var nodes)
            || nodes.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var entry in nodes.EnumerateArray())
        {
            if (!entry.TryGetProperty("commit", out var commit)
                || !commit.TryGetProperty("statusCheckRollup", out var rollup)
                || rollup.ValueKind != JsonValueKind.Object
                || !rollup.TryGetProperty("contexts", out var contexts)
                || contexts.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            int running = 0, passed = 0, failed = 0;
            foreach (var tally in new[] { "checkRunCountsByState", "statusContextCountsByState" })
            {
                if (!contexts.TryGetProperty(tally, out var byState) || byState.ValueKind != JsonValueKind.Array) continue;
                foreach (var row in byState.EnumerateArray())
                {
                    var count = row.TryGetProperty("count", out var c) ? c.GetInt32() : 0;
                    switch (row.TryGetProperty("state", out var st) ? Bucket(st.GetString() ?? "") : null)
                    {
                        case "running": running += count; break;
                        case "passed": passed += count; break;
                        case "failed": failed += count; break;
                    }
                }
            }

            var total = contexts.TryGetProperty("totalCount", out var tc) ? tc.GetInt32() : running + passed + failed;
            return total == 0 ? null : new CheckCounts(running, passed, failed, total);
        }

        return null;
    }

    /// <summary>The head commit's statusCheckRollup state, lower-case — or null when the PR
    /// has no commits visible or no checks at all (a repo with no CI is not "pending").</summary>
    private static string? checksOf(JsonElement node)
    {
        if (!node.TryGetProperty("commits", out var commits)
            || !commits.TryGetProperty("nodes", out var nodes)
            || nodes.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var entry in nodes.EnumerateArray())
        {
            if (entry.TryGetProperty("commit", out var commit)
                && commit.TryGetProperty("statusCheckRollup", out var rollup)
                && rollup.ValueKind == JsonValueKind.Object
                && rollup.TryGetProperty("state", out var state))
            {
                return state.GetString()?.ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>GitHub's <c>mergeable</c>, lower-cased; null for UNKNOWN, which means it is still computing.</summary>
    private static string? mergeableOf(JsonElement node)
        => lower(node, "mergeable") is { } mergeable && mergeable != "unknown" ? mergeable : null;

    /// <summary>The commit a merged PR's merge made. Read only for a merged one: an open PR's would be GitHub's test merge,
    /// which moves with every push and base move.</summary>
    private static string? mergeCommitOf(JsonElement node)
        => node.TryGetProperty("mergeCommit", out var commit) && commit.ValueKind == JsonValueKind.Object ? textOf(commit, "oid") : null;

    private static DateTimeOffset? mergedAtOf(JsonElement node)
        => textOf(node, "mergedAt") is { } at && DateTimeOffset.TryParse(at, out var parsed) ? parsed : null;

    private static string? textOf(JsonElement node, string property)
        => node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? lower(JsonElement node, string property) => textOf(node, property)?.ToLowerInvariant();

    private static string stateOf(JsonElement node)
        => node.TryGetProperty("state", out var state)
            ? state.GetString()?.ToLowerInvariant() ?? "open"
            : "open";

    private static IReadOnlyList<string> names(JsonElement node, string collection, string field)
    {
        if (!node.TryGetProperty(collection, out var outer)
            || outer.ValueKind != JsonValueKind.Object
            || !outer.TryGetProperty("nodes", out var nodes))
        {
            return [];
        }

        return nodes.EnumerateArray()
            .Select(x => x.TryGetProperty(field, out var value) ? value.GetString() : null)
            .Where(x => x is not null)
            .Select(x => x!)
            .ToArray();
    }
}
