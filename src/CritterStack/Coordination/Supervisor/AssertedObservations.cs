using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;

namespace CritterStack.Coordination.Supervisor;

/// <summary>An assertion's subject, read and checked.</summary>
public record ParsedAssertion(
    string? Id,
    string? Subject,
    string? Repository,
    int? Number,
    string? Feed,
    string? Package,
    string? Version,
    IReadOnlyList<string> Errors);

/// <summary>How long after an assertion a sweep's word that it did not see the fact is taken as a contradiction. A merge shows on
/// GitHub's API within seconds; a package can take many minutes to be listed on its feed.</summary>
public record AssertionGrace(TimeSpan GitHub, TimeSpan Package)
{
    public static AssertionGrace Default { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(15));

    public static AssertionGrace From(IConfiguration configuration)
        => new(
            int.TryParse(configuration["CritterStack:AssertedGitHubGraceSeconds"], out var seconds) && seconds >= 0
                ? TimeSpan.FromSeconds(seconds)
                : Default.GitHub,
            int.TryParse(configuration["CritterStack:AssertedPackageGraceMinutes"], out var minutes) && minutes >= 0
                ? TimeSpan.FromMinutes(minutes)
                : Default.Package);

    public TimeSpan For(string kind) => kind == AssertedKinds.PackagePublished ? Package : GitHub;
}

/// <summary>A sweep's verdict on one assertion.</summary>
public record AssertionVerdict(string Verdict, DateTimeOffset ObservedAt, string Detail);

/// <summary>
/// The asserted observations a read sees: every one judged or recorded lately (<see cref="Window"/>), and the time of the read,
/// so what a node shows is decided once per load.
/// </summary>
public sealed class AssertionCache
{
    /// <summary>How long a contradiction stays on its node.</summary>
    public static readonly TimeSpan ShownFor = TimeSpan.FromHours(24);

    /// <summary>How far back a read looks: anything recorded or judged earlier changes nothing a supervisor still waits on.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(7);

    public AssertionCache(IEnumerable<AssertedObservation>? assertions = null, DateTimeOffset? asOf = null)
    {
        AsOf = asOf ?? DateTimeOffset.UtcNow;
        All = (assertions ?? []).Where(x => x.AssertionId is not null).ToList();
    }

    public DateTimeOffset AsOf { get; }

    public IReadOnlyList<AssertedObservation> All { get; }

    /// <summary>The ones that still count: pending.</summary>
    public IEnumerable<AssertedObservation> Pending => All.Where(x => x.State == AssertionStates.Pending);

    /// <summary>What a node shows: pending, and a contradiction for a day after it was made.</summary>
    public IEnumerable<AssertedObservation> Shown => All.Where(x => x.State == AssertionStates.Pending
                                                                     || (x.State == AssertionStates.Contradicted && x.JudgedAt > AsOf - ShownFor));
}

/// <summary>
/// The pure half of asserted observations (critterstack#8): reading what was asserted, judging it against what the sweeps
/// observed, letting a pending one advance the nodes waiting on it, and saying so on those nodes.
/// </summary>
public static class AssertedObservations
{
    public const string DefaultFeed = "nuget.org";

