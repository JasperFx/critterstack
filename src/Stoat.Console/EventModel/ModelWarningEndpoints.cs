using Microsoft.AspNetCore.Http;
using Stoat.Console.Contracts;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Console.EventModel;

public record DismissModelWarningRequest(string Key, string? By, string? Reason);

/// <summary>
/// The Event Model's tool warnings (stoat#91), on the same open wire as the model itself: a person pipes a tool's
/// <c>--json</c> here (<c>wolverine scaffold --json | critterstack warnings push</c>, or curl), and the Event Model page and a
/// plan's slice cards read it back. Open, like <c>/api/event-model</c>: the producers are MIT tools, and the canvas the
/// warnings sit beside is open.
/// </summary>
public static class ModelWarningEndpoints
{
    /// <summary>Every source's latest report and its warnings, each with its dismissal if a person gave one.</summary>
    [WolverineGet("/api/event-model-warnings")]
    public static ModelWarningsView Get([NotBody] ModelWarningStore store) => store.View();

    /// <summary>A tool's report under the tool's own name: <c>wolverine-scaffold</c> or <c>bobcat-import</c>.</summary>
    [WolverinePut("/api/event-model-warnings")]
    public static Task<IResult> Put(HttpRequest request, [NotBody] ModelWarningStore store, [NotBody] IMessageBus bus)
        => PutSource(null, request, store, bus);

    /// <summary>
    /// A tool's report under a source name of the pusher's choosing, for two applications' scaffolds on one console.
    /// Replaces that source's last report. 400 with the reason when the body is neither tool's <c>--json</c>.
    /// </summary>
    [WolverinePut("/api/event-model-warnings/{source}")]
    public static async Task<IResult> PutSource(string? source, HttpRequest request, [NotBody] ModelWarningStore store, [NotBody] IMessageBus bus)
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);

        var report = store.Store(body, source, DateTimeOffset.UtcNow, out var error);
        if (report is null) return Results.Problem(statusCode: 400, detail: error);

        await bus.PublishAsync(new ModelWarningsChanged(report.Source));
        return Results.Ok(new { source = report.Source, tool = report.Tool, model = report.Model, warnings = report.Warnings.Count });
    }

    /// <summary>A person judged a warning fine (stoat#91). It stays listed, as dismissed, while the tool still reports it.</summary>
    [WolverinePost("/api/event-model-warnings/dismissals")]
    public static async Task<IResult> Dismiss(DismissModelWarningRequest request, [NotBody] ModelWarningStore store, [NotBody] IMessageBus bus)
    {
        var dismissal = store.Dismiss(request.Key, request.By ?? "critterstack-ui", request.Reason, DateTimeOffset.UtcNow, out var error);
        if (dismissal is null) return Results.Conflict(new { errors = new[] { error } });

        await bus.PublishAsync(new ModelWarningsChanged(dismissal.Source));
        return Results.Ok(dismissal);
    }

    /// <summary>Take a dismissal back.</summary>
    [WolverineDelete("/api/event-model-warnings/dismissals/{key}")]
    public static async Task<IResult> Restore(string key, [NotBody] ModelWarningStore store, [NotBody] IMessageBus bus)
    {
        if (!store.Restore(key)) return Results.NotFound();

        await bus.PublishAsync(new ModelWarningsChanged(""));
        return Results.NoContent();
    }
}
