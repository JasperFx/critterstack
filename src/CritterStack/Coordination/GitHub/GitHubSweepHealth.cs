namespace CritterStack.Coordination.GitHub;

/// <summary>
/// Why the GitHub sweep cannot see GitHub right now, in memory: no token, or a spent rate limit. A node
/// that has never been observed says it on its detail instead of reading <c>unknown</c> with nothing after it; a node
/// observed before keeps its last observation, since a sweep that cannot ask is absence of new evidence.
/// </summary>
/// <remarks>
/// The rate limit is also the sweep's pause: until it resets, <see cref="GitHubPoller"/> asks nothing. Before this the
/// first server of 2026-10-22 asked every 60s regardless and logged a stack trace per repository each time, 15,671 of
/// them and a 101 MB log.
/// </remarks>
public sealed class GitHubSweepHealth
{
    public const string NoToken =
        "no GitHub token: set CritterStack:GitHubToken, GITHUB_TOKEN or GH_TOKEN, or sign in with `gh auth login`, and restart critterstack";

    private readonly Lock _gate = new();
    private bool _unconfigured;
    private DateTimeOffset? _pausedUntil;
    // A repository whose sweep failed for a reason other than the rate limit: since when, and why.
    private readonly Dictionary<string, (DateTimeOffset Since, string Reason)> _failing = new(StringComparer.OrdinalIgnoreCase);

    public void Unconfigured()
    {
        lock (_gate) _unconfigured = true;
    }

    /// <summary>The limit is spent until <paramref name="until"/>. True only when this starts a pause, so it is logged once.</summary>
    public bool RateLimited(DateTimeOffset until, DateTimeOffset now)
    {
        lock (_gate)
        {
            var starts = _pausedUntil is not { } paused || paused <= now;
            _pausedUntil = until;
            return starts;
        }
    }

    /// <summary>GitHub answered: the rate limit is not spent, and this repository's sweep is not failing.</summary>
    public void Answered(string? repo = null)
    {
        lock (_gate)
        {
            _pausedUntil = null;
            if (repo is not null) _failing.Remove(repo);
        }
    }

    /// <summary>A repository's sweep failed for a reason other than the rate limit. The first failure's time is
    /// kept, so the board says how long it has been failing, not when it last tried.</summary>
    public void Failed(string repo, string reason, DateTimeOffset at)
    {
        var line = reason.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? reason;
        if (line.Length > 200) line = line[..199] + "…";
        lock (_gate)
        {
            _failing[repo] = (_failing.TryGetValue(repo, out var known) ? known.Since : at, line);
        }
    }

    /// <summary>Forget the failures of repositories no plan references any more: nothing will ever answer for them.</summary>
    public void Referenced(IEnumerable<string> repos)
    {
        var keep = repos.ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var gone in _failing.Keys.Where(x => !keep.Contains(x)).ToList()) _failing.Remove(gone);
        }
    }

    public bool PausedAt(DateTimeOffset now)
    {
        lock (_gate) return _pausedUntil is { } until && until > now;
    }

    /// <summary>Where the sweep stands, for the supervisor stream: whether a token is missing, the rate limit's reset while it is spent,
    /// and each failing repository with since when and why.</summary>
    public GitHubSweepState State(DateTimeOffset now)
    {
        lock (_gate)
        {
            return new GitHubSweepState(_unconfigured, _pausedUntil is { } until && until > now ? until : null,
                _failing.ToDictionary(x => x.Key, x => (x.Value.Since, x.Value.Reason), StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>The sentence a never-observed node carries, or null when the sweep can see GitHub.</summary>
    public string? Problem(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_unconfigured) return NoToken;
            if (_pausedUntil is { } until && until > now)
                return $"GitHub's rate limit is spent: the sweep resumes at {until.ToLocalTime():HH:mm}";
            if (_failing.Count == 0) return null;

            var (repo, (since, reason)) = _failing.OrderBy(x => x.Value.Since).First();
            var others = _failing.Count > 1 ? $" (and {_failing.Count - 1} other repositor{(_failing.Count == 2 ? "y" : "ies")})" : "";
            return $"the GitHub sweep has been failing for {repo}{others} since {since.ToLocalTime():HH:mm}: {reason}";
        }
    }
}

/// <summary>A copy of <see cref="GitHubSweepHealth"/> at one moment.</summary>
public record GitHubSweepState(bool Unconfigured, DateTimeOffset? PausedUntil, IReadOnlyDictionary<string, (DateTimeOffset Since, string Reason)> Failing)
{
    public static GitHubSweepState Healthy { get; } = new(false, null, new Dictionary<string, (DateTimeOffset, string)>());
}
