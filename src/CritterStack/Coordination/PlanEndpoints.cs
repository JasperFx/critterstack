using Microsoft.AspNetCore.Http.HttpResults;
using CritterStack.Coordination.Gates;
using Microsoft.AspNetCore.Mvc;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Security;
using Wolverine;
using Wolverine.Attributes;
using Wolverine.Http;

namespace CritterStack.Coordination;

/// <summary>REST bodies for the planning steps. Every one carries <c>by</c> — who is asking —
/// because every plan event records it.</summary>
/// <summary><c>repoBranches</c>: the branch each repository's pins are read from, keyed by alias or "org/name".</summary>
public record CreatePlanRequest(string Slug, string? Title, string? Anchor, Dictionary<string, string>? Repos, string? By, string? Color = null, string? Branch = null,
    Dictionary<string, string>? RepoBranches = null);

/// <summary>Branch null = unchanged, "" = cleared. RepoBranches null = unchanged, {} = cleared.</summary>
public record ChangePlanHeaderRequest(string? Title, string? Anchor, Dictionary<string, string>? Repos, string? By, string? Color = null, string? Branch = null,
    Dictionary<string, string>? RepoBranches = null);

/// <summary>A plan's shared resources: name to capacity.</summary>
public record PlanResourcesRequest(Dictionary<string, int>? Resources, string? By, List<string>? Machine = null);

/// <summary>A person's note: what they say, any http(s) links that back it, and who.</summary>
public record PlanNoteRequest(string? Text, IReadOnlyList<string>? Links, string? By);

/// <param name="Checkout">A checkout to check a gate's steps against; left out, nothing is checked.</param>
public record PlanNodeRequest(NodeSpec Node, string? By, string? Checkout = null);

public record BindNodeRequest(string? Repo, int? Issue, int? Pr, string? By);

/// <summary>A purge: <c>Confirm</c> is the slug typed again.</summary>
public record PurgePlanRequest(string? Confirm, string? By);

/// <summary>An archived plan, as the plans page lists them for purging.</summary>
public record ArchivedPlanView(string Slug, string Title, string? Color, int Nodes, DateTimeOffset ArchivedAt, string ArchivedBy);

/// <summary>DependsOn is a bare node id or a qualified <c>plan/node</c> — in the body, because a
/// slash in a path segment does not survive routing.</summary>
public record LinkNodesRequest(string DependsOn, string? By);

/// <summary>A purged plan: where its YAML was written, how many streams went, and the YAML itself.</summary>
public record PlanPurged(string Slug, string? ExportPath, int StreamsDeleted, string? Yaml);

/// <summary>200 with the purge, 404 for no such plan, 400 when the confirmation is not the slug, 409 when the plan cannot go.</summary>
public union PurgeOutcome(PlanPurged, NotFoundErrors, BadRequestErrors, ConflictErrors);

/// <summary>A plan command's answer: 200 with the plan as it now stands, 404 for no such plan, 400 with the handler's own reasons.</summary>
public union PlanCommandOutcome(PlanDetail, NotFoundErrors, BadRequestErrors);

/// <summary><see cref="PlanCommandOutcome"/> for a create (a plan, a node): 201 with its location when it made something.</summary>
public union PlanCreateOutcome(PlanDetail, Created<PlanDetail>, NotFoundErrors, BadRequestErrors);

/// <summary>
/// The live DAG read, in its own class because its 409 guard is class-scoped middleware —
/// parked beside <see cref="PlanEndpoints"/> it would attach to every slug-bearing route,
/// including <c>Find</c>, which deliberately serves invalid plans so their errors render.
/// The endpoint returns the CONCRETE view: a nullable return is Wolverine's 200-or-404, and
/// the concrete type is what OpenAPI and the Event Model read — an <c>IResult</c> here rendered
/// a literal "IResult" read-model card on the canvas (Jeremy's 2026-08-31 review note, and the
/// reason the reads in this file dropped IResult).
/// </summary>
public static class PlanStatusEndpoint
{
    /// <summary>409 for a plan that registered with errors — there is no DAG to report on, and
    /// a 404 would send the caller hunting for a typo in the slug instead of at the errors.</summary>
    public static async Task<ProblemDetails> ValidateAsync(
        string slug, IPlanReader plans, CancellationToken ct)
    {
        var plan = (await plans.LoadAsync(ct)).Find(slug);
        if (plan is { IsValid: false })
            return new ProblemDetails
            {
                Detail = $"Plan '{slug}' registered with errors: {string.Join("; ", plan.Errors)}",
                Status = 409,
            };

        return WolverineContinue.NoProblems;
    }

