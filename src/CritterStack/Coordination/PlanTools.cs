using CritterStack.Coordination.Gates;
using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;
using Wolverine;

namespace CritterStack.Coordination;

/// <summary>
/// The agent-facing surface of the coordination context. Reads (list/get/status/ready/history)
/// come from snapshots of the store; every planning step and every claim is a command through
/// Wolverine to <see cref="PlanHandler"/> / <see cref="ClaimHandler"/> — the tools only send it
/// and relay the answer, and the REST endpoints send the very same commands. The await tools
/// are the token-optimization mechanism — an agent blocks here instead of burning tokens
/// polling GitHub and feeds itself; they park on <see cref="CoordinationChangeSignal"/>, the
/// in-process fan-out of the store's event subscription.
/// </summary>
[McpServerToolType]
public class PlanTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    // ------------------------------------------------------------------------------------------
    // Reads
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "list_plans")]
    [Description(
        "List every active coordination plan — cross-repo DAGs of GitHub issues, NuGet " +
        "publish/consume steps, and test-run gates. Use the slug with get_plan / plan_status.")]
    public static async Task<string> ListPlans(IPlanReader plans, CancellationToken cancellationToken = default)
    {
        return toJson((await plans.LoadAsync(cancellationToken)).All().Select(PlanViews.Summarize).ToArray());
    }

    [McpServerTool(Name = "get_plan")]
    [Description(
        "One plan's full DAG: nodes (kind, repo, package, bump, merge policy), depends_on " +
        "edges, and dependencyOrder — every node listed after everything it depends on. " +
        "A node with an empty depends_on whose upstreams are all done is ready work.")]
    public static async Task<string> GetPlan(
        IPlanReader plans,
        [Description("Plan slug from list_plans.")] string slug,
        CancellationToken cancellationToken = default)
    {
        var plan = (await plans.LoadAsync(cancellationToken)).Find(slug);
        return plan is null
            ? error($"no plan '{slug}' — list_plans shows what exists")
            : toJson(PlanViews.Detail(plan));
    }

    [McpServerTool(Name = "export_plan")]
    [Description(
        "One plan as a YAML document (schema 1) — the same shape import_plan takes, so a plan " +
        "built through these tools can be read, shared or moved as a file. Importing it back " +
        "records nothing.")]
    public static async Task<string> ExportPlan(
        IPlanReader plans,
        [Description("Plan slug from list_plans.")] string slug,
        CancellationToken cancellationToken = default)
    {
        var plan = (await plans.LoadAsync(cancellationToken)).Find(slug);
        return plan?.Document is { } document
            ? PlanParser.Export(document)
            : error($"no plan '{slug}' — list_plans shows what exists");
    }

    [McpServerTool(Name = "plan_status")]
    [Description(
        "The live view of one plan's DAG: every node's derived status (unrealized, unknown, " +
        "missing, open, claimed, pr-open, abandoned, done, waiting, running, failed, mismatch, partial) " +
        "from observation, plus the ready list — nodes whose dependencies are all done. Ready " +
        "unrealized work means 'materialize the issue, bind_plan_node, and start'. Each ready node nobody is on says whether " +
        "it is free to take (its launch: next) or what holds it (machine-resource, exclusive).")]
    public static async Task<string> PlanStatusFor(
        IPlanReader plans,
        IObservationReader observations,
        [Description("Plan slug from list_plans.")] string slug,
        CancellationToken cancellationToken = default)
    {
        var registry = await plans.LoadAsync(cancellationToken);
        var plan = registry.Find(slug);
        if (plan is null) return error($"no plan '{slug}' — list_plans shows what exists");
        if (!plan.IsValid) return toJson(new { error = $"plan '{slug}' has document errors", errors = plan.Errors });

        return toJson(PlanStatus.ForAll(registry, await observations.LoadAsync(cancellationToken))[slug]);
    }

    [McpServerTool(Name = "get_node")]
    [Description(
        "One node, zoomed in: everything critterstack knows about it in one read, the same view a person gets by clicking its " +
        "card. Its plan_status entry (status, PRs with CI and review, claim health), why it is or is not ready, its brief, " +
        "its claim (who, since when, session, steps), the questions asked on it, people's notes, a gate's runs, " +
        "its Activity lines, what it depends " +
        "on and what it unblocks, and the repository notes and memories worth reading before starting it. " +
        "includeGitHub adds the issue's body and recent comments and each PR's description, diff stat and checks, a " +
        "failing check with the tail of its log (a GitHub request or two, cached for a minute).")]
    public static async Task<string> GetNode(
        IPlanReader plans,
        IObservationReader observations,
        IDocumentSessionFactory store,
        CritterStack.Coordination.Memories.IMemoryReader memories,
        CritterStack.Coordination.GitHub.NodeGitHubReader gitHub,
        [Description("Plan slug from list_plans.")] string slug,
        [Description("Node id within the plan, as plan_status lists it.")] string id,
        [Description("Also read the GitHub text the node is about: the issue, its PRs and their failing checks' log tails.")]
        bool includeGitHub = false,
        CancellationToken cancellationToken = default)
    {
        var detail = await NodeDetails.LoadAsync(slug, id, plans, observations, store, memories, cancellationToken);
        if (detail is null)
        {
            return (await plans.LoadAsync(cancellationToken)).Find(slug) is null
                ? error($"no plan '{slug}' — list_plans shows what exists")
                : error($"plan '{slug}' has no node '{id}' (or has document errors) — plan_status lists its nodes");
        }

        if (!includeGitHub) return toJson(detail);

        var text = await NodeDetails.LoadGitHubAsync(slug, id, plans, gitHub, refresh: false, cancellationToken);
        return toJson(new { detail, gitHub = text });
    }

    [McpServerTool(Name = "plan_history")]
    [Description(
        "Every change ever made to a plan, oldest first: who (agent or user), when, and what " +
        "(plan_created, node_added, node_changed, node_removed, dependency_added, " +
        "dependency_removed, node_bound, plan_header_changed, plan_archived).")]
    public static async Task<string> PlanHistoryFor(
        IDocumentSessionFactory store,
        [Description("Plan slug.")] string slug,
        CancellationToken cancellationToken = default)
    {
        var history = await PlanHistory.LoadAsync(store, slug, cancellationToken);
        return history.Count == 0 ? error($"no plan '{slug}' — list_plans shows what exists") : toJson(history);
    }

    [McpServerTool(Name = "next_ready_nodes")]
    [Description(
        "Ready work across every plan (or one plan): nodes whose dependencies — wherever they " +
        "live — are all done and which are not themselves done, missing, or running. Sorted by " +
        "leverage (unblocks = how many nodes across plans transitively wait on it), then plan. " +
        "Each entry carries claimedBy when another agent already holds it — pick unclaimed " +
        "work, then claim_node. Each also carries the node's launch: 'next' when nothing holds it, or what does " +
        "(machine-resource, exclusive) — read it before you claim.")]
    public static async Task<string> NextReadyNodes(
        IPlanReader plans,
        IObservationReader observations,
        [Description("Optional plan slug to scope to; omit for all plans.")] string? plan = null,
        CancellationToken cancellationToken = default)
    {
        var registry = await plans.LoadAsync(cancellationToken);
        if (plan is not null && registry.Find(plan) is not { IsValid: true })
            return error($"no valid plan '{plan}' — list_plans shows what exists");

        // Derived across EVERY plan even when scoped to one: a node's dependencies and its
        // leverage live wherever they live.
        var all = PlanStatus.ForAll(registry, await observations.LoadAsync(cancellationToken));

        var ready = all.Values
            .Where(status => plan is null || status.Slug == plan)
            .SelectMany(status => status.Nodes
                .Where(n => n.Ready && !n.ForPerson)
                .Select(n => new { plan = status.Slug, node = n }))
            .OrderByDescending(x => x.node.Unblocks)
            .ThenBy(x => x.plan, StringComparer.Ordinal)
            .ToArray();

        return toJson(ready);
    }

    // ------------------------------------------------------------------------------------------
    // Planning — every step is a command; the REST endpoints send the same ones.
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "create_plan")]
    [Description(
        "Create an empty plan. Then add_plan_node for each piece of work, link_plan_nodes for " +
        "the edges (or give depends_on on each node), and the plan is live — status derives " +
        "from observation immediately. Slug is lower-case kebab and is the plan's identity.")]
    public static async Task<string> CreatePlan(
        IMessageBus bus,
        [Description("Plan slug (lower-case kebab).")] string slug,
        [Description("Your agent identity — recorded on every change you make.")] string agent,
        [Description("Human title; defaults to the slug.")] string? title = null,
        [Description("Anchoring GitHub issue, 'org/repo#n' — the epic's face for discussion.")] string? anchor = null,
        [Description("Repo aliases, alias -> 'org/name', so node repos can stay terse.")] Dictionary<string, string>? repos = null,
        [Description("Plan colour on the board, #rrggbb; the server assigns a distinct one when omitted.")] string? color = null,
        [Description("The plan's integration branch: where its finished work is gathered before one PR to the default branch (never main); omit for none.")] string? branch = null,
        [Description("The branch each repository's consume pins are read from, alias or 'org/name' -> branch; omit for the default branch.")] Dictionary<string, string>? repoBranches = null,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(
            new Plans.CreatePlan(slug, title ?? slug, anchor, repos, agent, color, branch, repoBranches), cancellationToken), includePlan: includePlan);
    }

    [McpServerTool(Name = "change_plan")]
    [Description("Change a plan's title, anchor, or repo aliases. Omitted values keep their current value.")]
    public static async Task<string> ChangePlan(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("Your agent identity.")] string agent,
        string? title = null,
        string? anchor = null,
        Dictionary<string, string>? repos = null,
        [Description("Plan colour on the board, #rrggbb.")] string? color = null,
        [Description("Integration branch (never main); \"\" clears it, omit to leave it.")] string? branch = null,
        [Description("The branch each repository's consume pins are read from, alias or 'org/name' -> branch, replacing what the plan had; {} clears them, omit to leave them.")] Dictionary<string, string>? repoBranches = null,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(
            new ChangePlanHeader(slug, title, anchor, repos, agent, color, branch, repoBranches), cancellationToken), includePlan: includePlan);
    }

    [McpServerTool(Name = "declare_plan_resources")]
    [Description(
        "Declare the infrastructure a plan's nodes share and how many may hold each at once, replacing what the plan had: " +
        "{ \"postgres\": 1, \"sqlserver\": 1 } for databases two parallel agents would both reset (more than 1 when each " +
        "worktree gets its own schema). Nodes then name what they hold with 'uses', for the sessions working the plan to read " +
        "and honour. A resource a node still uses cannot be removed. Name some in 'machine' for infrastructure " +
        "every plan on this machine shares (a docker fleet, fixed ports): critterstack itself then holds it across every plan and repository, " +
        "refusing a claim while it is full, a running `critterstack gate exec` included. 'heavy' needs no declaration: a node with uses: [heavy] runs one at a time on the machine.")]
    public static async Task<string> DeclarePlanResources(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("Resource name (lower-case kebab) to capacity (at least 1). An empty map declares none.")] Dictionary<string, int> resources,
        [Description("Your agent identity.")] string agent,
        [Description("The declared resources every plan on this machine shares, e.g. ['docker-fleet'].")] string[]? machine = null,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(new Plans.DeclarePlanResources(slug, resources, agent, machine), cancellationToken), includePlan: includePlan);
    }

    [McpServerTool(Name = "add_plan_node")]
    [Description(
        "Add a node to a plan. Kinds: issue (repo; issue number optional — unbound means " +
        "unrealized, bind later), pr (repo; pr number optional), publish (package; bump " +
        "fix|minor|major or an exact version; feed defaults to nuget.org, npmjs.org for an npm " +
        "package), consume (repo + package; manifest names the pin file — a package.json for npm, " +
        "default Directory.Packages.props), test-run-gate (nothing else), slice (an Event Modeling slice: pattern " +
        "command|view|automation|translation|query required; slice name defaults to the id; specs are " +
        "the bound {Feature}/{Scenario} identities whose green evidence IS the node's done — " +
        "empty specs derive as unrealized), review (a review of the integration branch before the plan's PR: its agent " +
        "records findings with submit_review, a person accepts or rejects each, and it is done only when they have), " +
        "person (a step a person does: no agent can claim it; only a person marks it done). " +
        "depends_on names nodes that must already exist " +
        "— add upstream nodes first, or link_plan_nodes afterwards. Refused with the reason when " +
        "it would break the plan (unknown dependency, cycle, wrong field for the kind).")]
    public static async Task<string> AddPlanNode(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("Node id (lower-case kebab), unique within the plan.")] string id,
        [Description("issue | pr | publish | consume | test-run-gate | slice | review | person")] string kind,
        [Description("Your agent identity.")] string agent,
        string? title = null,
        [Description("'org/name' or a declared alias — issue, pr and consume nodes; optional on a test-run-gate, where it names the checkout its steps run in, and on a publish, where it names the checkout that packs it.")] string? repo = null,
        int? issue = null,
        int? pr = null,
        [Description("manual-review (the default) for issue/pr nodes. merge-on-green is refused here: only a person sets it, from the plan page; a node a person already set keeps it.")] string? merge = null,
        [Description("Package id — publish and consume nodes.")] string? package = null,
        [Description("Feed name — publish nodes; default nuget.org, npmjs.org for npm.")] string? feed = null,
        [Description("fix | minor | major — publish nodes.")] string? bump = null,
        [Description("Exact version — publish nodes that already shipped.")] string? version = null,
        [Description("Ids of nodes this one depends on.")] string[]? dependsOn = null,
        [Description("Event Modeling slice name — slice nodes; defaults to the node id.")] string? slice = null,
        [Description("command | view | automation | translation | query — slice nodes.")] string? pattern = null,
        [Description("Domain / bounded context — slice nodes.")] string? domain = null,
        [Description("Bound specification identities ({Feature}/{Scenario}) — slice nodes.")] string[]? specs = null,
        [Description("Repo-relative pin file — consume nodes: a package.json for npm, a csproj/props for NuGet; default Directory.Packages.props.")] string? manifest = null,
        [Description("Declared steps — test-run-gate nodes: [{ id, title?, run?, cwd?, env?, timeout? }], run being the command for that step, cwd a directory relative to the repository root, env a map of variables (never BOBCAT_RUN_TAG, which critterstack stamps itself), timeout a duration such as 20m or 00:20:00. With steps declared, the gate is done only when every step has a passing `critterstack gate exec --step <id>` run.")] GateStepSpec[]? steps = null,
        [Description("The author's instructions for the node, markdown, any kind: what a session that takes the node reads with get_node. Use it instead of filing an issue only to hold a brief.")] string? brief = null,
        [Description("test-run-gate nodes: 'on-branch-change' says the gate verifies the whole branch, so its pass stands only for the tree it ran on and it is due again when the branch moves. critterstack watches no branch: whoever works the plan runs it again, or a person asks with re-verify. Leave it out for a gate that verifies its own slice.")] string? reverify = null,
        [Description("The plan's declared resources this node holds while it runs, e.g. ['postgres'] (declare_plan_resources first). 'heavy' needs no declaration: a node using it runs one at a time on the whole machine, across every plan.")] string[]? uses = null,
        [Description("The branch this node's pin is read from — consume nodes; over the repo's declared branch, default the remote's default branch.")] string? branch = null,
        [Description("'person' keeps the node for a person: no agent claims it.")] string? assignee = null,
        [Description("Publish nodes on a local folder feed: the id of the real publish this local pack rehearses, the same package on nuget.org. The rehearsal packs {that release}-local.N, consumers take it, and once the real version ships their pins are due to move to it. Leave it out for a local pack that stays local.")] string? rehearses = null,
        [Description("'machine' when the node must be the only work on the machine while it runs, e.g. a memory stress test: its claim waits until every other claim and gate run has finished, and while it holds one no other claim is taken in any plan. Issue, slice, test-run-gate and review nodes only.")] string? exclusive = null,
        [Description("Consume nodes: the id of another node in this plan that moves this pin, e.g. a release PR that bumps every pin. The card names that node, and no person is asked to bump the pin.")] string? bumpedBy = null,
        [Description(CheckoutDescription)] string? checkout = null,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        var node = spec(id, kind, title, repo, issue, pr, merge, package, feed, bump, version, dependsOn,
            slice, pattern, domain, specs, manifest, steps, brief, reverify, uses, branch, assignee, rehearses, exclusive, bumpedBy);
        var result = await bus.InvokeAsync<PlanCommandResult>(new AddPlanNode(slug, node, agent, FromAgent: true), cancellationToken);
        return relay(result, PlanCheckouts.Warnings(result, id, PlanCheckouts.For(checkout)), includePlan, id);
    }

    [McpServerTool(Name = "change_plan_node")]
    [Description(
        "Replace a node wholesale — give the complete node as you want it (same fields as " +
        "add_plan_node); anything omitted is cleared. For just the edges use link/unlink; for " +
        "just the GitHub binding use bind_plan_node.")]
    public static async Task<string> ChangePlanNode(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("Node id.")] string id,
        [Description("issue | pr | publish | consume | test-run-gate | slice | review")] string kind,
        [Description("Your agent identity.")] string agent,
        string? title = null,
        string? repo = null,
        int? issue = null,
        int? pr = null,
        [Description("manual-review (the default) for issue/pr nodes. Moving a node to merge-on-green is refused here: only a person sets it, from the plan page; a node a person already set keeps it if you pass it back.")] string? merge = null,
        string? package = null,
        string? feed = null,
        string? bump = null,
        string? version = null,
        string[]? dependsOn = null,
        string? slice = null,
        [Description("command | view | automation | translation | query — slice nodes.")] string? pattern = null,
        string? domain = null,
        string[]? specs = null,
        string? manifest = null,
        [Description("Declared steps — test-run-gate nodes; same shape as add_plan_node's.")] GateStepSpec[]? steps = null,
        [Description("The author's instructions for the node, markdown; omitted clears it, like every field here.")] string? brief = null,
        [Description("test-run-gate nodes: 'on-branch-change', or omitted for none.")] string? reverify = null,
        [Description("The plan's declared resources this node holds while it runs; omitted clears them. 'heavy' needs no declaration (one at a time on the machine).")] string[]? uses = null,
        [Description("The branch a consume node's pin is read from; omitted clears it, back to the repo's declared branch or the default.")] string? branch = null,
        [Description("'person' keeps the node for a person. An agent cannot take it off once it is set: pass it back when editing such a node.")] string? assignee = null,
        [Description("The real publish a local publish rehearses; omitted clears it.")] string? rehearses = null,
        [Description("'machine' when the node runs alone on the machine; omitted clears it.")] string? exclusive = null,
        [Description("The node that moves a consume node's pin; omitted clears it.")] string? bumpedBy = null,
        [Description(CheckoutDescription)] string? checkout = null,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        var node = spec(id, kind, title, repo, issue, pr, merge, package, feed, bump, version, dependsOn,
            slice, pattern, domain, specs, manifest, steps, brief, reverify, uses, branch, assignee, rehearses, exclusive, bumpedBy);
        var result = await bus.InvokeAsync<PlanCommandResult>(new ChangePlanNode(slug, node, agent, FromAgent: true), cancellationToken);
        return relay(result, PlanCheckouts.Warnings(result, id, PlanCheckouts.For(checkout)), includePlan, id);
    }

    [McpServerTool(Name = "remove_plan_node")]
    [Description("Remove a node. Refused while other nodes depend on it — unlink_plan_nodes first; dropping an edge is a decision, not a side effect.")]
    public static async Task<string> RemovePlanNode(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("Node id.")] string id,
        [Description("Your agent identity.")] string agent,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(new RemovePlanNode(slug, id, agent), cancellationToken), includePlan: includePlan);
    }

    [McpServerTool(Name = "link_plan_nodes")]
    [Description("Add a dependency edge: node depends on dependsOn. Refused if it would make a cycle.")]
    public static async Task<string> LinkPlanNodes(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("The downstream node id.")] string node,
        [Description("The upstream node id it must wait for.")] string dependsOn,
        [Description("Your agent identity.")] string agent,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(new LinkPlanNodes(slug, node, dependsOn, agent), cancellationToken), null, includePlan, node);
    }

    [McpServerTool(Name = "unlink_plan_nodes")]
    [Description("Remove a dependency edge.")]
    public static async Task<string> UnlinkPlanNodes(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("The downstream node id.")] string node,
        [Description("The upstream node id to stop waiting for.")] string dependsOn,
        [Description("Your agent identity.")] string agent,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(new UnlinkPlanNodes(slug, node, dependsOn, agent), cancellationToken), null, includePlan, node);
    }

    [McpServerTool(Name = "bind_plan_node")]
    [Description(
        "Bind an unrealized issue/pr node to the real GitHub thing you just created — the " +
        "materialize step. Status stops being 'unrealized' from here; the poller observes it " +
        "from the next sweep.")]
    public static async Task<string> BindPlanNode(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("Node id.")] string node,
        [Description("Your agent identity.")] string agent,
        [Description("'org/name' or a declared alias; keeps the node's current repo when omitted.")] string? repo = null,
        [Description("Issue number (issue nodes).")] int? issue = null,
        [Description("PR number (pr nodes).")] int? pr = null,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(new BindPlanNode(slug, node, repo, issue, pr, agent), cancellationToken), null, includePlan, node);
    }

    [McpServerTool(Name = "archive_plan")]
    [Description("Archive a plan — out of the active set; its history stays.")]
    public static async Task<string> ArchivePlan(
        IMessageBus bus,
        [Description("Plan slug.")] string slug,
        [Description("Your agent identity.")] string agent,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<PlanCommandResult>(new ArchivePlan(slug, agent), cancellationToken), includePlan: includePlan);
    }

    [McpServerTool(Name = "import_plan")]
    [Description(
        "Import a whole plan as a YAML document (schema 1) — bulk authoring, or moving a plan " +
        "in. Creates the plan, or diffs the document into the existing one so only what changed " +
        "is recorded; importing the same document twice records nothing. A document that moves " +
        "any node to merge: merge-on-green is refused whole: only a person sets that. A node whose " +
        "document says nothing about merge keeps the policy it has (a warning says so).")]
    public static async Task<string> ImportPlan(
        IMessageBus bus,
        [Description("The YAML document.")] string yaml,
        [Description("Your agent identity.")] string agent,
        [Description(CheckoutDescription)] string? checkout = null,
        [Description(IncludePlanDescription)] bool includePlan = false,
        CancellationToken cancellationToken = default)
    {
        var parsed = PlanParser.Parse(yaml);
        if (!parsed.Succeeded) return toJson(new { error = "the document does not parse", errors = parsed.Errors });

        var result = await bus.InvokeAsync<PlanCommandResult>(new Plans.ImportPlan(parsed.Document!.Plan, yaml, agent, FromAgent: true), cancellationToken);
        return relay(result, PlanCheckouts.Warnings(result, null, PlanCheckouts.For(checkout)), includePlan);
    }

    [McpServerTool(Name = "plan_from_model")]
    [Description(
        "Create or update a plan from the merged Event Model this server holds (what PUT /api/event-model received): one " +
        "slice node per slice with its pattern and bound {Feature}/{Scenario} specs, edges from the model (a view on the " +
        "slices emitting the events it reads, an automation on the slice emitting its trigger, a query on the views it " +
        "reads, a translation and a command on none), a test-run gate per module or chapter, and a review node before " +
        "the plan's PR from its integration branch. A re-run diffs like import_plan: an unchanged model records nothing, " +
        "and a node the model no longer derives stays when someone worked on it. A slice only derived from code that binds " +
        "no specification (a GET route, an inline snapshot, a trigger event) gets no node unless includeDerived is true; " +
        "the answer's leftOut names each one. A chapter gate gets a step running its chapter's specs when a spec run pushed its " +
        "half of the model from a checkout on this machine; the answer's needsStep names each gate left without one, and why. " +
        "Starts no work. dryRun says what would change.")]
    public static async Task<string> PlanFromModel(
        IMessageBus bus,
        global::Bobcat.Ui.EventModel.EventModelStore store,
        global::Bobcat.Ui.Repositories.IRepositoryIdentity identity,
        IPlanReader plans,
        IObservationReader observations,
        [Description("Your agent identity.")] string agent,
        [Description("The plan's slug; the model's name in kebab case when omitted.")] string? slug = null,
        [Description("The plan's title (a stored plan keeps its own when omitted).")] string? title = null,
        [Description("The integration branch; the slug for a new plan.")] string? branch = null,
        [Description("What each gate covers: auto (default), module or chapter.")] string? gates = null,
        [Description("Which model the server holds; the one pushed last when omitted.")] string? model = null,
        [Description("The application's owner/name for the gates; the repository the model was pushed from when omitted.")] string? repository = null,
        [Description("Say what would change and change nothing.")] bool dryRun = false,
        [Description("Make a node for every slice, including those only derived from code that bind no specification; left out by default.")] bool includeDerived = false,
        CancellationToken cancellationToken = default)
    {
        var request = new PlanFromModelRequest
        {
            Slug = slug, Title = title, Branch = branch, Gates = gates, Model = model, Repository = repository, DryRun = dryRun,
            IncludeDerived = includeDerived
        };
        var result = await PlanFromModelRun.RunAsync(request, store, identity, plans, observations, bus, agent, fromAgent: true, cancellationToken);
        return result.Succeeded ? toJson(result) : toJson(new { error = "refused", errors = result.Errors, notes = result.Notes });
    }

    [McpServerTool(Name = "agent_roster")]
    [Description(
        "Every Claude Code session on this box — and every agent that declared itself with " +
        "declare_agent, on this box or any other — and what it holds: running / idle / stopped " +
        "(with the cause a stopped one stopped for), the claims each session is holding and " +
        "whether anyone is actually working them, sub-agents in flight, and which session owns " +
        "which working tree. Observed from the session files — it works when the agent is dead, " +
        "which is when it matters; each entry's 'provenance' says whether its liveness was " +
        "observed or only declared. Use it to find work that LOOKS taken but is not: a claim on " +
        "an idle session is stalled, one on a stopped session is orphaned and will free on its " +
        "lease. The whole board carries the machine lock too: who holds the box for heavy work, and who waits.")]
    public static async Task<string> AgentRosterFor(
        IPlanReader plans,
        IObservationReader observations,
        MachineLocks.MachineLockService locks,
        [Description("Only this session — omit for the whole board.")] string? session = null,
        CancellationToken cancellationToken = default)
    {
        var registry = await plans.LoadAsync(cancellationToken);
        var stores = await observations.LoadAsync(cancellationToken);

        if (session is not { Length: > 0 }) return toJson(AgentRoster.For(registry, stores) with { MachineLock = await locks.StatusAsync(cancellationToken) });

        var view = AgentRoster.Find(registry, stores, session);
        return view is null ? error($"no session '{session}' has been observed") : toJson(view);
    }

    // ------------------------------------------------------------------------------------------
    // Claims
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "claim_node")]
    [Description(
        "Claim a plan node for in-flight work, or renew your own claim. Refused with the " +
        "holder's name when someone else has it, and refused outright for done nodes. The " +
        "claim is a LEASE (default 30 minutes) — report_node renews it; a crashed agent's " +
        "claim simply expires. Claiming does not touch GitHub. Pass your CLAUDE_CODE_SESSION_ID " +
        "as 'session' so the board can say WHY your claim went quiet if you die holding it. " +
        "A cloud agent passes where='cloud' and its session's page as 'link', and renews with " +
        "report_node at least once a lease (up to 240 minutes): no probe on the critterstack machine can see it.")]
    public static async Task<string> ClaimNode(
        IPlanReader plans,
        IObservationReader observations,
        IMessageBus bus,
        [Description("Plan slug from list_plans.")] string plan,
        [Description("Node id within the plan.")] string node,
        [Description("Your agent identity — shown on the dashboard and to other agents.")] string agent,
        [Description("Lease minutes before the claim expires unrenewed (default 30, max 240).")]
        double leaseMinutes = 30,
        [Description("Your Claude Code session id ($CLAUDE_CODE_SESSION_ID) — links the claim to " +
                     "your session so a stop or a stall is explainable rather than just a lease " +
                     "running out. Optional; without it the board falls back to matching the " +
                     "repository you are working in.")]
        string? session = null,
        [Description("'cloud' when you are a cloud agent; leave it out on a local machine.")] string? where = null,
        [Description("Your session's page, where a person can watch you (a cloud agent's URL). Shown on the card.")] string? link = null,
        CancellationToken cancellationToken = default)
    {
        if (ClaimPlacement.Problem(where, link) is { } placement) return error(placement);

        var (status, problem) = await statusAndNode(plans, observations, plan, node, cancellationToken);
        if (problem is not null) return problem;

        if (status!.Status == "done") return error($"node '{node}' is already done — nothing to claim");
        if (status.ForPerson) return error(Plans.PersonNode.ClaimRefusal);

        var result = await ClaimSender.SendAsync(bus,
            new Claims.ClaimNode(NodeClaim.KeyFor(plan, node), plan, node, agent, TimeSpan.FromMinutes(leaseMinutes), session, where, link),
            cancellationToken);

        if (result.Held is { } held)
            return toJson(new { claimed = false, held = true, reason = held, hint = "wait: it frees itself when that work finishes" });

        if (!result.Succeeded)
        {
            return toJson(new
            {
                claimed = false,
                heldBy = result.Conflict!.Agent,
                heldUntil = result.Conflict.ExpiresAt,
                hint = "pick other work from next_ready_nodes, or wait for the lease to expire"
            });
        }

        // The result NAMES what you claimed, top-level and unmissable: work exactly this node.
        // An agent that re-derives "the next ready node" after claiming finds a different one
        // (its claim moved the board) and orphans the claim it holds — the single most expensive
        // coordination failure the K9DatingApp orchestrator log records.
        return toJson(new
        {
            claimed = true,
            plan,
            nodeId = node,
            title = status.Title,
            expiresAt = result.Claim!.ExpiresAt,
            node = status with { ClaimedBy = agent },
            guidance = $"you claimed '{plan}/{node}' ({status.Title}) — work exactly this node; do not re-derive next_ready_nodes",
            readyWarning = status.Ready
                ? null
                : $"this node is not ready (status {status.Status}) — its dependencies may not be done"
        });
    }

    [McpServerTool(Name = "report_node")]
    [Description(
        "Report progress on a node you claimed: attaches/replaces your note (shown on the " +
        "dashboard) and renews the lease. Use for decisions worth surfacing — 'reproduced, " +
        "fix is in the parser', not a transcript. Once you open a pull request for an issue node, " +
        "pass its number as 'pr': GitHub attaches a PR to its issue only by a closing keyword, so a " +
        "'Part of #n' PR is otherwise invisible to the plan. A linked PR never closes the node.")]
    public static async Task<string> ReportNode(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("Node id.")] string node,
        [Description("Your agent identity — must match the claim.")] string agent,
        [Description("The note to attach (replaces the previous one).")] string note,
        [Description("Lease minutes to renew for (default 30, max 240).")] double leaseMinutes = 30,
        [Description("Your Claude Code session id ($CLAUDE_CODE_SESSION_ID) — fills in the link " +
                     "if the claim did not name one.")]
        string? session = null,
        [Description("Your session's page, once you know it (a cloud agent's URL).")] string? link = null,
        [Description("What you left out of the node. The node then waits for a person even once its issue closes, so say it honestly. [] clears an earlier report once the rest is done.")] string[]? leftOut = null,
        [Description("How many of the issue's items are done, with leftOut.")] int? scopeDone = null,
        [Description("How many items the issue has, with leftOut.")] int? scopeTotal = null,
        [Description("The number of the pull request you opened for this issue node, in the node's repository: attaches it " +
                     "to the node however its body is worded, so its CI, review and merge policy are read. It never closes the node.")]
        int? pr = null,
        CancellationToken cancellationToken = default)
    {
        if (ClaimPlacement.Problem(null, link) is { } placement) return error(placement);

        var result = await bus.InvokeAsync<ReportResult>(
            new Claims.ReportNode(NodeClaim.KeyFor(plan, node), agent, note, TimeSpan.FromMinutes(leaseMinutes), session, link, leftOut, scopeDone, scopeTotal),
            cancellationToken);
        if (!result.Succeeded) return error($"no live claim on '{plan}/{node}' held by '{agent}' — claim_node first");

        // Only the holder links a PR, so it rides the report and its claim check.
        var linked = pr is { } number ? await bus.InvokeAsync<PlanCommandResult>(new LinkNodePr(plan, node, number, agent), cancellationToken) : null;
        return linked is { Succeeded: false }
            ? toJson(new { reported = true, expiresAt = result.Claim!.ExpiresAt, gateRunning = result.GateRunning, prLinked = false, prErrors = linked.Errors })
            : toJson(new { reported = true, expiresAt = result.Claim!.ExpiresAt, gateRunning = result.GateRunning, prLinked = linked is not null ? true : (bool?)null });
    }

    [McpServerTool(Name = "report_gate_result")]
    [Description(
        "State a test-run gate's result in your own words, when its suite reports to no Bobcat " +
        "monitor and could not be run through `critterstack gate exec` either. ASSERTED, not observed: it is " +
        "recorded and shown as yours, and it decides the gate only where a person allowed asserted results " +
        "on it. The answer says whether it counts. Prefer `critterstack gate exec <plan>/<node> -- <command>`, " +
        "which critterstack observes.")]
    public static async Task<string> ReportGateResult(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("The test-run gate's node id.")] string node,
        [Description("Your agent identity.")] string agent,
        [Description("Whether the gate's suite passed.")] bool passed,
        [Description("What you ran and what it said — shown beside the result.")] string? note = null,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<Gates.GateCommandResult>(
            new Gates.AssertGateResult(plan, node, passed, agent, note), cancellationToken);

        if (!result.Succeeded) return toJson(new { error = result.NotFound ? "no such gate" : "refused", errors = result.Errors });

        return toJson(new
        {
            recorded = result.Appended,
            counts = result.Counts,
            note = result.Counts
                ? "a person allowed asserted results on this gate, so this decides it"
                : "recorded, and it does NOT decide the gate: no person has allowed asserted results on it"
        });
    }

    [McpServerTool(Name = "ask_person")]
    [Description(
        "Ask a question about the node you hold, and wait for the answer: a decision, a trade-off, a missing fact you " +
        "should not guess. Mark who may answer with 'needs': 'agent' when the plan's lead agent may (a technical question, " +
        "a wrong gate step, whether to retry), 'person' when only a person can decide (scope, a trade-off with a cost, " +
        "anything a review guards). Left out, it goes to the plan's lead while one is alive, else a person. " +
        "The question shows on the plan page, and a person's on the 'needs a human' strip; this call parks (no tokens " +
        "spent) for at most about four minutes per call, renewing your claim. Say what you would do if nobody " +
        "answers as 'recommended': the person sees it as the default. Returns 'answered' with the answer and who gave it, or " +
        "'pending' (pending: true, with its questionId) when nobody has answered yet: call ask_person again with that questionId " +
        "to keep waiting, as often as it takes (a person may be away for hours). While it is pending, do not carry on with your " +
        "recommendation unless your question said you would; if you truly cannot wait, report where you stopped with report_node " +
        "and end your run: the question stays open while your claim's lease holds. 'unanswered' only when you asked for a " +
        "shorter timeoutSeconds. One open question at a time. It never changes " +
        "the node's status.")]
    public static async Task<string> AskPerson(
        IMessageBus bus,
        IObservationReader observations,
        CoordinationChangeSignal signal,
        [Description("Plan slug.")] string plan,
        [Description("Node id you hold.")] string node,
        [Description("Your agent identity — must match the claim.")] string agent,
        [Description("The question, with what a person needs to answer it: the options and what each costs.")] string question,
        [Description("Short answers to choose from, when there are some; the person can still answer in words.")] string[]? options = null,
        [Description("Your Claude Code session id ($CLAUDE_CODE_SESSION_ID).")] string? session = null,
        [Description("Seconds you will wait before going without an answer (default 14400). A call still comes back 'pending' after " +
                     "about four minutes when this is longer: call again with the questionId.")] int timeoutSeconds = 14_400,
        [Description("Who may answer: 'agent' (the plan's lead) or 'person'. Left out: the lead while one is alive, else a person.")]
        string? needs = null,
        [Description("What you will do if nobody answers: one of your options, or a sentence. Shown to the person as your default.")]
        string? recommended = null,
        [Description("Keep waiting on a question you already asked (from a 'pending' or 'unanswered' result) instead of asking a new one.")]
        string? questionId = null,
        AskPersonWait? wait = null,
        CancellationToken cancellationToken = default)
    {
        var key = NodeClaim.KeyFor(plan, node);
        var asked = string.IsNullOrWhiteSpace(questionId)
            ? await bus.InvokeAsync<ClaimQuestionResult>(new Claims.AskPerson(key, agent, question, options, session, needs, recommended), cancellationToken)
            : await bus.InvokeAsync<ClaimQuestionResult>(new ResumeQuestionWait(key, questionId.Trim(), agent), cancellationToken);
        if (!asked.Succeeded) return toJson(new { error = "refused", errors = asked.Errors });

        var id = asked.Question!.Id;
        var said = asked.Question.Recommended;
        // ⚠️ One call never parks past the park limit (ask_person_never_outlasts_the_clients_tool_timeout): a client
        // cuts a tool call off at its own timeout (300s is common), and the worker then guessed. Past it the question is pending.
        var started = DateTimeOffset.UtcNow;
        var willing = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 14_400));
        var park = (wait ?? AskPersonWait.Default).Limit;
        var pendingAtLimit = willing > park;
        var deadline = started + (pendingAtLimit ? park : willing);
        var renewed = started;
        while (true)
        {
            // Taken BEFORE the read, so an answer landing between the read and the wait still wakes us.
            var changed = signal.Changed;
            var claim = (await observations.LoadAsync(cancellationToken)).Claims.Find(plan, node);
            var now = claim?.Questions.FirstOrDefault(x => x.Id == id);
            if (now is null) return toJson(new { outcome = "gone", questionId = id, detail = "your claim on the node is gone, and the question with it" });
            if (!now.Open)
            {
                return toJson(new
                {
                    outcome = "answered", questionId = id, answer = now.Answer, by = now.AnsweredBy, at = now.AnsweredAt,
                    byLead = now.AnsweredByLead
                });
            }
            if (DateTimeOffset.UtcNow >= deadline && pendingAtLimit)
            {
                // The agent is coming back for it: its lease is kept, and nothing is recorded, since nobody stopped listening.
                await bus.InvokeAsync<ReportResult>(new Claims.ReportNode(key, agent, null, NodeClaim.DefaultLease, session), cancellationToken);
                return toJson(new
                {
                    outcome = "pending", pending = true, questionId = id, waitedSeconds = (int)(DateTimeOffset.UtcNow - started).TotalSeconds,
                    next = $"nobody has answered yet and the question is still open: call ask_person again with questionId '{id}' to keep waiting. "
                           + "Do not carry on with " + (said is null ? "the option you would recommend" : $"your recommended option ({said})")
                           + " while it is pending unless your question said you would. If you cannot wait, report where you stopped with "
                           + "report_node and end your run: the question stays open while your claim's lease holds."
                });
            }
            if (DateTimeOffset.UtcNow >= deadline)
            {
                // Said on the question, so the card and the chat do not show a parked agent nobody is listening for.
                await bus.InvokeAsync<ClaimQuestionResult>(new NoteQuestionTimeout(key, id, agent), cancellationToken);
                return toJson(new
                {
                    outcome = "unanswered", questionId = id, waitedSeconds = timeoutSeconds,
                    next = $"the question is still open: call ask_person again with questionId '{id}' to keep waiting. Only if you cannot, "
                           + (said is null ? "carry on with the option you would recommend" : $"carry on with your recommended option ({said})")
                           + " and say so in a report_node note"
                });
            }

            // The agent is alive, parked in this call: keeping its lease is honest, and losing it would kill the question.
            if (DateTimeOffset.UtcNow - renewed >= TimeSpan.FromMinutes(5))
            {
                renewed = DateTimeOffset.UtcNow;
                await bus.InvokeAsync<ReportResult>(new Claims.ReportNode(key, agent, null, NodeClaim.DefaultLease, session), cancellationToken);
            }

            var remaining = deadline - DateTimeOffset.UtcNow;
            var tick = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            await CoordinationChangeSignal.WaitAsync(
                changed, tick < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : tick, cancellationToken);
        }
    }

    [McpServerTool(Name = "submit_review")]
    [Description(
        "Record your review of the integration branch, for the review node you hold: one finding per real problem " +
        "(correctness first, then regressions outside the feature, then the security of anything new), each with a title " +
        "and a brief that tells the agent fixing it what to change, plus steps when you know how to prove the fix. A " +
        "finding is a PROPOSAL: a person accepts (it becomes a fix node), edits or rejects each one, and the review is done " +
        "only when they have. Submitting again replaces the findings nobody has decided yet. An empty list is a review " +
        "that found nothing, which a person still signs off. On a red test-run gate you hold, record your diagnosis the same " +
        "way: one finding per cause, each with a cause (product, test, environment, tooling, flaky, lane-clash; product names " +
        "its repository), the repository you suggest, fixKind person for an environment only a person sets up, and evidence.")]
    public static async Task<string> SubmitReview(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("The review node, or red test-run gate, you hold.")] string node,
        [Description("Your agent identity — must match the claim.")] string agent,
        [Description("The findings: [{ title, brief, severity?, steps?: [{ id, title?, run? }], cause?, repository?, fixKind?, " +
                     "evidence?: { failingTests?, step?, framework?, rerun? } }].")] Reviews.ReviewFindingSpec[] findings,
        [Description("A paragraph on what you reviewed and how.")] string? summary = null,
        [Description("Your Claude Code session id ($CLAUDE_CODE_SESSION_ID).")] string? session = null,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<Reviews.ReviewCommandResult>(new Reviews.SubmitReview(plan, node, agent, summary, findings, session), cancellationToken);
        return result.Succeeded
            ? toJson(new { recorded = true, findings = result.Review!.Findings.Where(x => x.Open).Select(x => new { x.Id, x.Title }) })
            : toJson(new { error = "refused", errors = result.Errors });
    }

    [McpServerTool(Name = "declare_node_steps")]
    [Description(
        "Tell critterstack the steps you mean to take on a node you claimed, so the agent view can show " +
        "what is and is not complete. Each step is { id, title, gate?, runTag? }: 'gate' names a " +
        "repository gate the step runs (declare_repository_gate), and 'runTag' names the " +
        "BOBCAT_RUN_TAG of the run that proves it — the one way a step's completion is OBSERVED " +
        "rather than only your word. Replaces the list; a step whose id you keep keeps its state. " +
        "Steps live and die with your claim, and they NEVER change the node's status: finishing is " +
        "still proven by evidence, never by a checklist.")]
    public static async Task<string> DeclareNodeSteps(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("Node id.")] string node,
        [Description("Your agent identity — must match the claim.")] string agent,
        [Description("The steps, in order.")] Claims.ClaimStepSpec[] steps,
        CancellationToken cancellationToken = default)
    {
        return stepsRelay(await bus.InvokeAsync<ClaimStepsResult>(
            new DeclareClaimSteps(NodeClaim.KeyFor(plan, node), agent, steps), cancellationToken));
    }

    [McpServerTool(Name = "report_node_step")]
    [Description(
        "Report where one of your declared steps stands: pending | running | done | failed | " +
        "skipped, with an optional note — and, for a step that ran a repository gate, the exit " +
        "code it returned. Reporting the state a step is already in records nothing. Does not " +
        "renew your lease; report_node does.")]
    public static async Task<string> ReportNodeStep(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("Node id.")] string node,
        [Description("Your agent identity — must match the claim.")] string agent,
        [Description("The step id you declared.")] string step,
        [Description("pending | running | done | failed | skipped")] string state,
        string? note = null,
        [Description("What a gate this step ran returned.")] int? exitCode = null,
        CancellationToken cancellationToken = default)
    {
        return stepsRelay(await bus.InvokeAsync<ClaimStepsResult>(
            new ReportClaimStep(NodeClaim.KeyFor(plan, node), agent, step, state, note, exitCode), cancellationToken));
    }

    private static string stepsRelay(ClaimStepsResult result)
        => result.Succeeded
            ? toJson(new { recorded = result.Appended, steps = result.Claim!.Steps })
            : toJson(new { error = "refused", errors = result.Errors });

    [McpServerTool(Name = "release_node")]
    [Description(
        "Release your claim on a node — done working or handing it back. Status stays " +
        "whatever observation says it is: finishing the work is proven by the issue closing, " +
        "the version appearing, the suite passing — never by this call.")]
    public static async Task<string> ReleaseNode(
        IMessageBus bus,
        [Description("Plan slug.")] string plan,
        [Description("Node id.")] string node,
        [Description("Your agent identity — must match the claim.")] string agent,
        CancellationToken cancellationToken = default)
    {
        var result = await bus.InvokeAsync<ReleaseResult>(
            new Claims.ReleaseNode(NodeClaim.KeyFor(plan, node), agent), cancellationToken);

        return result.Released
            ? toJson(new { released = true, gateRunning = result.GateRunning })
            : error($"no live claim on '{plan}/{node}' held by '{agent}'");
    }

    // ------------------------------------------------------------------------------------------
    // Awaits
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "await_dependencies")]
    [Description(
        "Block until every dependency of a node is done — the token-efficient alternative to " +
        "polling plan_status in a loop. Returns 'ready' with the node's current view, or " +
        "'timeout' with the dependencies still blocking.")]
    public static async Task<string> AwaitDependencies(
        IPlanReader plans,
        IObservationReader observations,
        CoordinationChangeSignal signal,
        [Description("Plan slug.")] string plan,
        [Description("Node id whose dependencies to wait for.")] string node,
        [Description("Seconds to wait before giving up (default 240, under a client's usual tool-call timeout; max 3600). Call again on a timeout.")] int timeoutSeconds = 240,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, 3600));

        while (true)
        {
            // Taken BEFORE the read, so a change landing between the read and the wait still wakes us.
            var changed = signal.Changed;

            var (status, problem) = await statusAndNode(plans, observations, plan, node, cancellationToken);
            if (problem is not null) return problem;

            var all = PlanStatus.ForAll(await plans.LoadAsync(cancellationToken), await observations.LoadAsync(cancellationToken));
            var full = all[plan];
            var doneKeys = all.Values
                .SelectMany(s => s.Nodes.Where(Plans.Landing.Done).Select(n => PlanRefs.Qualify(s.Slug, n.Id)))
                .ToHashSet();
            var blocking = status!.DependsOn.Where(d => !doneKeys.Contains(PlanRefs.Resolve(plan, d))).ToArray();

            if (blocking.Length == 0)
            {
                return toJson(new { outcome = "ready", node = status });
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                return toJson(new
                {
                    outcome = "timeout",
                    waitedSeconds = timeoutSeconds,
                    blockedOn = full.Nodes.Concat(full.Borrowed)
                        .Where(n => blocking.Contains(n.Plan == plan ? n.Id : PlanRefs.Qualify(n.Plan, n.Id)))
                        .ToArray()
                });
            }

            // Wake on the next coordination event, or on the backstop tick — and never past the
            // deadline. The tick is insurance against a stalled subscription, not the mechanism.
            var remaining = deadline - DateTimeOffset.UtcNow;
            var tick = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            await CoordinationChangeSignal.WaitAsync(
                changed, tick < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : tick, cancellationToken);
        }
    }

    [McpServerTool(Name = "await_package_version")]
    [Description(
        "Block until a feed serves a package version >= minVersion — how a downstream agent " +
        "waits out an upstream publish without polling the feed itself. Queries the feed " +
        "directly, so it works for any package, not just ones a plan references.")]
    public static async Task<string> AwaitPackageVersion(
        NuGetFeeds feeds,
        IObservationRecorder recorder,
        CoordinationChangeSignal signal,
        [Description("Feed name from monitor config; 'nuget.org' and 'npmjs.org' are built in.")] string feed,
        [Description("The package id.")] string package,
        [Description("Resolve once any version >= this is observed.")] string minVersion,
        [Description("Seconds to wait before giving up (default 240, under a client's usual tool-call timeout; max 3600). Call again on a timeout.")] int timeoutSeconds = 240,
        CancellationToken cancellationToken = default)
    {
        var target = PackageVersion.TryParse(minVersion);
        if (target is null) return error($"'{minVersion}' is not a parseable package version");

        var resolved = feeds.Resolve(feed);
        if (resolved is null) return error($"feed '{feed}' is not configured (CritterStack:Feeds:{feed})");

        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, 3600));
        string[] lastVersions = [];

        while (true)
        {
            var changed = signal.Changed;

            try
            {
                // A feed answering 304 Not Modified (null) changed nothing: keep what this wait has read.
                if (await resolved.GetVersionsAsync(package, cancellationToken) is { } read)
                {
                    lastVersions = read.ToArray();

                    // The await IS an observation — record it so the dashboard benefits too. The
                    // recorder's change detection makes a quiet feed append nothing.
                    await recorder.RecordAsync(new NuGetObservation(
                        feed, package, lastVersions, null, DateTimeOffset.UtcNow), cancellationToken);
                }

                var satisfying = lastVersions
                    .Select(PackageVersion.TryParse)
                    .Where(x => x is not null && x.CompareTo(target) >= 0)
                    .Select(x => x!)
                    .ToArray();

                if (satisfying.Length > 0)
                {
                    return toJson(new { outcome = "observed", version = satisfying.Max()!.Text, feed, package });
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // A transient feed failure inside an await is just a tick with no news.
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                return toJson(new
                {
                    outcome = "timeout",
                    waitedSeconds = timeoutSeconds,
                    latest = lastVersions
                        .Select(PackageVersion.TryParse)
                        .Where(x => x is not null)
                        .Max()?.Text
                });
            }

            // The feed is external, so this still has to ask it — but a coordination event (the
            // NuGet poller, or another await, recording a newer version) cuts the wait short.
            // Never sleep past the deadline — a 1s timeout should time out in ~1s.
            var remaining = deadline - DateTimeOffset.UtcNow;
            var tick = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            await CoordinationChangeSignal.WaitAsync(
                changed, tick < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : tick, cancellationToken);
        }
    }

    // ------------------------------------------------------------------------------------------

    private static NodeSpec spec(
        string id, string kind, string? title, string? repo, int? issue, int? pr, string? merge,
        string? package, string? feed, string? bump, string? version, string[]? dependsOn,
        string? slice = null, string? pattern = null, string? domain = null, string[]? specs = null,
        string? manifest = null, GateStepSpec[]? steps = null, string? brief = null, string? reverify = null, string[]? uses = null,
        string? branch = null, string? assignee = null,
        string? rehearses = null, string? exclusive = null, string? bumpedBy = null) => new()
    {
        Id = id,
        Kind = kind,
        Title = title,
        Repo = repo,
        Issue = issue,
        Pr = pr,
        Merge = merge,
        Package = package,
        Feed = feed,
        Bump = bump,
        Version = version,
        Rehearses = rehearses,
        BumpedBy = bumpedBy,
        Manifest = manifest,
        Branch = branch,
        Steps = steps?.ToList(),
        Slice = slice,
        Pattern = pattern,
        Domain = domain,
        Specs = specs?.ToList(),
        Brief = brief,
        Reverify = reverify,
        Uses = uses?.ToList(),
        Assignee = assignee,
        Exclusive = exclusive,
        DependsOn = dependsOn?.ToList()
    };

    private const string CheckoutDescription =
        "A checkout of the work (your working directory) to check gate steps against: a `dotnet test` step's project exists, is a test project and targets the framework it names. " +
        "Left out, nothing is checked. Problems come back as warnings, never a refusal.";

    private const string IncludePlanDescription =
        "True to have the whole plan back (every node, the dependency order). Left out, the answer is a short ack: whether " +
        "anything changed, the plan's header and version, and only the nodes this call touched. get_plan or plan_status read the rest.";

    /// <summary>
    /// A planning command's answer (critterstack#75): whether it changed anything, the warnings, the plan's header and
    /// version, and the nodes it touched as their own views, with <paramref name="about"/> (the node the call named)
    /// counted as touched even when nothing changed, so a no-op still shows the node as it stands. A removed node is
    /// listed by id. The whole plan only when the caller asks, since an edit answering with a 70-node plan spent about
    /// 125 KB of the agent's context.
    /// </summary>
    private static string relay(PlanCommandResult result, IReadOnlyList<string>? warnings = null, bool includePlan = false,
        params string[] about)
    {
        if (!result.Succeeded) return toJson(new { error = result.NotFound ? "no such plan" : "refused", errors = result.Errors });

        var plan = result.Plan!;
        var touched = result.Touched.Concat(about).Distinct(StringComparer.Ordinal).ToArray();
        var nodes = touched.Select(id => plan.Nodes.FirstOrDefault(x => x.Id == id)).OfType<PlanNode>().Select(PlanViews.Node).ToArray();
        var removed = touched.Where(id => plan.Nodes.All(x => x.Id != id)).ToArray();

        return toJson(new
        {
            changed = result.EventsAppended > 0,
            eventsRecorded = result.EventsAppended,
            warnings = result.Warnings.Concat(warnings ?? []).ToList() is { Count: > 0 } all ? all : null,
            plan = includePlan ? (object)PlanViews.Detail(plan.ToRegisteredPlan()) : PlanViews.Header(plan),
            nodes,
            removed = removed.Length > 0 ? removed : null
        });
    }

    /// <summary>Common guard: valid plan, known node — returns the node's current status view.</summary>
    private static async Task<(NodeStatusView? Node, string? Problem)> statusAndNode(
        IPlanReader plans, IObservationReader observations, string plan, string node, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        var registered = registry.Find(plan);
        if (registered is null)
            return (null, error($"no plan '{plan}' — list_plans shows what exists"));
        if (!registered.IsValid)
            return (null, toJson(new { error = $"plan '{plan}' has document errors", errors = registered.Errors }));

        var status = PlanStatus.ForAll(registry, await observations.LoadAsync(ct))[plan];
        var view = status.Nodes.FirstOrDefault(x => x.Id == node);
        return view is null
            ? (null, error($"plan '{plan}' has no node '{node}'"))
            : (view, null);
    }

    private static string error(string message) => toJson(new { error = message });
}
