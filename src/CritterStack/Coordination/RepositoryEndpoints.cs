using Bobcat.Ui.Runs;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Security;
using Wolverine;
using Wolverine.Attributes;
using Wolverine.Http;

namespace CritterStack.Coordination;

/// <summary>One repository over the wire — the UI's shape, not the store document.</summary>
public record RepositoryView(
    string Slug,
    string Host,
    string? Description,
    string? DefaultBranch,
    IReadOnlyList<string> Publishes,
    IReadOnlyList<string> Consumes,
    IReadOnlyList<string> CiWorkflows,
    IReadOnlyList<RepositoryDependencyView> DependsOn,
    IReadOnlyList<RepositoryNote> Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string LastChangedBy,
    // The repository's own gates, which critterstack records and never runs.
    IReadOnlyList<RepositoryGate>? Gates = null,
    // The checks a person said may end cancelled or timed out without blocking a merge (critterstack#44).
    IReadOnlyList<string>? MayCancelChecks = null,
    // How merge-when-green merges its pull requests (critterstack#39): merge, squash or rebase; null for merge.
    string? MergeMethod = null,
    // The checks a person said may fail, with any ending, without blocking a merge or turning a branch red (critterstack#88).
    IReadOnlyList<string>? MayFailChecks = null)
{
    public static RepositoryView From(RepositoryRecord r) => new(
        r.Slug, r.Host, r.Description, r.DefaultBranch,
        r.Publishes, r.Consumes, r.CiWorkflows,
        r.DependsOn.OrderBy(x => x.Key).Select(x => new RepositoryDependencyView(x.Key, x.Value)).ToList(),
        r.Notes, r.CreatedAt, r.UpdatedAt, r.LastChangedBy, r.Gates, r.MayCancelChecks, r.MergeMethod, r.MayFailChecks);
}

public record RepositoryDependencyView(string Repository, string? Reason);

/// <summary>
/// The repository knowledge base over HTTP — reads only, for the console. Every assertion goes
/// through the MCP tools (or a future command endpoint twin) to <see cref="RepositoryHandler"/>.
/// Owner and name are separate route segments because a slash in one segment does not
/// survive routing — the lesson the plan link endpoints carry.
/// </summary>
public static class RepositoryEndpoints
{
    [WolverineGet("/api/repositories")]
    public static async Task<RepositoryView[]> All(IRepositoryReader repositories, CancellationToken ct)
        => (await repositories.LoadAsync(ct)).All().Select(RepositoryView.From).ToArray();

    /// <summary>
    /// The repository swimlanes: one lane per repository with its agents, every plan's items attributed to it, and its
    /// recent runs — <see cref="RepositoryLanes"/> over the same snapshots the plan pages and the roster read. One segment, so it never meets the
    /// <c>{owner}/{name}</c> route below.
    /// </summary>
    [WolverineGet("/api/repositories/lanes")]
    public static async Task<RepositoryLanesView> Lanes(
        IPlanReader plans, IObservationReader observations, IRepositoryReader repositories,
        MonitorRunRegistry runs, CancellationToken ct)
        => RepositoryLanes.For(
            await plans.LoadAsync(ct), await observations.LoadAsync(ct), await repositories.LoadAsync(ct),
            runs.All().Select(r => new RunSighting(r.RepositorySlug, RepositoryLanes.Verdict(
                r.RunId, r.Suite, r.Branch, r.Finished, r.Orphaned, r.ExitCode, r.Passed, r.Failed, r.StartedAt, r.FinishedAt, r.Command, r.Tag,
                r.PassedOnRetry, r.Indeterminate))),
            DateTimeOffset.UtcNow);

