using System.Text.Json;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Repositories;
using JasperFx.Events.EventModeling;
using CritterStack.Coordination.Observations;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Plans;

/// <summary>
/// A plan made from an Event Model (critterstack#7): what <c>POST /api/plans/from-model</c>, the <c>plan_from_model</c> MCP
/// tool and <c>critterstack model plan</c> send. Every field is optional.
/// </summary>
public record PlanFromModelRequest
{
    /// <summary>The plan's slug; the model's name in kebab case when left out.</summary>
    public string? Slug { get; init; }

    /// <summary>The plan's title for a new plan, or a new title for a stored one; a stored plan keeps its own otherwise.</summary>
    public string? Title { get; init; }

    /// <summary>The integration branch; the slug for a new plan, and a stored plan's own otherwise.</summary>
    public string? Branch { get; init; }

    /// <summary><c>module</c>, <c>chapter</c> or <c>auto</c> (the default): what each test-run gate covers.</summary>
    public string? Gates { get; init; }

    /// <summary>Which model the console holds to read; the one pushed last when left out.</summary>
    public string? Model { get; init; }

    /// <summary>The application's <c>owner/name</c> for the gates; the repository the model's halves were pushed from,
    /// when they agree on one, when left out.</summary>
    public string? Repository { get; init; }

    /// <summary>The model itself (what <c>GET /api/event-model</c> serves), in place of one the console holds.</summary>
    public JsonElement? Descriptor { get; init; }

    /// <summary>Say what the import would do, and do nothing.</summary>
    public bool DryRun { get; init; }

    /// <summary>Make a node for every slice, the ones only derived from code that bind no specification included
    /// (critterstack#23). Left out by default, and listed in <see cref="PlanFromModelResult.LeftOut"/>.</summary>
    public bool IncludeDerived { get; init; }

    public string? By { get; init; }
}

/// <summary>What a plan-from-model run did, or would do with <see cref="DryRun"/>.</summary>
/// <param name="Yaml">The document imported (or that would be): the plan as it stands after the run.</param>
/// <param name="EventsAppended">What the import recorded; 0 on a dry run, and on a re-run of an unchanged model.</param>
public record PlanFromModelResult(
    string? Slug,
    string? Model,
    bool DryRun,
    bool Creates,
    string? GroupedBy,
    string? Yaml,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Removed,
    IReadOnlyList<KeptNode> Kept,
    IReadOnlyList<string> Notes,
    int EventsAppended,
    IReadOnlyList<string> Errors)
{
    public bool Succeeded => Errors.Count == 0;

    /// <summary>The slices that got no node because they are only derived from code and bind no specification
    /// (critterstack#23), by name; empty when <see cref="PlanFromModelRequest.IncludeDerived"/> asked for them.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];

    /// <summary>The plan's gates with no test step after the run, and why (critterstack#28): no spec run's half of the model
    /// named a spec project that holds their specs, and nobody declared one. A person declares the command.</summary>
    public IReadOnlyList<GateWithoutStep> NeedsStep { get; init; } = [];

    public static PlanFromModelResult Failed(string? slug, string? model, params string[] errors)
        => new(slug, model, false, false, null, null, [], [], [], [], [], 0, errors);
}

/// <summary>
/// The server half of plan-from-model: read the merged model, derive the plan (<see cref="PlanFromModel.Derive"/>), fold it
/// into the stored one with what has been worked on (<see cref="PlanFromModel.Merge"/>), and send the result through the
/// ordinary <see cref="ImportPlan"/> diff. It creates or changes a plan and nothing else: no claim, no session, no run.
/// </summary>
public static class PlanFromModelRun
{
    public static async Task<PlanFromModelResult> RunAsync(PlanFromModelRequest request, EventModelStore store, IRepositoryIdentity identity,
        IPlanReader plans, IObservationReader observations, IMessageBus bus, string by, bool fromAgent, CancellationToken ct)
    {
        if (!TryGrouping(request.Gates, out var grouping))
            return PlanFromModelResult.Failed(request.Slug, request.Model, $"gates '{request.Gates}' is not one of: auto, module, chapter");

        // The model: the one in the body, else the merge of every half of the model the console holds
        EventModelDescriptor? model;
        try
        {
            if (request.Descriptor is { ValueKind: JsonValueKind.Object } body)
            {
                model = body.Deserialize<EventModelDescriptor>(EventModelStore.Wire);
            }
            else
            {
                var json = store.Read(request.Model);
                if (json is null)
                {
                    return PlanFromModelResult.Failed(request.Slug, request.Model, request.Model is null
                        ? "no Event Model has been pushed to this server (PUT /api/event-model)"
                        : $"no Event Model named '{request.Model}' has been pushed to this server (GET /api/event-model/halves lists them)");
                }

                model = JsonSerializer.Deserialize<EventModelDescriptor>(json, EventModelStore.Wire);
            }
        }
        catch (JsonException e)
        {
            return PlanFromModelResult.Failed(request.Slug, request.Model, $"the Event Model does not read: {e.Message}");
        }

        if (model is null || string.IsNullOrWhiteSpace(model.Name))
            return PlanFromModelResult.Failed(request.Slug, request.Model, "the Event Model is empty");

        // The spec projects behind the spec runs' halves of this model, read from their checkouts on this machine: what each
        // gate's test step is written from (critterstack#28)
        var halves = store.Models();
        var options = new PlanFromModelOptions(request.Slug, request.Title, request.Branch, grouping,
            request.Repository ?? RepositoryOf(halves, model.Name, identity.SlugFor), request.IncludeDerived,
            SpecProjects.Find(halves, model.Name, identity.SlugFor));

        DerivedPlan derived;
        try
        {
            derived = PlanFromModel.Derive(model, options);
        }
        catch (InvalidOperationException e)
        {
            return PlanFromModelResult.Failed(request.Slug, model.Name, e.Message);
        }

        var slug = derived.Document.Plan;
        var registry = await plans.LoadAsync(ct);
        var registered = registry.Find(slug);
        if (registered is { IsValid: false })
            return PlanFromModelResult.Failed(slug, model.Name, $"plan '{slug}' does not read ({string.Join("; ", registered.Errors)}), so nothing is merged into it");

        var stores = await observations.LoadAsync(ct);
        var merge = PlanFromModel.Merge(derived, registered?.Document, id => WorkedOn(slug, id, stores, registry), options);
        if (merge.Refusal is { } refusal) return PlanFromModelResult.Failed(slug, model.Name, refusal);

        var result = new PlanFromModelResult(slug, model.Name, request.DryRun, merge.Creates, derived.GroupedBy, merge.Yaml,
            merge.Added, merge.Changed, merge.Removed, merge.Kept, merge.Notes, 0, []) { LeftOut = derived.LeftOut, NeedsStep = merge.NeedsStep };
        if (request.DryRun) return result;

        var imported = await bus.InvokeAsync<PlanCommandResult>(new ImportPlan(slug, merge.Yaml!, by, FromAgent: fromAgent), ct);
        return imported.Succeeded
            ? result with { EventsAppended = imported.EventsAppended }
            : result with { Errors = imported.Errors.Count > 0 ? imported.Errors : ["the import was refused"] };
    }

