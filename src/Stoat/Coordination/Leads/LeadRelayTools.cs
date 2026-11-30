using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Reviews;
using Wolverine;

namespace Stoat.Coordination.Leads;

/// <summary>
/// A person's controls, relayed by the plan's live lead (stoat#244). Each is the MCP twin of a person-only REST control and sends
/// the very command that endpoint sends, so the decision is the handler's exactly as it is for a person; what a tool adds is the
/// gate in front (<see cref="LeadRelay.WhyNot"/>: the plan's declared lead, its session alive, never on a node it holds) and the
/// record behind: the person in <c>by</c> (<c>relayFor</c>), the lead in <see cref="IRelayedDecision.RelayedBy"/>, both on the
/// event and both on the plan's Activity. Kept off the worker profile (<see cref="McpProfiles.WorkerTools"/>).
/// </summary>
/// <remarks>
/// Left a person's alone, with no twin: a plan purge (irreversible), clearing a lead (the person's check on the lead itself),
/// dismissing a question (a question marked for a person is theirs, stoat#120), and the plan runner's commands (they act on
/// processes, not on the record; stoat#245 is their redesign).
/// </remarks>
[McpServerToolType]
public class LeadRelayTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    private static string refused(params IEnumerable<string> errors) => toJson(new { error = "refused", errors });

    private const string LeadOnly =
        " Only the plan's live lead (lead_plan) may call this, relaying a decision a person made; it is recorded as theirs (relayFor) " +
        "with your name beside it, and refused on a node you hold yourself.";

    private const string AgentDescription = "Your agent identity, recorded as who relayed it.";
    private const string SessionDescription = "Your Claude Code session id ($CLAUDE_CODE_SESSION_ID): must be the plan's live lead.";
    private const string RelayForDescription = "The person whose decision this is, as they would sign it (e.g. 'Jeremy D. Miller').";

    private static string answer(PlanCommandResult result)
        => result.Succeeded ? toJson(new { changed = result.EventsAppended > 0 }) : refused(result.Errors);

    private static async Task<string?> gate(
        IPlanReader plans, IObservationReader observations, string plan, string agent, string session, string relayFor,
        IEnumerable<string> nodes, CancellationToken ct)
        => await LeadRelay.WhyNotAsync(plans, observations, plan, agent, session, relayFor, nodes, ct);

    /// <summary>The plan gate, then that the plan touches the repository.</summary>
    private static async Task<string?> repositoryGate(
        IPlanReader plans, IObservationReader observations, string plan, string agent, string session, string relayFor, string? repository,
        CancellationToken ct)
    {
        var document = (await plans.LoadAsync(ct)).Find(plan)?.Document;
        if (LeadRelay.WhyNot(document, plan, agent, session, relayFor, [], await observations.LoadAsync(ct), DateTimeOffset.UtcNow) is { } why)
            return why;
        return repository is not null && !LeadRelay.Touches(document!, repository)
            ? $"plan '{plan}' names no node in {repository}: relay a repository's control from the lead of a plan that works in it"
            : null;
    }

    // ------------------------------------------------------------------- the go-ahead

    [McpServerTool(Name = "approve_for_agents")]
    [Description(
        "Give issue nodes the person's go-ahead for agents to claim them, or take it back (withdraw). Each node is judged as it " +
        "stands: one already done, approved or not bound to an issue is skipped and named." + LeadOnly)]
    public static async Task<string> ApproveForAgents(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node ids.")] string[] nodes,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True to take the go-ahead back instead.")] bool withdraw = false,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, nodes ?? [], cancellationToken) is { } why) return refused(why);

        if (withdraw)
        {
            return answer(await bus.InvokeAsync<PlanCommandResult>(
                new WithdrawNodeApprovals(plan, nodes ?? [], relayFor.Trim(), agent.Trim()), cancellationToken));
        }

        var (approved, errors, _) = await ClaimEndpoints.ApproveManyAsync(
            bus, plans, observations, plan, nodes, relayFor.Trim(), agent.Trim(), cancellationToken);
        return approved is null ? refused(errors) : toJson(approved);
    }

    [McpServerTool(Name = "set_merge_policy")]
    [Description(
        "Set how an issue, pr or consume node's PR lands: manual-review (a person merges) or merge-on-green (the runner merges it " +
        "once Stoat observes its CI green). Keeps the node's go-ahead." + LeadOnly)]
    public static async Task<string> SetMergePolicy(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node id.")] string node,
        [Description("manual-review or merge-on-green.")] string merge,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(
            new SetNodeMergePolicy(plan, node, merge, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "accept_partial")]
    [Description(
        "Accept a node's reported partial work as enough: it counts as done, its dependents go on, and what was left out stays said. " +
        "sendBack takes an acceptance back, so the node reads partial and its dependents wait again." + LeadOnly)]
    public static async Task<string> AcceptPartial(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True to send accepted partial work back instead.")] bool sendBack = false,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(
            new AcceptPartialNode(plan, node, relayFor.Trim(), Accept: !sendBack, RelayedBy: agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "mark_person_node_done")]
    [Description(
        "Mark a person's node (kind person, or assignee person) done, or take that back (undo). Refused for any other node: those " +
        "are done by their evidence." + LeadOnly)]
    public static async Task<string> MarkPersonNodeDone(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True to take the mark back.")] bool undo = false,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(
            new MarkNodeDone(plan, node, relayFor.Trim(), Done: !undo, RelayedBy: agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "expedite_node")]
    [Description(
        "Ask for a node the runner launches (issue, slice, test-run-gate, review) to run next, ahead of every other launchable node, " +
        "or take that back (withdraw). It never skips the go-ahead, a resource or a dependency." + LeadOnly)]
    public static async Task<string> ExpediteNode(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True to take the expedite back.")] bool withdraw = false,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        object command = withdraw
            ? new WithdrawExpedite(plan, node, relayFor.Trim(), agent.Trim())
            : new Plans.ExpediteNode(plan, node, relayFor.Trim(), agent.Trim());
        return answer(await bus.InvokeAsync<PlanCommandResult>(command, cancellationToken));
    }

    [McpServerTool(Name = "set_machine_use")]
    [Description(
        "Mark a node heavy (one heavy node at a time on the machine, across every plan) or exclusive (the machine to itself while it " +
        "runs). Leave either out to keep it as it is. Keeps the node's go-ahead." + LeadOnly)]
    public static async Task<string> SetMachineUse(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True for heavy, false for not; leave out to keep.")] bool? heavy = null,
        [Description("True for exclusive, false for not; leave out to keep.")] bool? exclusive = null,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(
            new SetNodeMachineUse(plan, node, heavy, exclusive, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "mark_for_cloud")]
    [Description(
        "Keep a node for a cloud agent: the plan runner never takes a local slot for it. withdraw takes a person's mark back (a plan's " +
        "own 'agent: cloud' is changed by editing the node)." + LeadOnly)]
    public static async Task<string> MarkForCloud(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True to take the mark back.")] bool withdraw = false,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        object command = withdraw
            ? new WithdrawCloudMark(plan, node, relayFor.Trim(), agent.Trim())
            : new MarkNodeForCloud(plan, node, relayFor.Trim(), agent.Trim());
        return answer(await bus.InvokeAsync<PlanCommandResult>(command, cancellationToken));
    }

    // ------------------------------------------------------------------- gates

    [McpServerTool(Name = "reverify_gate")]
    [Description(
        "Ask for a done test-run gate to be verified again: a pass from before now stops counting, and the runner relaunches it." + LeadOnly)]
    public static async Task<string> ReverifyGate(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The gate's node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(
            new RequestGateReverify(plan, node, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "accept_stale_gate_pass")]
    [Description(
        "Accept a test-run gate's stale pass as it stands: one that passed on a dirty tree, or behind the branch it releases from, which " +
        "otherwise reads stale and holds its dependents. It counts for that pass only; a newer run replaces it. withdraw takes it back." + LeadOnly)]
    public static async Task<string> AcceptStaleGatePass(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The gate's node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True to take an acceptance back: the gate reads stale again.")] bool withdraw = false,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        if (withdraw)
        {
            return answer(await bus.InvokeAsync<PlanCommandResult>(
                new AcceptStaleGatePass(plan, node, relayFor.Trim(), Accept: false, RelayedBy: agent.Trim()), cancellationToken));
        }

        var (commit, refusal) = await Gates.StalePasses.ForAsync(plans, observations, plan, node, cancellationToken);
        if (refusal is not null) return refused(refusal);
        return answer(await bus.InvokeAsync<PlanCommandResult>(
            new AcceptStaleGatePass(plan, node, relayFor.Trim(), Commit: commit, RelayedBy: agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "allow_asserted_results")]
    [Description(
        "Let a test-run gate be decided by an agent's asserted result (report_gate_result) where no run can be observed, or take that " +
        "back (withdraw). Cleared when the node changes." + LeadOnly)]
    public static async Task<string> AllowAssertedResults(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The gate's node id.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("True to require observed evidence again.")] bool withdraw = false,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        object command = withdraw
            ? new WithdrawGateAssertions(plan, node, relayFor.Trim(), agent.Trim())
            : new AllowGateAssertions(plan, node, relayFor.Trim(), agent.Trim());
        return answer(await bus.InvokeAsync<PlanCommandResult>(command, cancellationToken));
    }

    // ------------------------------------------------------------------- the plan

    [McpServerTool(Name = "set_agent_cap")]
    [Description("Cap how many agents may hold claims on the plan at once, across every runner and agent; leave cap out to clear it." + LeadOnly)]
    public static async Task<string> SetAgentCap(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("At least 1; leave out to clear the cap.")] int? cap = null,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(new SetPlanAgentCap(plan, cap, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "set_realize_issues")]
    [Description(
        "Let the plan's runners create the GitHub issue for an approved unbound issue node from its title and brief, or stop them. " +
        "Issues may be public: relay it only when the person said so." + LeadOnly)]
    public static async Task<string> SetRealizeIssues(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("True to let runners create issues, false to stop them.")] bool on,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(new Plans.SetRealizeIssues(plan, on, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "propose_base_fix")]
    [Description(
        "Add the fix node for a default branch a node's merge turned red (its card says 'merged #n · main red since …'): an unbound issue " +
        "node with a brief naming what fails and the merge, linked ahead of the nodes whose open PRs are red only because of it. It still " +
        "needs a go-ahead, and a runner in that repository adds the same node on its own; answers the existing fix if there is one." + LeadOnly)]
    public static async Task<string> ProposeBaseFix(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The node whose merge turned the branch red.")] string node,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        var (added, errors, _) = await BaseFixEndpoints.ProposeAsync(bus, plans, observations, plan, node, relayFor.Trim(), false, agent.Trim(),
            cancellationToken);
        return added is null ? refused(errors) : toJson(added);
    }

    [McpServerTool(Name = "add_person_note")]
    [Description(
        "Record a person's note on the plan or one node: a fact no poll can see ('merged by hand', 'waiting on X outside the plan'). " +
        "It never moves status. Your own notes as a worker ride your claim (report_node)." + LeadOnly)]
    public static async Task<string> AddPersonNote(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("What the person said.")] string text,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("The node it is about; leave out for the plan.")] string? node = null,
        [Description("http(s) links it points at.")] string[]? links = null,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, node is null ? [] : [node], cancellationToken) is { } why) return refused(why);

        return answer(await bus.InvokeAsync<PlanCommandResult>(
            new AddPlanNote(plan, node, text, links, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "decide_review")]
    [Description(
        "Decide a review node's findings: 'accept' a finding (its fix node, a test-run gate briefed by the finding, is added and the " +
        "review depends on it), 'reject' one (say why in reason), or 'sign-off' a review that found nothing. The review agent never " +
        "decides its own findings. A red test-run gate's findings (stoat#270) are decided the same way: an accepted one becomes an " +
        "unbound issue in its suggested repository (or a person node for an environment), and the gate waits on it." + LeadOnly)]
    public static async Task<string> DecideReview(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug.")] string plan,
        [Description("The review node's id.")] string node,
        [Description("accept, reject or sign-off.")] string decision,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("The finding's id (f1, f2...), for accept and reject.")] string? findingId = null,
        [Description("Why, for a rejection.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (await gate(plans, observations, plan, agent, session, relayFor, [node], cancellationToken) is { } why) return refused(why);

        var by = relayFor.Trim();
        var lead = agent.Trim();
        switch (decision?.Trim().ToLowerInvariant())
        {
            case "accept" when !string.IsNullOrWhiteSpace(findingId):
                var accepted = await ReviewEndpoints.AcceptFindingAsync(bus, plans, observations, plan, node, findingId, null, by, lead, cancellationToken);
                return accepted.Errors.Count > 0 ? refused(accepted.Errors) : toJson(new { accepted = findingId, node = accepted.Node });

            case "reject" when !string.IsNullOrWhiteSpace(findingId):
                return review(await bus.InvokeAsync<ReviewCommandResult>(new RejectFinding(plan, node, findingId, reason, by, lead), cancellationToken));

            case "sign-off":
                return review(await bus.InvokeAsync<ReviewCommandResult>(new SignOffReview(plan, node, by, lead), cancellationToken));

            case "accept" or "reject":
                return refused($"name the finding to {decision!.Trim().ToLowerInvariant()} in findingId");

            default:
                return refused($"decision '{decision}' is not one of accept, reject, sign-off");
        }

        static string review(ReviewCommandResult result)
            => result.Succeeded ? toJson(new { recorded = result.Appended, findings = result.Review?.Findings }) : refused(result.Errors);
    }

    // ------------------------------------------------------------------- repositories and the machine

    [McpServerTool(Name = "set_repository_ci")]
    [Description(
        "Turn a repository's CI off on purpose (workers prove changes with its commit gate and stop at the open PR, so the Actions " +
        "queue gates only a release), or back on. It removes the wait, never the review. The repository must be one the plan works in." + LeadOnly)]
    public static async Task<string> SetRepositoryCi(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug: the plan you lead.")] string plan,
        [Description("The repository, owner/name.")] string repository,
        [Description("True to turn CI off, false to turn it back on.")] bool off,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("Why, shown with it.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (await repositoryGate(plans, observations, plan, agent, session, relayFor, repository, cancellationToken) is { } why) return refused(why);

        return repositoryAnswer(await bus.InvokeAsync<RepositoryCommandResult>(
            new SetRepositoryCiMode(repository, off, reason, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "set_gate_stand_in")]
    [Description(
        "Let a repository's declared commit or push gate stand in for CI, so merge-on-green reads the gate's passes in place of " +
        "checks, or take that back. A new command or checkout on the gate clears it. The repository must be one the plan works in." + LeadOnly)]
    public static async Task<string> SetGateStandIn(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug: the plan you lead.")] string plan,
        [Description("The repository, owner/name.")] string repository,
        [Description("The gate's name, as declare_repository_gate recorded it.")] string gate,
        [Description("True to let it stand in, false to take that back.")] bool standsIn,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        CancellationToken cancellationToken = default)
    {
        if (await repositoryGate(plans, observations, plan, agent, session, relayFor, repository, cancellationToken) is { } why) return refused(why);

        return repositoryAnswer(await bus.InvokeAsync<RepositoryCommandResult>(
            new SetRepositoryGateStandIn(repository, gate, standsIn, relayFor.Trim(), agent.Trim()), cancellationToken));
    }

    [McpServerTool(Name = "set_session_limit")]
    [Description(
        "Set how many sessions may work in a repository, or on the whole machine with repository left out, across every plan and " +
        "runner. 0 is the hold; release restores the limit from before a hold; leave limit out (and release false) to clear it. It " +
        "stops new claims, never running work. A repository must be one the plan works in." + LeadOnly)]
    public static async Task<string> SetSessionLimit(
        IMessageBus bus, IPlanReader plans, IObservationReader observations,
        [Description("Plan slug: the plan you lead.")] string plan,
        [Description(AgentDescription)] string agent,
        [Description(SessionDescription)] string session,
        [Description(RelayForDescription)] string relayFor,
        [Description("owner/name; leave out for the machine.")] string? repository = null,
        [Description("How many sessions; 0 holds.")] int? limit = null,
        [Description("True to release a hold, restoring the limit before it.")] bool release = false,
        [Description("Why, shown on held cards.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var scope = string.IsNullOrWhiteSpace(repository) ? null : repository.Trim();
        if (await repositoryGate(plans, observations, plan, agent, session, relayFor, scope, cancellationToken) is { } why) return refused(why);

        var result = await bus.InvokeAsync<SessionLimitResult>(
            new Claims.SetSessionLimit(scope ?? SessionLimit.Machine, limit, reason, relayFor.Trim(), release, agent.Trim()), cancellationToken);
        return result.Error is null ? toJson(new { changed = result.Changed }) : refused(result.Error);
    }

    private static string repositoryAnswer(RepositoryCommandResult result)
        => result.Succeeded && !result.NotFound ? toJson(new { changed = result.EventsAppended > 0 }) : refused(result.Errors);
}
