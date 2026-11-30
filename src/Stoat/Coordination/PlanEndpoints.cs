using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Gates;
using Microsoft.AspNetCore.Mvc;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Coordination;

/// <summary>REST bodies for the planning steps. Every one carries <c>by</c> — who is asking —
/// because every plan event records it.</summary>
/// <summary><c>repoBranches</c>: the branch each repository's pins are read from (stoat#156), keyed by alias or "org/name".</summary>
/// <summary><c>model</c> / <c>skills</c>: what the plan's workers start with (stoat#178).</summary>
public record CreatePlanRequest(string Slug, string? Title, string? Anchor, Dictionary<string, string>? Repos, string? By, string? Color = null, string? Branch = null,
    Dictionary<string, string>? RepoBranches = null, string? Model = null, List<string>? Skills = null);

/// <summary>Branch null = unchanged, "" = cleared. RepoBranches null = unchanged, {} = cleared.</summary>
/// <summary>Model null = unchanged, "" = cleared; Skills null = unchanged, [] = cleared (stoat#178).</summary>
public record ChangePlanHeaderRequest(string? Title, string? Anchor, Dictionary<string, string>? Repos, string? By, string? Color = null, string? Branch = null,
    Dictionary<string, string>? RepoBranches = null, string? Model = null, List<string>? Skills = null);

/// <summary>A plan's shared resources (stoat#101): name to capacity.</summary>
public record PlanResourcesRequest(Dictionary<string, int>? Resources, string? By, List<string>? Machine = null);

/// <summary>A person's note (stoat#119): what they say, any http(s) links that back it, and who.</summary>
public record PlanNoteRequest(string? Text, IReadOnlyList<string>? Links, string? By);

/// <param name="Checkout">A checkout to check a gate's steps against (stoat#122); defaults to the plan runner's on this machine.</param>
public record PlanNodeRequest(NodeSpec Node, string? By, string? Checkout = null);

public record BindNodeRequest(string? Repo, int? Issue, int? Pr, string? By);

/// <summary>A purge (stoat#96): <c>Confirm</c> is the slug typed again.</summary>
public record PurgePlanRequest(string? Confirm, string? By);

/// <summary>An archived plan, as the plans page lists them for purging.</summary>
public record ArchivedPlanView(string Slug, string Title, string? Color, int Nodes, DateTimeOffset ArchivedAt, string ArchivedBy);

/// <summary>DependsOn is a bare node id or a qualified <c>plan/node</c> — in the body, because a
/// slash in a path segment does not survive routing.</summary>
public record LinkNodesRequest(string DependsOn, string? By);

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
/// in the Wolverine.HTTP guidance yields to it here, deliberately). The command responses keep
/// <c>IResult</c> under that guidance's own carve-out — mapping one <see cref="PlanCommandResult"/>
/// onto 201/200/400/404 is genuinely variable runtime branching, and the refusal errors are the
/// HANDLER's (the parser's own messages), not re-derivable in a Validate without a second decider.
/// </summary>
public static class PlanEndpoints
{
    private const string DefaultBy = "http";

    [WolverineGet("/api/plans")]
    public static async Task<PlanSummary[]> All(IPlanReader plans, CancellationToken ct)
        => (await plans.LoadAsync(ct)).All().Select(PlanViews.Summarize).ToArray();

    /// <summary>The archived plans, newest archive first (stoat#96): what the plans page offers to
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
    /// Hard archive (stoat#96): delete an ARCHIVED plan, its claims and its baselines, after writing
    /// its YAML to <c>Stoat:PurgedPath</c>. The body's <c>confirm</c> must be the slug. People only:
    /// there is no MCP twin. 404 for no such plan, 409 when it is active or another plan depends on it.
    /// </summary>
    [WolverinePost("/api/plans/{slug}/purge")]
    public static async Task<IResult> Purge(string slug, PurgePlanRequest request, PlanPurger purger, CancellationToken ct)
    {
        var result = await purger.PurgeAsync(slug, request.Confirm, request.By ?? DefaultBy, DateTimeOffset.UtcNow, ct);
        if (result.NotFound) return Results.NotFound(new { errors = new[] { $"no plan '{slug}'" } });
        if (result.Errors.Count > 0)
        {
            return request.Confirm != slug
                ? Results.BadRequest(new { errors = result.Errors })
                : Results.Conflict(new { errors = result.Errors });
        }

        return Results.Ok(new { slug, exportPath = result.ExportPath, streamsDeleted = result.StreamsDeleted, yaml = result.Yaml });
    }

