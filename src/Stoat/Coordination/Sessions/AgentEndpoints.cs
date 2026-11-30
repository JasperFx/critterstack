using Stoat.Coordination.Repositories;
using Stoat.Console.Runs;
using Stoat.Coordination.Observations;
using System.Text.Json.Nodes;
using Stoat.Coordination.Memories;
using Stoat.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Coordination.Sessions;

/// <summary>
/// The agent roster over HTTP — the read side of the fourth observed source. Same shape as the
/// plan endpoints: a snapshot from <see cref="IObservationReader"/>, then a pure derivation.
///
/// <para>
/// Nothing here mutates a session — Stoat observes sessions, it does not own them, so there is no
/// "kill this agent" to expose. The one write is the hook capture, which records what Claude Code
/// reported.
/// </para>
///
/// <para>
/// Session id is a first-class key here (issue #10), which is what makes
/// <c>/api/agents/{sessionId}</c> the thing another tool can deep-link — the UI route over it is
/// issue #11.
/// </para>
/// </summary>
public static class AgentEndpoints
{
    [WolverineGet("/api/agents")]
    public static async Task<AgentRosterView> Roster(
        IPlanReader plans, IObservationReader observations, CancellationToken ct)
        => AgentRoster.For(await plans.LoadAsync(ct), await observations.LoadAsync(ct));

    [WolverineGet("/api/agents/{sessionId}")]
    public static async Task<IResult> Find(
        string sessionId, IPlanReader plans, IObservationReader observations, CancellationToken ct)
    {
        var view = AgentRoster.Find(await plans.LoadAsync(ct), await observations.LoadAsync(ct), sessionId);
        return view is null ? Results.NotFound() : Results.Ok(view);
    }

    /// <summary>
    /// Session-memory capture (stoat#4): a Claude Code hook posts its own payload here, verbatim —
    /// <c>curl --data-binary @-</c> from the hook command, with no parsing on the agent's side. Most
    /// payloads carry nothing for the journal and record nothing; that is the ordinary answer, and
    /// the hook never waits on it (202 either way, and nothing a hook can send is an error to it).
    /// </summary>
    [WolverinePost("/api/agents/hooks")]
    public static async Task<IResult> CaptureHook(HttpRequest request, [NotBody] IMessageBus bus)
    {
        var body = await new StreamReader(request.Body).ReadToEndAsync(request.HttpContext.RequestAborted);

        string? session;
        try
        {
            session = SessionHooks.SessionOf(JsonNode.Parse(body));
        }
        catch (System.Text.Json.JsonException)
        {
            return Results.Accepted();
        }

        if (session is null || session.Length > 128 || session.Any(c => char.IsWhiteSpace(c) || c == '/')) return Results.Accepted();

        var recorded = await bus.InvokeAsync<SessionHookRecorded>(new RecordSessionHook(session, body), request.HttpContext.RequestAborted);
        return Results.Accepted(value: recorded);
    }

    /// <summary>
    /// What a starting session is told (stoat#186): the <c>SessionStart</c> hook posts its payload here and prints the answer, which is
    /// Claude Code's own <c>additionalContext</c> shape. An empty 200 says nothing, and that is the ordinary answer: the hook is on every
    /// session on the box, and only a repository Stoat already knows hears anything.
    /// </summary>
    [WolverinePost("/api/agents/session-context")]
    public static async Task<IResult> SessionContextFor(HttpRequest request, IPlanReader plans, IObservationReader observations, IMemoryReader memories)
    {
        var ct = request.HttpContext.RequestAborted;
        var body = await new StreamReader(request.Body).ReadToEndAsync(ct);

        string? cwd = null;
        try
        {
            JsonNode.Parse(body)?["cwd"]?.AsValue().TryGetValue(out cwd);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
        {
            return Results.Ok();
        }

        // Only a rooted path resolves (stoat#64): anything else would read the server's own working directory.
        if (cwd is null || !Path.IsPathRooted(cwd)) return Results.Ok();
        if (Stoat.Console.Repositories.GitRemotes.FindRoot(cwd) is not { } root
            || Stoat.Console.Repositories.GitRemotes.SlugForRoot(root) is not { } slug) return Results.Ok();

        var registry = await plans.LoadAsync(ct);
        var stores = await observations.LoadAsync(ct);
        if (!SessionContext.Knows(slug, registry, stores.Repositories)) return Results.Ok();

        var recorded = await memories.ListAsync(new MemoryFilter(MemoryScope.Repository(slug), PageSize: SessionContext.MaxItems + 1), ct);
        var text = SessionContext.For(slug, registry, PlanStatus.ForAll(registry, stores), stores.Repositories, recorded);
        return text is null
            ? Results.Ok()
            : Results.Json(new { hookSpecificOutput = new { hookEventName = "SessionStart", additionalContext = text } });
    }

    /// <summary>
    /// What a session did (stoat#4): its hook-captured journal joined with its claims, the memories it
    /// recorded in Session scope, and its runs. 404 only when there is nothing at all.
    /// </summary>
    [WolverineGet("/api/agents/{sessionId}/journal")]
    public static async Task<IResult> Journal(
        string sessionId, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store,
        IMemoryReader memories, MonitorRunRegistry runs, CancellationToken ct)
    {
        var view = await JournalFor(sessionId, plans, observations, store, memories, runs, ct);
        return view.IsEmpty ? Results.NotFound() : Results.Ok(view);
    }

    public static async Task<SessionJournalView> JournalFor(
        string sessionId, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store,
        IMemoryReader memories, MonitorRunRegistry runs, CancellationToken ct)
    {
        var snapshot = await observations.LoadAsync(ct);

        SessionJournal? journal;
        await using (var session = store.QuerySession())
        {
            journal = await session.LoadAsync<SessionJournal>(SessionJournal.KeyFor(sessionId), ct);
        }

        var recorded = await memories.ListAsync(new MemoryFilter(Scope: MemoryScope.Session(sessionId), PageSize: 100), ct);

        var agent = AgentRoster.Find(await plans.LoadAsync(ct), snapshot, sessionId);
        var agentRuns = agent is null ? [] : AgentRuns.For(agent, sightings(runs));

        return SessionJournals.For(sessionId, journal, snapshot.Claims.All(), recorded, agentRuns);
    }

    private static IEnumerable<AgentRunSighting> sightings(MonitorRunRegistry runs)
        => runs.All().Select(r => new AgentRunSighting(
            RepositoryLanes.Verdict(r.RunId, r.Suite, r.Branch, r.Finished, r.Orphaned, r.ExitCode, r.Passed, r.Failed, r.StartedAt, r.FinishedAt),
            r.Repository, r.Tag, r.Session));

    /// <summary>
    /// The test runs that belong to this agent (stoat#76), newest first, each saying how it was tied
    /// to the agent — <see cref="AgentRuns"/>. 404 for a session the roster does not know.
    /// </summary>
    [WolverineGet("/api/agents/{sessionId}/runs")]
    public static async Task<IResult> Runs(
        string sessionId, IPlanReader plans, IObservationReader observations, MonitorRunRegistry runs, CancellationToken ct)
    {
        var view = AgentRoster.Find(await plans.LoadAsync(ct), await observations.LoadAsync(ct), sessionId);
        if (view is null) return Results.NotFound();

        return Results.Ok(AgentRuns.For(view, sightings(runs)));
    }
}
