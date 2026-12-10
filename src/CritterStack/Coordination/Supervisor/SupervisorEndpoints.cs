using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination.Supervisor;

/// <summary>
/// The longest one read of the stream parks: under the 300s a client commonly allows a tool call, as <c>ask_person</c> does.
/// <c>CritterStack:AwaitEventsSeconds</c> (<c>CritterStack:AwaitEventsSeconds</c>), default 240.
/// </summary>
public record SupervisorWait(TimeSpan Limit)
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(240);

    public static SupervisorWait Default { get; } = new(DefaultLimit);

    public static SupervisorWait From(IConfiguration configuration)
        => int.TryParse(configuration["CritterStack:AwaitEventsSeconds"], out var seconds) && seconds > 0
            ? new SupervisorWait(TimeSpan.FromSeconds(seconds))
            : Default;

    /// <summary>What a caller asked for, never past the limit.</summary>
    public TimeSpan For(int? seconds) => seconds is null || seconds.Value < 0 || TimeSpan.FromSeconds(seconds.Value) > Limit
        ? Limit
        : TimeSpan.FromSeconds(seconds.Value);
}

/// <summary>
/// Which events a reader wants: one plan's, one type. A plan's events are those about one of its nodes, and every event about no
/// node (a throttled sweep), except a session's: a session is about a plan only when it claims one of its nodes, started one of
/// its runs or leads it, so a supervisor parked on a plan never wakes for every agent on the machine (critterstack#25).
/// </summary>
public static class SupervisorFilter
{
    public static Func<SupervisorEvent, bool>? Of(string? plan, string? type)
    {
        if (string.IsNullOrWhiteSpace(plan) && string.IsNullOrWhiteSpace(type)) return null;
        return e => (string.IsNullOrWhiteSpace(type) || string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase))
                    && (string.IsNullOrWhiteSpace(plan) || About(e, plan));
    }

    /// <summary>Whether an event is about the plan, as a plan filter reads it.</summary>
    public static bool About(SupervisorEvent e, string plan)
        => e.Nodes.Any(n => n.Plan == plan)
           || e.Plans?.Contains(plan, StringComparer.Ordinal) == true
           || (e.Nodes.Count == 0 && e.Plans is null && e.Source != SessionSource);

    /// <summary>The source of <c>session-state</c> and <c>session-activity</c>.</summary>
    public const string SessionSource = "sessions";
}

/// <summary>400: <c>since</c> (or <c>Last-Event-ID</c>) is not a cursor.</summary>
[Microsoft.AspNetCore.Mvc.ProducesResponseType(StatusCodes.Status400BadRequest)]
public record CursorRefused(string Error);

/// <summary>The events after the cursor, or 400 for one that is not a cursor.</summary>
public union EventsReadOutcome(SupervisorPage, CursorRefused);

/// <summary>An assertion recorded: whether it was news, the assertion, and its id.</summary>
public record AssertionAnswer(bool Recorded, AssertedObservationView Assertion, string Id);

/// <summary>400: the assertion was refused, and why.</summary>
[Microsoft.AspNetCore.Mvc.ProducesResponseType(StatusCodes.Status400BadRequest)]
public record AssertionRefused(string Error, IReadOnlyList<string> Errors);

/// <summary>200 with the assertion, 400 refused.</summary>
public union AssertOutcome(AssertionAnswer, AssertionRefused);

/// <summary>
/// The stream for programs (critterstack#8): Server-Sent Events with <c>Last-Event-ID</c>, a JSON long-poll twin of
/// <c>await_events</c>, and the REST twin of <c>assert_observation</c>. Reads only, but the assertion; behind the local-request guard
/// like every route.
/// </summary>
public static class SupervisorEndpoints
{
    private static int? number(HttpRequest request, string name)
        => int.TryParse(request.Query[name].FirstOrDefault(), out var n) ? n : null;

    private static CursorRefused badCursor(string? text)
        => new($"'{text}' is not a cursor: pass an event's id, a stored number, or nothing for now");

