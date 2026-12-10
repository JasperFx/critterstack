using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.EventModel;

public record DismissModelWarningRequest(string Key, string? By, string? Reason);

/// <summary>What a pushed report was stored as: its source, the tool, the model and how many warnings it carries.</summary>
public record ModelWarningsStored(string Source, string Tool, string? Model, int Warnings);

/// <summary>200 with what was stored, or a 400 problem saying why the body is neither tool's <c>--json</c>.</summary>
public union ModelWarningsPushOutcome(ModelWarningsStored, ProblemDetails);

/// <summary>200 with the dismissal, 409 when there is no such warning to dismiss.</summary>
public union ModelWarningDismissOutcome(ModelWarningDismissal, ConflictErrors);

/// <summary>204 when the dismissal was taken back, 404 when there was none.</summary>
public union ModelWarningRestoreOutcome(NoContent, NotFound);

/// <summary>
/// The Event Model's tool warnings, on the same open wire as the model itself: a person pipes a tool's
/// <c>--json</c> here (<c>wolverine scaffold --json | critterstack warnings push</c>, or curl), and the Event Model page and a
/// plan's slice cards read it back. Open, like <c>/api/event-model</c>: the producers are MIT tools, and the canvas the
/// warnings sit beside is open.
/// </summary>
public static class ModelWarningEndpoints
{
    /// <summary>Every source's latest report and its warnings, each with its dismissal if a person gave one.</summary>
    [WolverineGet("/api/event-model-warnings")]
    public static ModelWarningsView Get(ModelWarningStore store) => store.View();

    /// <summary>A tool's report under the tool's own name: <c>wolverine-scaffold</c> or <c>bobcat-import</c>.</summary>
    [WolverinePut("/api/event-model-warnings")]
    public static Task<ModelWarningsPushOutcome> Put(HttpRequest request, ModelWarningStore store, IMessageBus bus)
        => PutSource(null, request, store, bus);

    /// <summary>
    /// A tool's report under a source name of the pusher's choosing, for two applications' scaffolds on one console.
    /// Replaces that source's last report. 400 with the reason when the body is neither tool's <c>--json</c>.
    /// </summary>
    [WolverinePut("/api/event-model-warnings/{source}")]
    public static async Task<ModelWarningsPushOutcome> PutSource(string? source, HttpRequest request, ModelWarningStore store, IMessageBus bus)
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);

        var report = store.Store(body, source, DateTimeOffset.UtcNow, out var error);
        if (report is null) return new ProblemDetails { Status = StatusCodes.Status400BadRequest, Detail = error };

        await bus.PublishAsync(new ModelWarningsChanged(report.Source));
        return new ModelWarningsStored(report.Source, report.Tool, report.Model, report.Warnings.Count);
    }

    /// <summary>A person judged a warning fine. It stays listed, as dismissed, while the tool still reports it.</summary>
    [WolverinePost("/api/event-model-warnings/dismissals")]
    public static async Task<ModelWarningDismissOutcome> Dismiss(DismissModelWarningRequest request, ModelWarningStore store, IMessageBus bus)
    {
        var dismissal = store.Dismiss(request.Key, request.By ?? "critterstack-ui", request.Reason, DateTimeOffset.UtcNow, out var error);
        if (dismissal is null) return new ConflictErrors(error!);

        await bus.PublishAsync(new ModelWarningsChanged(dismissal.Source));
        return dismissal;
    }

    /// <summary>Take a dismissal back.</summary>
    [WolverineDelete("/api/event-model-warnings/dismissals/{key}")]
    public static async Task<ModelWarningRestoreOutcome> Restore(string key, ModelWarningStore store, IMessageBus bus)
    {
        if (!store.Restore(key)) return TypedResults.NotFound();

        await bus.PublishAsync(new ModelWarningsChanged(""));
        return TypedResults.NoContent();
    }
}