    /// <summary>Per-node derived status plus the ready set, for one plan.</summary>
    [WolverineGet("/api/plans/{slug}/status")]
    public static async Task<PlanStatusView?> Status(
        string slug, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        var plan = registry.Find(slug);
        if (plan is null || !plan.IsValid) return null;

        return PlanStatus.ForAll(registry, await observations.LoadAsync(ct))[slug];
    }
}

/// <summary>
/// The plan surface over HTTP — reads as concrete views, every planning step as a command
/// through Wolverine to <see cref="PlanHandler"/>, exactly as the MCP tools send it: one
/// decision path, two transports (the architecture of record; the endpoint-as-mediator caution
/// in the Wolverine.HTTP guidance yields to it here, deliberately). The command responses map one
/// <see cref="PlanCommandResult"/> onto 201/200/400/404, the refusal errors being the HANDLER's (the parser's own
/// messages), not re-derivable in a Validate without a second decider. They return <see cref="PlanCommandOutcome"/>,
/// a C# union whose cases carry those statuses (critterstack#77); they returned <c>IResult</c> before.
/// </summary>
public static class PlanEndpoints
{
    private const string DefaultBy = "http";

    [WolverineGet("/api/plans")]
    public static async Task<PlanSummary[]> All(IPlanReader plans, CancellationToken ct)
        => (await plans.LoadAsync(ct)).All().Select(PlanViews.Summarize).ToArray();

    /// <summary>The archived plans, newest archive first: what the plans page offers to
    /// purge. <c>ArchivedAt</c> is the plan's last change, which for an archived plan is the archive.</summary>
    [WolverineGet("/api/plans/archived")]
    public static async Task<ArchivedPlanView[]> Archived(IDocumentSessionFactory store, CancellationToken ct)
    {
        await using var session = store.QuerySession();
        return (await session.Query<PlanRecord>().Where(x => x.Archived).ToListAsync(ct))
            .OrderByDescending(x => x.UpdatedAt)
            .Select(x => new ArchivedPlanView(x.Slug, x.Title, x.Color, x.Nodes.Count, x.UpdatedAt, x.LastChangedBy))
            .ToArray();
    }

    /// <summary>
    /// Hard archive: delete an ARCHIVED plan, its claims and its baselines, after writing
    /// its YAML to <c>CritterStack:PurgedPath</c>. The body's <c>confirm</c> must be the slug. People only:
    /// there is no MCP twin. 404 for no such plan, 409 when it is active or another plan depends on it.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/purge")]
    public static async Task<PurgeOutcome> Purge(string slug, PurgePlanRequest request, PlanPurger purger, CancellationToken ct)
    {
        var result = await purger.PurgeAsync(slug, request.Confirm, request.By ?? DefaultBy, DateTimeOffset.UtcNow, ct);
        if (result.NotFound) return new NotFoundErrors($"no plan '{slug}'");
        if (result.Errors.Count > 0)
        {
            return request.Confirm != slug
                ? new BadRequestErrors(result.Errors)
                : new ConflictErrors(result.Errors);
        }

        return new PlanPurged(slug, result.ExportPath, result.StreamsDeleted, result.Yaml);
    }

    [WolverineGet("/api/plans/{slug}")]
    public static async Task<PlanDetail?> Find(string slug, IPlanReader plans, CancellationToken ct)
    {
        var plan = (await plans.LoadAsync(ct)).Find(slug);
        return plan is null ? null : PlanViews.Detail(plan);
    }

    /// <summary>
    /// The plan as a schema-1 YAML document, as plain text. Importing it back into the
    /// plan appends nothing. Null (a 404) for a plan that is not here, or one with no readable
    /// document to export.
    /// </summary>
    /// <summary>The folder feeds this server watches, by name: what <c>critterstack setup</c> registers as NuGet sources on this machine.</summary>
    [WolverineGet("/api/plans/feeds")]
    public static IReadOnlyDictionary<string, string> Feeds(NuGet.NuGetFeeds feeds) => feeds.FolderFeeds();

    [WolverineGet("/api/plans/{slug}/export")]
    public static async Task<string?> Export(string slug, IPlanReader plans, CancellationToken ct)
        => (await plans.LoadAsync(ct)).Find(slug)?.Document is { } document ? PlanParser.Export(document) : null;