    /// <summary><c>GET /api/events?since=&amp;wait=&amp;max=&amp;plan=&amp;type=</c>: the events after <c>since</c>, waiting up to
    /// <c>wait</c> seconds (default 0, at most the limit) for one.</summary>
    [WolverineGet("/api/events")]
    public static async Task<EventsReadOutcome> Read(HttpRequest request, SupervisorLog log, SupervisorWait limit)
    {
        var since = request.Query["since"].FirstOrDefault();
        if (!SupervisorCursor.TryParse(since, out var cursor)) return badCursor(since);

        var wait = number(request, "wait") is { } seconds ? limit.For(seconds) : TimeSpan.Zero;
        var page = await log.WaitAsync(cursor, wait, number(request, "max") ?? 100,
            SupervisorFilter.Of(request.Query["plan"].FirstOrDefault(), request.Query["type"].FirstOrDefault()),
            request.HttpContext.RequestAborted);
        return page;
    }

    /// <summary><c>GET /api/events/stream</c>: Server-Sent Events. Resumes after the <c>Last-Event-ID</c> header, else after
    /// <c>?since=</c>, else starts now with a snapshot. A comment line every 15 seconds keeps the connection open.</summary>
    [WolverineGet("/api/events/stream")]
    public static IResult Stream(HttpRequest request, SupervisorLog log)
    {
        var resume = request.Headers["Last-Event-ID"].FirstOrDefault() is { Length: > 0 } header ? header : request.Query["since"].FirstOrDefault();
        if (!SupervisorCursor.TryParse(resume, out var cursor)) return TypedResults.BadRequest(badCursor(resume));

        return new SupervisorStreamResult(log, cursor,
            SupervisorFilter.Of(request.Query["plan"].FirstOrDefault(), request.Query["type"].FirstOrDefault()));
    }

    /// <summary><c>POST /api/observations/asserted</c>: the REST twin of <c>assert_observation</c>.</summary>
    [WolverinePost("/api/observations/asserted")]
    public static async Task<AssertOutcome> Assert(AssertObservation command, IMessageBus bus, HttpContext context)
    {
        var result = await bus.InvokeAsync<AssertionResult>(command, context.RequestAborted);
        return result.Succeeded
            ? new AssertionAnswer(result.Appended, result.Assertion!.View(), result.Assertion.AssertionId)
            : new AssertionRefused("refused", result.Errors);
    }
}

/// <summary>Writes the stream as Server-Sent Events until the client goes: <c>id</c> is the event's cursor, <c>event</c> its type,
/// <c>data</c> the event as JSON on one line.</summary>
public sealed class SupervisorStreamResult : IResult
{
    private readonly SupervisorLog _log;
    private readonly SupervisorCursor? _cursor;
    private readonly Func<SupervisorEvent, bool>? _keep;

    public SupervisorStreamResult(SupervisorLog log, SupervisorCursor? cursor, Func<SupervisorEvent, bool>? keep)
    {
        _log = log;
        _cursor = cursor;
        _keep = keep;
    }

    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(15);

    public async Task ExecuteAsync(HttpContext context)
    {
        var ct = context.RequestAborted;
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        var body = context.Response.Body;
        async Task write(string text)
        {
            await body.WriteAsync(Encoding.UTF8.GetBytes(text), ct);
            await body.FlushAsync(ct);
        }

        var cursor = _cursor;
        try
        {
            await write("retry: 3000\n\n");
            while (!ct.IsCancellationRequested)
            {
                var page = await _log.WaitAsync(cursor, Heartbeat, 100, _keep, ct);
                if (page.Events.Count == 0)
                {
                    await write(": keep-alive\n\n");
                }
                else
                {
                    var frame = new StringBuilder();
                    foreach (var e in page.Events)
                    {
                        frame.Append("id: ").Append(e.Id).Append('\n')
                            .Append("event: ").Append(e.Type).Append('\n')
                            .Append("data: ").Append(JsonSerializer.Serialize(e, SupervisorEvent.Json)).Append("\n\n");
                    }

                    await write(frame.ToString());
                }

                SupervisorCursor.TryParse(page.Cursor, out cursor);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The client went.
        }
    }
}

/// <summary>
/// The stream for agents (critterstack#8): <c>await_events</c> parks on it the way <c>ask_person</c> parks on an answer, and
/// <c>assert_observation</c> is the one thing a supervisor tells it. Every other action goes through the tools that already exist.
/// </summary>
[McpServerToolType]
public class SupervisorTools
{
    private static string toJson(object value) => JsonSerializer.Serialize(value, SupervisorEvent.Json);

