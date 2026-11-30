using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Live;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Wolverine;

namespace Stoat.Coordination.Leads;

/// <summary>
/// The lead agent's surface (stoat#120): take a plan's lead, park until a worker asks something an agent may answer,
/// answer it or hand it to a person. Every decision is a command through Wolverine, like <see cref="PlanTools"/>; the
/// rules live in <see cref="ClaimHandler"/> and <see cref="PlanHandler"/>, so a tool here cannot be the way round them.
/// </summary>
/// <remarks>
/// ⚠️ A lead holds none of a person's checkpoints of its own. Since stoat#244 it RELAYS a person's: the go-ahead, merge policy,
/// allow-asserted, re-verify and the rest are in <see cref="LeadRelayTools"/>, callable only by the plan's live lead, recorded as
/// the person's with the lead beside them, and never on a node the lead holds. A question marked for a person, the runner's
/// commands and a purge stay a person's alone.
/// </remarks>
[McpServerToolType]
public class LeadTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    [McpServerTool(Name = "lead_plan")]
    [Description(
        "Take the lead of a plan's run, as the agent session supervising it with a person. Workers' ask_person questions " +
        "marked for an agent then come to you first (await_questions): technical questions, a wrong gate step, whether to " +
        "retry. You hold none of a person's checkpoints of your own, and a question marked for a person stays theirs, but you " +
        "may RELAY a decision the person made in your conversation (approve_for_agents, set_merge_policy, accept_partial and " +
        "the rest), naming them in relayFor: it is recorded as theirs, with your name beside it. Refused while another " +
        "lead's session is alive. If your session stops, Stoat sees it, every question goes to the person again and no " +
        "relay is accepted from you.")]
    public static async Task<string> LeadPlan(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("Your agent identity.")] string agent,
        [Description("Your Claude Code session id ($CLAUDE_CODE_SESSION_ID): whether you are alive is read from it.")] string session,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<PlanCommandResult>(new TakePlanLead(plan, session, agent), cancellationToken);
        return result.Succeeded
            ? toJson(new
            {
                leading = true,
                plan,
                recorded = result.EventsAppended > 0,
                next = "start the run (stoat run-plan), then park on await_questions"
            })
            : toJson(new { error = "refused", errors = result.Errors });
    }

    [McpServerTool(Name = "release_plan_lead")]
    [Description("Step down as a plan's lead. Its open questions go to the person from then on.")]
    public static async Task<string> ReleasePlanLead(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("Your agent identity.")] string agent,
        [Description("Your Claude Code session id — must be the lead's.")] string session,
        [Description("Why, shown on the plan's Activity.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<PlanCommandResult>(new ClearPlanLead(plan, agent, session, reason), cancellationToken);
        return result.Succeeded
            ? toJson(new { released = result.EventsAppended > 0 })
            : toJson(new { error = "refused", errors = result.Errors });
    }

    [McpServerTool(Name = "await_questions")]
    [Description(
        "As a plan's lead, wait for a worker's question you may answer. Returns at once with every open question routed to " +
        "you, or parks (no tokens spent) until one arrives or the timeout. Answer each with answer_question, or hand it to " +
        "the person with escalate_question when it is a decision only they can make: scope, a trade-off with a cost, or " +
        "anything a person's checkpoint guards. Questions marked for a person never come here.")]
    public static async Task<string> AwaitQuestions(
        IPlanReader plans,
        IObservationReader observations,
        CoordinationChangeSignal signal,
        [Description("Plan slug.")] string plan,
        [Description("Your agent identity.")] string agent,
        [Description("Your Claude Code session id — must be the plan's lead.")] string session,
        [Description("Seconds to wait (default 240, under a client's usual tool-call timeout; max 14400). Call again on a timeout.")] int timeoutSeconds = 240,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, 14_400));
        while (true)
        {
            // Taken BEFORE the read, so a question landing between the read and the wait still wakes us.
            var changed = signal.Changed;
            var registry = await plans.LoadAsync(cancellationToken);
            var lead = registry.Find(plan)?.Document?.Lead;
            if (registry.Find(plan)?.Document is null) return toJson(new { error = $"no plan '{plan}' — list_plans shows what exists" });
            if (lead is null || lead.Session != session)
            {
                return toJson(new
                {
                    error = lead is null
                        ? $"plan '{plan}' has no lead — lead_plan first"
                        : $"plan '{plan}' is led by {lead.Agent} (session {lead.Session}), not you"
                });
            }

            var stores = await observations.LoadAsync(cancellationToken);

            // A lead Stoat cannot see is routed nothing, so parking would wait forever for nothing: say so instead.
            if (!QuestionRouting.IsLive(lead, stores.Sessions))
            {
                return toJson(new
                {
                    outcome = "not-routed",
                    detail = $"Stoat does not see session {session} alive, so every question on '{plan}' goes to the person. " +
                             "On another machine, declare_agent with this session id puts you on the roster."
                });
            }

            var mine = QuestionRouting.Open(registry, stores, DateTimeOffset.UtcNow)
                .Where(x => x.Plan == plan && x.Route == QuestionRoutes.Lead)
                .ToList();
            if (mine.Count > 0)
            {
                return toJson(new
                {
                    outcome = "questions",
                    questions = mine.Select(x => new
                    {
                        node = x.Node,
                        questionId = x.Question.Id,
                        askedBy = x.Question.Agent,
                        text = x.Question.Text,
                        options = x.Question.Options,
                        askedAt = x.Question.AskedAt
                    }),
                    next = "answer_question each you can answer; escalate_question any a person must decide"
                });
            }

            if (DateTimeOffset.UtcNow >= deadline) return toJson(new { outcome = "quiet", waitedSeconds = timeoutSeconds });

            var remaining = deadline - DateTimeOffset.UtcNow;
            var tick = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            await CoordinationChangeSignal.WaitAsync(
                changed, tick < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : tick, cancellationToken);
        }
    }

    [McpServerTool(Name = "answer_question")]
    [Description(
        "As a plan's live lead, answer a worker's question that is marked for an agent. The worker parked in ask_person " +
        "wakes with your answer, recorded as the lead's. A question marked for a person is refused here: only a person " +
        "answers it, from the plan page. " +
        "Leave questionId out to RELAY a person's answer to an exited worker (stoat#141): the question it left in its final " +
        "message, which the plan runner holds the node for. Name the person in relayFor; the runner resumes that worker's " +
        "session with the answer, so nobody resumes it by hand. The same relay answers a runner's fix callout (stoat#263): the person's words " +
        "resume the agent with one more fix attempt, recorded as theirs with you named as the relay; an agent can never grant one itself.")]
    public static async Task<string> AnswerQuestion(
        IMessageBus bus,
        IPlanReader plans,
        IObservationReader observations,
        Stoat.Coordination.PlanRunners.PlanRunnerRegistry runners,
        [Description("Plan slug.")] string plan,
        [Description("The node the question was asked on.")] string node,
        [Description("Your answer, with what the worker needs to act on it.")] string answer,
        [Description("Your agent identity.")] string agent,
        [Description("Your Claude Code session id — must be the plan's lead.")] string session,
        [Description("The question's id, from await_questions. Leave it out to relay a person's answer to an exited worker.")] string? questionId = null,
        [Description("When relaying: the person whose answer this is. Required without a questionId.")] string? relayFor = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(questionId))
        {
            if (string.IsNullOrWhiteSpace(relayFor))
                return toJson(new { error = "refused", errors = new[] { "without a questionId this relays a person's answer: name them in relayFor" } });

            // The lead relays; it holds no checkpoint of its own, so it must be the plan's live lead, like every lead tool.
            var lead = (await plans.LoadAsync(cancellationToken)).Find(plan)?.Document?.Lead;
            if (lead is null || lead.Session != session)
                return toJson(new { error = "refused", errors = new[] { lead is null ? $"plan '{plan}' has no lead — lead_plan first" : $"plan '{plan}' is led by {lead.Agent}, not you" } });
            if (!QuestionRouting.IsLive(lead, (await observations.LoadAsync(cancellationToken)).Sessions))
                return toJson(new { error = "refused", errors = new[] { $"Stoat does not see session {session} alive, so it cannot act as the plan's lead" } });

            var (commandId, error) = await NodeConversation.AnswerExitedAgentAsync(plans, runners, bus, plan, node, answer,
                $"{relayFor.Trim()} (relayed by {agent})", cancellationToken);
            return error is null
                ? toJson(new { relayed = true, commandId, next = "the plan runner resumes the worker's session with it" })
                : toJson(new { error = "refused", errors = new[] { error } });
        }

        // An exited worker's question kept on the plan (stoat#230): the lead answers it there, under the same rules as a claim's.
        if ((await plans.LoadAsync(cancellationToken)).Find(plan)?.Document is { } document
            && document.Questions.GetValueOrDefault(node) is { } kept && kept.Id == questionId)
        {
            if (await leadRefusal(document.Lead, observations, plan, session, cancellationToken) is { } refused) return refused;

            var answered = await bus.InvokeAsync<PlanCommandResult>(new AnswerNodeQuestion(plan, node, questionId, answer, agent, ByLead: true), cancellationToken);
            return answered.Succeeded
                ? toJson(new { answered = true, recorded = answered.EventsAppended > 0, next = "the plan runner resumes the worker's session with it" })
                : toJson(new { error = "refused", errors = answered.Errors });
        }

        var result = await bus.InvokeAsync<ClaimQuestionResult>(
            new Claims.AnswerQuestion(NodeClaim.KeyFor(plan, node), questionId, answer, agent, session), cancellationToken);
        return result.Succeeded
            ? toJson(new { answered = true, recorded = result.Appended })
            : toJson(new { error = "refused", errors = result.Errors });
    }

    [McpServerTool(Name = "escalate_question")]
    [Description(
        "As a plan's live lead, hand a worker's question to the person: it becomes theirs to answer, shows on the plan page " +
        "and the 'needs a human' strip, and notifies them where notifications are on. Say why in a sentence.")]
    public static async Task<string> EscalateQuestion(
        IMessageBus bus,
        IPlanReader plans,
        IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node the question was asked on.")] string node,
        [Description("The question's id, from await_questions.")] string questionId,
        [Description("Your agent identity.")] string agent,
        [Description("Your Claude Code session id — must be the plan's lead.")] string session,
        [Description("Why a person must decide it.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if ((await plans.LoadAsync(cancellationToken)).Find(plan)?.Document is { } document
            && document.Questions.GetValueOrDefault(node) is { } kept && kept.Id == questionId)
        {
            if (await leadRefusal(document.Lead, observations, plan, session, cancellationToken) is { } refused) return refused;

            var handed = await bus.InvokeAsync<PlanCommandResult>(new EscalateNodeQuestion(plan, node, questionId, agent, reason), cancellationToken);
            return handed.Succeeded
                ? toJson(new { escalated = true, recorded = handed.EventsAppended > 0 })
                : toJson(new { error = "refused", errors = handed.Errors });
        }

        var result = await bus.InvokeAsync<ClaimQuestionResult>(
            new Claims.EscalateQuestion(NodeClaim.KeyFor(plan, node), questionId, agent, session, reason), cancellationToken);
        return result.Succeeded
            ? toJson(new { escalated = true, recorded = result.Appended })
            : toJson(new { error = "refused", errors = result.Errors });
    }

    /// <summary>Why <paramref name="session"/> may not act as the plan's lead now, as the tool's answer, or null when it may.</summary>
    private static async Task<string?> leadRefusal(PlanLead? lead, IObservationReader observations, string plan, string session, CancellationToken ct)
    {
        if (lead is null || lead.Session != session)
            return toJson(new { error = "refused", errors = new[] { lead is null ? $"plan '{plan}' has no lead — lead_plan first" : $"plan '{plan}' is led by {lead.Agent}, not you" } });
        if (!QuestionRouting.IsLive(lead, (await observations.LoadAsync(ct)).Sessions))
            return toJson(new { error = "refused", errors = new[] { $"Stoat does not see session {session} alive, so it cannot act as the plan's lead" } });
        return null;
    }
}
