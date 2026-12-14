namespace CritterStack.Coordination.GitHub;

/// <summary>A pull request GitHub reports as closing an observed issue. <paramref name="Checks"/>
/// is the head commit's statusCheckRollup state (success/failure/error/pending/expected),
/// lower-case; null when the PR has no checks or the field predates observation.</summary>
/// <remarks>
/// The rest are the PR's settled facts, stored because each changes at the pace of a
/// person or an agent acting, never with every check: <paramref name="Mergeable"/> is GitHub's
/// <c>mergeable</c> lower-cased (<c>mergeable</c> / <c>conflicting</c>; null while GitHub is still computing
/// it, which is never news, see <see cref="GitHubObservation.KeepingKnownFacts"/>), <paramref name="Review"/> its
/// <c>reviewDecision</c> (<c>approved</c> / <c>changes_requested</c> / <c>review_required</c>, null with no
/// review policy), <paramref name="HeadSha"/> the head commit (a push is
/// news), <paramref name="MergedAt"/> when it merged, <paramref name="Base"/> the branch it targets and
/// <paramref name="MergeCommit"/> the commit its merge made on the base (a squash merge's one commit, or the merge
/// commit; null until it merged, read only for a merged PR so GitHub's test merge of an open one is never news).
/// What moves with each finished check (counts, the failing checks' names, <c>mergeStateStatus</c>) is the
/// sweep's memory instead: <see cref="PullRequestLive"/>. <paramref name="ResolvedAt"/> is the head that resolved a
/// conflict: a head pushed while the PR was <c>conflicting</c>, worked out from the last observation by
/// <see cref="GitHubObservation.KeepingKnownFacts"/>, never read from GitHub.
/// </remarks>
public record ClosingPr(int Number, string State, bool Merged, string? Checks = null,
    bool Draft = false, string? Mergeable = null, string? Review = null, string? HeadSha = null,
    DateTimeOffset? MergedAt = null, string? Base = null, string? MergeCommit = null, string? ResolvedAt = null);

/// <summary>
/// What GitHub last said about one issue or pull request — an OBSERVATION, never an
/// assertion (docs/agent-coordination-design.md). Ref is "org/repo#n", the identity the plan
/// nodes share. State is lower-case wire vocabulary: open, closed, merged — or "missing"
/// when the reference points at nothing, because a plan naming a nonexistent issue is a
/// wiring mistake that must surface, not a row to skip.
/// </summary>
public record GitHubObservation(
    string Ref,
    string Kind,
    string State,
    string? Title,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string> Assignees,
    IReadOnlyList<ClosingPr> ClosingPrs,
    bool Draft,
    DateTimeOffset ObservedAt,
    string? Checks = null,
    string? Mergeable = null,
    string? Review = null,
    string? HeadSha = null,
    DateTimeOffset? MergedAt = null,
    string? Base = null,
    string? MergeCommit = null,
    string? ResolvedAt = null)
{
    /// <summary>Same facts, ignoring WHEN they were observed — the "did anything change" answer
    /// the change-detection seam (and now the recording handler) is built on.</summary>
    public bool SameAs(GitHubObservation other)
        => Kind == other.Kind
           && State == other.State
           && Title == other.Title
           && Draft == other.Draft
           && Checks == other.Checks
           && Mergeable == other.Mergeable
           && Review == other.Review
           && HeadSha == other.HeadSha
           && MergedAt == other.MergedAt
           && Base == other.Base
           && MergeCommit == other.MergeCommit
           && ResolvedAt == other.ResolvedAt
           && Labels.SequenceEqual(other.Labels)
           && Assignees.SequenceEqual(other.Assignees)
           && ClosingPrs.SequenceEqual(other.ClosingPrs);

    /// <summary>
    /// This observation with what only the last one can say filled from <paramref name="previous"/>. GitHub works out a
    /// PR's mergeability lazily and answers UNKNOWN (null here) for a sweep or two after the base moves. That is not
    /// news, and recording it would append an event each way for every open PR on every merge to main; the next
    /// sweep's real answer is. A merged PR's merge commit is settled the same way: a read that leaves it out
    /// keeps the one known, so it is news once, when the PR merges. And a head pushed while the PR conflicted is a conflict
    /// resolution, which no single sweep can see: it is the transition, so it is worked out here and kept.
    /// </summary>
    public GitHubObservation KeepingKnownFacts(GitHubObservation? previous)
    {
        if (previous is null) return this;

        var closing = ClosingPrs
            .Select(pr => previous.ClosingPrs.FirstOrDefault(x => x.Number == pr.Number) is { } before
                ? pr with
                {
                    Mergeable = pr.Mergeable ?? before.Mergeable,
                    MergeCommit = pr.MergeCommit ?? (pr.Merged ? before.MergeCommit : null),
                    ResolvedAt = pr.ResolvedAt ?? ResolutionOf(before.Mergeable, before.HeadSha, before.ResolvedAt, pr.HeadSha)
                }
                : pr)
            .ToList();

        return this with
        {
            ClosingPrs = closing,
            Mergeable = Mergeable ?? (Kind == "pr" ? previous.Mergeable : null),
            MergeCommit = MergeCommit ?? (Kind == "pr" && State == "merged" ? previous.MergeCommit : null),
            ResolvedAt = Kind != "pr" ? ResolvedAt : ResolvedAt ?? ResolutionOf(previous.Mergeable, previous.HeadSha, previous.ResolvedAt, HeadSha)
        };
    }

    /// <summary>
    /// The head a PR's conflict was last resolved at: a new head observed while GitHub last said <c>conflicting</c>
    /// is one (a web-editor merge, a rebase, a merge of the base), and otherwise the one already known stands, through later
    /// pushes too, since the resolution is still in their history. A push to a PR that did not conflict resolves nothing.
    /// </summary>
    public static string? ResolutionOf(string? mergeableBefore, string? headBefore, string? resolvedBefore, string? head)
        => mergeableBefore == "conflicting" && head is not null && headBefore is not null
           && !string.Equals(head, headBefore, StringComparison.OrdinalIgnoreCase)
            ? head
            : resolvedBefore;
}

