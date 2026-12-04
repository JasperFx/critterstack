using CritterStack.Coordination.Supervisor;

namespace CritterStack.Coordination.Progress;

/// <summary>
/// A step's inner count moving, on the supervisor stream as the ephemeral <c>progress-tick</c> (critterstack#51): at most one per step
/// every <see cref="Every"/>, never stored, the latest kept as the present until the step or its progress ends.
/// </summary>
public sealed class ProgressTicks(SupervisorLog log, TimeProvider? time = null)
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, DateTimeOffset> _last = new(StringComparer.Ordinal);

    /// <summary>After a report that recorded something: a tick for the step when its count moved, else nothing.</summary>
    public SupervisorEvent? After(ProgressRecord record, ReportProgress report)
    {
        if (report.Step is not { } id || record.Step(id) is not { } step) return null;
        var key = $"progress/{record.ProgressId}#{id}";
        var ends = ProgressStates.IsFinished(step.State) || record.IsFinished;
        if (report.Done is null && report.Total is null && !report.ClearsTotal && !ends) return null;

        var now = _time.GetUtcNow();
        lock (_last)
        {
            if (!ends && _last.TryGetValue(key, out var last) && now - last < Every) return null;
            if (ends) _last.Remove(key);
            else _last[key] = now;
        }

        return log.Publish(new SupervisorEvent
        {
            Kind = SupervisorKinds.ProgressTick, At = now, Source = "progress", Progress = record.ProgressId, Name = record.Name, Step = id,
            State = step.State, Done = step.Done, Total = step.Total, Session = record.Session, Repository = record.Repository,
            Url = $"/api/progress/{record.ProgressId}",
            Summary = $"{record.Name}: {step.Title} {step.Done ?? 0}{(step.Total is { } total ? $"/{total}" : "")}{(step.Unit is { } unit ? $" {unit}" : "")}"
        }, key, ends);
    }
}
