using System.Globalization;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Supervisor;

/// <summary>
/// One fact the stream reports on, as one pass derived it: its fields (what is compared, and what is kept in the baseline between
/// passes) and the plan nodes it affects now (which are not compared). <see cref="Plans"/> names a plan it is about with no node of
/// it: the plans a session leads.
/// </summary>
public record SupervisorFact(string Key, IReadOnlyDictionary<string, string?> Fields, IReadOnlyList<SupervisorNode> Nodes,
    IReadOnlyList<string>? Plans = null)
{
    public string? this[string field] => Fields.GetValueOrDefault(field);
}

/// <summary>The facts the last pass derived, kept so the next pass, in this run or after a restart, says only what changed.
/// Written in the same commit as the events it produced.</summary>
public class SupervisorBaseline
{
    public const string Key = "supervisor/baseline";

    public string Id { get; set; } = Key;
    public DateTimeOffset At { get; set; }
    public Dictionary<string, Dictionary<string, string?>> Facts { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// The pure half of the supervisor stream's stored events (critterstack#8): what the plans and the monitors show as a set of facts,
/// and the events that move one set to the next. Derived from the same status the plan page shows (<see cref="PlanStatus.ForAll"/>)
/// and the same observations, so the stream cannot say something the page does not; monitor facts are read from what the sweeps
/// OBSERVED, never from a pending assertion laid over them, so a contradicted assertion never reads as a PR reopening.
/// </summary>
public static class SupervisorFacts
{
    /// <summary>A session that stopped longer ago than this is no longer a fact the stream follows.</summary>
    public static readonly TimeSpan SessionsFor = TimeSpan.FromDays(1);

    public static IReadOnlyDictionary<string, SupervisorFact> Of(PlanRegistry registry, IReadOnlyDictionary<string, PlanStatusView> statuses,
        ObservationStores stores, GitHubSweepState sweep, DateTimeOffset now)
    {
        var facts = new Dictionary<string, SupervisorFact>(StringComparer.Ordinal);
        void add(string key, IReadOnlyList<SupervisorNode> nodes, params (string Field, string? Value)[] fields)
            => facts[key] = new SupervisorFact(key, fields.ToDictionary(x => x.Field, x => x.Value, StringComparer.Ordinal), nodes);

        // Every plan's own nodes, once each, with the node as authored beside its status.
        var own = statuses.Values
            .SelectMany(p => p.Nodes.Select(v => (Plan: p.Slug, View: v, Node: registry.Find(p.Slug)?.Document?.FindNode(v.Id))))
            .Where(x => x.Node is not null)
            .Select(x => (x.Plan, x.View, Node: x.Node!))
            .ToList();

        SupervisorNode at((string Plan, NodeStatusView View, PlanNode Node) x) => new(x.Plan, x.View.Id, x.View.Status);
        IReadOnlyList<SupervisorNode> where(Func<(string Plan, NodeStatusView View, PlanNode Node), bool> test)
            => own.Where(test).Select(at).ToList();

        // Which nodes each issue or pull request speaks for: its own node, and an issue's node for each of its PRs.
        var byRef = new Dictionary<string, List<SupervisorNode>>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in own)
        {
            void index(string reference)
            {
                if (!byRef.TryGetValue(reference, out var list)) byRef[reference] = list = [];
                if (!list.Any(n => n.Plan == x.Plan && n.Node == x.View.Id)) list.Add(at(x));
            }

            if (x.Node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest && x.View.Ref is { } reference) index(reference);
            if (x.Node.Repo is { } repo)
                foreach (var pr in x.View.Prs ?? []) index($"{repo}#{pr.Number}");
        }

        IReadOnlyList<SupervisorNode> nodesOf(string reference) => byRef.TryGetValue(reference, out var list) ? list : [];

        // A PR's CI as its repository reads it: checks it lets end cancelled or timed out (critterstack#44) or fail (critterstack#88) pass, so
        // checks-passed means what merge-on-green means. The failed checks are the sweep's memory: until it has read them, GitHub's word stands.
        string? checksOf(string repo, string reference, string? checks)
            => stores.Repositories.Find(repo) is { } record && (record.MayCancelChecks.Count > 0 || record.MayFailChecks.Count > 0)
               && stores.CheckCounts.LiveFor(reference) is { } live
                ? GitHub.MayCancelChecks.Effective(checks, live.FailedChecks, live.Counts, record.MayCancelChecks, record.MayFailChecks).Checks
                : checks;

        // GitHub, as observed.
        foreach (var observation in stores.ObservedGitHub.All())
        {
            if (AssertedObservations.ParseRef(observation.Ref) is not { } reference) continue;
            var (repo, number) = reference;

            if (observation.Kind == "pr")
            {
                add(PrKey(repo, number), nodesOf(observation.Ref),
                    ("repo", repo), ("number", number.ToString(CultureInfo.InvariantCulture)), ("url", PrUrl(repo, number)),
                    ("state", observation.State == "open" && observation.Draft ? "draft" : observation.State), ("head", observation.HeadSha),
                    ("checks", ChecksClass(checksOf(repo, observation.Ref, observation.Checks))), ("mergeable", observation.Mergeable), ("review", observation.Review),
                    ("mergeCommit", observation.MergeCommit), ("mergedAt", stamp(observation.MergedAt)), ("base", observation.Base),
                    ("title", observation.Title));
                continue;
            }

            add($"issue/{repo}#{number}".ToLowerInvariant(), nodesOf(observation.Ref),
                ("repo", repo), ("number", number.ToString(CultureInfo.InvariantCulture)), ("url", IssueUrl(repo, number)),
                ("state", observation.State), ("title", observation.Title));

            foreach (var pr in observation.ClosingPrs)
            {
                var key = PrKey(repo, pr.Number);
                // A pull request's own observation is the fuller word on it.
                if (facts.ContainsKey(key) && stores.ObservedGitHub.Find($"{repo}#{pr.Number}") is not null) continue;
                var state = pr.Merged ? "merged" : pr.State == "open" && pr.Draft ? "draft" : pr.State;
                add(key, nodesOf($"{repo}#{pr.Number}"),
                    ("repo", repo), ("number", pr.Number.ToString(CultureInfo.InvariantCulture)), ("url", PrUrl(repo, pr.Number)),
                    ("state", state), ("head", pr.HeadSha), ("checks", ChecksClass(checksOf(repo, $"{repo}#{pr.Number}", pr.Checks))), ("mergeable", pr.Mergeable),
                    ("review", pr.Review), ("mergeCommit", pr.MergeCommit), ("mergedAt", stamp(pr.MergedAt)), ("base", pr.Base),
                    ("closes", observation.Ref));
            }
        }

        // Each repository's default branch, from the sweep's memory: a red one is a fact every open PR there is read against.
        foreach (var repo in own.Where(x => x.Node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest or PlanNodeKind.Consume)
                     .Select(x => x.Node.Repo).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (stores.CheckCounts.BaseFor(repo) is not { } known) continue;
            var (health, red) = known;
            add($"base/{repo}".ToLowerInvariant(),
                where(x => string.Equals(x.Node.Repo, repo, StringComparison.OrdinalIgnoreCase)
                           && x.Node.Kind is PlanNodeKind.Issue or PlanNodeKind.PullRequest && x.View.Status != "done"),
                ("repo", repo), ("branch", health.Branch), ("red", red is null ? "false" : "true"), ("since", red?.Since ?? health.Sha),
                ("checks", red is null ? null : string.Join(", ", red.Tests.Count > 0 ? red.Tests.Take(5) : red.Checks.Take(5))),
                ("headline", red?.SinceHeadline ?? health.Headline));
        }

        // Feeds, as observed.
        foreach (var feed in stores.ObservedNuGet.All())
        {
            add($"feed/{NuGetObservation.KeyFor(feed.Feed, feed.Package)}",
                where(x => string.Equals(x.Node.Package, feed.Package, StringComparison.OrdinalIgnoreCase)
                           && (x.Node.Kind == PlanNodeKind.Consume
                               || (x.Node.Kind == PlanNodeKind.Publish
                                   && string.Equals(x.Node.Feed ?? AssertedObservations.DefaultFeed, feed.Feed, StringComparison.OrdinalIgnoreCase)))),
                ("feed", feed.Feed), ("package", feed.Package), ("versions", string.Join(",", feed.Versions)), ("error", feed.Error));
        }

        foreach (var pin in stores.Pins.All())
        {
            add($"pin/{PackagePin.KeyFor(pin.Repo, pin.Package, pin.Branch)}".ToLowerInvariant(),
                where(x => x.Node.Kind == PlanNodeKind.Consume && string.Equals(x.Node.Repo, pin.Repo, StringComparison.OrdinalIgnoreCase)
                                                                && string.Equals(x.Node.Package, pin.Package, StringComparison.OrdinalIgnoreCase)),
                ("repo", pin.Repo), ("package", pin.Package), ("branch", pin.Branch), ("version", pin.Version));
        }

        // The GitHub sweep itself.
        add("sweep/github", [], ("until", stamp(sweep.PausedUntil)), ("unconfigured", sweep.Unconfigured ? "true" : null));
        foreach (var (repo, (since, reason)) in sweep.Failing)
        {
            add($"sweep/github/{repo}".ToLowerInvariant(), where(x => string.Equals(x.Node.Repo, repo, StringComparison.OrdinalIgnoreCase)),
                ("repo", repo), ("reason", reason), ("since", stamp(since)));
        }

        // Every node: its status, and who holds it and whether they are there.
        foreach (var x in own)
        {
            add($"node/{x.Plan}/{x.View.Id}", [at(x)],
                ("plan", x.Plan), ("node", x.View.Id), ("kind", x.View.Kind), ("title", x.View.Title), ("status", x.View.Status),
                ("holder", x.View.ClaimedBy), ("health", x.View.ClaimHealth), ("reason", x.View.ClaimHealthReason),
                ("session", x.View.ClaimSession), ("repo", x.View.Repository));
        }

        // What to act on: a person's (the plan's own needs), a free node an agent can take, and what is broken.
        foreach (var x in own)
        {
            void need(string kind, string actor, string why, string? link = null, int? pr = null, string? command = null)
                => add($"need/{x.Plan}/{x.View.Id}/{kind}", [at(x)],
                    ("plan", x.Plan), ("node", x.View.Id), ("need", kind), ("actor", actor), ("title", x.View.Title), ("why", why),
                    ("link", link), ("pr", pr?.ToString(CultureInfo.InvariantCulture)), ("command", command), ("repo", x.Node.Repo ?? x.View.Repository));

            foreach (var kind in x.View.Needs)
            {
                var open = (x.View.Prs ?? []).FirstOrDefault(pr => pr.IsOpen);
                switch (kind)
                {
                    case NodeNeeds.Merge:
                        need(kind, NeedActors.Person, open is null ? "merge" : $"merge #{open.Number}", open?.Url, open?.Number);
                        break;
                    case NodeNeeds.FixBase:
                        need(kind, NeedActors.Person, x.View.BrokeBase?.Describe() ?? "fix the red default branch", x.View.BrokeBase?.Url, x.View.BrokeBase?.Pr);
                        break;
                    case NodeNeeds.Question:
                        need(kind, NeedActors.Person, x.View.Question?.Text ?? "answer a question");
                        break;
                    default:
                        need(kind, NeedActors.Person, NeedWords.GetValueOrDefault(kind, kind));
                        break;
                }
            }

            if (x.View.Stance == Stances.Broken) need("broken", NeedActors.Any, x.View.StanceWhy ?? "broken");
            if (x.View.Launch?.Reason == LaunchReasons.Next) need("claim", NeedActors.Agent, "ready for an agent to claim");
        }

        // Asserted observations, and what the sweeps made of them, on the nodes each is about whatever its state, so a confirmation
        // names the node it confirmed (a confirmed assertion leaves the card). A package version is about the publishes it finishes.
        foreach (var assertion in stores.Assertions.All)
        {
            add($"assert/{assertion.AssertionId}",
                where(x => AssertedObservations.Concerns(assertion, x.View, x.Node,
                    version => PlanStatus.PublishTakes(x.Plan, x.Node, registry.Find(x.Plan)?.Document, version, stores.Baselines))),
                ("id", assertion.AssertionId), ("kind", assertion.Kind), ("subject", assertion.Subject), ("state", assertion.State),
                ("by", assertion.By), ("at", stamp(assertion.At)), ("detail", assertion.Detail), ("repo", assertion.Repository),
                ("number", assertion.Number?.ToString(CultureInfo.InvariantCulture)), ("feed", assertion.Feed), ("package", assertion.Package),
                ("version", assertion.Version), ("session", assertion.Session));
        }

        // Sessions, by the transitions a supervisor acts on: blocked on a prompt, and gone. A session is about the nodes it claims and
        // the nodes its Bobcat runs were tagged for (the run stamped with its id, #16/#17), and about the plans it leads, so a plan
        // filter keeps only the sessions tied to the plan (critterstack#25).
        var runs = stores.Runs.All().Where(r => r.Session is not null && r.Tag is not null).ToList();
        foreach (var session in stores.Sessions.All())
        {
            if (session.State == "stopped" && session.ObservedAt < now - SessionsFor) continue;
            var started = runs.Where(r => r.Session == session.SessionId).ToList();
            var leads = statuses.Values.Where(p => p.Lead?.Session == session.SessionId).Select(p => p.Slug).Distinct(StringComparer.Ordinal).ToList();
            add($"session/{session.SessionId}",
                where(x => x.View.ClaimSession == session.SessionId || started.Any(r => RunTag.IsForNode(r.Tag, x.Plan, x.Node.Id))),
                ("session", session.SessionId), ("state", session.State), ("cause", session.StopCause), ("waiting", session.WaitingFor),
                ("repo", session.Repository), ("name", session.Name));
            if (leads.Count > 0) facts[$"session/{session.SessionId}"] = facts[$"session/{session.SessionId}"] with { Plans = leads };
        }

        // Progress (critterstack#51): each progress, and each of its steps, by state. A progress finished an hour ago is no longer followed.
        foreach (var progress in stores.Progress)
        {
            if (progress.FinishedAt is { } finished && now - finished > Progress.ProgressReads.RecentlyFinished) continue;
            var nodes = progress.Plan is { } plan && progress.Node is { } node
                ? where(x => x.Plan == plan && x.Node.Id == node)
                : (IReadOnlyList<SupervisorNode>)[];
            add($"progress/{progress.ProgressId}", nodes,
                ("id", progress.ProgressId), ("name", progress.Name), ("state", progress.State), ("session", progress.Session),
                ("by", progress.By), ("repo", progress.Repository), ("message", progress.Message));
            foreach (var step in progress.Steps.Where(x => x.StateReported))
            {
                add($"progress/{progress.ProgressId}#{step.Id}", nodes,
                    ("id", progress.ProgressId), ("name", progress.Name), ("step", step.Id), ("title", step.Title), ("state", step.State),
                    ("session", progress.Session), ("repo", progress.Repository), ("note", step.Note));
            }
        }

        // Merge-when-green requests (critterstack#39), as each node's card carries them.
        foreach (var x in own.Where(x => x.View.MergeRequest is not null))
        {
            var request = x.View.MergeRequest!;
            add($"merge/{x.Plan}/{x.View.Id}", [at(x)],
                ("state", request.State), ("pr", request.Pr?.ToString(CultureInfo.InvariantCulture)), ("head", request.Head), ("by", request.By),
                ("reason", request.Reason), ("method", request.Method), ("repo", x.View.Repository),
                ("requested", stamp(request.RequestedAt)));
        }

        return facts;
    }

    /// <summary>What a person owes, in a few words, for a need with nothing more particular to say.</summary>
    public static IReadOnlyDictionary<string, string> NeedWords { get; } = new Dictionary<string, string>
    {
        [NodeNeeds.Partial] = "accept or send back partial work",
        [NodeNeeds.Findings] = "decide findings",
        [NodeNeeds.Person] = "a person's step is ready",
        [NodeNeeds.Publish] = "publish to the real feed",
        [NodeNeeds.Bump] = "bump a package",
        [NodeNeeds.Align] = "align a version",
        [NodeNeeds.Bind] = "bind an issue",
        [NodeNeeds.MergeRefused] = "look at a merge critterstack stopped"
    };

    public static string PrKey(string repo, int number) => $"pr/{repo}#{number}".ToLowerInvariant();
    public static string PrUrl(string repo, int number) => $"https://github.com/{repo}/pull/{number}";
    public static string IssueUrl(string repo, int number) => $"https://github.com/{repo}/issues/{number}";

    /// <summary>A rollup state as passed, failed, running or none.</summary>
    public static string ChecksClass(string? checks) => checks switch
    {
        "success" => "passed",
        "failure" or "error" => "failed",
        "pending" or "expected" => "running",
        _ => "none"
    };

    private static string? stamp(DateTimeOffset? at) => at?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? time(string? text)
        => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;

    private static int? number(string? text) => int.TryParse(text, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The needs open in <paramref name="facts"/>, as a snapshot carries them.</summary>
    public static IReadOnlyList<SupervisorEvent> OpenNeeds(IReadOnlyDictionary<string, SupervisorFact> facts, DateTimeOffset at)
        => facts.Values.Where(f => f.Key.StartsWith("need/", StringComparison.Ordinal))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => needEvent(SupervisorKinds.NeedAppeared, f.Fields, f.Nodes, at))
            .ToList();

    /// <summary>
    /// The events that move <paramref name="before"/> to <paramref name="now"/>, in a stable order. <paramref name="since"/> is
    /// when <paramref name="before"/> was taken: a pull request first seen already merged is reported only if it merged after it.
    /// </summary>
    public static IReadOnlyList<SupervisorEvent> Diff(IReadOnlyDictionary<string, Dictionary<string, string?>> before,
        IReadOnlyDictionary<string, SupervisorFact> now, DateTimeOffset at, DateTimeOffset since)
    {
        var events = new List<SupervisorEvent>();
        foreach (var key in now.Keys.Concat(before.Keys).Distinct(StringComparer.Ordinal).OrderBy(order).ThenBy(x => x, StringComparer.Ordinal))
        {
            var was = before.GetValueOrDefault(key);
            var fact = now.GetValueOrDefault(key);
            var prefix = key[..key.IndexOf('/')];
            events.AddRange(prefix switch
            {
                "pr" => pullRequest(was, fact, at, since),
                "issue" => issue(was, fact, at),
                "base" => baseBranch(was, fact, at),
                "feed" => feed(was, fact, at),
                "pin" => pin(was, fact, at),
                "sweep" => sweep(key, was, fact, at),
                "node" => node(was, fact, at),
                "need" => need(was, fact, at),
                "assert" => assertion(was, fact, at),
                "session" => session(was, fact, at),
                "progress" => progress(was, fact, at),
                "merge" => merge(was, fact, at),
                _ => []
            });
        }

        return events;

        // The monitors' facts first, then what they did to the plans, then the needs that follow from it.
        static int order(string key) => key.StartsWith("sweep/", StringComparison.Ordinal) ? 0
            : key.StartsWith("assert/", StringComparison.Ordinal) ? 1
            : key.StartsWith("need/", StringComparison.Ordinal) ? 4
            : key.StartsWith("node/", StringComparison.Ordinal) ? 3
            : 2;
    }

    private static string? field(IReadOnlyDictionary<string, string?>? fields, string name) => fields?.GetValueOrDefault(name);

    private static SupervisorEvent github(string kind, SupervisorFact fact, DateTimeOffset at, string summary)
        => new()
        {
            Kind = kind, At = at, Source = "github", Summary = summary, Nodes = fact.Nodes,
            Repository = fact["repo"], Url = fact["url"],
            Pr = fact.Key.StartsWith("pr/", StringComparison.Ordinal) ? number(fact["number"]) : null,
            Issue = fact.Key.StartsWith("issue/", StringComparison.Ordinal) ? number(fact["number"]) : null
        };

    private static IEnumerable<SupervisorEvent> pullRequest(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at, DateTimeOffset since)
    {
        if (fact is null) yield break;
        var name = $"{fact["repo"]}#{fact["number"]}";
        var state = fact["state"];
        var head = fact["head"];
        bool open(string? s) => s is "open" or "draft";

        if (was is null)
        {
            if (open(state))
                yield return github(SupervisorKinds.PrOpened, fact, at, $"{name} opened{(state == "draft" ? " as a draft" : "")}") with
                {
                    Sha = head, State = state, Branch = fact["base"]
                };
            else if (state == "merged" && time(fact["mergedAt"]) is { } merged && merged > since)
                yield return github(SupervisorKinds.PrMerged, fact, at, $"{name} merged") with { Sha = fact["mergeCommit"] ?? head, State = state };
            yield break;
        }

        var before = field(was, "state");
        if (before != state)
        {
            if (state == "merged")
            {
                yield return github(SupervisorKinds.PrMerged, fact, at, $"{name} merged") with
                {
                    Sha = fact["mergeCommit"] ?? head, State = state, From = before, Branch = fact["base"]
                };
                yield break;
            }

            if (state == "closed" && open(before))
            {
                yield return github(SupervisorKinds.PrClosed, fact, at, $"{name} closed without merging") with { Sha = head, State = state, From = before };
                yield break;
            }

            if (open(state) && before is "closed")
                yield return github(SupervisorKinds.PrReopened, fact, at, $"{name} reopened") with { Sha = head, State = state, From = before };
            else if (state == "open" && before == "draft")
                yield return github(SupervisorKinds.PrReady, fact, at, $"{name} is ready for review") with { Sha = head, State = state, From = before };
        }

        if (!open(state)) yield break;

        var pushed = head is not null && field(was, "head") is { } earlier && !string.Equals(head, earlier, StringComparison.OrdinalIgnoreCase);
        if (pushed)
            yield return github(SupervisorKinds.PrPushed, fact, at, $"{name} has a new head {shortSha(head)}") with
            {
                Sha = head, From = field(was, "head")
            };

        var checks = fact["checks"];
        if ((checks != field(was, "checks") || pushed) && checks is "passed" or "failed")
            yield return github(checks == "passed" ? SupervisorKinds.ChecksPassed : SupervisorKinds.ChecksFailed, fact, at,
                $"{name} CI {(checks == "passed" ? "passed" : "failed")} at {shortSha(head)}") with
            {
                Sha = head, State = checks, From = field(was, "checks")
            };

        var mergeable = fact["mergeable"];
        if (mergeable != field(was, "mergeable"))
        {
            if (mergeable == "conflicting")
                yield return github(SupervisorKinds.PrConflicting, fact, at, $"{name} conflicts with {fact["base"] ?? "its base"}") with
                {
                    Sha = head, State = mergeable, Branch = fact["base"]
                };
            else if (mergeable == "mergeable" && field(was, "mergeable") == "conflicting")
                yield return github(SupervisorKinds.PrMergeable, fact, at, $"{name} no longer conflicts") with { Sha = head, State = mergeable };
        }

        if (fact["review"] is { } review && review != field(was, "review"))
            yield return github(SupervisorKinds.PrReviewed, fact, at, $"{name} review: {review.Replace('_', ' ')}") with
            {
                Sha = head, State = review, From = field(was, "review")
            };
    }

    private static IEnumerable<SupervisorEvent> issue(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null || was is null) yield break;
        var name = $"{fact["repo"]}#{fact["number"]}";
        var (before, state) = (field(was, "state"), fact["state"]);
        if (before == state) yield break;

        if (state == "closed") yield return github(SupervisorKinds.IssueClosed, fact, at, $"{name} closed") with { State = state, From = before };
        else if (state == "open" && before == "closed") yield return github(SupervisorKinds.IssueReopened, fact, at, $"{name} reopened") with { State = state, From = before };
    }