    [WolverineGet("/api/plans/{slug}")]
    public static async Task<PlanDetail?> Find(string slug, IPlanReader plans, CancellationToken ct)
    {
        var plan = (await plans.LoadAsync(ct)).Find(slug);
        return plan is null ? null : PlanViews.Detail(plan);
    }

    /// <summary>
    /// The plan as a schema-1 YAML document (stoat#65), as plain text. Importing it back into the
    /// plan appends nothing. Null (a 404) for a plan that is not here, or one with no readable
    /// document to export.
    /// </summary>
    /// <summary>Every skill the active plans' nodes use (stoat#185), so <c>stoat setup</c> can say which aren't installed here.</summary>
    [WolverineGet("/api/plans/skills")]
    public static async Task<IReadOnlyList<string>> Skills(IPlanReader plans, CancellationToken ct)
        => (await plans.LoadAsync(ct)).All()
            .Where(x => x.Document is not null)
            .SelectMany(x => x.Document!.Nodes.SelectMany(n => Runner.WorkerSkills.For(n, x.Document.Skills)))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>The folder feeds this server watches (stoat#218), by name: what <c>stoat setup</c> registers as NuGet sources on this machine.</summary>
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
    public static async Task<IResult> Create(CreatePlanRequest request, IMessageBus bus, CancellationToken ct)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new CreatePlan(request.Slug, request.Title ?? request.Slug, request.Anchor, request.Repos, request.By ?? DefaultBy, request.Color, request.Branch,
                request.RepoBranches, request.Model, request.Skills), ct),
            created: true);

    [WolverinePatch("/api/plans/{slug}")]
    public static async Task<IResult> ChangeHeader(string slug, ChangePlanHeaderRequest request, IMessageBus bus, CancellationToken ct)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new ChangePlanHeader(slug, request.Title, request.Anchor, request.Repos, request.By ?? DefaultBy, request.Color, request.Branch,
                request.RepoBranches, request.Model, request.Skills), ct));

    /// <summary>
    /// Import a whole YAML document (raw body). Creates the plan or diffs the document into the
    /// existing one; an invalid document is refused with its errors — the importer is right
    /// there to hear them. <c>?by=</c> names who is importing.
    /// </summary>
    [WolverinePut("/api/plans/{slug}")]
    public static async Task<IResult> Import(string slug, HttpRequest request, [NotBody] IMessageBus bus, [NotBody] PlanRunnerRegistry runners)
    {
        using var reader = new StreamReader(request.Body);
        var yaml = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
        var by = request.Query["by"].FirstOrDefault() ?? DefaultBy;

        var result = await bus.InvokeAsync<PlanCommandResult>(new ImportPlan(slug, yaml, by), request.HttpContext.RequestAborted);
        return respond(result, warnings: PlanCheckouts.Warnings(result, null, PlanCheckouts.For(slug, runners, request.Query["checkout"].FirstOrDefault())));
    }

    /// <summary>Archive — out of the active set; the history stays. <c>?by=</c> names who.</summary>
    [WolverineDelete("/api/plans/{slug}")]
    public static async Task<IResult> Archive(string slug, HttpRequest request, [NotBody] IMessageBus bus)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new ArchivePlan(slug, request.Query["by"].FirstOrDefault() ?? DefaultBy), request.HttpContext.RequestAborted));

    [WolverinePost("/api/plans/{slug}/nodes")]
    public static async Task<IResult> AddNode(string slug, PlanNodeRequest request, IMessageBus bus, PlanRunnerRegistry runners, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<PlanCommandResult>(new AddPlanNode(slug, request.Node, request.By ?? DefaultBy), ct);
        return respond(result, created: true, PlanCheckouts.Warnings(result, request.Node.Id, PlanCheckouts.For(slug, runners, request.Checkout)));
    }

    [WolverinePut("/api/plans/{slug}/nodes/{id}")]
    public static async Task<IResult> ChangeNode(string slug, string id, PlanNodeRequest request, IMessageBus bus, PlanRunnerRegistry runners, CancellationToken ct)
    {
        request.Node.Id ??= id;
        if (request.Node.Id != id) return Results.BadRequest(new { errors = new[] { $"the body names node '{request.Node.Id}' but the route names '{id}'" } });

        var result = await bus.InvokeAsync<PlanCommandResult>(new ChangePlanNode(slug, request.Node, request.By ?? DefaultBy), ct);
        return respond(result, warnings: PlanCheckouts.Warnings(result, id, PlanCheckouts.For(slug, runners, request.Checkout)));
    }

    /// <summary>The plan's shared resources and their capacities, replaced whole (stoat#101).</summary>
    [WolverinePut("/api/plans/{slug}/resources")]
    public static async Task<IResult> DeclareResources(string slug, PlanResourcesRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(new DeclarePlanResources(slug, request.Resources ?? [], request.By ?? DefaultBy, request.Machine), ct));
    }

    /// <summary>A person's note on the plan (stoat#119). A person's; over MCP only the plan's live lead relays one (stoat#244).</summary>
    [WolverinePost("/api/plans/{slug}/notes")]
    public static async Task<IResult> AddNote(string slug, PlanNoteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(new AddPlanNote(slug, null, request.Text ?? "", request.Links, request.By ?? DefaultBy), ct));
    }

    /// <summary>A person's note on one node (stoat#119).</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/notes")]
    public static async Task<IResult> AddNodeNote(string slug, string id, PlanNoteRequest request, IMessageBus bus, CancellationToken ct)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(new AddPlanNote(slug, id, request.Text ?? "", request.Links, request.By ?? DefaultBy), ct));
    }

    /// <summary>A person clears the plan's lead (stoat#120): <c>?by=…&amp;reason=…</c>. The lead takes it over MCP
    /// (<c>lead_plan</c>), and a person can always take it away, alive or not.</summary>
    [WolverineDelete("/api/plans/{slug}/lead")]
    public static async Task<IResult> ClearLead(string slug, HttpRequest request, [NotBody] IMessageBus bus)
    {
        return respond(await bus.InvokeAsync<PlanCommandResult>(
            new ClearPlanLead(slug, request.Query["by"].FirstOrDefault() ?? DefaultBy, Reason: request.Query["reason"].FirstOrDefault()),
            request.HttpContext.RequestAborted));
    }

    [WolverineDelete("/api/plans/{slug}/nodes/{id}")]
    public static async Task<IResult> RemoveNode(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new RemovePlanNode(slug, id, request.Query["by"].FirstOrDefault() ?? DefaultBy), request.HttpContext.RequestAborted));

    /// <summary>Add a dependency edge; the dependency may be <c>plan/node</c> in another plan.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/depends-on")]
    public static async Task<IResult> Link(string slug, string id, LinkNodesRequest request, IMessageBus bus, CancellationToken ct)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new LinkPlanNodes(slug, id, request.DependsOn, request.By ?? DefaultBy), ct));

    /// <summary>Remove a dependency edge: <c>?dependsOn=plan/node&amp;by=…</c>.</summary>
    [WolverineDelete("/api/plans/{slug}/nodes/{id}/depends-on")]
    public static async Task<IResult> Unlink(string slug, string id, HttpRequest request, [NotBody] IMessageBus bus)
    {
        var dependsOn = request.Query["dependsOn"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(dependsOn))
            return Results.BadRequest(new { errors = new[] { "'dependsOn' query parameter is required" } });

        return respond(await bus.InvokeAsync<PlanCommandResult>(
            new UnlinkPlanNodes(slug, id, dependsOn, request.Query["by"].FirstOrDefault() ?? DefaultBy), request.HttpContext.RequestAborted));
    }

    /// <summary>Bind an unrealized issue/pr node to the real GitHub thing.</summary>
    [WolverinePost("/api/plans/{slug}/nodes/{id}/bind")]
    public static async Task<IResult> Bind(string slug, string id, BindNodeRequest request, IMessageBus bus, CancellationToken ct)
        => respond(await bus.InvokeAsync<PlanCommandResult>(
            new BindPlanNode(slug, id, request.Repo, request.Issue, request.Pr, request.By ?? DefaultBy), ct));

    /// <summary>Re-import the plans directory — the "I just edited the file" button. Seed-only, like
    /// startup: a file whose plan the store already has is not diffed in, and its entry's <c>note</c>
    /// says so and names the <c>PUT /api/plans/{slug}</c> that would (stoat#158).</summary>
    [WolverinePost("/api/plans/rescan")]
    public static Task<ImportReport> Rescan([NotBody] PlanImporter importer, [NotBody] IConfiguration configuration, CancellationToken ct)
        => importer.ImportDirectoryAsync(PlanImporter.ResolvePlansPath(configuration), ct);

    private static IResult respond(PlanCommandResult result, bool created = false, IReadOnlyList<string>? warnings = null)
    {
        if (result.NotFound) return Results.NotFound(new { errors = result.Errors });
        if (!result.Succeeded) return Results.BadRequest(new { errors = result.Errors });

        var detail = PlanViews.Detail(result.Plan!.ToRegisteredPlan()) with { Warnings = warnings is { Count: > 0 } ? warnings : null };
        return created && result.EventsAppended > 0 ? Results.Created($"/api/plans/{result.Plan.Slug}", detail) : Results.Ok(detail);
    }
}