    [McpServerTool(Name = "await_events")]
    [Description(
        "Wait for what happens next across the plans and the monitors, instead of polling: CI going red or green on a PR, a PR opened, " +
        "pushed, merged or conflicting, a default branch turning red, a package version on its feed, a pin moving, the GitHub sweep " +
        "throttled (with when it resets), a node's status changing, a claim stalling or orphaned, a session blocked on a prompt, and " +
        "the needs (a person's checkpoints, nodes free to claim, broken nodes) as they appear and clear. Each event carries the " +
        "repository, PR or package, the commit or version, and the plan nodes it affects. Pass the 'cursor' each call returns as " +
        "'since' on the next. With no 'since' you get a snapshot of the present (the open needs, CI counts, runs in flight) and a " +
        "cursor. Returns as soon as there is something, or empty after the wait (at most about four minutes; call again). Ephemeral " +
        "events (CI counts, run progress, session activity) are not replayed after a server restart: you get a snapshot instead.")]
    public static async Task<string> AwaitEvents(
        SupervisorLog log,
        [Description("The cursor from your last call, or an event's id. Leave out to start now.")] string? since = null,
        [Description("Seconds to wait for an event (default and most: about 240).")] int? timeoutSeconds = null,
        [Description("Most events in one answer (default 100, at most 500).")] int max = 100,
        [Description("Only this plan's events (and those about no node, such as a throttled sweep). A session's events come only for a session that claims one of its nodes, started one of its runs or leads it.")] string? plan = null,
        [Description("Only 'activity' or only 'need' (snapshots and log events always come).")] string? type = null,
        SupervisorWait? wait = null,
        CancellationToken cancellationToken = default)
    {
        if (!SupervisorCursor.TryParse(since, out var cursor))
            return toJson(new { error = $"'{since}' is not a cursor: pass the 'cursor' your last call returned, or leave 'since' out" });

        var page = await log.WaitAsync(cursor, (wait ?? SupervisorWait.Default).For(timeoutSeconds), max, SupervisorFilter.Of(plan, type),
            cancellationToken);
        return toJson(new
        {
            events = page.Events,
            cursor = page.Cursor,
            timedOut = page.TimedOut,
            next = page.TimedOut ? "nothing happened in the wait: call await_events again with this cursor" : null
        });
    }

    [McpServerTool(Name = "assert_observation")]
    [Description(
        "Tell critterstack a fact its monitors have not seen yet, because you just made it happen or the GitHub API is throttled: " +
        "'pr-merged' (subject owner/name#n), 'issue-closed' (subject owner/name#n) or 'package-published' (package, version, feed). " +
        "It is recorded as ASSERTED, with who and when, and advances the nodes waiting on it at once. The next sweep that reads the " +
        "subject confirms it, or contradicts it if it does not see the fact (after a grace of 30 seconds for GitHub, 15 minutes for a " +
        "feed); a contradicted assertion stops counting and is shown on the node and as an event. Asserting it again re-opens it.")]
    public static async Task<string> AssertObservation(
        IMessageBus bus,
        [Description("pr-merged, issue-closed or package-published.")] string kind,
        [Description("Your agent identity: who is asserting this.")] string by,
        [Description("For pr-merged and issue-closed: owner/name#n.")] string? subject = null,
        [Description("For package-published: the package id.")] string? package = null,
        [Description("For package-published: the version, e.g. 4.2.0.")] string? version = null,
        [Description("For package-published: the feed's name (default nuget.org).")] string? feed = null,
        [Description("When it happened, ISO 8601, if not just now.")] string? at = null,
        [Description("A line on how you know.")] string? note = null,
        [Description("Your Claude Code session id ($CLAUDE_CODE_SESSION_ID).")] string? session = null,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset? when = null;
        if (!string.IsNullOrWhiteSpace(at))
        {
            if (!DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
                return toJson(new { error = $"'at' must be an ISO 8601 time, not '{at}'" });
            when = parsed;
        }

        var result = await bus.InvokeAsync<AssertionResult>(
            new AssertObservation(kind, subject, feed, package, version, by, session, note, when), cancellationToken);
        if (!result.Succeeded) return toJson(new { error = "refused", errors = result.Errors });

        var assertion = result.Assertion!;
        return toJson(new
        {
            recorded = result.Appended,
            id = assertion.AssertionId,
            state = assertion.State,
            assertion = assertion.View(),
            next = result.Appended
                ? "recorded: the nodes waiting on it advance now; the next sweep that reads it confirms or contradicts it (await_events says which)"
                : assertion.State == AssertionStates.Confirmed
                    ? "the sweep has already observed this: nothing to assert"
                    : "already asserted and still pending: nothing new recorded"
        });
    }
}
