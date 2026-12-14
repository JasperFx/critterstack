using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Progress;

// The wire bodies, contract version 1 (docs/reference/progress.md). `v` may be sent and need not be.

public record StartProgressRequest(
    string? Name, string? Id = null, string? Session = null, string? Plan = null, string? Node = null, string? Repository = null,
    string? By = null, IReadOnlyList<ProgressStepSpec>? Steps = null, int? V = null);

public record AddProgressStepsRequest(string? Parent = null, IReadOnlyList<ProgressStepSpec>? Steps = null, int? V = null);

/// <param name="Total">A JSON element so a report can tell "left out" (keeps the total) from <c>null</c> (makes it unknown).</param>
public record ReportProgressRequest(
    string? Step = null, string? State = null, int? Done = null, JsonElement Total = default, string? Unit = null, string? Note = null,
    int? ExitCode = null, string? Message = null, bool? Speak = null, string? Title = null, string? Parent = null, string? RunTag = null,
    int? V = null);

public record FinishProgressRequest(string? State = null, string? Message = null, int? ExitCode = null, int? V = null);

/// <summary>
/// The progress routes (critterstack#51): a script's or an agent's named, nested steps. Writes relay through the handler, as the MCP
/// tools and the command line do; reads fold the snapshot with the run console's memory for a step linked to a run.
/// </summary>
public static class ProgressEndpoints
{
    [WolverinePost("/api/progress")]
    public static async Task<ProgressWriteOutcome> Start(StartProgressRequest request, IMessageBus bus, IPlanReader plans, IObservationReader observations,
        CancellationToken ct)
    {
        if (await nodeRefusal(request.Plan, request.Node, plans, ct) is { } refusal) return ProgressRefusals.BadRequest(refusal);
        var id = request.Id ?? ProgressHandler.MintId(request.Name ?? "");
        var result = await bus.InvokeAsync<ProgressResult>(
            new StartProgress(id, request.Name ?? "", request.Session, request.Plan, request.Node, request.Repository, request.By, request.Steps ?? []), ct);
        return await answer(id, result, observations, ct);
    }

    [WolverinePost("/api/progress/{id}/steps")]
    public static async Task<ProgressWriteOutcome> AddSteps(string id, AddProgressStepsRequest request, IMessageBus bus, IObservationReader observations,
        CancellationToken ct)
        => await answer(id, await bus.InvokeAsync<ProgressResult>(new AddProgressSteps(id, request.Parent, request.Steps ?? []), ct), observations, ct);

    [WolverinePost("/api/progress/{id}/report")]
    public static async Task<ProgressWriteOutcome> Report(string id, ReportProgressRequest request, IMessageBus bus, IObservationReader observations,
        ProgressTicks ticks, IDocumentSessionFactory store, Voice.VoiceQueue voice, Voice.VoiceSwitch voiceSwitch, CancellationToken ct)
    {
        int? total = null;
        var clears = false;
        switch (request.Total.ValueKind)
        {
            case JsonValueKind.Null:
                clears = true;
                break;
            case JsonValueKind.Number when request.Total.TryGetInt32(out var value):
                total = value;
                break;
            case JsonValueKind.Undefined:
                break;
            default:
                return ProgressRefusals.BadRequest("'total' is a whole number, or null for unknown");
        }

        var report = new ReportProgress(id, request.Step, request.State, request.Done, total, clears,
            request.Unit, request.Note, request.ExitCode, request.Message, request.Speak ?? false, request.Title, request.Parent, request.RunTag);
        var result = await bus.InvokeAsync<ProgressResult>(report, ct);
        if (result is { Recorded: true, Record: { } record })
        {
            ticks.After(record, report);
            // speak: true reaches the machine's one voice queue (critterstack#53), while a person has the voice on.
            await Voice.VoiceOffers.OfferAsync(report, record, voice, voiceSwitch, store, ct);
        }
        return await answer(id, result, observations, ct);
    }

    [WolverinePost("/api/progress/{id}/finish")]
    public static async Task<ProgressWriteOutcome> Finish(string id, FinishProgressRequest request, IMessageBus bus, IObservationReader observations,
        CancellationToken ct)
        => await answer(id, await bus.InvokeAsync<ProgressResult>(new FinishProgress(id, request.State, request.Message, request.ExitCode), ct),
            observations, ct);

