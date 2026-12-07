using System.Text.Json;
using System.Text.Json.Serialization;

namespace CritterStack.Coordination.Supervisor;

/// <summary>The four types of message on the supervisor stream (critterstack#8).</summary>
public static class SupervisorTypes
{
    /// <summary>A fact: CI went red, a version shipped, a session stalled.</summary>
    public const string Activity = "activity";

    /// <summary>Something to act on, which appears and later clears.</summary>
    public const string Need = "need";

    /// <summary>The present, for a client the stream cannot replay to: the open needs and the facts kept only in memory.</summary>
    public const string Snapshot = "snapshot";

    /// <summary>About the stream itself: stored events dropped by retention before the client's cursor.</summary>
    public const string Log = "log";
}

/// <summary>Every <see cref="SupervisorEvent.Kind"/>, by where it comes from. A kind is a contract: one is added, never renamed.</summary>
public static class SupervisorKinds
{
    // GitHub, stored.
    public const string PrOpened = "pr-opened";
    public const string PrPushed = "pr-pushed";
    public const string PrReady = "pr-ready";
    public const string PrMerged = "pr-merged";
    public const string PrClosed = "pr-closed";
    public const string PrReopened = "pr-reopened";
    public const string PrConflicting = "pr-conflicting";
    public const string PrMergeable = "pr-mergeable";
    public const string PrReviewed = "pr-reviewed";
    public const string ChecksPassed = "checks-passed";
    public const string ChecksFailed = "checks-failed";
    public const string IssueClosed = "issue-closed";
    public const string IssueReopened = "issue-reopened";
    public const string BaseRed = "base-red";
    public const string BaseGreen = "base-green";

    // Feeds and pins, stored.
    public const string PackagePublished = "package-published";
    public const string PinMoved = "pin-moved";

    // The sweeps themselves, stored.
    public const string SweepThrottled = "sweep-throttled";
    public const string SweepResumed = "sweep-resumed";
    public const string SweepFailing = "sweep-failing";
    public const string SweepRecovered = "sweep-recovered";

    // Plans, claims and sessions, stored.
    public const string NodeStatus = "node-status";
    public const string NodeClaimed = "node-claimed";
    public const string NodeReleased = "node-released";
    public const string ClaimHealth = "claim-health";
    public const string SessionState = "session-state";

    // Asserted observations, stored.
    public const string AssertionRecorded = "assertion-recorded";
    public const string AssertionConfirmed = "assertion-confirmed";
    public const string AssertionContradicted = "assertion-contradicted";

    // A script's or an agent's progress (critterstack#51), stored; its inner count moving is the ephemeral progress-tick.
    public const string ProgressStarted = "progress-started";
    public const string ProgressStep = "progress-step";
    public const string ProgressFinished = "progress-finished";
    public const string ProgressTick = "progress-tick";

    // Merge-when-green (critterstack#39), stored: an agent asked critterstack to merge a node's PR once green, critterstack merged it, or
    // it stopped and handed the merge to a person.
    public const string MergeRequested = "merge-requested";
    public const string Merged = "merged";
    public const string MergeRefused = "merge-refused";

    // Needs, stored.
    public const string NeedAppeared = "need-appeared";
    public const string NeedCleared = "need-cleared";

    // Kept only in memory, so ephemeral.
    public const string CiProgress = "ci-progress";
    public const string RunStarted = "run-started";
    public const string RunProgressed = "run-progressed";
    public const string RunFinished = "run-finished";
    public const string SessionActivity = "session-activity";

    // The stream's own.
    public const string Snapshot = "snapshot";
    public const string Truncated = "truncated";
}

/// <summary>Who acts on a need.</summary>
public static class NeedActors
{
    /// <summary>A person's checkpoint: a merge under manual review, a question, partial work.</summary>
    public const string Person = "person";

    /// <summary>Work an agent can take: a ready node nobody holds.</summary>
    public const string Agent = "agent";

    /// <summary>Something broken that whoever supervises looks at: an orphaned claim, a red PR nobody is on.</summary>
    public const string Any = "any";
}

/// <summary>A plan node an event affects, with its status when the event was made.</summary>
public record SupervisorNode(string Plan, string Node, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null);

/// <summary>CI checks, or a run's scenarios: how many are running, passed and failed, of the total. A run's total is null while
/// its size is not known (a suite that announces no count until it ends), never the count so far.</summary>
public record SupervisorCounts(int Running, int Passed, int Failed, int? Total);