/// <summary>
/// The monitor's view of GitHub state, keyed by "org/repo#n" — a read-time snapshot of the
/// <c>GitHubIssueState</c> documents (or, in a poller test, the thing the in-memory recorder
/// folds into). <see cref="Upsert"/>'s change detection is the same answer the recording
/// handler gives before it appends a <c>GitHubIssueObserved</c> event: everything but the
/// observation timestamp.
/// </summary>
public sealed class GitHubStatusCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, GitHubObservation> _observations = new();

    /// <summary>True when this observation differs from the last one (or is the first).</summary>
    public bool Upsert(GitHubObservation observation)
    {
        lock (_gate)
        {
            _observations.TryGetValue(observation.Ref, out var last);
            observation = observation.KeepingKnownFacts(last);
            var changed = last is null || !last.SameAs(observation);
            _observations[observation.Ref] = observation;
            return changed;
        }
    }

    public GitHubObservation? Find(string @ref)
    {
        lock (_gate) return _observations.GetValueOrDefault(@ref);
    }

    public IReadOnlyList<GitHubObservation> All()
    {
        lock (_gate) return _observations.Values.ToList();
    }
}

/// <summary>
/// What the GitHub sweep last saw of one pull request that moves with every finished check:
/// its counts, the names of the checks failing on its head, and GitHub's <c>mergeStateStatus</c> lower-cased
/// (<c>clean</c>, <c>behind</c>, <c>blocked</c>, <c>dirty</c>, <c>unstable</c>, <c>draft</c>, …). Memory only, like the
/// counts always were: recording any of it would make every sweep news.
/// </summary>
/// <param name="FailingTests">The failing tests the failing checks' annotations name; empty when none do.</param>
public record PullRequestLive(CheckCounts? Counts, IReadOnlyList<string> FailingChecks, string? MergeState, IReadOnlyList<string>? FailingTests = null,
    IReadOnlyList<FailedCheck>? FailedChecks = null, string? Title = null);

/// <summary>A check that failed on a head commit and how it ended, lower-case GitHub words: <c>failure</c>, <c>cancelled</c>,
/// <c>timed_out</c>, <c>error</c>, <c>startup_failure</c>, … (critterstack#38).</summary>
public record FailedCheck(string Name, string Conclusion);

public static class FailedCheckWords
{
    /// <summary>"test (failure), docs (cancelled)": each failed check with how it ended.</summary>
    public static string Of(IEnumerable<FailedCheck> failed) => string.Join(", ", failed.Select(x => $"{x.Name} ({x.Conclusion})"));
}

