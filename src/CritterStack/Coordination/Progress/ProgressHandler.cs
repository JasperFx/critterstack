using System.Text.RegularExpressions;
using JasperFx.Events;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Progress;

// Commands. ProgressRecordId is the stream key ("progress/{id}"), named so by convention, so [WriteModel] finds it.

public record StartProgress(
    string ProgressId, string Name, string? Session, string? Plan, string? Node, string? Repository, string? By,
    IReadOnlyList<ProgressStepSpec> Steps)
{
    public string ProgressRecordId => ProgressRecord.KeyFor(ProgressId);
}

public record AddProgressSteps(string ProgressId, string? Parent, IReadOnlyList<ProgressStepSpec> Steps)
{
    public string ProgressRecordId => ProgressRecord.KeyFor(ProgressId);
}

/// <param name="Total">The step's total; with <paramref name="ClearsTotal"/>, the report made it unknown.</param>
public record ReportProgress(
    string ProgressId, string? Step, string? State, int? Done, int? Total, bool ClearsTotal, string? Unit, string? Note,
    int? ExitCode, string? Message, bool Speak, string? Title, string? Parent, string? RunTag)
{
    public string ProgressRecordId => ProgressRecord.KeyFor(ProgressId);
}

public record FinishProgress(string ProgressId, string? State, string? Message, int? ExitCode)
{
    public string ProgressRecordId => ProgressRecord.KeyFor(ProgressId);
}

/// <summary>
/// A progress decision's answer. <see cref="Errors"/> is a 400, <see cref="NotFound"/> a 404, <see cref="Conflict"/> a 409;
/// otherwise <see cref="Record"/> is the progress as it stands and <see cref="Recorded"/> whether anything was appended.
/// </summary>
public record ProgressResult(
    ProgressRecord? Record, bool Recorded, IReadOnlyList<string> Errors, bool NotFound = false, string? Conflict = null,
    bool Started = false, IReadOnlyList<string>? Ignored = null)
{
    public static ProgressResult Refused(params string[] errors) => new(null, false, errors);
    public static ProgressResult Missing(string id) => new(null, false, [$"no progress '{id}'"], NotFound: true);
    public static ProgressResult Conflicting(string why) => new(null, false, [why], Conflict: why);
}

/// <summary>
/// The progress decisions (critterstack#51). Store-agnostic like the claim and declaration handlers: each takes the stream,
/// appends explicitly, and answers with a result for the route or tool that asked. A report that changes nothing appends nothing.
/// </summary>
public static partial class ProgressHandler
{
    /// <summary>The longest an id or a step id may be.</summary>
    public const int MaxIdLength = 100;

    public static bool IsProgressId(string? id) => id is not null && ProgressIdRegex().IsMatch(id);

    public static bool IsStepId(string? id) => id is not null && StepIdRegex().IsMatch(id);

    /// <summary>An id minted from the name, when the reporter gave none: <c>pushgate-4f1c9a02</c>.</summary>
    public static string MintId(string name)
    {
        var kebab = NotIdRegex().Replace(name.Trim().ToLowerInvariant(), "-").Trim('-', '.', '_');
        if (kebab.Length == 0) kebab = "progress";
        if (kebab.Length > MaxIdLength - 9) kebab = kebab[..(MaxIdLength - 9)].TrimEnd('-', '.', '_');
        return $"{kebab}-{Guid.NewGuid():N}"[..(kebab.Length + 9)];
    }

