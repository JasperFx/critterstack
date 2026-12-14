using CritterStack.Coordination.Repositories;
using Bobcat.Ui.Runs;
using CritterStack.Coordination.Observations;
using System.Text.Json.Nodes;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Plans;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// The agent roster over HTTP — the read side of the fourth observed source. Same shape as the
/// plan endpoints: a snapshot from <see cref="IObservationReader"/>, then a pure derivation.
///
/// <para>
/// Nothing here mutates a session — critterstack observes sessions, it does not own them, so there is no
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
    /// <summary>202 for every hook payload, with what was recorded when the payload named a session.</summary>
    public union HookOutcome(Microsoft.AspNetCore.Http.HttpResults.Accepted, Microsoft.AspNetCore.Http.HttpResults.Accepted<SessionHookRecorded>);

    /// <summary>The roster, with each session's latest runs and their live progress (critterstack#17).</summary>
    [WolverineGet("/api/agents")]
    public static async Task<AgentRosterView> Roster(
        IPlanReader plans, IObservationReader observations, MonitorRunRegistry runs, MachineLocks.MachineLockService locks, CancellationToken ct)
    {
        var roster = AgentRoster.For(await plans.LoadAsync(ct), await observations.LoadAsync(ct));
        return roster with { Runs = AgentRuns.ForBoard(roster.Sessions, Sightings(runs)), MachineLock = await locks.StatusAsync(ct) };
    }

    [WolverineGet("/api/agents/{sessionId}")]
    public static async Task<AgentSessionView?> Find(
        string sessionId, IPlanReader plans, IObservationReader observations, CancellationToken ct)
        => AgentRoster.Find(await plans.LoadAsync(ct), await observations.LoadAsync(ct), sessionId);

    /// <summary>
    /// Session-memory capture: a Claude Code hook posts its own payload here, verbatim —
    /// <c>curl --data-binary @-</c> from the hook command, with no parsing on the agent's side. Most
    /// payloads carry nothing for the journal and record nothing; that is the ordinary answer, and
    /// the hook never waits on it (202 either way, and nothing a hook can send is an error to it).
    /// </summary>
    [WolverinePost("/api/agents/hooks")]
    public static async Task<HookOutcome> CaptureHook(HttpRequest request, IMessageBus bus)
    {
        var body = await new StreamReader(request.Body).ReadToEndAsync(request.HttpContext.RequestAborted);

        string? session;
        try
        {
            session = SessionHooks.SessionOf(JsonNode.Parse(body));
        }
        catch (System.Text.Json.JsonException)
        {
            return TypedResults.Accepted((string?)null);
        }

        if (session is null || session.Length > 128 || session.Any(c => char.IsWhiteSpace(c) || c == '/')) return TypedResults.Accepted((string?)null);

        var recorded = await bus.InvokeAsync<SessionHookRecorded>(new RecordSessionHook(session, body), request.HttpContext.RequestAborted);
        return TypedResults.Accepted((string?)null, recorded);
    }

    /// <summary>
    /// What a session did: its hook-captured journal joined with its claims, the memories it
    /// recorded in Session scope, and its runs. 404 only when there is nothing at all.
    /// </summary>
    [WolverineGet("/api/agents/{sessionId}/journal")]
    public static async Task<SessionJournalView?> Journal(
        string sessionId, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store,
        IMemoryReader memories, MonitorRunRegistry runs, CancellationToken ct)
    {
        var view = await JournalFor(sessionId, plans, observations, store, memories, runs, ct);
        return view.IsEmpty ? null : view;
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

        // A session the roster no longer lists (its files gone) still has the runs Bobcat stamped with its id.
        var agent = AgentRoster.Find(await plans.LoadAsync(ct), snapshot, sessionId);
        var agentRuns = agent is null ? AgentRuns.Stamped(sessionId, Sightings(runs)) : AgentRuns.For(agent, Sightings(runs));

        return SessionJournals.For(sessionId, journal, snapshot.Claims.All(), recorded, agentRuns);
    }

    /// <summary>Every run the console holds, with the session Bobcat stamped on it and, while it is in flight, its live count.
    /// Read under the registry's gate: a run mutates under live ingestion.</summary>
    public static IReadOnlyList<AgentRunSighting> Sightings(MonitorRunRegistry runs)
        => runs.ReadAll<IReadOnlyList<AgentRunSighting>>(all => all.Select(r => new AgentRunSighting(
            RepositoryLanes.Verdict(r.RunId, r.Suite, r.Branch, r.Finished, r.Orphaned, r.ExitCode, r.Passed, r.Failed, r.StartedAt, r.FinishedAt,
                r.Command, r.Tag, r.PassedOnRetry, r.Indeterminate),
            r.Repository, r.Tag, r.Session, r.Finished || r.Orphaned ? null : Gates.LiveRunProgress.From(r))).ToList());

    /// <summary>
    /// The test runs that belong to this agent, newest first, each saying how it was tied
    /// to the agent — <see cref="AgentRuns"/>. 404 for a session the roster does not know.
    /// </summary>
    [WolverineGet("/api/agents/{sessionId}/runs")]
    public static async Task<IReadOnlyList<AgentRunView>?> Runs(
        string sessionId, IPlanReader plans, IObservationReader observations, MonitorRunRegistry runs, CancellationToken ct)
    {
        var view = AgentRoster.Find(await plans.LoadAsync(ct), await observations.LoadAsync(ct), sessionId);
        return view is null ? null : AgentRuns.For(view, Sightings(runs));
    }
}