/// <summary>
/// A repository's default branch and the CI on its latest commit, from the sweep that already reads the PRs. Memory
/// only. When it is red, a PR whose failing checks are the same checks is red because of main, not because of itself.
/// </summary>
/// <param name="MayFail">Its failing checks that the repository lets fail (critterstack#88), set aside by <see cref="MayFailChecks.Read"/>:
/// they are no longer in <paramref name="FailingChecks"/> and make it red no longer. Null when none.</param>
public record DefaultBranchHealth(string Repo, string Branch, string? Sha, string? Headline, string? State,
    IReadOnlyList<string> FailingChecks, IReadOnlyList<string> FailingTests, IReadOnlyList<string>? MayFail = null)
{
    public bool Red => State is "failure" or "error";
}

/// <summary>
/// A PR's base is the repository's default branch and it is red: which checks, and since which commit (the
/// first one the sweep saw red, which names the merge that broke it).
/// </summary>
/// <param name="Turned">The sweep saw this branch green before <paramref name="Since"/>, so it is where the branch
/// turned red. False for a red that was already red when this process first looked (a restart): its <paramref name="Since"/>
/// is only the latest commit then, and attributing the red to whoever merged it would blame the wrong node.</param>
public record BaseRedView(string Branch, IReadOnlyList<string> Checks, IReadOnlyList<string> Tests, string? Since, string? SinceHeadline,
    DateTimeOffset SinceAt, bool Turned = false)
{
    /// <summary>"main is red since 1a2b3c4 'Merge #639' (test)".</summary>
    public string Describe()
        => $"{Branch} is red since {(Since is { Length: >= 7 } sha ? sha[..7] : "its last commit")}{(SinceHeadline is { } headline ? $" '{headline}'" : "")}"
           + (Checks.Count > 0 ? $" ({string.Join(", ", Tests.Count > 0 ? Tests.Take(3) : Checks.Take(3))})" : "");
}

/// <summary>
/// A pull request's CI on its head commit, counted (#CI counts): checks still running, passed and
/// failed, out of every check and status context GitHub reports. Held in memory only, like a running
/// gate's progress: it moves every time a check finishes, and the store records state
/// changes, never progress. The settled verdict stays on the observation as
/// <see cref="GitHubObservation.Checks"/>.
/// </summary>
public record CheckCounts(int Running, int Passed, int Failed, int Total);

/// <summary>
/// The latest <see cref="PullRequestLive"/> per pull request ("org/repo#n"), written by the GitHub poller
/// on every sweep and read into each status snapshot. Empty after a restart until the first sweep,
/// which is a blank pill for a minute, not a wrong one.
/// </summary>
public sealed class CheckCountsCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PullRequestLive> _byPr = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DefaultBranchHealth Health, BaseRedView? Red)> _bases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The default branch's CI as the sweep last saw it. While it stays red the commit it first went red on is kept,
    /// since that is the merge that broke it; green clears it. It is <see cref="BaseRedView.Turned"/> only when the sweep saw the
    /// branch green just before.
    /// </summary>
    public void RecordBase(DefaultBranchHealth health, DateTimeOffset at)
    {
        lock (_gate)
        {
            var known = _bases.GetValueOrDefault(health.Repo);
            var red = !health.Red
                ? null
                : known.Red is { } still && known.Health.Branch == health.Branch
                    ? still with { Checks = health.FailingChecks, Tests = health.FailingTests }
                    : new BaseRedView(health.Branch, health.FailingChecks, health.FailingTests, health.Sha, health.Headline, at,
                        Turned: known.Health is { } before && before.Branch == health.Branch && !before.Red);
            _bases[health.Repo] = (health, red);
        }
    }

    /// <summary>The repository's default branch, when the sweep has seen it, and whether it is red.</summary>
    public (DefaultBranchHealth Health, BaseRedView? Red)? BaseFor(string repo)
    {
        lock (_gate) return _bases.TryGetValue(repo, out var known) ? known : null;
    }

    public void Record(string pullRequest, CheckCounts counts)
    {
        lock (_gate)
        {
            var known = _byPr.GetValueOrDefault(pullRequest);
            _byPr[pullRequest] = known is null ? new PullRequestLive(counts, [], null) : known with { Counts = counts };
        }
    }

    public void Record(string pullRequest, PullRequestLive live)
    {
        lock (_gate) _byPr[pullRequest] = live;
    }

    public CheckCounts? For(string pullRequest)
    {
        lock (_gate) return _byPr.GetValueOrDefault(pullRequest)?.Counts;
    }

    public PullRequestLive? LiveFor(string pullRequest)
    {
        lock (_gate) return _byPr.GetValueOrDefault(pullRequest);
    }
}