/// <summary>
/// One message on the supervisor stream, contract version <see cref="SupervisorLog.ContractVersion"/>. Every field but the first
/// eight is optional and left out of the JSON when it does not apply; each kind's fields are in <c>docs/reference/events.md</c>.
/// Carries enough to act on with no second call: the repository and PR or the package and version, the commit, and the plan nodes.
/// </summary>
public record SupervisorEvent
{
    /// <summary>The event's cursor: pass it back to resume after it. <c>{stored}.{ephemeral}.{epoch}</c>.</summary>
    public string Id { get; init; } = "";

    /// <summary>The contract version.</summary>
    public int V { get; init; } = SupervisorLog.ContractVersion;

    /// <summary><see cref="SupervisorTypes"/>.</summary>
    public string Type { get; init; } = SupervisorTypes.Activity;

    /// <summary><see cref="SupervisorKinds"/>.</summary>
    public string Kind { get; init; } = "";

    /// <summary>Kept only in memory: never replayed after a restart, and a client that missed it gets a snapshot instead.</summary>
    public bool Ephemeral { get; init; }

    public DateTimeOffset At { get; init; }

    /// <summary>One line a person can read.</summary>
    public string Summary { get; init; } = "";

    /// <summary>The nodes this is about, across plans; empty for a fact about no node (a sweep throttled).</summary>
    public IReadOnlyList<SupervisorNode> Nodes { get; init; } = [];

    /// <summary>On a session's event: the plans the session leads, which it is about with no node of theirs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? Plans { get; init; }

    /// <summary><c>github</c>, <c>feed</c>, <c>plans</c>, <c>sessions</c>, <c>bobcat</c>, <c>assertion</c> or <c>stream</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Source { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Repository { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Pr { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Issue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Url { get; init; }

    /// <summary>The commit: a PR's head, a merge's commit, where a default branch turned red.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Sha { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Branch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Feed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Package { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Version { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Session { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? RunId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Tag { get; init; }

    /// <summary>The state now, in the source's vocabulary; <see cref="From"/> the state before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? State { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? From { get; init; }

    /// <summary>On a <c>progress-*</c> event: the progress's id, its name and the step it is about (critterstack#51).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Progress { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Name { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Step { get; init; }

    /// <summary>On <c>progress-tick</c>: how far the step is inside it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Done { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Total { get; init; }

    /// <summary>On a need: its kind, as the plan's needs name it (<c>merge</c>, <c>bind</c>…), or <c>claim</c> / <c>broken</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Need { get; init; }

    /// <summary>On a need: who acts on it (<see cref="NeedActors"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Actor { get; init; }

    /// <summary>On a need, when the action is a command: the exact command.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Command { get; init; }

    /// <summary>Who said it: the agent behind an asserted observation, the holder of a claim.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? By { get; init; }

    /// <summary>On <c>sweep-throttled</c>: when the rate limit resets.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? Until { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SupervisorCounts? Counts { get; init; }

    /// <summary>On <c>ci-progress</c>: each failed check and how it ended (<c>failure</c>, <c>cancelled</c>, <c>timed_out</c>, …), so a
    /// job cancelled at its time cap can be told from a failure without asking GitHub (critterstack#38). Absent when none failed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<GitHub.FailedCheck>? FailedChecks { get; init; }

    /// <summary>More words: the failing checks, a sweep's error, what a contradicting sweep saw.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Detail { get; init; }

    /// <summary>On a snapshot: the present, as events of the kinds above with no id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<SupervisorEvent>? Snapshot { get; init; }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>
/// A position on the stream. Stored events are numbered from 1 and the number survives a restart; ephemeral events are numbered
/// in memory, within one run of the server (its <see cref="Epoch"/>). A plain number is a stored position with no ephemeral one.
/// </summary>
public readonly record struct SupervisorCursor(long Stored, long? Ephemeral = null, string? Epoch = null)
{
    public override string ToString() => Ephemeral is null || Epoch is null ? $"{Stored}" : $"{Stored}.{Ephemeral}.{Epoch}";

    /// <summary>Null or empty is "now". False for anything else that is not a cursor.</summary>
    public static bool TryParse(string? text, out SupervisorCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrWhiteSpace(text)) return true;

        var parts = text.Trim().Split('.');
        if (!long.TryParse(parts[0], out var stored) || stored < 0) return false;
        switch (parts.Length)
        {
            case 1:
                cursor = new SupervisorCursor(stored);
                return true;
            case 3 when long.TryParse(parts[1], out var ephemeral) && ephemeral >= 0 && parts[2].Length > 0:
                cursor = new SupervisorCursor(stored, ephemeral, parts[2]);
                return true;
            default:
                return false;
        }
    }
}

/// <summary>What one read of the stream gives back: the events after the cursor, and the cursor to pass next.</summary>
public record SupervisorPage(IReadOnlyList<SupervisorEvent> Events, string Cursor, bool TimedOut = false);
