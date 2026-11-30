using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Stoat.Coordination.Plans;
using Wolverine.Http;

namespace Stoat.Coordination.PlanRunners;

/// <summary>What a person asks of a plan runner from the plan page.</summary>
/// <param name="Text">The answer, for <c>answer-question</c> (stoat#141).</param>
public record PlanRunnerCommandRequest(string Kind, string? Node, string? By, string? Text = null);

/// <summary>
/// The plan runner wire and the people's half of it (stoat#102), every route under <c>/api/plans</c>.
/// There is no MCP twin for the commands: starting, pausing and restarting a plan's agents is a
/// person's call, like the go-ahead.
/// </summary>
public static class PlanRunnerEndpoints
{
    public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    public const string CommandEvent = "command";
    public const string KeepAliveEvent = "keepalive";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [WolverinePost("/api/plans/runners/{runnerId}/register")]
    public static async Task<IResult> Register(string runnerId, PlanRunnerRegistration registration, PlanRunnerRegistry runners, IPlanReader plans,
        Live.CoordinationChangeSignal signal, CancellationToken ct)
    {
        if (registration.RunnerId != runnerId) return refuse($"the body names runner '{registration.RunnerId}' but the route names '{runnerId}'");
        if ((await plans.LoadAsync(ct)).Find(registration.Plan) is null) return Results.NotFound(new { errors = new[] { $"no active plan '{registration.Plan}'" } });

        if (runners.Register(registration) is { } live)
            return Results.Conflict(new { errors = new[] { $"runner '{live.RunnerId}' (pid {live.Pid}) already works '{registration.Plan}' from {live.ProjectDir}: two runners in one checkout launch into one working tree" } });

        // A plan's ready nodes now have a runner to explain themselves by (stoat#176): push their status again.
        signal.Pulse();
        return Results.Ok(new { registered = runnerId });
    }

    /// <summary>The runner's state, running nodes and callouts. 404 for a runner Stoat does not know
    /// (it restarted), which tells the runner to register again.</summary>
    /// <remarks>A report that changes what a ready node would say about its launch (stoat#176) — paused or resumed, a slot taken
    /// or freed, a node held — pulses the change signal, so the plan's pushed status says it too. Most reports change none of
    /// it: a runner reports every poll.</remarks>
    [WolverinePost("/api/plans/runners/{runnerId}/status")]
    public static IResult Status(string runnerId, PlanRunnerStatus status, PlanRunnerRegistry runners, Live.CoordinationChangeSignal signal)
    {
        var before = launchState(runners.Find(runnerId));
        if (!runners.Report(runnerId, status)) return Results.NotFound(new { errors = new[] { $"no runner '{runnerId}' — register again" } });
        if (launchState(runners.Find(runnerId)) != before) signal.Pulse();
        return Results.Accepted();
    }

    /// <summary>What a runner's report says that a ready node's <see cref="NodeLaunch"/> reads (stoat#176), as one comparable string.</summary>
    private static string launchState(PlanRunnerView? view)
        => view is null
            ? ""
            : string.Join('|', view.State, view.Paused?.By, view.Paused?.At.ToString("O"), string.Join(',', view.Running),
                string.Join(',', (PlanRunnerSummary.From(view).Holds?.Keys ?? []).Order(StringComparer.Ordinal)));

    [WolverinePost("/api/plans/runners/{runnerId}/acks")]
    public static IResult Acknowledge(string runnerId, PlanRunnerAck ack, PlanRunnerRegistry runners)
    {
        return runners.Acknowledge(runnerId, ack) ? Results.Accepted() : Results.NotFound(new { errors = new[] { $"no command '{ack.CommandId}' for runner '{runnerId}'" } });
    }

    /// <summary>The runner's command stream, held open while it listens: each command a JSON
    /// <c>command</c> event whose id is the command's, which a reconnect's <c>Last-Event-ID</c> resumes from.</summary>
    [WolverineGet("/api/plans/runners/{runnerId}/commands")]
    public static IResult Commands(string runnerId, HttpContext context, PlanRunnerRegistry runners)
    {
        if (!runners.Exists(runnerId)) return Results.NotFound(new { errors = new[] { $"no runner '{runnerId}' — register it first" } });

        Guid? lastEventId = Guid.TryParse(context.Request.Headers["Last-Event-ID"].FirstOrDefault(), out var id) ? id : null;
        return TypedResults.ServerSentEvents(events(runners.Stream(runnerId, lastEventId, KeepAlive, context.RequestAborted)));
    }

    /// <summary>Every plan runner Stoat knows, connected or not.</summary>
    [WolverineGet("/api/plans/runners")]
    public static IReadOnlyList<PlanRunnerView> All(PlanRunnerRegistry runners) => runners.All();

    /// <summary>
    /// A person's command: <c>start</c>, <c>pause</c>, <c>resume</c>, or <c>restart-node</c> /
    /// <c>dismiss-question</c> with a node of the runner's plan. 202 with the command id; the runner's acknowledgement shows on the list.
    /// </summary>
    [WolverinePost("/api/plans/runners/{runnerId}/commands")]
    public static async Task<IResult> Ask(string runnerId, PlanRunnerCommandRequest request, PlanRunnerRegistry runners, IPlanReader plans, CancellationToken ct)
    {
        var plan = runners.PlanOf(runnerId);
        if (plan is null) return Results.NotFound(new { errors = new[] { $"no runner '{runnerId}'" } });

        // A command to a runner that is gone would sit pending forever (stoat#112).
        if (runners.Unreachable(runnerId) is { } unreachable)
            return Results.Conflict(new { errors = new[] { $"{unreachable} — start a new runner: stoat run-plan {plan} <checkout> --watch" } });

        var kind = request.Kind?.Trim().ToLowerInvariant() ?? "";
        if (!PlanRunnerCommands.All.Contains(kind))
            return refuse($"'{request.Kind}' is not a plan runner command — {string.Join(", ", PlanRunnerCommands.All.Order())}");

        if (PlanRunnerCommands.AboutANode.Contains(kind))
        {
            if (string.IsNullOrWhiteSpace(request.Node)) return refuse($"{kind} needs the node it is about");
            if ((await plans.LoadAsync(ct)).Find(plan)?.Document?.FindNode(request.Node) is null)
                return refuse($"plan '{plan}' has no node '{request.Node}'");
        }
        else if (request.Node is not null)
        {
            return refuse($"'{kind}' is about the whole plan, not a node");
        }

        if (kind == PlanRunnerCommands.AnswerQuestion && string.IsNullOrWhiteSpace(request.Text))
            return refuse("answer-question needs the answer as 'text'");

        var by = string.IsNullOrWhiteSpace(request.By) ? "stoat-ui" : request.By.Trim();
        var commandId = runners.Enqueue(runnerId, kind, request.Node, by, kind == PlanRunnerCommands.AnswerQuestion ? request.Text!.Trim() : null);
        return Results.Accepted(value: new { commandId, kind, node = request.Node });
    }

    private static async IAsyncEnumerable<SseItem<string>> events(IAsyncEnumerable<PlanRunnerCommand?> stream, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var command in stream.WithCancellation(ct))
        {
            yield return command is null
                ? new SseItem<string>("{}", KeepAliveEvent)
                : new SseItem<string>(JsonSerializer.Serialize(command, Json), CommandEvent) { EventId = command.CommandId.ToString() };
        }
    }

    private static IResult refuse(string error) => Results.BadRequest(new { errors = new[] { error } });
}