    /// <summary><c>auto</c> (or nothing), <c>module</c> or <c>chapter</c>.</summary>
    public static bool TryGrouping(string? value, out GateGrouping grouping)
    {
        grouping = GateGrouping.Auto;
        if (string.IsNullOrWhiteSpace(value)) return true;
        return Enum.TryParse(value.Trim(), ignoreCase: true, out grouping) && Enum.IsDefined(grouping);
    }

    /// <summary>
    /// What work a node of the plan has seen, in a few words, or null for none: a claim (released or lapsed included, and
    /// so every report and step on it), a gate run, a review submitted, or a node of another plan depending on it.
    /// </summary>
    public static string? WorkedOn(string slug, string id, ObservationStores stores, PlanRegistry registry)
    {
        if (stores.Claims.Latest(slug, id) is { } claim) return $"claimed by {claim.Agent}";
        if (stores.Gates.For(slug, id) is { Runs.Count: > 0 } gate) return $"its gate ran {gate.Runs.Count} time(s)";
        if (stores.Reviews.For(slug, id) is { Submitted: true } review) return $"reviewed by {review.Agent ?? "an agent"}";

        var qualified = PlanRefs.Qualify(slug, id);
        var borrower = registry.All()
            .Where(x => x.IsValid && x.Slug != slug)
            .SelectMany(x => x.Document!.Nodes.Where(n => n.DependsOn.Contains(qualified)).Select(n => PlanRefs.Qualify(x.Slug, n.Id)))
            .FirstOrDefault();
        return borrower is null ? null : $"'{borrower}' depends on it";
    }

    /// <summary>The repository every half of the model was pushed from, when they name exactly one; else null.</summary>
    public static string? RepositoryOf(IReadOnlyList<EventModelSummary> models, string model, Func<string, string?> repositoryOfRoot)
    {
        var sources = models.Where(x => string.Equals(x.Name, model, StringComparison.Ordinal)).SelectMany(x => x.Sources);
        var repositories = sources
            .Select(x => x.Repository ?? (x.Root is { } root ? repositoryOfRoot(root.TrimEnd('/', '\\')) : null))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return repositories.Count == 1 ? repositories[0] : null;
    }
}

/// <summary>
/// <c>POST /api/plans/from-model</c>: create or update a plan from the merged Event Model the server holds (or one in the
/// body). A 200 with what changed; a 400 with the reason when nothing is imported. <c>dryRun</c> says what would change.
/// </summary>
public static class PlanFromModelEndpoints
{
    /// <summary>200 with what changed (or would), or the 400 when nothing is imported: its reasons as <c>errors</c>, with the plan's
    /// <c>slug</c>, the <c>model</c> and any <c>notes</c> beside them (critterstack#90).</summary>
    public union Outcome(PlanFromModelResult, Microsoft.AspNetCore.Mvc.ProblemDetails);

    [WolverinePost("/api/plans/from-model")]
    public static async Task<Outcome> Post(PlanFromModelRequest request, EventModelStore store, IRepositoryIdentity identity,
        IPlanReader plans, IObservationReader observations, IMessageBus bus, CancellationToken ct)
    {
        var result = await PlanFromModelRun.RunAsync(request, store, identity, plans, observations, bus, request.By ?? "http", fromAgent: false, ct);
        return result.Succeeded
            ? result
            : Refusals.BadRequest(result.Errors).With("slug", result.Slug).With("model", result.Model)
                .With("notes", result.Notes.Count > 0 ? result.Notes : null);
    }
}
