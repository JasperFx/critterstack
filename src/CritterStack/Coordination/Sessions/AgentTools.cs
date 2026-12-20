using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Bobcat.Ui.Runs;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using Wolverine;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// The declaration tools: how an agent puts itself on the roster, says what it is doing,
/// and leaves — and <c>session_journal</c>, what a session did. They relay
/// through the same handlers and reads the REST twins use.
/// </summary>
[McpServerToolType]
public class AgentTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    [McpServerTool(Name = "declare_agent")]
    [Description(
        "Put yourself on the agent roster, or re-declare what you are doing. This is how an agent " +
        "critterstack cannot observe gets seen — one on ANOTHER machine, or a non-Claude agent — and it " +
        "adds your intent and current activity to a Claude Code session critterstack already observes. " +
        "Pass your CLAUDE_CODE_SESSION_ID as 'session' so the declaration joins that session and " +
        "the claims you made from it. A declaration is a LEASE (default 10 minutes, max 60): " +
        "report_activity renews it, and if you stop, you age off the roster as 'lapsed'. It never " +
        "overrides what critterstack observes — a session the box has seen stop stays stopped.")]
    public static async Task<string> DeclareAgent(
        IMessageBus bus,
        [Description("Your session id — $CLAUDE_CODE_SESSION_ID for a Claude Code agent.")] string session,
        [Description("Your agent identity, as you give it to claim_node.")] string agent,
        [Description("The machine you run on.")] string host,
        [Description("Your working directory on that machine.")] string? cwd = null,
        [Description("The org/name repository you are working in.")] string? repository = null,
        string? branch = null,
        [Description("What you set out to do.")] string? intent = null,
        [Description("What you are doing right now.")] string? activity = null,
        [Description("Lease minutes (default 10, max 60).")] double? leaseMinutes = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<DeclarationResult>(new DeclareAgent(
            session, agent, host, cwd, repository, branch, intent, activity,
            AgentDeclarationEndpoints.lease(leaseMinutes)), cancellationToken));
    }

    [McpServerTool(Name = "report_activity")]
    [Description(
        "Say what you are doing now and renew your declaration's lease. Call it as your work moves " +
        "on, or as a heartbeat: an unchanged report inside the first half of the lease records " +
        "nothing, so calling it often is cheap. Refused when you have no live declaration — " +
        "declare_agent first. It renews the machine lock too, when this session or agent holds it.")]
    public static async Task<string> ReportActivity(
        IMessageBus bus,
        MachineLocks.MachineLockService locks,
        [Description("Your session id.")] string session,
        [Description("Your agent identity.")] string agent,
        [Description("What you are doing right now; omit to just renew.")] string? activity = null,
        [Description("Lease minutes (default 10, max 60).")] double? leaseMinutes = null,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<DeclarationResult>(
            new ReportAgentActivity(session, agent, activity, AgentDeclarationEndpoints.lease(leaseMinutes)), cancellationToken);
        // The holder's activity is a sign of life for its machine lock too (critterstack#94).
        if (result.Succeeded) await locks.RenewForActivityAsync(session, agent, cancellationToken);
        return relay(result);
    }

    [McpServerTool(Name = "depart_agent")]
    [Description(
        "Leave the roster in an orderly way when you are done, so you read as 'departed' rather than " +
        "'lapsed' when your lease would have run out. Claims you still hold are NOT released — " +
        "release_node them first.")]
    public static async Task<string> DepartAgent(
        IMessageBus bus,
        [Description("Your session id.")] string session,
        [Description("Your agent identity.")] string agent,
        [Description("Why, in a few words.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<DeclarationResult>(new DepartAgent(session, agent, reason), cancellationToken));
    }

    [McpServerTool(Name = "session_journal")]
    [Description(
        "What a Claude Code session did, oldest first: when it started and ended (and why — a resume, " +
        "a clear, a compaction), the commits it made and pull requests it opened (captured by hooks), " +
        "the nodes it claimed with its notes, the decisions and notes it recorded as Session-scope " +
        "memories, and its test runs. Each line says where it came from, so an agent's own words read " +
        "apart from what was observed. Read it before picking up a node another session held.")]
    public static async Task<string> ReadSessionJournal(
        IPlanReader plans,
        IObservationReader observations,
        IDocumentSessionFactory store,
        IMemoryReader memories,
        MonitorRunRegistry runs,
        [Description("The session id — a claim's session, or a roster entry's.")] string session,
        CancellationToken cancellationToken = default)
    {
        var view = await AgentEndpoints.JournalFor(session, plans, observations, store, memories, runs, cancellationToken);
        return view.IsEmpty
            ? toJson(new { error = "unknown", errors = new[] { $"nothing is recorded for session '{session}'" } })
            : toJson(view);
    }

    private static string relay(DeclarationResult result)
    {
        if (result.Conflict is { } holder)
        {
            return toJson(new
            {
                error = "conflict",
                errors = new[] { $"session '{holder.SessionId}' is declared by '{holder.Agent}' until {holder.ExpiresAt:O}" },
                heldBy = holder.Agent,
                heldUntil = holder.ExpiresAt
            });
        }

        if (!result.Succeeded) return toJson(new { error = "refused", errors = result.Errors });

        return toJson(new
        {
            recorded = result.Appended,
            declaration = AgentDeclarationViews.View(result.Declaration!, DateTimeOffset.UtcNow)
        });
    }
}