    public static ProgressResult Handle(StartProgress command, [WriteModel(Required = false)] IEventStream<ProgressRecord> stream, DateTimeOffset now)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(command.Name)) errors.Add("'name' is required");
        if (!IsProgressId(command.ProgressId)) errors.Add(idRule(command.ProgressId));
        if ((command.Plan is null) != (command.Node is null)) errors.Add("'plan' and 'node' go together");
        if (command.Repository is { } repo && repo.Split('/') is not [{ Length: > 0 }, { Length: > 0 }])
            errors.Add($"repository '{repo}' must look like owner/name");
        checkSteps(command.Steps, [], errors);
        if (errors.Count > 0) return ProgressResult.Refused([.. errors]);

        var existing = stream.Aggregate;
        if (existing is not null)
        {
            if (existing.IsFinished) return ProgressResult.Conflicting($"progress '{command.ProgressId}' has finished: start another id");
            if (existing.Name != command.Name)
                return ProgressResult.Conflicting($"progress '{command.ProgressId}' is open under the name '{existing.Name}'");

            // Starting an open progress again adds only the steps it does not have yet.
            var fresh = newSteps(existing, command.Steps);
            if (fresh.Count == 0) return new ProgressResult(existing, false, []);
            var added = new ProgressStepsAdded(null, fresh, now);
            stream.AppendOne(added);
            existing.Apply(added);
            return new ProgressResult(existing, true, []);
        }

        var started = new ProgressStarted(command.ProgressId, command.Name.Trim(), blank(command.Session), command.Plan, command.Node,
            command.Repository, blank(command.By), command.Steps, now);
        stream.AppendOne(started);
        var record = new ProgressRecord();
        record.Apply(started);
        return new ProgressResult(record, true, [], Started: true);
    }

    public static ProgressResult Handle(AddProgressSteps command, [WriteModel(Required = false)] IEventStream<ProgressRecord> stream, DateTimeOffset now)
    {
        var existing = stream.Aggregate;
        if (existing is null) return ProgressResult.Missing(command.ProgressId);
        if (existing.IsFinished) return ProgressResult.Conflicting($"progress '{command.ProgressId}' has finished");

        var errors = new List<string>();
        if (command.Parent is { } parent && existing.Step(parent) is null) errors.Add($"no step '{parent}' to add under");
        checkSteps(command.Steps, [], errors);
        if (errors.Count > 0) return ProgressResult.Refused([.. errors]);

        var fresh = newSteps(existing, command.Steps);
        var ignored = ids(command.Steps).Where(id => existing.Step(id) is not null).ToArray();
        if (fresh.Count == 0) return new ProgressResult(existing, false, [], Ignored: ignored);

        var added = new ProgressStepsAdded(command.Parent, fresh, now);
        stream.AppendOne(added);
        existing.Apply(added);
        return new ProgressResult(existing, true, [], Ignored: ignored);
    }

    public static ProgressResult Handle(ReportProgress command, [WriteModel(Required = false)] IEventStream<ProgressRecord> stream, DateTimeOffset now)
    {
        var existing = stream.Aggregate;
        if (existing is null) return ProgressResult.Missing(command.ProgressId);
        if (existing.IsFinished) return ProgressResult.Conflicting($"progress '{command.ProgressId}' has finished and takes no more reports");

        var errors = new List<string>();
        if (command.Step is null && command.Message is null) errors.Add("a report names a 'step' or carries a 'message'");
        if (command.Step is { } id && !IsStepId(id)) errors.Add(stepRule(id));
        if (command.State is { } state && !ProgressStates.Step.Contains(state))
            errors.Add($"state '{state}' is not one of {string.Join(", ", ProgressStates.Step)}");
        if (command.Step is null && (command.State ?? command.Unit ?? command.Note ?? command.Title ?? command.Parent ?? command.RunTag) is not null
            || command.Step is null && (command.Done ?? command.Total ?? command.ExitCode) is not null)
            errors.Add("step fields need a 'step'");
        if (command.Parent is { } parent && existing.Step(parent) is null && parent != command.Step) errors.Add($"no step '{parent}'");

        var step = command.Step is null ? null : existing.Step(command.Step);
        var done = command.Done ?? step?.Done;
        var total = command.ClearsTotal ? null : command.Total ?? step?.Total;
        if (command.Done is < 0) errors.Add("'done' cannot be below 0");
        if (command.Total is < 0) errors.Add("'total' cannot be below 0");
        if (done is { } d && total is { } t && d > t) errors.Add($"'done' ({d}) is above 'total' ({t})");
        if (errors.Count > 0) return ProgressResult.Refused([.. errors]);

        if (command.Message is null && step is not null && changesNothing(step, command)) return new ProgressResult(existing, false, []);

        var reported = new ProgressReported(command.Step, command.State, command.Done, command.Total, command.ClearsTotal, command.Unit,
            command.Note, command.ExitCode, command.Message, command.Speak, command.Title, step is null ? command.Parent : null,
            command.RunTag, now);
        stream.AppendOne(reported);
        existing.Apply(reported);
        return new ProgressResult(existing, true, []);
    }

    public static ProgressResult Handle(FinishProgress command, [WriteModel(Required = false)] IEventStream<ProgressRecord> stream, DateTimeOffset now)
    {
        var existing = stream.Aggregate;
        if (existing is null) return ProgressResult.Missing(command.ProgressId);
        if (command.State is { } wanted && !ProgressStates.Finish.Contains(wanted))
            return ProgressResult.Refused($"state '{wanted}' is not one of {string.Join(", ", ProgressStates.Finish)}");

        var state = command.State ?? (existing.Steps.Any(x => x.State == ProgressStates.Failed) ? ProgressStates.Failed : ProgressStates.Done);
        if (existing.IsFinished)
        {
            return existing.State == state
                ? new ProgressResult(existing, false, [])
                : ProgressResult.Conflicting($"progress '{command.ProgressId}' already finished {existing.State}");
        }

        var finished = new ProgressFinished(state, command.Message, command.ExitCode, now);
        stream.AppendOne(finished);
        existing.Apply(finished);
        return new ProgressResult(existing, true, []);
    }

    private static bool changesNothing(ProgressStep step, ReportProgress command)
        => (command.State is null || command.State == step.State && step.StateReported)
           && (command.Done is null || command.Done == step.Done)
           && (command.ClearsTotal ? step.Total is null : command.Total is null || command.Total == step.Total)
           && (command.Unit is null || command.Unit == step.Unit)
           && (command.Note is null || command.Note == step.Note)
           && (command.ExitCode is null || command.ExitCode == step.ExitCode)
           && (command.Title is null || command.Title == step.Title)
           && (command.RunTag is null || command.RunTag == step.RunTag);

    private static List<ProgressStepSpec> newSteps(ProgressRecord existing, IReadOnlyList<ProgressStepSpec> steps)
        => steps.Where(x => existing.Step(x.Id) is null).Select(x => x with { Steps = x.Steps is null ? null : newSteps(existing, x.Steps) }).ToList();

    private static IEnumerable<string> ids(IReadOnlyList<ProgressStepSpec>? steps)
        => (steps ?? []).SelectMany(x => ids(x.Steps).Prepend(x.Id));

    private static void checkSteps(IReadOnlyList<ProgressStepSpec>? steps, HashSet<string> seen, List<string> errors)
    {
        foreach (var step in steps ?? [])
        {
            if (!IsStepId(step.Id)) errors.Add(stepRule(step.Id));
            else if (!seen.Add(step.Id)) errors.Add($"step '{step.Id}' is declared twice: step ids are unique within a progress");
            checkSteps(step.Steps, seen, errors);
        }
    }

    private static string idRule(string? id)
        => $"id '{id}' must be lower-case letters, digits, '.', '_' and '-', at most {MaxIdLength} characters";

    private static string stepRule(string? id)
        => $"step id '{id}' must be letters, digits, '.', '_' and '-', at most {MaxIdLength} characters";

    private static string? blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,99}$")]
    private static partial Regex ProgressIdRegex();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex StepIdRegex();

    [GeneratedRegex("[^a-z0-9._-]+")]
    private static partial Regex NotIdRegex();
}