    /// <summary>A person turns the repository's CI off on purpose, <c>reason</c> saying why. A person's at this machine (critterstack#91); over
    /// MCP only a plan's live lead relays it (<c>set_repository_ci</c>). <c>by</c> and <c>reason</c> as a query string or a JSON body.</summary>
    [WolverinePost("/api/repositories/{owner}/{name}/ci-off")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> CiOff(string owner, string name, HttpRequest request, IMessageBus bus)
        => ciModeAsync($"{owner}/{name}", true, request, bus);

    /// <summary>And back on: CI is watched again.</summary>
    [WolverineDelete("/api/repositories/{owner}/{name}/ci-off")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> CiOn(string owner, string name, HttpRequest request, IMessageBus bus)
        => ciModeAsync($"{owner}/{name}", false, request, bus);

    private static async Task<ChangeOutcome> ciModeAsync(string slug, bool off, HttpRequest request, IMessageBus bus)
    {
        var said = await PersonWord.ReadAsync(request);
        return changed(await bus.InvokeAsync<RepositoryCommandResult>(
            new SetRepositoryCiMode(slug, off, said.Reason, said.By!), request.HttpContext.RequestAborted));
    }

    private static ChangeOutcome changed(RepositoryCommandResult result)
    {
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        return result.Succeeded ? new ChangedView(result.EventsAppended > 0) : new BadRequestErrors(result.Errors);
    }

    /// <summary>
    /// A person says a check may end cancelled or timed out without blocking a merge (critterstack#44): <c>?check=</c> names it as GitHub
    /// does (<c>*</c> a wildcard), in the query because a check's name can hold a slash. A person's; over MCP only a plan's live lead relays it
    /// (<c>set_check_may_cancel</c>). A person at this machine on critterstack's own page (<see cref="PersonAtThisMachine"/>,
    /// critterstack#79, #91): an agent able to call it could get its own PR read green.
    /// </summary>
    [WolverinePost("/api/repositories/{owner}/{name}/may-cancel")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> MayCancel(string owner, string name, HttpRequest request, IMessageBus bus)
        => mayCancelAsync($"{owner}/{name}", true, request, bus);

    /// <summary>And back: a cancelled or timed-out run of the check blocks a merge again.</summary>
    [WolverineDelete("/api/repositories/{owner}/{name}/may-cancel")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> MayNotCancel(string owner, string name, HttpRequest request, IMessageBus bus)
        => mayCancelAsync($"{owner}/{name}", false, request, bus);

    private static async Task<ChangeOutcome> mayCancelAsync(string slug, bool mayCancel, HttpRequest request, IMessageBus bus)
    {
        var check = request.Query["check"].FirstOrDefault() ?? "";
        var result = await bus.InvokeAsync<RepositoryCommandResult>(
            new SetCheckMayCancel(slug, check, mayCancel, (await PersonWord.ReadAsync(request)).By!), request.HttpContext.RequestAborted);
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        return result.Succeeded ? new ChangedView(result.EventsAppended > 0) : new BadRequestErrors(result.Errors);
    }

    /// <summary>
    /// A person says a check may FAIL, with any ending, without blocking a merge or turning a branch red (critterstack#88): a
    /// <c>continue-on-error</c> job expected to end red. <c>?check=</c> names it as GitHub does (<c>*</c> a wildcard). A person's at this
    /// machine; over MCP only a plan's live lead relays it (<c>set_check_may_fail</c>): an agent able to call it could get its own PR read green.
    /// </summary>
    [WolverinePost("/api/repositories/{owner}/{name}/may-fail")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> MayFail(string owner, string name, HttpRequest request, IMessageBus bus)
        => mayFailAsync($"{owner}/{name}", true, request, bus);

    /// <summary>And back: a failed run of the check blocks a merge, and turns its branch red, again.</summary>
    [WolverineDelete("/api/repositories/{owner}/{name}/may-fail")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> MayNotFail(string owner, string name, HttpRequest request, IMessageBus bus)
        => mayFailAsync($"{owner}/{name}", false, request, bus);

    private static async Task<ChangeOutcome> mayFailAsync(string slug, bool mayFail, HttpRequest request, IMessageBus bus)
    {
        var check = request.Query["check"].FirstOrDefault() ?? "";
        return changed(await bus.InvokeAsync<RepositoryCommandResult>(
            new SetCheckMayFail(slug, check, mayFail, (await PersonWord.ReadAsync(request)).By!), request.HttpContext.RequestAborted));
    }

    /// <summary>A person lets a gate stand in for CI. A person's at this machine (critterstack#91); over MCP only a plan's live lead relays it
    /// (<c>set_gate_stand_in</c>).</summary>
    [WolverinePost("/api/repositories/{owner}/{name}/gates/{gate}/stand-in")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> StandIn(string owner, string name, string gate, HttpRequest request, IMessageBus bus)
        => standInAsync($"{owner}/{name}", gate, true, request, bus);

    [WolverineDelete("/api/repositories/{owner}/{name}/gates/{gate}/stand-in")]
    [Middleware(typeof(PersonAtThisMachine))]
    public static Task<ChangeOutcome> WithdrawStandIn(string owner, string name, string gate, HttpRequest request, IMessageBus bus)
        => standInAsync($"{owner}/{name}", gate, false, request, bus);

    private static async Task<ChangeOutcome> standInAsync(string slug, string gate, bool standsIn, HttpRequest request, IMessageBus bus)
        => changed(await bus.InvokeAsync<RepositoryCommandResult>(
            new SetRepositoryGateStandIn(slug, gate, standsIn, (await PersonWord.ReadAsync(request)).By!), request.HttpContext.RequestAborted));

    /// <summary>
    /// Every repository with an icon of its own (a favicon in its tree), slug to the URL to load it from. The SPA reads this
    /// once and shows an icon only where one exists, so a repository with none costs no request.
    /// </summary>
    [WolverineGet("/api/repositories/icons")]
    public static IReadOnlyDictionary<string, string> Icons(RepositoryIconStore icons) => icons.Manifest();

    /// <summary>
    /// The repository's icon. An SVG is a document, so it is served sandboxed with no scripts allowed: an icon opened
    /// on its own must never run in critterstack's origin.
    /// </summary>
    [WolverineGet("/api/repositories/{owner}/{name}/icon")]
    public static IResult Icon(string owner, string name, RepositoryIconStore icons, HttpResponse response)
    {
        if (icons.Read($"{owner}/{name}") is not { } icon) return Results.NotFound();

        response.Headers.CacheControl = "public, max-age=86400";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
        return Results.File(icon.Bytes, icon.ContentType);
    }

    /// <summary>200 with the repository, or Wolverine's 404 for a slug nobody registered.</summary>
    [WolverineGet("/api/repositories/{owner}/{name}")]
    public static async Task<RepositoryView?> Find(
        string owner, string name, IRepositoryReader repositories, CancellationToken ct)
    {
        var repo = (await repositories.LoadAsync(ct)).Find($"{owner}/{name}");
        return repo is null ? null : RepositoryView.From(repo);
    }
}
