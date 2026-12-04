using JasperFx.Events;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Supervisor;

/// <summary>The facts a supervisor may assert before a monitor has seen them (critterstack#8).</summary>
public static class AssertedKinds
{
    /// <summary>A pull request merged. Subject <c>owner/name#n</c>.</summary>
    public const string PrMerged = "pr-merged";

    /// <summary>An issue closed. Subject <c>owner/name#n</c>.</summary>
    public const string IssueClosed = "issue-closed";

    /// <summary>A package version is on its feed. Feed, package and version.</summary>
    public const string PackagePublished = "package-published";

    public static IReadOnlyList<string> All { get; } = [PrMerged, IssueClosed, PackagePublished];
}

/// <summary>Where an asserted observation stands against what the monitors observed since.</summary>
public static class AssertionStates
{
    /// <summary>No sweep has read the subject since the assertion: it counts, as asserted.</summary>
    public const string Pending = "pending";

    /// <summary>A sweep observed the fact. The observation decides from here on.</summary>
    public const string Confirmed = "confirmed";

    /// <summary>A sweep read the subject after the assertion and did not observe the fact. It no longer counts.</summary>
    public const string Contradicted = "contradicted";
}

/// <summary>
/// A supervisor said a fact the monitor has not seen yet: it merged the PR a minute ago, the package is pushed, the API is
/// throttled. ASSERTED, with who and when. Stream: <c>assertion/{id}</c>, one per fact (<see cref="AssertedObservation.IdFor"/>).
/// </summary>
/// <param name="At">When the fact happened, as the supervisor says. <paramref name="RecordedAt"/> is when critterstack heard it.</param>
public record ObservationAsserted(
    string Id,
    string Kind,
    string Subject,
    string? Repository,
    int? Number,
    string? Feed,
    string? Package,
    string? Version,
    string By,
    string? Session,
    string? Note,
    DateTimeOffset At,
    DateTimeOffset RecordedAt);

/// <summary>A sweep observed the asserted fact. OBSERVED provenance, appended by <see cref="AssertedObservationJudge"/>.</summary>
public record AssertedObservationConfirmed(string Id, DateTimeOffset ObservedAt, string Detail, DateTimeOffset At);

/// <summary>A sweep read the subject after the assertion (and its grace) and did not observe the fact.</summary>
public record AssertedObservationContradicted(string Id, DateTimeOffset ObservedAt, string Detail, DateTimeOffset At);

/// <summary>An asserted observation and where it stands: the inline snapshot of its stream.</summary>
public class AssertedObservation
{
    public static string KeyFor(string id) => $"assertion/{id}";

    /// <summary>The fact's identity, the same for every supervisor that asserts it: <c>pr-merged/jasperfx/wolverine#5475</c>,
    /// <c>package-published/nuget.org/wolverinefx@7.0.0</c>. Lower case.</summary>
    public static string IdFor(string kind, string subject) => $"{kind}/{subject.ToLowerInvariant()}";

    /// <summary>The stream key, <c>assertion/{AssertionId}</c>.</summary>
    public string Id { get; set; } = null!;