    public static ParsedAssertion Parse(AssertObservation command)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(command.By)) errors.Add("'by' (who is asserting this) is required");

        switch (command.Kind)
        {
            case AssertedKinds.PrMerged or AssertedKinds.IssueClosed:
            {
                if (ParseRef(command.Subject) is not { } reference)
                {
                    errors.Add($"'subject' must name the {(command.Kind == AssertedKinds.PrMerged ? "pull request" : "issue")} as owner/name#n");
                    return new ParsedAssertion(null, null, null, null, null, null, null, errors);
                }

                var subject = $"{reference.Repository}#{reference.Number}";
                return new ParsedAssertion(AssertedObservation.IdFor(command.Kind, subject), subject, reference.Repository, reference.Number,
                    null, null, null, errors);
            }
            case AssertedKinds.PackagePublished:
            {
                var feed = string.IsNullOrWhiteSpace(command.Feed) ? DefaultFeed : command.Feed.Trim();
                if (string.IsNullOrWhiteSpace(command.Package)) errors.Add("'package' is required for package-published");
                if (PackageVersion.TryParse(command.Version?.Trim()) is null) errors.Add("'version' must be a package version, e.g. 4.2.0");
                if (errors.Count > 0) return new ParsedAssertion(null, null, null, null, feed, command.Package, command.Version, errors);

                var package = command.Package!.Trim();
                var version = command.Version!.Trim();
                var subject = $"{feed}/{package}@{version}";
                return new ParsedAssertion(AssertedObservation.IdFor(command.Kind, subject), subject, null, null, feed, package, version, errors);
            }
            default:
                errors.Add($"'kind' must be one of {string.Join(", ", AssertedKinds.All)}");
                return new ParsedAssertion(null, null, null, null, null, null, null, errors);
        }
    }

    /// <summary><c>owner/name#n</c>, or null.</summary>
    public static (string Repository, int Number)? ParseRef(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        var hash = reference.Trim().LastIndexOf('#');
        if (hash <= 0 || !int.TryParse(reference.Trim()[(hash + 1)..], out var number) || number <= 0) return null;
        var repository = reference.Trim()[..hash];
        return repository.Split('/') is [{ Length: > 0 }, { Length: > 0 }] ? (repository, number) : null;
    }

    private static bool sameRepository(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? repositoryOf(GitHubObservation observation) => ParseRef(observation.Ref)?.Repository;

    private static bool samePackage(NuGetObservation observation, AssertedObservation assertion)
        => string.Equals(observation.Feed, assertion.Feed, StringComparison.OrdinalIgnoreCase)
           && string.Equals(observation.Package, assertion.Package, StringComparison.OrdinalIgnoreCase);

    private static bool lists(IEnumerable<string> versions, string version)
        => PackageVersion.TryParse(version) is { } wanted
            ? versions.Any(x => PackageVersion.TryParse(x) is { } v && v.CompareTo(wanted) == 0)
            : versions.Any(x => string.Equals(x, version, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every observation that says something about the subject: an issue's or pull request's own, and, for a merge, each issue
    /// observation that lists the pull request among its closing pull requests.</summary>
    public static IReadOnlyList<GitHubObservation> ObservationsOf(AssertedObservation assertion, IEnumerable<GitHubObservation> observed)
        => observed.Where(o => string.Equals(o.Ref, assertion.Subject, StringComparison.OrdinalIgnoreCase)
                               || (assertion.Kind == AssertedKinds.PrMerged && sameRepository(repositoryOf(o), assertion.Repository)
                                   && o.ClosingPrs.Any(pr => pr.Number == assertion.Number)))
            .ToList();

    /// <summary>The sweep's word on one assertion, or null when no sweep has answered for it since.</summary>
    /// <param name="lastRead">When a sweep last read a subject, by <see cref="ObservationReads"/> key, from memory.</param>
    public static AssertionVerdict? Judge(AssertedObservation assertion, GitHubStatusCache gitHub, NuGetStatusCache nuGet,
        Func<string, DateTimeOffset?> lastRead, AssertionGrace grace)
    {
        var after = assertion.At + grace.For(assertion.Kind);

        switch (assertion.Kind)
        {
            case AssertedKinds.PrMerged:
            {
                var observations = ObservationsOf(assertion, gitHub.All());
                if (observations.FirstOrDefault(o => isOwn(o) && o.State == "merged") is { } merged)
                    return new AssertionVerdict(AssertionStates.Confirmed, merged.ObservedAt, $"the sweep saw {assertion.Subject} merged");
                if (observations.Select(o => (o, pr: o.ClosingPrs.FirstOrDefault(p => p.Number == assertion.Number)))
                        .FirstOrDefault(x => x.pr is { Merged: true }) is { o: not null } closing)
                    return new AssertionVerdict(AssertionStates.Confirmed, closing.o.ObservedAt, $"the sweep saw {assertion.Subject} merged");

                var read = latest(observations.Select(o => lastRead(ObservationReads.GitHub(o.Ref))).Append(lastRead(ObservationReads.GitHub(assertion.Subject))));
                if (read is { } at && at >= after)
                {
                    var state = observations.FirstOrDefault(isOwn)?.State
                                ?? observations.SelectMany(o => o.ClosingPrs).FirstOrDefault(p => p.Number == assertion.Number)?.State
                                ?? "not found";
                    return new AssertionVerdict(AssertionStates.Contradicted, at, $"the sweep read {assertion.Subject} at {at:u} and saw it {state}");
                }

                return null;
            }
            case AssertedKinds.IssueClosed:
            {
                var own = gitHub.All().FirstOrDefault(isOwn);
                if (own is { State: "closed" })
                    return new AssertionVerdict(AssertionStates.Confirmed, own.ObservedAt, $"the sweep saw {assertion.Subject} closed");

                if (lastRead(ObservationReads.GitHub(assertion.Subject)) is { } at && at >= after)
                    return new AssertionVerdict(AssertionStates.Contradicted, at,
                        $"the sweep read {assertion.Subject} at {at:u} and saw it {own?.State ?? "not found"}");

                return null;
            }
            case AssertedKinds.PackagePublished:
            {
                var observation = nuGet.Find(assertion.Feed!, assertion.Package!);
                if (observation is { Error: null } && lists(observation.Versions, assertion.Version!))
                    return new AssertionVerdict(AssertionStates.Confirmed, observation.ObservedAt,
                        $"{assertion.Feed} lists {assertion.Package} {assertion.Version}");

                if (lastRead(ObservationReads.Feed(assertion.Feed!, assertion.Package!)) is { } at && at >= after)
                {
                    var newest = observation?.Versions.Select(PackageVersion.TryParse).Where(x => x is not null).Max();
                    return new AssertionVerdict(AssertionStates.Contradicted, at,
                        $"{assertion.Feed} did not list {assertion.Package} {assertion.Version} at {at:u}"
                        + (newest is null ? "" : $" (newest {newest})"));
                }

                return null;
            }
            default:
                return null;
        }

        bool isOwn(GitHubObservation o) => string.Equals(o.Ref, assertion.Subject, StringComparison.OrdinalIgnoreCase);
    }

    private static DateTimeOffset? latest(IEnumerable<DateTimeOffset?> times)
        => times.Where(x => x is not null).Select(x => x!.Value).DefaultIfEmpty().Max() is var max && max != default ? max : null;

    /// <summary>
    /// What the derivation reads while assertions are pending: the observations with each pending fact laid over them, so a node
    /// waiting on it advances. A merge also closes the issues the pull request closes, when it targets the repository's default
    /// branch (<paramref name="defaultBranchOf"/>, else <c>main</c> or <c>master</c>), since that is what GitHub does. A
    /// confirmed or contradicted assertion lays nothing: the observation decides.
    /// </summary>
    public static (GitHubStatusCache GitHub, NuGetStatusCache NuGet) Overlay(GitHubStatusCache gitHub, NuGetStatusCache nuGet,
        IEnumerable<AssertedObservation> pending, Func<string, string?>? defaultBranchOf = null)
    {
        var assertions = pending.Where(x => x.State == AssertionStates.Pending).ToList();
        if (assertions.Count == 0) return (gitHub, nuGet);

        var observations = gitHub.All().ToDictionary(x => x.Ref, StringComparer.OrdinalIgnoreCase);
        var feeds = new List<NuGetObservation>();

        foreach (var assertion in assertions)
        {
            switch (assertion.Kind)
            {
                case AssertedKinds.PrMerged:
                {
                    if (observations.TryGetValue(assertion.Subject, out var own))
                    {
                        if (own.State != "merged") observations[own.Ref] = own with { State = "merged", MergedAt = own.MergedAt ?? assertion.At };
                    }
                    else
                    {
                        observations[assertion.Subject] = new GitHubObservation(assertion.Subject, "pr", "merged", null, [], [], [], false,
                            assertion.At, MergedAt: assertion.At);
                    }

                    foreach (var issue in observations.Values.Where(o => sameRepository(repositoryOf(o), assertion.Repository)
                                                                         && o.ClosingPrs.Any(pr => pr.Number == assertion.Number)).ToList())
                    {
                        var pr = issue.ClosingPrs.First(p => p.Number == assertion.Number);
                        var defaultBranch = defaultBranchOf?.Invoke(assertion.Repository!);
                        var closes = pr.Base is null || (defaultBranch is not null ? pr.Base == defaultBranch : pr.Base is "main" or "master");
                        observations[issue.Ref] = issue with
                        {
                            ClosingPrs = issue.ClosingPrs.Select(p => p.Number == assertion.Number && !p.Merged
                                ? p with { State = "merged", Merged = true, MergedAt = p.MergedAt ?? assertion.At }
                                : p).ToList(),
                            State = closes && issue.Kind == "issue" ? "closed" : issue.State
                        };
                    }

                    break;
                }
                case AssertedKinds.IssueClosed:
                {
                    observations[assertion.Subject] = observations.TryGetValue(assertion.Subject, out var own)
                        ? own with { State = "closed" }
                        : new GitHubObservation(assertion.Subject, "issue", "closed", null, [], [], [], false, assertion.At);
                    break;
                }
                case AssertedKinds.PackagePublished:
                {
                    // What this pass has already laid for the package first: two versions asserted for one package are both laid.
                    var known = feeds.LastOrDefault(x => samePackage(x, assertion))
                                ?? nuGet.Find(assertion.Feed!, assertion.Package!);
                    feeds.Add(known is null
                        ? new NuGetObservation(assertion.Feed!, assertion.Package!, [assertion.Version!], null, assertion.At)
                        : lists(known.Versions, assertion.Version!)
                            ? known
                            : known with { Versions = [.. known.Versions, assertion.Version!], Error = null });
                    break;
                }
            }
        }

        var laid = new GitHubStatusCache();
        foreach (var observation in observations.Values) laid.Upsert(observation);

        var laidNuGet = nuGet;
        if (feeds.Count > 0)
        {
            laidNuGet = nuGet.Copy();
            foreach (var feed in feeds) laidNuGet.Upsert(feed);
        }

        return (laid, laidNuGet);
    }

    /// <summary>The assertions a node shows: those about its issue, its pull requests or the release it publishes.</summary>
    /// <param name="publishTakes">For a publish node, whether a version would finish it (<see cref="PlanStatus.PublishTakes"/>): a
    /// package assertion is about the nodes its version finishes, never every publish of the package (critterstack#24). Null takes
    /// any version.</param>
    public static NodeStatusView Stamp(NodeStatusView view, PlanNode node, AssertionCache assertions, Func<string, bool>? publishTakes = null)
    {
        var about = assertions.Shown.Where(a => Concerns(a, view, node, publishTakes)).OrderBy(a => a.At).Select(a => a.View()).ToList();
        return about.Count == 0 ? view : view with { Asserted = about };
    }

    /// <summary>Whether an assertion is about this node, whatever its state: the node's issue, its pull requests, or a release
    /// that would finish its publish (<paramref name="publishTakes"/>; null takes any version of the package).</summary>
    public static bool Concerns(AssertedObservation assertion, NodeStatusView view, PlanNode node, Func<string, bool>? publishTakes = null)
        => concerns(assertion, view, node)
           && (assertion.Kind != AssertedKinds.PackagePublished || publishTakes is null || publishTakes(assertion.Version!));

    private static bool concerns(AssertedObservation assertion, NodeStatusView view, PlanNode node)
        => assertion.Kind switch
        {
            AssertedKinds.PrMerged => sameRepository(node.Repo, assertion.Repository)
                                      && ((node.Kind == PlanNodeKind.PullRequest && node.PullRequest == assertion.Number)
                                          || (node.Kind is PlanNodeKind.Issue && (view.Prs ?? []).Any(pr => pr.Number == assertion.Number))),
            AssertedKinds.IssueClosed => node.Kind == PlanNodeKind.Issue && sameRepository(node.Repo, assertion.Repository) && node.Issue == assertion.Number,
            AssertedKinds.PackagePublished => node.Kind == PlanNodeKind.Publish
                                              && string.Equals(node.Package, assertion.Package, StringComparison.OrdinalIgnoreCase)
                                              && string.Equals(node.Feed ?? DefaultFeed, assertion.Feed, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
}

/// <summary>
/// When a sweep last read each subject, whether or not what it read was news: the clock an assertion is judged by, since a sweep
/// that sees nothing new appends nothing. Memory only; empty after a restart until the next sweep, which then judges.
/// </summary>
public sealed class ObservationReads
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _reads = new(StringComparer.OrdinalIgnoreCase);

    public static string GitHub(string reference) => $"github/{reference}";

    public static string Feed(string feed, string package) => $"feed/{feed}/{package}";

    public void Read(string key, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (!_reads.TryGetValue(key, out var known) || at > known) _reads[key] = at;
        }
    }

    public DateTimeOffset? LastRead(string key)
    {
        lock (_gate) return _reads.TryGetValue(key, out var at) ? at : null;
    }
}
