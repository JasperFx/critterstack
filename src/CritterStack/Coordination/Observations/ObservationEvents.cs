using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.Observations;

// The OBSERVED side of the coordination context, as events. One stream per observed subject;
// one event per CHANGE — the pollers' change-detection seam is exactly where these are emitted,
// so a re-poll that sees the same thing appends nothing (idempotent by construction), and the
// stream reads as "what did the source say, and when did it change its mind". Provenance is
// structural: these are the only events the pollers ever write, and agents never write them.

/// <summary>GitHub said something new about "org/repo#n". Stream: <c>github/{ref}</c>.</summary>
public record GitHubIssueObserved(GitHubObservation Observation);

/// <summary>A feed's version list for one package changed. Stream: <c>nuget/{feed}/{package}</c>.</summary>
public record PackageFeedObserved(NuGetObservation Observation);

/// <summary>A repository's committed pin for one package changed. Stream: <c>pin/{repo}|{package}</c>.</summary>
public record PackagePinObserved(PackagePin Pin);

/// <summary>
/// The Bobcat viewer's run list, or why we couldn't ask, carrying the WHOLE list. Written before
/// And kept only so those streams still fold; nothing appends it now (see
/// <see cref="BobcatRunsChanged"/>).
/// </summary>
public record BobcatRunsObserved(BobcatObservation Observation);

/// <summary>The whole folded verdict window. Written before the change events and kept only so those streams
/// still fold; nothing appends it now (see <see cref="SpecEvidenceChanged"/>).</summary>
public record SpecEvidenceObserved(SpecEvidenceObservation Observation);

/// <summary>
/// What changed in the Bobcat viewer's run list since the last change. One stream
/// (<c>bobcat/runs</c>), mirroring the wire's recent-runs window rather than inventing per-run
/// history — the history of a run is Bobcat's to keep, and drill-in links there. So a run Bobcat
/// forgets (a viewer restart, a run scrolling off) is <see cref="Removed"/> and drops out of the
/// evidence, exactly as it does on the wire.
/// </summary>
/// <remarks>
/// It carried the whole window until the change events, appended again on every change: 8 GB on one box.
/// The snapshot already holds the window, so the event only needs to say how it moved.
/// <see cref="Changed"/> holds runs <see cref="Bobcat.BobcatRun.Settled"/>, the same form the
/// snapshot keeps.
/// </remarks>
public record BobcatRunsChanged(
    IReadOnlyList<BobcatRun> Changed,
    IReadOnlyList<Guid> Removed,
    string? Error,
    DateTimeOffset ObservedAt);

/// <summary>
/// The verdicts that move the folded spec evidence: exactly the ones that win
/// <see cref="SpecEvidenceObservation.MergedWith"/> and differ from what the snapshot holds, so
/// folding them gives the same evidence folding the whole window would. The window is up to 5 MB;
/// this is usually a handful of verdicts.
/// </summary>
public record SpecEvidenceChanged(
    IReadOnlyList<SpecVerdict> Changed,
    string? Error,
    DateTimeOffset ObservedAt);

/// <summary>
/// A Claude Code session on this box changed state — the fourth observed source (issue #10).
/// Stream: <c>session/{sessionId}</c>, one per session, because a session id is a first-class key
/// here: it is what a claim names, what a deep link addresses, and what the session-memory layer
/// (issue #4) will hang its asserted half off.
///
/// <para>
/// Observed like the rest, and idempotent for the same reason — but note what the change detection
/// deliberately ignores (see <see cref="AgentSessionObservation.SameAs"/>): a running agent's
/// transcript ticks constantly, and only TRANSITIONS are news.
/// </para>
/// </summary>
public record AgentSessionObserved(AgentSessionObservation Observation);

/// <summary>
/// The feed state a publish node's bump is measured from, captured once on first observation.
/// Stream: <c>baseline/{plan}/{nodeId}</c>. This IS "the observation stream started here" — the
/// thing the JSON file used to approximate.
/// </summary>
public record PublishBaselineCaptured(string Plan, string NodeId, string BaselineVersion, DateTimeOffset At);

// ---------------------------------------------------------------------------------------------
// Inline snapshots — one document per stream, each just "the latest observation". They exist so
// the read side loads a handful of rows instead of replaying streams, and so a handler can
// decide "did this change?" against the current state with a plain [Entity] load. Self-
// aggregating (Projections.Snapshot<T>), so no projection class and no store named.
// ---------------------------------------------------------------------------------------------