    public string AssertionId { get; set; } = null!;
    public string Kind { get; set; } = null!;
    public string Subject { get; set; } = null!;
    public string? Repository { get; set; }
    public int? Number { get; set; }
    public string? Feed { get; set; }
    public string? Package { get; set; }
    public string? Version { get; set; }
    public string By { get; set; } = null!;
    public string? Session { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset RecordedAt { get; set; }

    public string State { get; set; } = AssertionStates.Pending;

    /// <summary>When the judgement was recorded, and what the sweep that made it observed.</summary>
    public DateTimeOffset? JudgedAt { get; set; }

    public DateTimeOffset? ObservedAt { get; set; }
    public string? Detail { get; set; }

    public void Apply(ObservationAsserted e)
    {
        Id = KeyFor(e.Id);
        AssertionId = e.Id;
        Kind = e.Kind;
        Subject = e.Subject;
        Repository = e.Repository;
        Number = e.Number;
        Feed = e.Feed;
        Package = e.Package;
        Version = e.Version;
        By = e.By;
        Session = e.Session;
        Note = e.Note;
        At = e.At;
        RecordedAt = e.RecordedAt;
        // A fresh assertion of a fact a sweep contradicted is a new claim, judged again.
        State = AssertionStates.Pending;
        JudgedAt = null;
        ObservedAt = null;
        Detail = null;
    }

    public void Apply(AssertedObservationConfirmed e)
    {
        State = AssertionStates.Confirmed;
        JudgedAt = e.At;
        ObservedAt = e.ObservedAt;
        Detail = e.Detail;
    }

    public void Apply(AssertedObservationContradicted e)
    {
        State = AssertionStates.Contradicted;
        JudgedAt = e.At;
        ObservedAt = e.ObservedAt;
        Detail = e.Detail;
    }

    /// <summary>The node-facing view.</summary>
    public AssertedObservationView View()
        => new(Kind, Subject, Version, By, At, State, Detail, JudgedAt, Note, Session);
}

/// <summary>An asserted observation as a node carries it (<see cref="NodeStatusView.Asserted"/>): who said what and when, and what the
/// sweep made of it. <paramref name="State"/> is <c>pending</c> (it advances the node) or <c>contradicted</c> (it no longer does).</summary>
public record AssertedObservationView(
    string Kind,
    string Subject,
    string? Version,
    string By,
    DateTimeOffset At,
    string State,
    string? Detail,
    DateTimeOffset? JudgedAt,
    string? Note,
    string? Session);

// ------------------------------------------------------------------------------------------------------------------------------
// Commands
// ------------------------------------------------------------------------------------------------------------------------------

/// <summary>Record an asserted observation. <see cref="AssertedObservationId"/> is the stream key [WriteModel] loads.</summary>
public record AssertObservation(
    string Kind,
    string? Subject,
    string? Feed,
    string? Package,
    string? Version,
    string By,
    string? Session = null,
    string? Note = null,
    DateTimeOffset? At = null)
{
    public string AssertedObservationId => AssertedObservation.KeyFor(AssertedObservations.Parse(this).Id ?? "invalid");
}

/// <summary>A sweep's verdict on an asserted observation, from <see cref="AssertedObservationJudge"/>.</summary>
public record JudgeAssertedObservation(string AssertionId, string Verdict, DateTimeOffset ObservedAt, string Detail)
{
    public string AssertedObservationId => AssertedObservation.KeyFor(AssertionId);
}

/// <param name="Appended">False for an accepted command that was not news: the same fact asserted while it is still pending, or a
/// fact the sweep has already observed.</param>
public record AssertionResult(AssertedObservation? Assertion, IReadOnlyList<string> Errors, bool Appended)
{
    public bool Succeeded => Assertion is not null;

    public static AssertionResult Refused(params string[] errors) => new(null, errors, false);
}

/// <summary>
/// The decisions. An assertion is news once while it is pending; a fact the sweep already confirmed is not asserted again; a fact
/// the sweep contradicted may be asserted again, and is judged again. A verdict never contradicts an assertion that is not pending,
/// and a later sweep that does observe the fact confirms a contradicted one.
/// </summary>
public static class AssertedObservationHandler
{
    public static AssertionResult Handle(
        AssertObservation command,
        [WriteModel(Required = false)] IEventStream<AssertedObservation> stream,
        DateTimeOffset now)
    {
        var parsed = AssertedObservations.Parse(command);
        if (parsed.Errors.Count > 0) return AssertionResult.Refused([.. parsed.Errors]);

        var existing = stream.Aggregate;
        if (existing is { State: AssertionStates.Pending or AssertionStates.Confirmed }) return new AssertionResult(existing, [], false);

        // When it happened, as said; never later than now, which only a clock skew could mean.
        var at = command.At is { } said && said < now ? said : now;
        var asserted = new ObservationAsserted(parsed.Id!, command.Kind, parsed.Subject!, parsed.Repository, parsed.Number, parsed.Feed,
            parsed.Package, parsed.Version, command.By.Trim(), blank(command.Session), blank(command.Note), at, now);
        stream.AppendOne(asserted);

        var view = existing ?? new AssertedObservation();
        view.Apply(asserted);
        return new AssertionResult(view, [], true);
    }

    public static AssertionResult Handle(
        JudgeAssertedObservation command,
        [WriteModel(Required = false)] IEventStream<AssertedObservation> stream,
        DateTimeOffset now)
    {
        var existing = stream.Aggregate;
        if (existing is null) return AssertionResult.Refused($"no assertion '{command.AssertionId}'");

        switch (command.Verdict)
        {
            case AssertionStates.Confirmed when existing.State != AssertionStates.Confirmed:
            {
                var confirmed = new AssertedObservationConfirmed(command.AssertionId, command.ObservedAt, command.Detail, now);
                stream.AppendOne(confirmed);
                existing.Apply(confirmed);
                return new AssertionResult(existing, [], true);
            }
            case AssertionStates.Contradicted when existing.State == AssertionStates.Pending:
            {
                var contradicted = new AssertedObservationContradicted(command.AssertionId, command.ObservedAt, command.Detail, now);
                stream.AppendOne(contradicted);
                existing.Apply(contradicted);
                return new AssertionResult(existing, [], true);
            }
            default:
                return new AssertionResult(existing, [], false);
        }
    }

    private static string? blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