    /// <summary>The plan's history: every event on its stream, with who and when. Null (a 404)
    /// for a stream with no events — the plan never existed here.</summary>
    [WolverineGet("/api/plans/{slug}/history")]
    public static async Task<IReadOnlyList<PlanHistoryEntry>?> History(
        string slug, IDocumentSessionFactory store, CancellationToken ct)
    {
        var history = await PlanHistory.LoadAsync(store, slug, ct);
        return history.Count == 0 ? null : history;
    }

    /// <summary>The plan's activity, newest first (<see cref="PlanTimeline"/>): its own stream, its nodes'
    /// claims, gate runs and GitHub observations, a line per change, each naming its node. Null (a 404)
    /// for a plan that never existed here; an archived plan's nodes are no longer read, only its stream.</summary>
    [WolverineGet("/api/plans/{slug}/timeline")]
    public static async Task<IReadOnlyList<TimelineEntry>?> Timeline(
        string slug, int? limit, IDocumentSessionFactory store, IPlanReader plans, CancellationToken ct)
    {
        var nodes = (await plans.LoadAsync(ct)).Find(slug)?.Document?.Nodes ?? [];
        var timeline = await PlanTimeline.LoadAsync(store, slug, nodes, Math.Clamp(limit ?? PlanTimeline.DefaultLimit, 1, 2000), ct);
        return timeline.Count == 0 ? null : timeline;
    }

    [WolverinePost("/api/plans")]
    public static async Task<PlanCreateOutcome> Create(CreatePlanRequest request, IMessageBus bus, CancellationToken ct)
        => created(await bus.InvokeAsync<PlanCommandResult>(
            new CreatePlan(request.Slug, request.Title ?? request.Slug, request.Anchor, request.Repos, request.By ?? DefaultBy, request.Color, request.Branch,
                request.RepoBranches), ct));

