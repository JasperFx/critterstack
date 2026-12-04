namespace CritterStack.Coordination.Progress;

// A progress (critterstack#51): a script's or an agent's named, nested steps and how far each has got. ASSERTED, like a claim's
// steps: the reporter's word about its own work, which describes and never decides a node, a gate or a merge. One stream per
// progress (`progress/{id}`), folded into an inline ProgressRecord the reads serve. The wire contract is docs/reference/progress.md.

/// <summary>A step as it is declared: its id, its title, the Bobcat run tag it follows, and its own child steps.</summary>
public record ProgressStepSpec(string Id, string? Title = null, string? RunTag = null, IReadOnlyList<ProgressStepSpec>? Steps = null);

/// <summary>A progress began, with whatever steps it declared up front.</summary>
public record ProgressStarted(
    string ProgressId, string Name, string? Session, string? Plan, string? Node, string? Repository, string? By,
    IReadOnlyList<ProgressStepSpec> Steps, DateTimeOffset At);

/// <summary>Steps added after the start, under <paramref name="Parent"/> (null: the top level).</summary>
public record ProgressStepsAdded(string? Parent, IReadOnlyList<ProgressStepSpec> Steps, DateTimeOffset At);

/// <summary>
/// One report: a step's state and inner progress, a message, or both. A field left null keeps its value, except
/// <paramref name="ClearsTotal"/>, which makes the step's total unknown.
/// </summary>
public record ProgressReported(
    string? Step, string? State, int? Done, int? Total, bool ClearsTotal, string? Unit, string? Note, int? ExitCode,
    string? Message, bool Speak, string? Title, string? Parent, string? RunTag, DateTimeOffset At);

/// <summary>The progress is over.</summary>
public record ProgressFinished(string State, string? Message, int? ExitCode, DateTimeOffset At);

/// <summary>The words a step's and a progress's state is said in: the contract's (version 1).</summary>
public static class ProgressStates
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Skipped = "skipped";
    public const string Cancelled = "cancelled";

    /// <summary>What a step may be reported as.</summary>
    public static readonly string[] Step = [Queued, Running, Done, Failed, Skipped];

    /// <summary>What a progress may finish as.</summary>
    public static readonly string[] Finish = [Done, Failed, Cancelled];

    public static bool IsFinished(string state) => state is Done or Failed or Skipped;
}

/// <summary>One step, kept flat in its progress with its parent's id; the read nests them.</summary>
public class ProgressStep
{
    public string Id { get; set; } = null!;
    public string? Parent { get; set; }
    public string Title { get; set; } = null!;
    /// <summary>The state as reported, or <c>queued</c> when it never was.</summary>
    public string State { get; set; } = ProgressStates.Queued;
    /// <summary>Whether anybody reported the state: a step with children takes its state from them until it is.</summary>
    public bool StateReported { get; set; }
    public int? Done { get; set; }
    public int? Total { get; set; }
    public string? Unit { get; set; }
    public string? Note { get; set; }
    public int? ExitCode { get; set; }
    public string? RunTag { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>A line of a progress's history: a message, with the step it was about.</summary>
public record ProgressLine(string? Step, string Message, bool Speak, DateTimeOffset At);

/// <summary>One progress: the write model its decisions read and the inline snapshot the reads serve.</summary>
public class ProgressRecord
{
    /// <summary>The most history lines a progress keeps: its messages, newest last.</summary>
    public const int MaxLines = 100;

    public static string KeyFor(string progressId) => $"progress/{progressId}";

    /// <summary><c>progress/{id}</c>, the stream key.</summary>
    public string Id { get; set; } = null!;

    public string ProgressId { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? Session { get; set; }
    public string? Plan { get; set; }
    public string? Node { get; set; }
    public string? Repository { get; set; }
    public string? By { get; set; }

    /// <summary><c>running</c> until finished, then <c>done</c>, <c>failed</c> or <c>cancelled</c>.</summary>
    public string State { get; set; } = ProgressStates.Running;

    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Message { get; set; }
    public int? ExitCode { get; set; }
    public List<ProgressStep> Steps { get; set; } = [];
    public List<ProgressLine> Lines { get; set; } = [];

    public bool IsFinished => FinishedAt is not null;

    public ProgressStep? Step(string id) => Steps.FirstOrDefault(x => x.Id == id);

    public void Apply(ProgressStarted e)
    {
        Id = KeyFor(e.ProgressId);
        ProgressId = e.ProgressId;
        Name = e.Name;
        Session = e.Session;
        Plan = e.Plan;
        Node = e.Node;
        Repository = e.Repository;
        By = e.By;
        StartedAt = e.At;
        ReportedAt = e.At;
        add(null, e.Steps);
    }

    public void Apply(ProgressStepsAdded e)
    {
        ReportedAt = e.At;
        add(e.Parent, e.Steps);
    }

    public void Apply(ProgressReported e)
    {
        ReportedAt = e.At;

        if (e.Step is { } id)
        {
            var step = Step(id);
            if (step is null)
            {
                step = new ProgressStep { Id = id, Parent = e.Parent, Title = e.Title ?? id };
                Steps.Add(step);
            }
            else if (e.Title is not null)
            {
                step.Title = e.Title;
            }

            if (e.RunTag is not null) step.RunTag = e.RunTag;
            if (e.State is { } state)
            {
                step.State = state;
                step.StateReported = true;
                if (state == ProgressStates.Running) step.StartedAt ??= e.At;
                if (ProgressStates.IsFinished(state))
                {
                    step.StartedAt ??= e.At;
                    step.FinishedAt = e.At;
                }
                else
                {
                    step.FinishedAt = null;
                }
            }

            if (e.Done is not null) step.Done = e.Done;
            if (e.ClearsTotal) step.Total = null;
            else if (e.Total is not null) step.Total = e.Total;
            if (e.Unit is not null) step.Unit = e.Unit;
            if (e.Note is not null) step.Note = e.Note;
            if (e.ExitCode is not null) step.ExitCode = e.ExitCode;
        }

        if (e.Message is { } message)
        {
            if (e.Step is null) Message = message;
            line(e.Step, message, e.Speak, e.At);
        }
    }

    public void Apply(ProgressFinished e)
    {
        State = e.State;
        FinishedAt = e.At;
        ReportedAt = e.At;
        ExitCode = e.ExitCode;
        if (e.Message is { } message)
        {
            Message = message;
            line(null, message, false, e.At);
        }
    }

    private void add(string? parent, IReadOnlyList<ProgressStepSpec>? specs)
    {
        foreach (var spec in specs ?? [])
        {
            if (Step(spec.Id) is not null) continue;
            Steps.Add(new ProgressStep { Id = spec.Id, Parent = parent, Title = spec.Title ?? spec.Id, RunTag = spec.RunTag });
            add(spec.Id, spec.Steps);
        }
    }

    private void line(string? step, string message, bool speak, DateTimeOffset at)
    {
        Lines.Add(new ProgressLine(step, message, speak, at));
        if (Lines.Count > MaxLines) Lines.RemoveRange(0, Lines.Count - MaxLines);
    }
}