    private static IEnumerable<SupervisorEvent> baseBranch(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null) yield break;
        var red = fact["red"] == "true";
        var wasRed = field(was, "red") == "true";
        if (red == wasRed) yield break;
        if (!red && was is null) yield break;

        yield return new SupervisorEvent
        {
            Kind = red ? SupervisorKinds.BaseRed : SupervisorKinds.BaseGreen, At = at, Source = "github", Nodes = fact.Nodes,
            Repository = fact["repo"], Branch = fact["branch"], Sha = fact["since"], State = red ? "red" : "green",
            Summary = red
                ? $"{fact["repo"]} {fact["branch"]} is red since {shortSha(fact["since"])}{(fact["headline"] is { } h ? $" '{h}'" : "")}"
                : $"{fact["repo"]} {fact["branch"]} is green again",
            Detail = red ? fact["checks"] : null
        };
    }

    private static IEnumerable<SupervisorEvent> feed(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null || was is null) yield break;

        var before = (field(was, "versions") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shipped = (fact["versions"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(v => !before.Contains(v))
            .OrderBy(v => PackageVersion.TryParse(v))
            .ToList();
        foreach (var version in shipped)
        {
            yield return new SupervisorEvent
            {
                Kind = SupervisorKinds.PackagePublished, At = at, Source = "feed", Nodes = fact.Nodes,
                Feed = fact["feed"], Package = fact["package"], Version = version,
                Summary = $"{fact["package"]} {version} is on {fact["feed"]}"
            };
        }

        var (error, earlier) = (fact["error"], field(was, "error"));
        if (error is not null && earlier is null)
            yield return new SupervisorEvent
            {
                Kind = SupervisorKinds.SweepFailing, At = at, Source = "feed", Nodes = fact.Nodes, Feed = fact["feed"], Package = fact["package"],
                Summary = $"the feed sweep cannot read {fact["package"]} on {fact["feed"]}", Detail = error
            };
        else if (error is null && earlier is not null)
            yield return new SupervisorEvent
            {
                Kind = SupervisorKinds.SweepRecovered, At = at, Source = "feed", Nodes = fact.Nodes, Feed = fact["feed"], Package = fact["package"],
                Summary = $"the feed sweep reads {fact["package"]} on {fact["feed"]} again"
            };
    }

    private static IEnumerable<SupervisorEvent> pin(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null || was is null || fact["version"] == field(was, "version")) yield break;

        yield return new SupervisorEvent
        {
            Kind = SupervisorKinds.PinMoved, At = at, Source = "github", Nodes = fact.Nodes,
            Repository = fact["repo"], Package = fact["package"], Branch = fact["branch"], Version = fact["version"], From = field(was, "version"),
            Summary = $"{fact["repo"]} pins {fact["package"]} at {fact["version"] ?? "nothing"}{(fact["branch"] is { } b ? $" on {b}" : "")}"
        };
    }

    private static IEnumerable<SupervisorEvent> sweep(string key, Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (key == "sweep/github")
        {
            if (fact is null) yield break;
            var (until, before) = (time(fact["until"]), time(field(was, "until")));
            if (until is not null && before is null)
                yield return new SupervisorEvent
                {
                    Kind = SupervisorKinds.SweepThrottled, At = at, Source = "github", Until = until,
                    Summary = $"GitHub's rate limit is spent: the sweep resumes at {until:u}"
                };
            else if (until is null && before is not null)
                yield return new SupervisorEvent
                {
                    Kind = SupervisorKinds.SweepResumed, At = at, Source = "github", Summary = "the GitHub sweep is reading again"
                };

            if (fact["unconfigured"] == "true" && field(was, "unconfigured") != "true")
                yield return new SupervisorEvent
                {
                    Kind = SupervisorKinds.SweepFailing, At = at, Source = "github", Summary = "the GitHub sweep has no token",
                    Detail = GitHubSweepHealth.NoToken
                };
            yield break;
        }

        if (fact is not null && was is null)
            yield return new SupervisorEvent
            {
                Kind = SupervisorKinds.SweepFailing, At = at, Source = "github", Nodes = fact.Nodes, Repository = fact["repo"],
                Summary = $"the GitHub sweep is failing for {fact["repo"]}", Detail = fact["reason"]
            };
        else if (fact is null && was is not null)
            yield return new SupervisorEvent
            {
                Kind = SupervisorKinds.SweepRecovered, At = at, Source = "github", Repository = field(was, "repo"),
                Summary = $"the GitHub sweep reads {field(was, "repo")} again"
            };
    }

    private static IEnumerable<SupervisorEvent> node(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null || was is null) yield break;
        var name = $"{fact["plan"]}/{fact["node"]}";

        SupervisorEvent of(string kind, string summary) => new()
        {
            Kind = kind, At = at, Source = "plans", Nodes = fact.Nodes, Summary = summary, Repository = fact["repo"], Session = fact["session"]
        };

        if (fact["status"] != field(was, "status"))
            yield return of(SupervisorKinds.NodeStatus, $"{name} is {fact["status"]} (was {field(was, "status")})") with
            {
                State = fact["status"], From = field(was, "status")
            };

        var (holder, before) = (fact["holder"], field(was, "holder"));
        if (holder != before)
        {
            if (holder is not null)
                yield return of(SupervisorKinds.NodeClaimed, $"{name} claimed by {holder}") with { By = holder, From = before };
            else
                yield return of(SupervisorKinds.NodeReleased, $"{before} no longer holds {name}") with { By = before, Session = field(was, "session") };
            yield break;
        }

        if (holder is null) yield break;
        var (health, wasHealth) = (fact["health"], field(was, "health"));
        if (health == wasHealth) yield break;
        var troubled = health is Sessions.ClaimHealth.Stalled or Sessions.ClaimHealth.Orphaned;
        var recovered = health == Sessions.ClaimHealth.Held && wasHealth is Sessions.ClaimHealth.Stalled or Sessions.ClaimHealth.Orphaned;
        if (troubled || recovered)
            yield return of(SupervisorKinds.ClaimHealth, $"{holder}'s claim on {name} is {health}") with
            {
                State = health, From = wasHealth, By = holder, Detail = fact["reason"]
            };
    }

    private static SupervisorEvent needEvent(string kind, IReadOnlyDictionary<string, string?> fields, IReadOnlyList<SupervisorNode> nodes, DateTimeOffset at)
    {
        var name = $"{fields.GetValueOrDefault("plan")}/{fields.GetValueOrDefault("node")}";
        var need = fields.GetValueOrDefault("need");
        var why = fields.GetValueOrDefault("why");
        return new SupervisorEvent
        {
            Type = SupervisorTypes.Need, Kind = kind, At = at, Source = "plans",
            Nodes = nodes.Count > 0 ? nodes : [new SupervisorNode(fields.GetValueOrDefault("plan") ?? "", fields.GetValueOrDefault("node") ?? "")],
            Need = need, Actor = fields.GetValueOrDefault("actor"), Url = fields.GetValueOrDefault("link"), Pr = number(fields.GetValueOrDefault("pr")),
            Command = fields.GetValueOrDefault("command"), Repository = fields.GetValueOrDefault("repo"), Detail = why,
            Summary = kind == SupervisorKinds.NeedAppeared
                ? $"{name} needs {need}: {why} ({fields.GetValueOrDefault("title")})"
                : $"{name} no longer needs {need}"
        };
    }

    private static IEnumerable<SupervisorEvent> need(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is not null && was is null) yield return needEvent(SupervisorKinds.NeedAppeared, fact.Fields, fact.Nodes, at);
        else if (fact is null && was is not null) yield return needEvent(SupervisorKinds.NeedCleared, was, [], at);
    }

    private static IEnumerable<SupervisorEvent> assertion(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null) yield break;
        var (state, before) = (fact["state"], field(was, "state"));
        if (state == before) yield break;

        SupervisorEvent of(string kind, string summary) => new()
        {
            Kind = kind, At = at, Source = "assertion", Nodes = fact.Nodes, Summary = summary, By = fact["by"], State = fact["state"],
            From = before, Repository = fact["repo"], Pr = fact["kind"] == AssertedKinds.PrMerged ? number(fact["number"]) : null,
            Issue = fact["kind"] == AssertedKinds.IssueClosed ? number(fact["number"]) : null, Feed = fact["feed"], Package = fact["package"],
            Version = fact["version"], Session = fact["session"], Detail = fact["detail"], Tag = fact["kind"]
        };

        var said = $"{fact["kind"]} {fact["subject"]}";
        if (was is null || state == AssertionStates.Pending)
            yield return of(SupervisorKinds.AssertionRecorded, $"{fact["by"]} asserted {said}") with { State = AssertionStates.Pending };

        if (state == AssertionStates.Confirmed)
            yield return of(SupervisorKinds.AssertionConfirmed, $"the sweep confirmed {said}, asserted by {fact["by"]}");
        else if (state == AssertionStates.Contradicted)
            yield return of(SupervisorKinds.AssertionContradicted, $"the sweep contradicted {said}, asserted by {fact["by"]}: {fact["detail"]}");
    }

    private static IEnumerable<SupervisorEvent> progress(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null) yield break;
        var state = fact["state"];
        if (was is not null && field(was, "state") == state) yield break;

        var draft = new SupervisorEvent
        {
            At = at, Source = "progress", Nodes = fact.Nodes, Progress = fact["id"], Name = fact["name"], Session = fact["session"],
            Repository = fact["repo"], State = state, From = field(was, "state"), Url = $"/api/progress/{fact["id"]}"
        };

        if (fact["step"] is { } step)
        {
            yield return draft with
            {
                Kind = SupervisorKinds.ProgressStep, Step = step,
                Summary = $"{fact["name"]}: {fact["title"]} {state}{(fact["note"] is { } note ? $" ({note})" : "")}"
            };
            yield break;
        }

        if (was is null && state == Progress.ProgressStates.Running)
            yield return draft with { Kind = SupervisorKinds.ProgressStarted, From = null, Summary = $"{fact["name"]} started" };
        else if (state != Progress.ProgressStates.Running)
            yield return draft with { Kind = SupervisorKinds.ProgressFinished, Summary = $"{fact["name"]} finished {state}{(fact["message"] is { } m ? $": {m}" : "")}" };
    }

    private static IEnumerable<SupervisorEvent> merge(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null) yield break;
        var state = fact["state"];
        // A new request after one ended is a request again, even in the same state.
        var again = was is not null && field(was, "requested") != fact["requested"];
        if (state == field(was, "state") && !again) yield break;

        var pr = number(fact["pr"]);
        var draft = new SupervisorEvent
        {
            At = at, Source = "merge", Nodes = fact.Nodes, Repository = fact["repo"], Pr = pr, Sha = fact["head"], By = fact["by"], State = state,
            From = field(was, "state"), Url = pr is { } n && fact["repo"] is { } repo ? PrUrl(repo, n) : null
        };
        var node = fact.Nodes.FirstOrDefault() is { } x ? $"{x.Plan}/{x.Node}" : "a node";
        var named = pr is { } prNumber ? $"#{prNumber}" : $"{node}'s PR";

        switch (state)
        {
            case Merging.MergeRequestStates.Waiting:
                yield return draft with { Kind = SupervisorKinds.MergeRequested, Summary = $"{fact["by"]} asked critterstack to merge {named} ({node}) once green" };
                break;
            case Merging.MergeRequestStates.Merged:
                yield return draft with
                {
                    Kind = SupervisorKinds.Merged, Detail = fact["method"],
                    Summary = $"{named} ({node}) merged at {shortSha(fact["head"])}{(fact["method"] is { } method ? $" ({method})" : "")}"
                };
                break;
            case Merging.MergeRequestStates.Refused:
                yield return draft with
                {
                    Kind = SupervisorKinds.MergeRefused, Detail = fact["reason"],
                    Summary = $"critterstack did not merge {named} ({node}): {fact["reason"]}"
                };
                break;
        }
    }

    private static IEnumerable<SupervisorEvent> session(Dictionary<string, string?>? was, SupervisorFact? fact, DateTimeOffset at)
    {
        if (fact is null) yield break;
        var (state, before) = (fact["state"], field(was, "state"));
        if (state == before) yield break;
        if (state is not ("awaiting-input" or "stopped") && before != "awaiting-input") yield break;
        if (was is null && state != "awaiting-input") yield break;

        yield return new SupervisorEvent
        {
            Kind = SupervisorKinds.SessionState, At = at, Source = "sessions", Nodes = fact.Nodes, Plans = fact.Plans, Session = fact["session"],
            Repository = fact["repo"], State = state, From = before,
            Detail = state == "awaiting-input" ? fact["waiting"] : state == "stopped" ? fact["cause"] : null,
            Summary = state switch
            {
                "awaiting-input" => $"session {fact["name"] ?? fact["session"]} is waiting on {fact["waiting"] ?? "input"}",
                "stopped" => $"session {fact["name"] ?? fact["session"]} stopped{(fact["cause"] is { } c ? $" ({c})" : "")}",
                _ => $"session {fact["name"] ?? fact["session"]} is {state} again"
            }
        };
    }

    private static string shortSha(string? sha) => sha is { Length: >= 7 } ? sha[..7] : sha ?? "?";
}