    [WolverinePatch("/api/plans/{slug}")]
    public static async Task<PlanCommandOutcome> ChangeHeader(string slug, ChangePlanHeaderRequest request, IMessageBus bus, CancellationToken ct)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new ChangePlanHeader(slug, request.Title, request.Anchor, request.Repos, request.By ?? DefaultBy, request.Color, request.Branch,
                request.RepoBranches), ct));

    /// <summary>
    /// Import a whole YAML document (raw body). Creates the plan or diffs the document into the
    /// existing one; an invalid document is refused with its errors — the importer is right
    /// there to hear them. <c>?by=</c> names who is importing.
    /// </summary>
    [WolverinePut("/api/plans/{slug}")]
    public static async Task<PlanCommandOutcome> Import(string slug, HttpRequest request, IMessageBus bus)
    {
        using var reader = new StreamReader(request.Body);
        var yaml = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
        var by = request.Query["by"].FirstOrDefault() ?? DefaultBy;

        var result = await bus.InvokeAsync<PlanCommandResult>(new ImportPlan(slug, yaml, by), request.HttpContext.RequestAborted);
        return respond(result, warnings: PlanCheckouts.Warnings(result, null, PlanCheckouts.For(request.Query["checkout"].FirstOrDefault())));
    }

    /// <summary>Archive — out of the active set; the history stays. <c>?by=</c> names who.</summary>
    [WolverineDelete("/api/plans/{slug}")]
    public static async Task<PlanCommandOutcome> Archive(string slug, HttpRequest request, IMessageBus bus)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new ArchivePlan(slug, request.Query["by"].FirstOrDefault() ?? DefaultBy), request.HttpContext.RequestAborted));

    [WolverinePost("/api/plans/{slug}/nodes")]
    public static async Task<PlanCreateOutcome> AddNode(string slug, PlanNodeRequest request, IMessageBus bus, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<PlanCommandResult>(new AddPlanNode(slug, request.Node, request.By ?? DefaultBy), ct);
        return created(result, PlanCheckouts.Warnings(result, request.Node.Id, PlanCheckouts.For(request.Checkout)));
    }

    [WolverinePut("/api/plans/{slug}/nodes/{id}")]
    public static async Task<PlanCommandOutcome> ChangeNode(string slug, string id, PlanNodeRequest request, IMessageBus bus, CancellationToken ct)
    {
        request.Node.Id ??= id;
        if (request.Node.Id != id) return new BadRequestErrors($"the body names node '{request.Node.Id}' but the route names '{id}'");

        var result = await bus.InvokeAsync<PlanCommandResult>(new ChangePlanNode(slug, request.Node, request.By ?? DefaultBy), ct);
        return respond(result, warnings: PlanCheckouts.Warnings(result, id, PlanCheckouts.For(request.Checkout)));
    }

    /// <summary>The plan's shared resources and their capacities, replaced whole.</summary>
    [WolverinePut("/api/plans/{slug}/resources")]
    public static async Task<PlanCommandOutcome> DeclareResources(string slug, PlanResourcesRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(new DeclarePlanResources(slug, request.Resources ?? [], request.By ?? DefaultBy, request.Machine), ct));
    }

    /// <summary>A person's note on the plan. A person's; over MCP only the plan's live lead relays one.</summary>
    [WolverinePost("/api/plans/{slug}/notes")]
    public static async Task<PlanCommandOutcome> AddNote(string slug, PlanNoteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(new AddPlanNote(slug, null, request.Text ?? "", request.Links, request.By ?? DefaultBy), ct));
    }

    /// <summary>A person's note on one node.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/notes")]
    public static async Task<PlanCommandOutcome> AddNodeNote(string slug, string id, PlanNoteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(new AddPlanNote(slug, id, request.Text ?? "", request.Links, request.By ?? DefaultBy), ct));
    }

    /// <summary>A person clears the plan's lead: <c>?by=…&amp;reason=…</c>. The lead takes it over MCP
    /// (<c>lead_plan</c>), and a person can always take it away, alive or not.</summary>
    [WolverineDelete("/api/plans/{slug}/lead")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static async Task<PlanCommandOutcome> ClearLead(string slug, HttpRequest request, IMessageBus bus)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(
            new ClearPlanLead(slug, request.Query["by"].FirstOrDefault() ?? DefaultBy, Reason: request.Query["reason"].FirstOrDefault()),
            request.HttpContext.RequestAborted));
    }

    [WolverineDelete("/api/plans/{slug}/nodes/{id}")]
    public static async Task<PlanCommandOutcome> RemoveNode(string slug, string id, HttpRequest request, IMessageBus bus)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new RemovePlanNode(slug, id, request.Query["by"].FirstOrDefault() ?? DefaultBy), request.HttpContext.RequestAborted));

    /// <summary>Add a dependency edge; the dependency may be <c>plan/node</c> in another plan.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/depends-on")]
    public static async Task<PlanCommandOutcome> Link(string slug, string id, LinkNodesRequest request, IMessageBus bus, CancellationToken ct)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new LinkPlanNodes(slug, id, request.DependsOn, request.By ?? DefaultBy), ct));

    /// <summary>Remove a dependency edge: <c>?dependsOn=plan/node&amp;by=…</c>.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/depends-on")]
    public static async Task<PlanCommandOutcome> Unlink(string slug, string id, HttpRequest request, IMessageBus bus)
    {
        var dependsOn = request.Query["dependsOn"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(dependsOn))
            return new BadRequestErrors("'dependsOn' query parameter is required");

        return respond(await bus.InvokeAsync<PlanCommandResult>(
            new UnlinkPlanNodes(slug, id, dependsOn, request.Query["by"].FirstOrDefault() ?? DefaultBy), request.HttpContext.RequestAborted));
    }

    /// <summary>Bind an unrealized issue/pr node to the real GitHub thing.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/bind")]
    public static async Task<PlanCommandOutcome> Bind(string slug, string id, BindNodeRequest request, IMessageBus bus, CancellationToken ct)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new BindPlanNode(slug, id, request.Repo, request.Issue, request.Pr, request.By ?? DefaultBy), ct));

    private static PlanCommandOutcome respond(PlanCommandResult result, IReadOnlyList<string>? warnings = null)
    {
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        if (!result.Succeeded) return new BadRequestErrors(result.Errors);
        return detailOf(result, warnings);
    }

    /// <summary><see cref="respond"/>, but 201 with the plan's location when the create appended anything.</summary>
    private static PlanCreateOutcome created(PlanCommandResult result, IReadOnlyList<string>? warnings = null)
    {
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        if (!result.Succeeded) return new BadRequestErrors(result.Errors);
        var detail = detailOf(result, warnings);
        return result.EventsAppended > 0 ? TypedResults.Created($"/api/plans/{result.Plan!.Slug}", detail) : detail;
    }

    private static PlanDetail detailOf(PlanCommandResult result, IReadOnlyList<string>? warnings)
    {
        var all = result.Warnings.Concat(warnings ?? []).ToList();
        return PlanViews.Detail(result.Plan!.ToRegisteredPlan()) with
        {
            Warnings = all.Count > 0 ? all : null, EventsRecorded = result.EventsAppended
        };
    }
}