    [WolverineGet("/api/progress/{id}")]
    public static async Task<ProgressReadOutcome> Get(string id, IDocumentSessionFactory store, IObservationReader observations, CancellationToken ct)
    {
        await using var session = store.QuerySession();
        var record = await session.LoadAsync<ProgressRecord>(ProgressRecord.KeyFor(id), ct);
        if (record is null) return ProgressRefusals.NotFound($"no progress '{id}'");
        var stores = await observations.LoadAsync(ct);
        return ProgressViews.For(record, stores.Runs, stores.LiveRuns, DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The progresses, newest report first, filtered by <c>session</c>, <c>plan</c> and <c>node</c>, <c>repository</c> and <c>state</c>
    /// (<c>open</c>, <c>finished</c> or <c>all</c>; by default the open ones and those finished within the last hour).
    /// </summary>
    [WolverineGet("/api/progress")]
    public static async Task<ProgressListOutcome> List(string? session, string? plan, string? node, string? repository, string? state,
        IDocumentSessionFactory store, IObservationReader observations, CancellationToken ct)
    {
        var records = await ProgressReads.AllAsync(store, ct);
        var now = DateTimeOffset.UtcNow;
        var filtered = ProgressReads.Filter(records, given(session), given(plan), given(node), given(repository), given(state), now);
        if (filtered is null) return ProgressRefusals.BadRequest("'state' is open, finished or all");

        var stores = await observations.LoadAsync(ct);
        return filtered.Select(x => ProgressViews.For(x, stores.Runs, stores.LiveRuns, now)).ToList();
    }

    private static string? given(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static async Task<string?> nodeRefusal(string? plan, string? node, IPlanReader plans, CancellationToken ct)
    {
        if (plan is null || node is null) return null;
        var registry = await plans.LoadAsync(ct);
        if (registry.Find(plan) is not { IsValid: true } found) return $"no plan '{plan}'";
        return found.Document!.Nodes.Any(x => x.Id == node) ? null : $"plan '{plan}' has no node '{node}'";
    }

    private static async Task<ProgressWriteOutcome> answer(string id, ProgressResult result, IObservationReader observations, CancellationToken ct)
    {
        if (result.NotFound) return ProgressRefusals.NotFound(result.Errors[0]);
        if (result.Conflict is { } conflict) return ProgressRefusals.Conflict(conflict);
        if (result.Record is null) return ProgressRefusals.BadRequest(result.Errors);

        var stores = await observations.LoadAsync(ct);
        var view = ProgressViews.For(result.Record, stores.Runs, stores.LiveRuns, DateTimeOffset.UtcNow);
        return new ProgressAnswer(ProgressViews.ContractVersion, result.Record.ProgressId, result.Recorded, view,
            result.Started ? true : null, result.Ignored);
    }
}

/// <summary>
/// A progress route's refusal: the one ProblemDetails every route answers with (critterstack#90), its reasons in <c>errors</c>, and the
/// contract version as <c>v</c> beside them, as every progress body carries it.
/// </summary>
public static class ProgressRefusals
{
    /// <summary>400: the request could not be read or acted on.</summary>
    public static ProblemDetails BadRequest(string error) => BadRequest([error]);

    /// <inheritdoc cref="BadRequest(string)"/>
    public static ProblemDetails BadRequest(IReadOnlyList<string> errors) => Refusals.BadRequest(errors).With("v", ProgressViews.ContractVersion);

    /// <summary>404: no such progress (or plan and node).</summary>
    public static ProblemDetails NotFound(string error) => Refusals.NotFound(error).With("v", ProgressViews.ContractVersion);

    /// <summary>409: the write conflicts with the progress as it stands (a finished progress reported to, say).</summary>
    public static ProblemDetails Conflict(string error) => Refusals.Conflict(error).With("v", ProgressViews.ContractVersion);
}

/// <summary>A write's answer, or why it was refused.</summary>
public union ProgressWriteOutcome(ProgressAnswer, ProblemDetails);

/// <summary>One progress, or 404.</summary>
public union ProgressReadOutcome(ProgressView, ProblemDetails);

/// <summary>The progresses, or 400 for a state the filter does not know.</summary>
public union ProgressListOutcome(List<ProgressView>, ProblemDetails);

/// <summary>A write's answer: <c>{ v, id, recorded, progress }</c>, a start's <c>started</c>, an add's <c>ignored</c>.</summary>
public record ProgressAnswer(
    int V, string Id, bool Recorded, ProgressView Progress,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Started,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Ignored);

/// <summary>The progress reads: every snapshot, and the list's filter.</summary>
public static class ProgressReads
{
    /// <summary>How long a finished progress stays in the default list.</summary>
    public static readonly TimeSpan RecentlyFinished = TimeSpan.FromHours(1);

    public static async Task<IReadOnlyList<ProgressRecord>> AllAsync(IDocumentSessionFactory store, CancellationToken ct)
    {
        await using var session = store.QuerySession();
        return (await session.Query<ProgressRecord>().ToListAsync(ct)).Where(x => x.ProgressId is not null).ToList();
    }

    /// <summary>The filter the list route applies; null for a <paramref name="state"/> it does not know.</summary>
    public static IReadOnlyList<ProgressRecord>? Filter(IEnumerable<ProgressRecord> records, string? session, string? plan, string? node,
        string? repository, string? state, DateTimeOffset now)
    {
        Func<ProgressRecord, bool>? byState = state switch
        {
            null => x => !x.IsFinished || now - x.FinishedAt!.Value <= RecentlyFinished,
            "open" => x => !x.IsFinished,
            "finished" => x => x.IsFinished,
            "all" => _ => true,
            _ => null
        };
        if (byState is null) return null;

        return records
            .Where(byState)
            .Where(x => session is null || x.Session == session)
            .Where(x => plan is null || x.Plan == plan)
            .Where(x => node is null || x.Node == node)
            .Where(x => repository is null || string.Equals(x.Repository, repository, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.ReportedAt)
            .ToList();
    }
}
