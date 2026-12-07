using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine;

namespace CritterStack.Coordination.Progress;

/// <summary>
/// The progress tools (critterstack#51), twins of the HTTP routes: an agent declares the steps of what it is doing and reports
/// through them, so the person and a supervising agent see where it is. Descriptions only: nothing here decides a node.
/// </summary>
[McpServerToolType]
public class ProgressTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    [McpServerTool(Name = "start_progress")]
    [Description(
        "Start a progress: a name for what you are doing and its steps, in order, nested as deep as you need (each " +
        "{ id, title?, runTag?, steps? }). Report through them with report_progress and end with finish_progress. Pass your " +
        "CLAUDE_CODE_SESSION_ID as 'session', and plan + node when it is a node's work. Give an 'id' to be able to start again " +
        "safely; left out, one is minted. A step with a runTag follows the Bobcat run under that tag on its own. It describes; it " +
        "never decides a node, a gate or a merge.")]
    public static async Task<string> StartProgress(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("What a person reads: the script, target or task.")] string name,
        [Description("Optional id: lower-case letters, digits, '.', '_' and '-'.")] string? id = null,
        [Description("Your session id, $CLAUDE_CODE_SESSION_ID.")] string? session = null,
        [Description("The plan this is a node's work in; with node.")] string? plan = null,
        [Description("The node; with plan.")] string? node = null,
        [Description("owner/name.")] string? repository = null,
        [Description("Who reports: your agent identity.")] string? by = null,
        [Description("The steps, in order: [{ id, title?, runTag?, steps? }].")] ProgressStepSpec[]? steps = null,
        CancellationToken cancellationToken = default)
    {
        if (plan is not null && node is not null)
        {
            var registry = await plans.LoadAsync(cancellationToken);
            if (registry.Find(plan)?.Document?.Nodes.Any(x => x.Id == node) != true) return error($"plan '{plan}' has no node '{node}'");
        }

        var progressId = id ?? ProgressHandler.MintId(name);
        var result = await bus.InvokeAsync<ProgressResult>(new Progress.StartProgress(progressId, name, session, plan, node, repository, by, steps ?? []),
            cancellationToken);
        return await relay(result, observations, cancellationToken);
    }

    [McpServerTool(Name = "add_progress_steps")]
    [Description("Add steps to a progress after its start, under 'parent' or at the top level. A step id it already has is left as it is.")]
    public static async Task<string> AddProgressSteps(
        IMessageBus bus, IObservationReader observations,
        [Description("The progress id start_progress answered.")] string id,
        [Description("The steps: [{ id, title?, runTag?, steps? }].")] ProgressStepSpec[] steps,
        [Description("The step to add them under; left out, the top level.")] string? parent = null,
        CancellationToken cancellationToken = default)
        => await relay(await bus.InvokeAsync<ProgressResult>(new Progress.AddProgressSteps(id, parent, steps), cancellationToken), observations, cancellationToken);

    [McpServerTool(Name = "report_progress")]
    [Description(
        "Report on a progress: a step's state (queued, running, done, failed, skipped), how far it is inside (done, total, unit: " +
        "'37 of 120 tests'), a note or exit code, and/or a message. A step it does not have is added. A field left out keeps its " +
        "value; unknownTotal makes the step's total unknown. 'speak' asks that the message (else the note, else the step and its state) be " +
        "read aloud by the machine's one voice queue, after a short name (the first three words of your session's title, else your declared " +
        "agent name, else the progress's 'by'), when a person has turned the voice on; otherwise it is recorded and not spoken. Never run `say` yourself: agents talking over one another is what the queue is for.")]
    public static async Task<string> ReportProgress(
        IMessageBus bus, IObservationReader observations, ProgressTicks ticks, IDocumentSessionFactory store,
        Voice.VoiceQueue voice, Voice.VoiceSwitch voiceSwitch,
        [Description("The progress id.")] string id,
        [Description("The step reported; left out, the report is about the whole progress.")] string? step = null,
        string? state = null, int? done = null, int? total = null,
        [Description("True to make the step's total unknown (a moving bar).")] bool unknownTotal = false,
        string? unit = null, string? note = null, int? exitCode = null, string? message = null, bool speak = false,
        [Description("For a step this adds, or to retitle one.")] string? title = null,
        [Description("For a step this adds: the step it goes under.")] string? parent = null,
        [Description("The Bobcat run tag the step follows.")] string? runTag = null,
        CancellationToken cancellationToken = default)
    {
        var report = new Progress.ReportProgress(id, step, state, done, unknownTotal ? null : total, unknownTotal, unit, note, exitCode, message, speak,
            title, parent, runTag);
        var result = await bus.InvokeAsync<ProgressResult>(report, cancellationToken);
        if (result is { Recorded: true, Record: { } record })
        {
            ticks.After(record, report);
            await Voice.VoiceOffers.OfferAsync(report, record, voice, voiceSwitch, store, cancellationToken);
        }
        return await relay(result, observations, cancellationToken);
    }

    [McpServerTool(Name = "finish_progress")]
    [Description("Finish a progress: done, failed or cancelled (left out: failed when a step failed, else done). It takes no reports after.")]
    public static async Task<string> FinishProgress(
        IMessageBus bus, IObservationReader observations,
        [Description("The progress id.")] string id,
        string? state = null, string? message = null, int? exitCode = null,
        CancellationToken cancellationToken = default)
        => await relay(await bus.InvokeAsync<ProgressResult>(new Progress.FinishProgress(id, state, message, exitCode), cancellationToken),
            observations, cancellationToken);

    [McpServerTool(Name = "get_progress")]
    [Description(
        "Read progresses: one by 'id', or the list (newest report first) filtered by session, plan and node, repository and state " +
        "(open, finished or all; by default the open ones and those finished within the hour). A supervisor sees its workers' steps here.")]
    public static async Task<string> GetProgress(
        IDocumentSessionFactory store, IObservationReader observations,
        string? id = null, string? session = null, string? plan = null, string? node = null, string? repository = null, string? state = null,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var records = await ProgressReads.AllAsync(store, cancellationToken);
        var stores = await observations.LoadAsync(cancellationToken);
        if (id is not null)
        {
            return records.FirstOrDefault(x => x.ProgressId == id) is { } one
                ? toJson(ProgressViews.For(one, stores.Runs, stores.LiveRuns, now))
                : error($"no progress '{id}'");
        }

        var filtered = ProgressReads.Filter(records, session, plan, node, repository, state, now);
        return filtered is null ? error("'state' is open, finished or all") : toJson(filtered.Select(x => ProgressViews.For(x, stores.Runs, stores.LiveRuns, now)));
    }

    private static async Task<string> relay(ProgressResult result, IObservationReader observations, CancellationToken ct)
    {
        if (result.Record is null) return toJson(new { error = result.Errors.FirstOrDefault(), errors = result.Errors });
        var stores = await observations.LoadAsync(ct);
        return toJson(new ProgressAnswer(ProgressViews.ContractVersion, result.Record.ProgressId, result.Recorded,
            ProgressViews.For(result.Record, stores.Runs, stores.LiveRuns, DateTimeOffset.UtcNow), result.Started ? true : null, result.Ignored));
    }

    private static string error(string message) => toJson(new { error = message });
}
