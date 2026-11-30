using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Server;

namespace Stoat.Coordination;

/// <summary>
/// Named subsets of Stoat's MCP tools, served at <c>/api/mcp?profile={name}</c> (stoat#178). The full surface is for
/// supervising sessions: authoring, the lead, repositories and memories, 71 tools and about 67K characters of schema, all
/// of which rode every call of every <c>run-plan</c> worker before this. A worker on one node uses a handful.
/// </summary>
/// <remarks>
/// The server is stateless, so <see cref="Configure"/> runs on every request and replaces that request's tool collection with
/// the profile's. A profile is only ever a SUBSET: a tool absent from it is not listed and cannot be called (the SDK answers an
/// unknown tool), and every tool in it behaves exactly as on the full surface. No query string is the full surface; an
/// unknown profile is refused with 400 before the MCP endpoint sees it (<see cref="RefuseUnknown"/>), so a typo never quietly
/// hands a worker everything.
/// </remarks>
public static class McpProfiles
{
    /// <summary>What <c>run-plan</c> hands every worker it launches.</summary>
    public const string Worker = "worker";

    public const string QueryKey = "profile";

    /// <summary>
    /// A launched worker's tools, and why each: its claim (renewed by <c>report_node</c>, let go with <c>release_node</c>, retaken
    /// with <c>claim_node</c> after a lapse), a gate's or a claim's steps (<c>report_node_step</c>), reaching a person
    /// (<c>ask_person</c>, which the prompt names), the waits it parks on instead of polling, the roster heartbeat
    /// (<c>report_activity</c>: the runner declares the worker on launch, so it renews rather than being refused), a review
    /// node's or a red gate's findings (<c>submit_review</c>, and the reads a gate's worker diagnoses with since stoat#270:
    /// <c>failing_tests</c>, <c>failing_spec</c>, <c>flaky_ledger</c>), and the learning loop: <c>recall</c> before it starts, <c>record_memory</c> for a
    /// decision, a gotcha or a convention it hit (the ai-skills workflow's step 5; workers are the sessions that hit them). 12
    /// tools at first, ~15.7K characters of <c>tools/list</c> against ~69K for all 71 (measured 2026-10-26); 16 of 91 since stoat#270. Left out on purpose:
    /// <c>declare_agent</c> (the runner declares) and <c>get_node</c> (a supervisor's read; the prompt carries the node).
    /// </summary>
    public static readonly IReadOnlySet<string> WorkerTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "claim_node", "report_node", "release_node", "report_node_step",
        "ask_person",
        "await_dependencies", "await_package_version", "await_run_completion",
        "report_activity",
        "submit_review",
        // A red gate's worker diagnoses before it retries (stoat#270): the failures, one in full, and what passes only on a retry.
        "failing_tests", "failing_spec", "flaky_ledger",
        "recall", "record_memory",
        // A worker that worked out how its repository packs records it (stoat#217), so the next pack needs no agent.
        "declare_repository_pack",
    };

    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> All =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal) { [Worker] = WorkerTools };

    /// <summary>The request's profile, or null for the full surface. Throws nothing: an unknown name is refused earlier.</summary>
    public static IReadOnlySet<string>? For(HttpContext context)
        => context.Request.Query[QueryKey].FirstOrDefault() is { Length: > 0 } name ? All.GetValueOrDefault(name) : null;

    /// <summary>
    /// <c>HttpServerTransportOptions.ConfigureSessionOptions</c>: narrow this request's tools to its profile. A new collection,
    /// never the shared one trimmed, so one worker's request cannot shrink the next supervisor's.
    /// </summary>
    public static Task Configure(HttpContext context, McpServerOptions options, CancellationToken ct)
    {
        if (For(context) is not { } allowed || options.ToolCollection is not { } tools) return Task.CompletedTask;

        var narrowed = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var tool in tools.Where(x => allowed.Contains(x.ProtocolTool.Name))) narrowed.Add(tool);
        options.ToolCollection = narrowed;
        return Task.CompletedTask;
    }

    /// <summary>400 for <c>/api/mcp?profile=</c> naming no profile Stoat has, ahead of the MCP endpoint.</summary>
    public static async Task RefuseUnknown(HttpContext context, Func<Task> next)
    {
        if (context.Request.Path.StartsWithSegments("/api/mcp")
            && context.Request.Query[QueryKey].FirstOrDefault() is { } name
            && !All.ContainsKey(name))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                errors = new[] { $"no MCP profile '{name}' — the profiles are: {string.Join(", ", All.Keys.Order(StringComparer.Ordinal))}; leave it out for every tool" }
            });
            return;
        }

        await next();
    }
}
