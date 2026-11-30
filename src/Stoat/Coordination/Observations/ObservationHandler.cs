using Stoat.Coordination.Bobcat;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.NuGet;
using Stoat.Coordination.Sessions;
using Wolverine.Persistence;

namespace Stoat.Coordination.Observations;

// Commands the pollers send — "here is what the source just said". The handler decides whether
// that is NEWS by comparing against the current snapshot, and appends an event only when it is.
// Putting the change detection here rather than in the poller is what makes idempotency a
// property of the store and not of poller discipline: two sweeps, a restart mid-sweep, an await
// tool folding its own observation — none of them can append a duplicate.

public record RecordGitHubObservation(GitHubObservation Observation)
{
    public string Id => GitHubIssueState.KeyFor(Observation.Ref);
}

public record RecordPackageFeedObservation(NuGetObservation Observation)
{
    public string Id => PackageFeedState.KeyFor(Observation.Feed, Observation.Package);
}

public record RecordPackagePinObservation(PackagePin Pin)
{
    public string Id => PackagePinState.KeyFor(Pin.Repo, Pin.Package, Pin.Branch);
}

public record RecordBobcatRunsObservation(BobcatObservation Observation)
{
    public string Id => BobcatRunsState.Key;
}

public record RecordSpecEvidenceObservation(SpecEvidenceObservation Observation)
{
    public string Id => SpecEvidenceState.Key;
}

public record RecordAgentSessionObservation(AgentSessionObservation Observation)
{
    public string Id => AgentSessionState.KeyFor(Observation.SessionId);
}

/// <summary>First capture wins — a baseline is a fact about when watching began, and re-capturing
/// it against a later feed state would erase the very change being watched for.</summary>
public record CapturePublishBaseline(string Plan, string NodeId, string BaselineVersion)
{
    public string Id => PublishBaseline.KeyFor(Plan, NodeId);
}

/// <summary>What the poller hears back: whether the observation was news.</summary>
public record ObservationOutcome(bool Changed);

/// <summary>
/// Store-agnostic throughout: <c>[Entity]</c> loads the current snapshot by the command's Id from
/// whichever store owns the document type, <c>Storage.AppendEvents</c> is the write, and the
/// commit is Wolverine's.
/// </summary>
public static class ObservationHandler
{
    public static (ObservationOutcome, AppendEvents?) Handle(
        RecordGitHubObservation command,
        [Entity(Required = false)] GitHubIssueState? current)
    {
        // GitHub still computing a PR's mergeability is not news (stoat#132): keep what it last said. A head pushed while it conflicted is a
        // resolution (stoat#268): only this transition shows it, so it is kept on the observation.
        var observation = command.Observation.KeepingKnownFacts(current?.Latest);
        if (current is not null && current.Latest.SameAs(observation))
        {
            return (new ObservationOutcome(false), null);
        }

        return (new ObservationOutcome(true),
            Storage.AppendEvents(command.Id, new GitHubIssueObserved(observation)));
    }

    public static (ObservationOutcome, AppendEvents?) Handle(
        RecordPackageFeedObservation command,
        [Entity(Required = false)] PackageFeedState? current)
    {
        if (current is not null && current.Latest.SameAs(command.Observation))
        {
            return (new ObservationOutcome(false), null);
        }

        return (new ObservationOutcome(true),
            Storage.AppendEvents(command.Id, new PackageFeedObserved(command.Observation)));
    }

    public static (ObservationOutcome, AppendEvents?) Handle(
        RecordPackagePinObservation command,
        [Entity(Required = false)] PackagePinState? current)
    {
        if (current is not null && current.Latest.SameAs(command.Pin))
        {
            return (new ObservationOutcome(false), null);
        }

        return (new ObservationOutcome(true),
            Storage.AppendEvents(command.Id, new PackagePinObserved(command.Pin)));
    }

    public static (ObservationOutcome, AppendEvents?) Handle(
        RecordBobcatRunsObservation command,
        [Entity(Required = false)] BobcatRunsState? current)
    {
        if (current is not null && current.Latest.SameAs(command.Observation))
        {
            return (new ObservationOutcome(false), null);
        }

        // Only how the window moved (stoat#94): the snapshot already holds the rest.
        return (new ObservationOutcome(true),
            Storage.AppendEvents(command.Id, command.Observation.ChangesFrom(current?.Latest ?? BobcatObservation.None)));
    }

    public static (ObservationOutcome, AppendEvents?) Handle(
        RecordSpecEvidenceObservation command,
        [Entity(Required = false)] SpecEvidenceState? current)
    {
        // "Is this news" is now "does the fold change anything", not "is this identical to the last
        // sweep" (issue #33). Evidence accumulates, so a window that merely SHRANK — runs scrolling
        // off the viewer — is not news, and recording it would append an event per sweep forever.
        var earlier = current?.Latest ?? SpecEvidenceObservation.None;
        var merged = earlier.MergedWith(command.Observation);
        if (current is not null && merged.SameAs(current.Latest))
        {
            return (new ObservationOutcome(false), null);
        }

        // Only the verdicts that move the fold (stoat#94), never the whole window again.
        return (new ObservationOutcome(true),
            Storage.AppendEvents(command.Id, new SpecEvidenceChanged(
                merged.VerdictsChangedFrom(earlier), command.Observation.Error, command.Observation.ObservedAt)));
    }

    public static (ObservationOutcome, AppendEvents?) Handle(
        RecordAgentSessionObservation command,
        [Entity(Required = false)] AgentSessionState? current)
    {
        if (current is not null && current.Latest.SameAs(command.Observation))
        {
            return (new ObservationOutcome(false), null);
        }

        return (new ObservationOutcome(true),
            Storage.AppendEvents(command.Id, new AgentSessionObserved(command.Observation)));
    }

    public static (ObservationOutcome, AppendEvents?) Handle(
        CapturePublishBaseline command,
        [Entity(Required = false)] PublishBaseline? existing,
        DateTimeOffset now)
    {
        if (existing is not null)
        {
            return (new ObservationOutcome(false), null);
        }

        return (new ObservationOutcome(true),
            Storage.AppendEvents(command.Id,
                new PublishBaselineCaptured(command.Plan, command.NodeId, command.BaselineVersion, now)));
    }
}
