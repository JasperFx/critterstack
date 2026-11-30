using Microsoft.AspNetCore.Http;
using Stoat.Coordination.Repositories;
using Stoat.Security;
using Wolverine;
using Wolverine.Http;

namespace Stoat.Coordination.PlanRunners;

/// <summary>A person's Start from a repository's band (stoat#245). Null members keep the repository's settings on this machine.</summary>
public record RunnerStartRequest(string Repository, string? Checkout = null, string? Launcher = null, int? Parallel = null, string? AgentArgs = null,
    string? By = null);

/// <summary>A person's runner launch settings for a repository on this machine (stoat#245).</summary>
public record RunnerLaunchRequest(string Checkout, string? Launcher = null, int? Parallel = null, string? AgentArgs = null, string? By = null);

/// <summary>
/// Starting a plan runner from the plan page (stoat#245). The two routes that start or shape a
/// process on this machine pass <see cref="LocalPersonRequest"/>: this machine, a loopback host name, the page's own header and
/// its own origin. People only for now; <see cref="PlanRunnerStarter"/> is what an MCP twin calls.
/// </summary>
public static class PlanRunnerStartEndpoints
{
    /// <summary>What a Start would run for the repository, with every reason it would be refused, and the last runner this page started for it.
    /// The query overrides the stored settings, so the dialog can show the command for what a person typed.</summary>
    [WolverineGet("/api/plans/{slug}/runner-start")]
    public static async Task<IResult> Preview(string slug, string? repository, string? checkout, string? launcher, int? parallel, string? agentArgs,
        HttpContext context, PlanRunnerStarter starter)
    {
        if (string.IsNullOrWhiteSpace(repository)) return refuse("name the repository: ?repository=owner/name");

        var preview = await starter.PreviewAsync(slug, repository.Trim(), new RunnerLaunchOverrides(checkout, launcher, parallel, agentArgs),
            ownUrl(context), context.RequestAborted);
        return preview is null ? noPlan(slug) : Results.Ok(preview);
    }

    /// <summary>Start the runner: 202 with what ran and where its output goes, 400 with every reason it was refused, 403 for a request that
    /// is not this machine's own page.</summary>
    [WolverinePost("/api/plans/{slug}/runner-start")]
    public static async Task<IResult> Start(string slug, RunnerStartRequest request, HttpContext context, PlanRunnerStarter starter, [NotBody] IMessageBus bus)
    {
        if (LocalPersonRequest.Refusal(context) is { } refused) return LocalPersonRequest.Refused(refused);
        if (string.IsNullOrWhiteSpace(request.Repository)) return refuse("name the repository the runner works");

        var by = string.IsNullOrWhiteSpace(request.By) ? "stoat-ui" : request.By.Trim();
        var result = await starter.StartAsync(
            new StartPlanRunner(slug, request.Repository.Trim(), new RunnerLaunchOverrides(request.Checkout, request.Launcher, request.Parallel, request.AgentArgs), by,
                ownUrl(context)),
            bus, context.RequestAborted);

        if (result is null) return noPlan(slug);
        if (result.Started is { } started) return Results.Accepted(value: new { started, preview = result.Preview });
        return Results.BadRequest(new { errors = result.Error is { } error ? [.. result.Preview.Refusals, error] : result.Preview.Refusals, preview = result.Preview });
    }

    /// <summary>The last runner this page started for the repository: its log's tail, and whether it has registered or exited. 404 when none.</summary>
    [WolverineGet("/api/plans/{slug}/runner-start/log")]
    public static IResult Log(string slug, string? repository, PlanRunnerStarter starter)
    {
        if (string.IsNullOrWhiteSpace(repository)) return refuse("name the repository: ?repository=owner/name");
        return starter.Latest(slug, repository.Trim()) is { } latest
            ? Results.Ok(latest)
            : Results.NotFound(new { errors = new[] { $"no runner was started from this page for {repository} on '{slug}'" } });
    }

    /// <summary>A person sets how the page starts the repository's runner on this machine, without starting one.</summary>
    [WolverinePut("/api/repositories/{owner}/{name}/runner-launch")]
    public static async Task<IResult> SetLaunch(string owner, string name, RunnerLaunchRequest request, HttpContext context, [NotBody] IMessageBus bus)
    {
        if (LocalPersonRequest.Refusal(context) is { } refused) return LocalPersonRequest.Refused(refused);

        var by = string.IsNullOrWhiteSpace(request.By) ? "stoat-ui" : request.By.Trim();
        var set = new SetRepositoryRunnerLaunch($"{owner}/{name}", PlanRunnerStarter.Machine, request.Checkout?.Trim() ?? "",
            string.IsNullOrWhiteSpace(request.Launcher) ? Runner.LauncherProfiles.DefaultName : request.Launcher.Trim(),
            request.Parallel ?? RunnerStarts.DefaultParallel, request.AgentArgs, by);
        var result = await bus.InvokeAsync<RepositoryCommandResult>(set, context.RequestAborted);
        if (result.NotFound)
        {
            // A plan may name a repository nobody registered: a person setting how its runner starts is saying it exists.
            var registered = await bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository(set.Slug, null, null, by), context.RequestAborted);
            if (!registered.Succeeded) return Results.BadRequest(new { errors = registered.Errors });
            result = await bus.InvokeAsync<RepositoryCommandResult>(set, context.RequestAborted);
        }

        return result.Succeeded ? Results.Ok(new { changed = result.EventsAppended > 0 }) : Results.BadRequest(new { errors = result.Errors });
    }

    /// <summary>The URL the runner reports to: this server as the request reached it, when that is a loopback name; else the default.</summary>
    private static string? ownUrl(HttpContext context)
        => LocalPersonRequest.IsLoopbackName(context.Request.Host.Host) && context.Request.Host.Port is not null
            ? $"{context.Request.Scheme}://{context.Request.Host.Value}"
            : null;

    private static IResult noPlan(string slug) => Results.NotFound(new { errors = new[] { $"no active plan '{slug}'" } });

    private static IResult refuse(string error) => Results.BadRequest(new { errors = new[] { error } });
}