public class GitHubIssueState
{
    public static string KeyFor(string @ref) => $"github/{@ref}";

    public string Id { get; set; } = null!;
    public GitHubObservation Latest { get; set; } = null!;

    public void Apply(GitHubIssueObserved e)
    {
        Id = KeyFor(e.Observation.Ref);
        Latest = e.Observation;
    }
}

public class PackageFeedState
{
    public static string KeyFor(string feed, string package) => $"nuget/{NuGetObservation.KeyFor(feed, package)}";

    public string Id { get; set; } = null!;
    public NuGetObservation Latest { get; set; } = null!;

    public void Apply(PackageFeedObserved e)
    {
        Id = KeyFor(e.Observation.Feed, e.Observation.Package);
        Latest = e.Observation;
    }
}

public class PackagePinState
{
    /// <summary>One stream per (repo, package) on the default branch, as before named branches; a pin read from a named branch
    /// is its own stream, so a stale default-branch read and a stale integration-branch read are never one fact.</summary>
    public static string KeyFor(string repo, string package, string? branch = null) => $"pin/{PackagePin.KeyFor(repo, package, branch)}";

    public string Id { get; set; } = null!;
    public PackagePin Latest { get; set; } = null!;

    public void Apply(PackagePinObserved e)
    {
        Id = KeyFor(e.Pin.Repo, e.Pin.Package, e.Pin.Branch);
        Latest = e.Pin;
    }
}

public class BobcatRunsState
{
    public const string Key = "bobcat/runs";

    public string Id { get; set; } = Key;
    public BobcatObservation Latest { get; set; } = null!;

    public void Apply(BobcatRunsObserved e)
    {
        Id = Key;
        Latest = e.Observation;
    }

    public void Apply(BobcatRunsChanged e)
    {
        Id = Key;
        Latest = (Latest ?? BobcatObservation.None).Applying(e);
    }
}

public class SpecEvidenceState
{
    public const string Key = "bobcat/specs";

    public string Id { get; set; } = Key;
    public SpecEvidenceObservation Latest { get; set; } = null!;

    /// <summary>
    /// Folds rather than replaces (issue #33). The sweep reports what the Bobcat viewer can
    /// currently see, and that is a recent-runs window — so replacing made a slice's done-ness
    /// evaporate the moment its run scrolled off, and made a host restart forget everything.
    /// </summary>
    public void Apply(SpecEvidenceObserved e)
    {
        Id = Key;
        Latest = (Latest ?? SpecEvidenceObservation.None).MergedWith(e.Observation);
    }

    public void Apply(SpecEvidenceChanged e)
    {
        Id = Key;
        Latest = (Latest ?? SpecEvidenceObservation.None)
            .MergedWith(new SpecEvidenceObservation(e.Changed, e.Error, e.ObservedAt));
    }

    /// <summary>
    /// This document as today's fold would hold it: forwarded plain tests left out (critterstack#18). A document written
    /// before keeps them until the store folds its next change (a sweep that finds anything new, or an error, appends
    /// one), so this is what <see cref="ObservationCompactor"/> compares with the stream's fold: that difference is the
    /// prune, not a disagreement.
    /// </summary>
    public SpecEvidenceState Pruned()
        => new() { Id = Id, Latest = Latest is null ? null! : SpecEvidenceObservation.None.MergedWith(Latest) };
}

public class AgentSessionState
{
    public static string KeyFor(string sessionId) => $"session/{sessionId}";

    public string Id { get; set; } = null!;
    public AgentSessionObservation Latest { get; set; } = null!;

    public void Apply(AgentSessionObserved e)
    {
        Id = KeyFor(e.Observation.SessionId);
        Latest = e.Observation;
    }
}

public class PublishBaseline
{
    public static string KeyFor(string plan, string nodeId) => $"baseline/{plan}/{nodeId}";

    public string Id { get; set; } = null!;
    public string Plan { get; set; } = null!;
    public string NodeId { get; set; } = null!;

    /// <summary>Empty = the package did not exist at capture (a first-ever publish).</summary>
    public string BaselineVersion { get; set; } = "";

    public void Apply(PublishBaselineCaptured e)
    {
        Id = KeyFor(e.Plan, e.NodeId);
        Plan = e.Plan;
        NodeId = e.NodeId;
        BaselineVersion = e.BaselineVersion;
    }
}
