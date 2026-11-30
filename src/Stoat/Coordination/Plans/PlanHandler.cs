using JasperFx.Events;
using Wolverine.Persistence;
using Wolverine.Persistence.EventSourcing;

namespace Stoat.Coordination.Plans;

// Commands — every planning step, one each. PlanRecordId is the stream key, named so that
// [WriteModel] finds the identity on the command by convention ({modelTypeName}Id). `By` is who
// is asking: an agent's name over MCP, a user string over REST, "file:<name>" from the feeder.

/// <summary>Color null = the server assigns one (see <see cref="PlanColors"/>).</summary>
/// <summary>RepoBranches: the branch a repository's pins are read from (stoat#156), keyed by alias or "org/name".</summary>
/// <summary>Model and Skills: what the plan's workers start with (stoat#178); null for none.</summary>
public record CreatePlan(string Slug, string Title, string? Anchor, IReadOnlyDictionary<string, string>? Repos, string By, string? Color = null, string? Branch = null,
    IReadOnlyDictionary<string, string>? RepoBranches = null, string? Model = null, IReadOnlyList<string>? Skills = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>Null members keep their current value.</summary>
/// <summary>Branch null = unchanged, "" = cleared. RepoBranches null = unchanged, {} = cleared (stoat#156).</summary>
/// <summary>Model null = unchanged, "" = cleared; Skills null = unchanged, [] = cleared (stoat#178).</summary>
public record ChangePlanHeader(string Slug, string? Title, string? Anchor, IReadOnlyDictionary<string, string>? Repos, string By, string? Color = null, string? Branch = null,
    IReadOnlyDictionary<string, string>? RepoBranches = null, string? Model = null, IReadOnlyList<string>? Skills = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <param name="FromAgent">Sent by an MCP tool. An agent may author a plan, but never move a node to
/// merge-on-green: that would let it skip the review its own PR waits on (see <see cref="PlanHandler.AgentAutoMerge"/>).</param>
public record AddPlanNode(string Slug, NodeSpec Node, string By, bool FromAgent = false)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>Replaces the node with the given id wholesale.</summary>
public record ChangePlanNode(string Slug, NodeSpec Node, string By, bool FromAgent = false)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

public record RemovePlanNode(string Slug, string NodeId, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>DependsOn is a bare node id in the same plan or a qualified <c>plan/node</c> in another.</summary>
public record LinkPlanNodes(string Slug, string NodeId, string DependsOn, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

public record UnlinkPlanNodes(string Slug, string NodeId, string DependsOn, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

public record BindPlanNode(string Slug, string NodeId, string? Repo, int? Issue, int? PullRequest, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

public record ArchivePlan(string Slug, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>
/// A whole YAML document in. Creates the plan, or DIFFS against the current one and emits only
/// the fine-grained events that make up the difference — importing the same document twice is
/// a no-op, and the stream reads the same whether a plan was built by tools or imported.
/// <para>
/// <paramref name="SeedOnly"/> is the plans directory's shape: <b>the store is the master copy</b>,
/// and a file only ever SEEDS a plan the store has never had. A plan the store knows — edited since,
/// or archived — is left exactly as it is, so a stale file can neither undo an edit made over the API
/// or MCP nor bring back a plan a person archived. Both happened: the seed shape once applied a file's
/// adds and changes (stoat#21 stopped only its removals), and an archive lasted until the next restart,
/// when the plan came back rebuilt from its file with everything authored since lost. Changing a stored
/// plan from a document is an explicit <c>import_plan</c> / <c>PUT</c>, where importing it IS the act.
/// </para>
/// </summary>
public record ImportPlan(string Slug, string Yaml, string By, bool SeedOnly = false, bool FromAgent = false)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);

    /// <summary>The purge tombstone a seed-only import must respect (stoat#96).</summary>
    public string PurgedPlanId => Slug;
}

/// <summary>A person marks a node heavy or exclusive from its card (stoat#236); null leaves that half as it is.</summary>
public record SetNodeMachineUse(string Slug, string NodeId, bool? Heavy, bool? Exclusive, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person sets how an issue or pr node's PR lands: <c>manual-review</c> or <c>merge-on-green</c>.</summary>
public record SetNodeMergePolicy(string Slug, string NodeId, string Merge, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person's go-ahead for the agent loop to claim an issue node (stoat#68).</summary>
public record ApproveNodeForAgents(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person allows a gate to be decided by an agent's asserted result (stoat#98).
/// A person's (the plan's live lead relays it, stoat#244), or the agent the gate is waiting on could allow itself.</summary>
public record AllowGateAssertions(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>Declare the plan's shared resources and their capacities, replacing what it had (stoat#101). <paramref name="Machine"/> names the ones
/// every plan on the machine shares (stoat#191).</summary>
public record DeclarePlanResources(string Slug, IReadOnlyDictionary<string, int> Resources, string By, IReadOnlyList<string>? Machine = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person's note on the plan (<see cref="NodeId"/> null) or a node (stoat#119). A person's, or the lead relaying one (stoat#244).</summary>
public record AddPlanNote(string Slug, string? NodeId, string Text, IReadOnlyList<string>? Links, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person asks for a gate to be verified again (stoat#124). A person's, or the lead relaying one (stoat#244): an agent that could
/// re-arm gates could also keep one from ever settling.</summary>
public record RequestGateReverify(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person accepts a gate's stale pass as it stands (stoat#256), or takes that back. A person's, or the lead relaying one
/// (stoat#244): an agent able to accept a pass on a dirty or outdated tree would unblock its dependents on code nobody verified.</summary>
public record AcceptStaleGatePass(string Slug, string NodeId, string By, bool Accept = true, string? Commit = null, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

public record WithdrawGateAssertions(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>Take a node's go-ahead back.</summary>
public record WithdrawNodeApproval(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>
/// A person's go-ahead for several issue nodes at once (stoat#127, a column's "approve all"). One
/// <see cref="NodeApprovedForAgents"/> per node, all with the same by and at, so withdrawal, the export and
/// clear-on-change keep working per node. All or nothing on what the plan can know (every node exists and takes a
/// go-ahead); a node already approved is skipped.
/// </summary>
public record ApproveNodesForAgents(string Slug, IReadOnlyList<string> NodeIds, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>Take several nodes' go-ahead back at once (stoat#127). A node without one is skipped.</summary>
public record WithdrawNodeApprovals(string Slug, IReadOnlyList<string> NodeIds, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person asks for a node to run next (stoat#131). A person's, or the lead relaying one (stoat#244).</summary>
public record ExpediteNode(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person lets the plan's runners create issues, or stops them (stoat#193). A person's, or the lead relaying one (stoat#244).</summary>
public record SetRealizeIssues(string Slug, bool On, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A runner created the issue for an approved unbound node (stoat#193), and binds it keeping the go-ahead.</summary>
public record RealizeNode(string Slug, string NodeId, int Issue, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person accepts a node's partial work as enough (stoat#200), or sends it back (stoat#229). A person's, or the lead relaying one (stoat#244).</summary>
public record AcceptPartialNode(string Slug, string NodeId, string By, bool Accept = true, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>The runner records the pin-bump PR a consume node's pin rides (stoat#226). Runner only, no MCP tool.</summary>
public record RecordBumpPr(string Slug, string NodeId, string Repo, int Number, string Url, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>
/// A PR attached to an issue node however its body is worded (stoat#265): <c>report_node</c>'s <c>pr</c>, by the worker holding the node, or the
/// runner from what its worker opened. <paramref name="Repo"/> left out is the node's; <paramref name="Url"/> left out is GitHub's.
/// </summary>
public record LinkNodePr(string Slug, string NodeId, int Number, string By, string? Repo = null, string? Url = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person marks a node of theirs done, or takes that back (stoat#199). A person's, or the lead relaying one (stoat#244).</summary>
public record MarkNodeDone(string Slug, string NodeId, string By, bool Done = true, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person sets a plan's agent cap, or clears it with null (stoat#181). A person's, or the lead relaying one (stoat#244).</summary>
public record SetPlanAgentCap(string Slug, int? Cap, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person takes an expedite back (stoat#131).</summary>
public record WithdrawExpedite(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>Record a person's answer to an exited agent's question, handed to the plan runner (stoat#141).</summary>
public record RecordAgentAnswer(string Slug, string NodeId, string Question, string Answer, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A plan runner records the words an agent's attempt ended on (stoat#230), on the agent's behalf.</summary>
public record RaiseNodeQuestion(
    string Slug, string NodeId, string QuestionId, string Text, bool Asked, string Agent, string? Session, string? Worktree, string? Host,
    string? Resume, string Needs)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person, or the plan's live lead (<paramref name="ByLead"/>), answers a node's question (stoat#230). The caller checks the
/// lead is the plan's live one; the handler checks the question is still open and, for the lead, marked for an agent.</summary>
public record AnswerNodeQuestion(string Slug, string NodeId, string QuestionId, string Answer, string By, bool ByLead = false)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>The plan's lead hands a node's question to a person (stoat#230).</summary>
public record EscalateNodeQuestion(string Slug, string NodeId, string QuestionId, string By, string? Reason)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person lets a node's question go (stoat#230); <paramref name="QuestionId"/> null means the node's current one.</summary>
public record DismissNodeQuestion(string Slug, string NodeId, string? QuestionId, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A runner says how it handed an answer to the agent (stoat#230): <c>resumed</c> or <c>prompt</c>, or <c>node-done</c> for one closed undelivered (stoat#258).</summary>
public record DeliverNodeAnswer(string Slug, string NodeId, string QuestionId, string How, string By)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person marks a node for a cloud agent (stoat#140). A person's, or the lead relaying one (stoat#244).</summary>
public record MarkNodeForCloud(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>A person takes a cloud mark back (stoat#140).</summary>
public record WithdrawCloudMark(string Slug, string NodeId, string By, string? RelayedBy = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>
/// An agent session takes the lead of the plan's run (stoat#120), over <c>lead_plan</c>. Refused while another lead's
/// session is alive; a person clears that one from the plan page (<see cref="ClearPlanLead"/>).
/// </summary>
public record TakePlanLead(string Slug, string Session, string Agent)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

/// <summary>The plan has no lead again (stoat#120). With <paramref name="Session"/>, the lead stepping down, refused for any
/// other session; without, a person clearing it from the plan page.</summary>
public record ClearPlanLead(string Slug, string By, string? Session = null, string? Reason = null)
{
    public string PlanRecordId => PlanRecord.KeyFor(Slug);
}

public record PlanCommandResult(PlanRecord? Plan, IReadOnlyList<string> Errors, int EventsAppended, bool NotFound = false)
{
    public bool Succeeded => Errors.Count == 0;

    /// <summary>A <see cref="ImportPlan.SeedOnly"/> import found the plan already stored — active or
    /// archived — and left it as it is, appending nothing. The store is the master copy.</summary>
    public bool AlreadyStored { get; init; }

    /// <summary>A <see cref="ImportPlan.SeedOnly"/> import found the plan purged (stoat#96) and did
    /// not bring it back. The store has no plan, and that is what it should keep having.</summary>
    public bool Purged { get; init; }

    public static PlanCommandResult Refused(params string[] errors) => new(null, errors, 0);

    public static PlanCommandResult NoSuchPlan(string slug)
        => new(null, [$"no plan '{slug}' — list_plans shows what exists"], 0, NotFound: true);
}

/// <summary>
/// The planning decisions, as store-agnostic Wolverine handlers: <c>[WriteModel]</c> hands over
/// the plan's stream under optimistic concurrency, the handler applies the candidate events to
/// a working copy, validates the would-be document with the parser's own rules — and, because
/// dependencies cross plans, validates every qualified reference against the OTHER active plans
/// (it exists; it does not close a cycle) through <see cref="IPlanReader"/> — and appends only
/// if it is valid. So the stream never holds a plan the status derivation cannot read, and an
/// edit is refused with the same messages a bad YAML document would get. The commit is
/// Wolverine's.
/// </summary>
public static class PlanHandler
{
    public static async Task<PlanCommandResult> Handle(
        CreatePlan command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is { Archived: false } existing)
        {
            return PlanCommandResult.Refused($"plan '{existing.Slug}' already exists — change_plan, or import_plan to diff a document into it");
        }

        var errors = new List<string>();
        var repos = command.Repos ?? new Dictionary<string, string>();
        PlanParser.ValidateHeader(command.Slug, command.Anchor, repos, errors);
        var repoBranches = PlanParser.ResolveRepoBranches(command.RepoBranches, repos, errors);
        if (string.IsNullOrWhiteSpace(command.By)) errors.Add("'by' (who is creating the plan) is required");
        if (command.Color is not null && !PlanColors.IsValid(command.Color)) errors.Add($"color '{command.Color}' must look like #rrggbb");
        PlanParser.ValidateBranch(command.Branch, errors);
        if (!string.IsNullOrWhiteSpace(command.Model)) PlanParser.ValidateModel(command.Model, "the plan's model", errors);
        var skills = PlanParser.SkillsFrom(command.Skills, errors);
        if (errors.Count > 0) return new PlanCommandResult(null, errors, 0);

        var title = string.IsNullOrWhiteSpace(command.Title) ? command.Slug : command.Title;
        var color = command.Color ?? await assignColor(command.Slug, plans, ct);
        List<object> events = [new PlanCreated(command.Slug, title, command.Anchor, repos, command.By, now, color,
            string.IsNullOrWhiteSpace(command.Branch) ? null : command.Branch, repoBranches)];
        var model = string.IsNullOrWhiteSpace(command.Model) ? null : command.Model.Trim();
        if (model is not null || skills.Count > 0) events.Add(new PlanWorkersDeclared(model, skills, command.By, now));
        return commit(stream, events);
    }

    public static PlanCommandResult Handle(
        ChangePlanHeader command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var title = command.Title ?? plan.Title;
        var anchor = command.Anchor ?? plan.Anchor;
        var repos = command.Repos is null ? plan.Repos : new Dictionary<string, string>(command.Repos);

        var errors = new List<string>();
        PlanParser.ValidateHeader(plan.Slug, anchor, repos, errors);
        var repoBranches = command.RepoBranches is null ? plan.RepoBranches : PlanParser.ResolveRepoBranches(command.RepoBranches, repos, errors);
        if (command.Color is not null && !PlanColors.IsValid(command.Color)) errors.Add($"color '{command.Color}' must look like #rrggbb");
        PlanParser.ValidateBranch(command.Branch, errors);
        if (!string.IsNullOrEmpty(command.Model)) PlanParser.ValidateModel(command.Model, "the plan's model", errors);
        var skills = command.Skills is null ? (IReadOnlyList<string>)plan.Skills : PlanParser.SkillsFrom(command.Skills, errors);
        if (errors.Count > 0) return new PlanCommandResult(null, errors, 0);

        var colorChanges = command.Color is not null && !string.Equals(command.Color, plan.Color, StringComparison.OrdinalIgnoreCase);
        var branchChanges = command.Branch is not null && (command.Branch.Length == 0 ? null : command.Branch) != plan.Branch;
        var headerChanges = title != plan.Title || anchor != plan.Anchor || !sameRepos(repos, plan.Repos) || !sameRepos(repoBranches, plan.RepoBranches)
                            || colorChanges || branchChanges;

        // What the workers start with (stoat#178): its own event, like the resources, so the header's stays as it was.
        var model = command.Model is null ? plan.Model : command.Model.Trim().Length == 0 ? null : command.Model.Trim();
        var workersChange = model != plan.Model || !skills.SequenceEqual(plan.Skills, StringComparer.Ordinal);

        if (!headerChanges && !workersChange) return new PlanCommandResult(plan, [], 0);

        var events = new List<object>();
        if (headerChanges)
            events.Add(new PlanHeaderChanged(title, anchor, repos, command.By, now, command.Color, branchChanges ? command.Branch : null, repoBranches));
        if (workersChange) events.Add(new PlanWorkersDeclared(model, skills.ToList(), command.By, now));
        return commit(stream, events, plan);
    }

    public static async Task<PlanCommandResult> Handle(
        AddPlanNode command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var errors = new List<string>();
        var node = PlanParser.BuildNode(command.Node, plan.Repos, errors);
        if (node is null || errors.Count > 0) return new PlanCommandResult(null, errors, 0);

        if (plan.Nodes.Any(x => x.Id == node.Id))
        {
            return PlanCommandResult.Refused($"node '{node.Id}' already exists in plan '{plan.Slug}' — change_plan_node to edit it");
        }

        if (command.FromAgent && AgentAutoMerge([node], plan.Nodes) is { } refusal) return PlanCommandResult.Refused(refusal);

        if (command.FromAgent && AgentTakesPersonNode([node], plan.Nodes) is { } refusalPerson) return PlanCommandResult.Refused(refusalPerson);

        return await decide(stream, plan, [new NodeAdded(node, command.By, now)], plans, ct);
    }

    public static async Task<PlanCommandResult> Handle(
        ChangePlanNode command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var errors = new List<string>();
        var node = PlanParser.BuildNode(command.Node, plan.Repos, errors);
        if (node is null || errors.Count > 0) return new PlanCommandResult(null, errors, 0);

        var current = plan.Nodes.FirstOrDefault(x => x.Id == node.Id);
        if (current is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{node.Id}' — add_plan_node to create it");
        if (command.FromAgent && AgentAutoMerge([node], plan.Nodes) is { } refusal) return PlanCommandResult.Refused(refusal);
        if (command.FromAgent && AgentTakesPersonNode([node], plan.Nodes) is { } refusalPerson) return PlanCommandResult.Refused(refusalPerson);
        if (PlanParser.SameNode(current, node)) return new PlanCommandResult(plan, [], 0);

        return await decide(stream, plan, [new NodeChanged(node, command.By, now)], plans, ct);
    }

    public static async Task<PlanCommandResult> Handle(
        RemovePlanNode command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.Nodes.All(x => x.Id != command.NodeId)) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");

        // Explicit over cascading: the dependents are the reason the node mattered, and silently
        // dropping their edges is how a dependency disappears without anyone deciding it should.
        // Dependents in OTHER plans count just the same — a borrowed junction is still a junction.
        var dependents = plan.Nodes.Where(x => x.DependsOn.Contains(command.NodeId)).Select(x => x.Id).ToList();
        var qualified = PlanRefs.Qualify(plan.Slug, command.NodeId);
        foreach (var other in (await plans.LoadAsync(ct)).All().Where(x => x.IsValid && x.Slug != plan.Slug))
        {
            dependents.AddRange(other.Document!.Nodes
                .Where(x => x.DependsOn.Contains(qualified))
                .Select(x => PlanRefs.Qualify(other.Slug, x.Id)));
        }

        if (dependents.Count > 0)
        {
            return PlanCommandResult.Refused(
                $"node '{command.NodeId}' is depended on by {string.Join(", ", dependents)} — unlink_plan_nodes first");
        }

        return await decide(stream, plan, [new NodeRemoved(command.NodeId, command.By, now)], plans, ct);
    }

    public static async Task<PlanCommandResult> Handle(
        LinkPlanNodes command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!PlanRefs.IsQualified(command.DependsOn) && plan.Nodes.All(x => x.Id != command.DependsOn))
            return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.DependsOn}' — for a node in another plan, say plan/node");
        if (node.DependsOn.Contains(command.DependsOn)) return new PlanCommandResult(plan, [], 0);

        return await decide(stream, plan, [new DependencyAdded(command.NodeId, command.DependsOn, command.By, now)], plans, ct);
    }

    public static async Task<PlanCommandResult> Handle(
        UnlinkPlanNodes command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!node.DependsOn.Contains(command.DependsOn)) return new PlanCommandResult(plan, [], 0);

        return await decide(stream, plan, [new DependencyRemoved(command.NodeId, command.DependsOn, command.By, now)], plans, ct);
    }

    public static async Task<PlanCommandResult> Handle(
        BindPlanNode command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (node.Kind is not (PlanNodeKind.Issue or PlanNodeKind.PullRequest))
        {
            return PlanCommandResult.Refused($"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only issue and pr nodes bind to GitHub");
        }

        // Re-run the node through the parser's rules with the binding applied, so a pr number on
        // an issue node (or the reverse) is refused with the same message the YAML path gives.
        var spec = PlanParser.ToSpec(node);
        spec.Repo = command.Repo ?? spec.Repo;
        if (node.Kind == PlanNodeKind.Issue) spec.Issue = command.Issue ?? spec.Issue;
        else spec.Pr = command.PullRequest ?? spec.Pr;
        if (node.Kind == PlanNodeKind.Issue && command.PullRequest is not null) spec.Pr = command.PullRequest;
        if (node.Kind == PlanNodeKind.PullRequest && command.Issue is not null) spec.Issue = command.Issue;

        var errors = new List<string>();
        var bound = PlanParser.BuildNode(spec, plan.Repos, errors);
        if (bound is null || errors.Count > 0) return new PlanCommandResult(null, errors, 0);
        if (bound.Repo is null) return PlanCommandResult.Refused($"node '{node.Id}' needs a repo to bind to");
        if (bound.Issue is null && bound.PullRequest is null) return PlanCommandResult.Refused($"binding node '{node.Id}' needs an issue or pr number");
        if (PlanParser.SameNode(node, bound)) return new PlanCommandResult(plan, [], 0);

        return await decide(stream, plan, [new NodeBound(node.Id, bound.Repo, bound.Issue, bound.PullRequest, command.By, now)], plans, ct);
    }

    /// <summary>
    /// Only issue nodes take a go-ahead: a slice's work is bounded by the specs bound to it, so its
    /// done is already defined; an issue's is not, which is what the checkpoint is for (stoat#68).
    /// </summary>
    /// <summary>
    /// The one thing plan authoring over MCP may not do: move a node TO merge-on-green. That policy lets
    /// the runner merge a PR with no person looking, so an agent that could set it could skip the review
    /// its own work waits on, which is the go-ahead's rule again. A node a person already set stays
    /// settable as it is (an agent editing its title keeps it), and back to manual review is always
    /// allowed, being the safe direction. Null when nothing is refused.
    /// </summary>
    public static string? AgentTakesPersonNode(IEnumerable<PlanNode> incoming, IReadOnlyList<PlanNode> current)
    {
        var freed = incoming
            .Where(node => !PersonNode.Is(node) && current.FirstOrDefault(x => x.Id == node.Id) is { } was && PersonNode.Is(was))
            .Select(node => node.Id)
            .ToList();
        return freed.Count == 0 ? null : $"{string.Join(", ", freed)} {(freed.Count == 1 ? "is" : "are")} a person's: an agent cannot take that off";
    }

    public static string? AgentAutoMerge(IEnumerable<PlanNode> incoming, IReadOnlyList<PlanNode> current)
    {
        var raised = incoming
            .Where(node => node.Merge == MergePolicy.MergeOnGreen
                           && current.FirstOrDefault(x => x.Id == node.Id)?.Merge != MergePolicy.MergeOnGreen)
            .Select(node => node.Id)
            .ToList();

        return raised.Count == 0
            ? null
            : $"only a person can set merge-on-green ({string.Join(", ", raised.Select(x => $"'{x}'"))}): it lets the runner merge a PR with no review, " +
              "so an agent cannot turn it on — leave merge as manual-review and a person can switch it from the node's pill on the plan page";
    }

    /// <summary>
    /// How a node's PR lands. Issue and pr nodes open PRs, and a consume rides the runner's pin-bump PR (stoat#226). Setting the policy a node already has
    /// appends nothing; an unset policy is manual review, so setting that on an unset node is no news.
    /// </summary>
    public static PlanCommandResult Handle(
        SetNodeMergePolicy command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        // A consume's policy is its pin-bump PR's (stoat#226).
        if (node.Kind is not (PlanNodeKind.Issue or PlanNodeKind.PullRequest or PlanNodeKind.Consume))
        {
            return PlanCommandResult.Refused(
                $"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only issue, pr and consume nodes have a merge policy");
        }

        if (!PlanWire.TryMerge(command.Merge, out var merge))
        {
            return PlanCommandResult.Refused($"merge '{command.Merge}' is not one of {PlanWire.MergeNames}");
        }

        if ((node.Merge ?? MergePolicy.ManualReview) == merge) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new NodeMergePolicyChanged(node.Id, merge, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>
    /// Heavy (stoat#191) and exclusive (stoat#221) from the card (stoat#236), on the nodes the runner launches, as the parser allows them. Keeps
    /// the go-ahead and the asserted grant a replace would clear, and appends nothing when the node already stands that way.
    /// </summary>
    public static PlanCommandResult Handle(
        SetNodeMachineUse command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!Expedite.Takes(node.Kind))
        {
            return PlanCommandResult.Refused(
                $"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only the nodes the plan runner launches (issue, slice, test-run-gate, review) can be heavy or exclusive");
        }

        // In the parser's order, so the export of a toggled card imports back as no change.
        var uses = (command.Heavy switch
        {
            true => node.Uses.Append(Claims.MachineResources.Heavy),
            false => node.Uses.Where(x => x != Claims.MachineResources.Heavy),
            _ => node.Uses
        }).Distinct().Order(StringComparer.Ordinal).ToList();
        var exclusive = command.Exclusive switch { true => ExclusiveScope.Machine, false => null, _ => node.Exclusive };

        if (uses.SequenceEqual(node.Uses) && exclusive == node.Exclusive) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new NodeMachineUseChanged(node.Id, uses, exclusive, command.By, now, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        ApproveNodeForAgents command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!GoAhead.Takes(node.Kind)) return PlanCommandResult.Refused(GoAhead.Refusal(node));

        if (plan.Approvals.ContainsKey(node.Id)) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new NodeApprovedForAgents(node.Id, command.By, now, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        ApproveNodesForAgents command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (command.NodeIds is not { Count: > 0 }) return PlanCommandResult.Refused("name at least one node to approve");

        var errors = new List<string>();
        var events = new List<object>();
        foreach (var id in command.NodeIds.Distinct(StringComparer.Ordinal))
        {
            var node = plan.Nodes.FirstOrDefault(x => x.Id == id);
            if (node is null) errors.Add($"plan '{plan.Slug}' has no node '{id}'");
            else if (!GoAhead.Takes(node.Kind)) errors.Add(GoAhead.Refusal(node));
            else if (!plan.Approvals.ContainsKey(id)) events.Add(new NodeApprovedForAgents(id, command.By, now, command.RelayedBy));
        }

        if (errors.Count > 0) return new PlanCommandResult(null, errors, 0);
        return events.Count == 0 ? new PlanCommandResult(plan, [], 0) : commit(stream, events, plan);
    }

    public static PlanCommandResult Handle(
        WithdrawNodeApprovals command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var events = (command.NodeIds ?? []).Distinct(StringComparer.Ordinal)
            .Where(plan.Approvals.ContainsKey)
            .Select(id => (object)new NodeApprovalWithdrawn(id, command.By, now, command.RelayedBy))
            .ToList();

        return events.Count == 0 ? new PlanCommandResult(plan, [], 0) : commit(stream, events, plan);
    }

    public static PlanCommandResult Handle(
        SetRealizeIssues command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        if (plan.RealizeIssues == command.On) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new PlanRealizeIssuesSet(command.On, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>A bind that keeps the go-ahead, which is why it is refused for everything but what it is for: a plan a person opted in, and an
    /// unbound issue node that person already approved. A plain bind clears a go-ahead, because a different issue is different work.</summary>
    public static PlanCommandResult Handle(
        RealizeNode command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!plan.RealizeIssues) return PlanCommandResult.Refused($"plan '{plan.Slug}' does not let its runners create issues: a person turns that on");
        if (node.Kind != PlanNodeKind.Issue || node.Repo is null || node.Issue is not null) return PlanCommandResult.Refused($"node '{node.Id}' is not an unbound issue node");
        if (!plan.Approvals.ContainsKey(node.Id)) return PlanCommandResult.Refused($"node '{node.Id}' has no go-ahead");

        return commit(stream, [new NodeBound(node.Id, node.Repo, command.Issue, node.PullRequest, command.By, now, Realized: true)], plan);
    }

    public static PlanCommandResult Handle(
        AcceptPartialNode command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.Nodes.All(x => x.Id != command.NodeId)) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");

        if (!command.Accept)
        {
            return plan.PartialAccepted.ContainsKey(command.NodeId)
                ? commit(stream, [new NodePartialAcceptWithdrawn(command.NodeId, command.By, now, command.RelayedBy)], plan)
                : new PlanCommandResult(plan, [], 0);
        }

        return commit(stream, [new NodePartialAccepted(command.NodeId, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>
    /// The pin-bump PR a consume node rides (stoat#226). The same PR again appends nothing, so the runner records it on every look; a newer one
    /// (a new title after a person closed the last) replaces it.
    /// </summary>
    public static PlanCommandResult Handle(
        RecordBumpPr command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (node.Kind != PlanNodeKind.Consume) return PlanCommandResult.Refused($"node '{node.Id}' is not a consume node: only a pin rides a pin-bump PR");
        if (command.Number <= 0) return PlanCommandResult.Refused($"'{command.Number}' is not a pull request number");

        if (plan.BumpPrs.GetValueOrDefault(node.Id) is { } known
            && known.Number == command.Number && string.Equals(known.Repo, command.Repo, StringComparison.OrdinalIgnoreCase))
            return new PlanCommandResult(plan, [], 0);

        return commit(stream, [new NodeBumpPrRecorded(node.Id, command.Repo, command.Number, command.Url, command.By, now)], plan);
    }

    /// <summary>
    /// A PR linked to an issue node (stoat#265). Only in the node's own repository, since that is where the sweep looks and where its merge
    /// policy acts; the same PR again appends nothing, so a worker and the runner may both say it.
    /// </summary>
    public static PlanCommandResult Handle(
        LinkNodePr command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (node.Kind != PlanNodeKind.Issue)
            return PlanCommandResult.Refused($"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node: only an issue node takes a linked PR");
        if (node.Repo is not { } repo || node.Issue is null)
            return PlanCommandResult.Refused($"node '{node.Id}' is bound to no issue yet: bind it before linking a PR");
        if (command.Number <= 0) return PlanCommandResult.Refused($"'{command.Number}' is not a pull request number");
        if (command.Repo is { Length: > 0 } named && !string.Equals(named, repo, StringComparison.OrdinalIgnoreCase))
            return PlanCommandResult.Refused($"#{command.Number} is in {named}, and '{node.Id}' is {repo}'s: a linked PR is in the node's repository");
        if (command.Number == node.Issue)
            return PlanCommandResult.Refused($"#{command.Number} is the node's own issue, not a pull request");

        if (plan.LinkedPrs.GetValueOrDefault(node.Id)?.Any(x => x.Number == command.Number) == true) return new PlanCommandResult(plan, [], 0);

        var url = command.Url is { Length: > 0 } given ? given : $"https://github.com/{repo}/pull/{command.Number}";
        return commit(stream, [new NodePrLinked(node.Id, repo, command.Number, url, command.By, now)], plan);
    }

    public static PlanCommandResult Handle(
        MarkNodeDone command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!PersonNode.Is(node)) return PlanCommandResult.Refused(PersonNode.MarkRefusal);

        if (plan.MarkedDone.ContainsKey(node.Id) == command.Done) return new PlanCommandResult(plan, [], 0);
        return commit(stream, command.Done
            ? [new NodeMarkedDone(node.Id, command.By, now, command.RelayedBy)]
            : [new NodeMarkedDoneWithdrawn(node.Id, command.By, now, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        SetPlanAgentCap command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (command.Cap is < 1) return PlanCommandResult.Refused("a plan's agent cap is at least 1; clear it to have none");

        if (plan.AgentCap == command.Cap) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new PlanAgentCapSet(command.Cap, command.By, now, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        ExpediteNode command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!Expedite.Takes(node.Kind)) return PlanCommandResult.Refused(Expedite.Refusal(node));

        if (plan.Expedited.ContainsKey(node.Id)) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new NodeExpedited(node.Id, command.By, now, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        WithdrawExpedite command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (!plan.Expedited.ContainsKey(command.NodeId)) return new PlanCommandResult(plan, [], 0);

        return commit(stream, [new NodeExpediteWithdrawn(command.NodeId, command.By, now, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        RecordAgentAnswer command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.Nodes.All(x => x.Id != command.NodeId)) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (string.IsNullOrWhiteSpace(command.Answer)) return PlanCommandResult.Refused("an answer needs some text");

        return commit(stream, [new AgentAnswerRelayed(command.NodeId, command.Question, command.Answer.Trim(), command.By, now)], plan);
    }

    public static PlanCommandResult Handle(
        RaiseNodeQuestion command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.Nodes.All(x => x.Id != command.NodeId)) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (string.IsNullOrWhiteSpace(command.Text)) return PlanCommandResult.Refused("a question needs some text");
        if (!Claims.QuestionNeeds.All.Contains(command.Needs)) return PlanCommandResult.Refused($"needs must be one of {string.Join(", ", Claims.QuestionNeeds.All)}");

        // The node's next question replaces its last: the newest attempt's words are the ones a person needs.
        return commit(stream, [new NodeQuestionRaised(command.NodeId, command.QuestionId, command.Text.Trim(), command.Asked, command.Agent,
            command.Session, command.Worktree, command.Host, command.Resume, command.Needs, now)], plan);
    }

    public static PlanCommandResult Handle(
        AnswerNodeQuestion command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (string.IsNullOrWhiteSpace(command.Answer)) return PlanCommandResult.Refused("an answer needs some text");
        if (openQuestion(plan, command.NodeId, command.QuestionId) is not { } question)
            return PlanCommandResult.Refused($"no open question '{command.QuestionId}' on '{plan.Slug}/{command.NodeId}' — it was answered, dismissed or replaced");

        // ⚠️ The lead answers only what is marked for an agent: a person's question is a person's (stoat#120).
        if (command.ByLead && question.Needs != Claims.QuestionNeeds.Agent)
            return PlanCommandResult.Refused($"the question on '{plan.Slug}/{command.NodeId}' is marked for a person: only a person answers it, from the plan page");

        return commit(stream, [new NodeQuestionAnswered(command.NodeId, question.Id, command.Answer.Trim(), command.By, command.ByLead, now)], plan);
    }

    public static PlanCommandResult Handle(
        EscalateNodeQuestion command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (openQuestion(plan, command.NodeId, command.QuestionId) is not { } question)
            return PlanCommandResult.Refused($"no open question '{command.QuestionId}' on '{plan.Slug}/{command.NodeId}'");
        if (question.Needs == Claims.QuestionNeeds.Person) return new PlanCommandResult(plan, [], 0);

        return commit(stream, [new NodeQuestionEscalated(command.NodeId, question.Id, command.By, command.Reason, now)], plan);
    }

    public static PlanCommandResult Handle(
        DismissNodeQuestion command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.Questions.GetValueOrDefault(command.NodeId) is not { Closed: false } question
            || (command.QuestionId is { } id && question.Id != id))
            return new PlanCommandResult(plan, [], 0);

        return commit(stream, [new NodeQuestionDismissed(command.NodeId, question.Id, command.By, now)], plan);
    }

    public static PlanCommandResult Handle(
        DeliverNodeAnswer command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.Questions.GetValueOrDefault(command.NodeId) is not { AwaitingDelivery: true } question || question.Id != command.QuestionId)
            return new PlanCommandResult(plan, [], 0);

        return commit(stream, [new NodeAnswerDelivered(command.NodeId, question.Id, command.How, command.By, now)], plan);
    }

    private static NodeQuestion? openQuestion(PlanRecord plan, string nodeId, string questionId)
        => plan.Questions.GetValueOrDefault(nodeId) is { Open: true } question && question.Id == questionId ? question : null;

    public static PlanCommandResult Handle(
        MarkNodeForCloud command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (!CloudAgent.Takes(node.Kind)) return PlanCommandResult.Refused(CloudAgent.Refusal(node));

        if (plan.CloudMarks.ContainsKey(node.Id)) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new NodeMarkedForCloud(node.Id, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>Takes back a person's mark only. A node whose plan declares <c>agent: cloud</c> stays marked: that is
    /// changed by editing the node, and saying so beats a silent no-op.</summary>
    public static PlanCommandResult Handle(
        WithdrawCloudMark command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (!plan.CloudMarks.ContainsKey(command.NodeId))
        {
            return plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId) is { Agent: AgentPlacement.Cloud }
                ? PlanCommandResult.Refused($"the plan itself declares 'agent: cloud' on '{command.NodeId}' — edit the node to run it locally")
                : new PlanCommandResult(plan, [], 0);
        }

        return commit(stream, [new NodeCloudMarkWithdrawn(command.NodeId, command.By, now, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        WithdrawNodeApproval command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (!plan.Approvals.ContainsKey(command.NodeId)) return new PlanCommandResult(plan, [], 0);

        return commit(stream, [new NodeApprovalWithdrawn(command.NodeId, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>Only a test-run gate takes it: it is the one kind whose done can come from a run Stoat
    /// cannot see, so it is the one kind where an agent's word is ever worth hearing (stoat#98).</summary>
    public static PlanCommandResult Handle(
        AllowGateAssertions command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (node.Kind != PlanNodeKind.TestRunGate)
        {
            return PlanCommandResult.Refused(
                $"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only a test-run gate can be decided by an asserted result");
        }

        if (plan.AssertionsAllowed.ContainsKey(node.Id)) return new PlanCommandResult(plan, [], 0);
        return commit(stream, [new GateAssertionsAllowed(node.Id, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>The map replaced whole (stoat#101). A resource some node still uses cannot go: the shared validation
    /// refuses a plan whose nodes use what it does not declare.</summary>
    public static async Task<PlanCommandResult> Handle(
        DeclarePlanResources command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var errors = new List<string>();
        var resources = PlanParser.ResourcesFrom(command.Resources.ToDictionary(x => x.Key, x => (ResourceSpec?)new ResourceSpec { Capacity = x.Value }), errors);
        foreach (var name in (command.Machine ?? []).Where(x => !resources.ContainsKey(x)))
            errors.Add($"'{name}' is named as a machine resource but not declared with a capacity");
        var machine = machineScoped(command.Machine ?? []);
        if (string.IsNullOrWhiteSpace(command.By)) errors.Add("'by' (who is declaring) is required");
        if (errors.Count > 0) return new PlanCommandResult(null, errors, 0);
        if (sameResources(resources, plan.Resources) && machine.SequenceEqual(machineScoped(plan.MachineResources))) return new PlanCommandResult(plan, [], 0);

        return await decide(stream, plan, [new PlanResourcesDeclared(resources, command.By, now, machine.Count > 0 ? machine : null)], plans, ct);
    }

    /// <summary>A note is appended as said, every time: two people saying the same thing is two facts (stoat#119).</summary>
    public static PlanCommandResult Handle(
        AddPlanNote command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (command.NodeId is { } id && plan.Nodes.All(x => x.Id != id))
            return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{id}'");
        if (string.IsNullOrWhiteSpace(command.Text)) return PlanCommandResult.Refused("a note needs some text");
        if (string.IsNullOrWhiteSpace(command.By)) return PlanCommandResult.Refused("'by' (who is saying it) is required");

        var links = (command.Links ?? []).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (links.FirstOrDefault(x => !Uri.TryCreate(x, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) is { } bad)
            return PlanCommandResult.Refused($"'{bad}' is not an http(s) link");

        return commit(stream, [new PlanNoteAdded(command.NodeId, command.Text.Trim(), links.Count > 0 ? links : null, command.By.Trim(), now, command.RelayedBy)], plan);
    }

    /// <summary>Every request is its own (stoat#124): it moves the line a pass must come after, so a second press after a
    /// re-run asks again rather than being a no-op.</summary>
    public static PlanCommandResult Handle(
        RequestGateReverify command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (node.Kind != PlanNodeKind.TestRunGate)
            return PlanCommandResult.Refused($"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only a test-run gate is verified again");

        return commit(stream, [new GateReverifyRequested(node.Id, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>Every acceptance is its own: it moves the line a stale pass must be from before to count, like a re-verify request.</summary>
    public static PlanCommandResult Handle(
        AcceptStaleGatePass command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);

        var node = plan.Nodes.FirstOrDefault(x => x.Id == command.NodeId);
        if (node is null) return PlanCommandResult.Refused($"plan '{plan.Slug}' has no node '{command.NodeId}'");
        if (node.Kind != PlanNodeKind.TestRunGate)
            return PlanCommandResult.Refused($"node '{node.Id}' is a {PlanWire.ToWire(node.Kind)} node — only a test-run gate's pass is accepted as it stands");
        if (string.IsNullOrWhiteSpace(command.By)) return PlanCommandResult.Refused("'by' (who is accepting it) is required");

        if (!command.Accept)
        {
            return plan.StalePassAccepted.ContainsKey(node.Id)
                ? commit(stream, [new GateStalePassAcceptWithdrawn(node.Id, command.By, now, command.RelayedBy)], plan)
                : new PlanCommandResult(plan, [], 0);
        }

        return commit(stream, [new GateStalePassAccepted(node.Id, command.By, now, command.Commit, command.RelayedBy)], plan);
    }

    public static PlanCommandResult Handle(
        WithdrawGateAssertions command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (!plan.AssertionsAllowed.ContainsKey(command.NodeId)) return new PlanCommandResult(plan, [], 0);

        return commit(stream, [new GateAssertionsWithdrawn(command.NodeId, command.By, now, command.RelayedBy)], plan);
    }

    /// <summary>Taking it again from the same session records nothing. A gone lead is replaced without asking anyone: the
    /// probe says nobody is there to ask.</summary>
    public static async Task<PlanCommandResult> Handle(
        TakePlanLead command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        Observations.IObservationReader observations, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (string.IsNullOrWhiteSpace(command.Session))
            return PlanCommandResult.Refused("a lead needs its session id ($CLAUDE_CODE_SESSION_ID): whether it is alive is read from it");
        if (string.IsNullOrWhiteSpace(command.Agent)) return PlanCommandResult.Refused("'agent' (who is leading) is required");

        if (plan.Lead is { } lead)
        {
            if (lead.Session == command.Session.Trim()) return new PlanCommandResult(plan, [], 0);
            if (Leads.QuestionRouting.IsLive(lead, (await observations.LoadAsync(ct)).Sessions))
            {
                return PlanCommandResult.Refused(
                    $"plan '{plan.Slug}' is led by {lead.Agent} (session {lead.Session}), which is alive — a person can clear it from the plan page");
            }
        }

        return commit(stream, [new PlanLeadTaken(command.Session.Trim(), command.Agent.Trim(), now)], plan);
    }

    public static PlanCommandResult Handle(
        ClearPlanLead command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        if (plan.Lead is null) return new PlanCommandResult(plan, [], 0);
        if (command.Session is { } session && session != plan.Lead.Session)
            return PlanCommandResult.Refused($"plan '{plan.Slug}' is led by {plan.Lead.Agent} (session {plan.Lead.Session}) — only the lead steps down");
        if (string.IsNullOrWhiteSpace(command.By)) return PlanCommandResult.Refused("'by' (who is clearing it) is required");

        return commit(stream, [new PlanLeadCleared(string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim(), command.By.Trim(), now)], plan);
    }

    public static PlanCommandResult Handle(
        ArchivePlan command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } plan) return PlanCommandResult.NoSuchPlan(command.Slug);
        return commit(stream, [new PlanArchived(command.By, now)], plan);
    }

    public static async Task<PlanCommandResult> Handle(
        ImportPlan command, [WriteModel(Required = false)] IEventStream<PlanRecord> stream,
        [Entity(Required = false)] PurgedPlan? purged,
        IPlanReader plans, DateTimeOffset now, CancellationToken ct)
    {
        var parsed = PlanParser.Parse(command.Yaml);
        if (!parsed.Succeeded) return new PlanCommandResult(null, parsed.Errors, 0);

        var document = parsed.Document!;
        if (document.Plan != command.Slug)
        {
            return PlanCommandResult.Refused($"the document declares plan '{document.Plan}' but was imported as '{command.Slug}'");
        }

        var plan = stream.Aggregate;
        var events = new List<object>();

        // An archived plan comes back as a new one, so its old nodes vouch for nothing.
        if (command.FromAgent && AgentAutoMerge(document.Nodes, plan is { Archived: false } ? plan.Nodes : []) is { } refusal)
        {
            return PlanCommandResult.Refused(refusal);
        }

        if (command.FromAgent && AgentTakesPersonNode(document.Nodes, plan is { Archived: false } ? plan.Nodes : []) is { } taken)
        {
            return PlanCommandResult.Refused(taken);
        }

        // The store is the master copy: a file seeds only a plan it has never had.
        if (plan is not null && command.SeedOnly)
        {
            return new PlanCommandResult(plan, [], 0) { AlreadyStored = true };
        }

        // ...and "never had" does not include "had, and a person purged" (stoat#96).
        if (plan is null && purged is not null && command.SeedOnly)
        {
            return new PlanCommandResult(null, [], 0) { Purged = true };
        }

        if (plan is null || plan.Archived)
        {
            // The author's declared colour wins outright, exactly as create_plan honours its
            // color argument; the server only assigns when the document says nothing (stoat#20 —
            // the old path assigned unconditionally and silently rewrote a declared colour).
            var color = document.DeclaredColor ?? await assignColor(document.Plan, plans, ct);
            events.Add(new PlanCreated(document.Plan, document.Title, document.Anchor, document.Repos, command.By, now, color, document.Branch,
                document.RepoBranches));
            if (document.Resources.Count > 0)
                events.Add(new PlanResourcesDeclared(document.Resources, command.By, now, machineScoped(document.MachineResources) is { Count: > 0 } machine ? machine : null));
            if (document.Model is not null || document.Skills.Count > 0) events.Add(new PlanWorkersDeclared(document.Model, document.Skills, command.By, now));
            events.AddRange(document.Nodes.Select(node => new NodeAdded(node, command.By, now)));
            return await decide(stream, new PlanRecord(), events, plans, ct);
        }

        // The diff: header, then nodes removed / changed / added. A DECLARED colour is the
        // author's word and diffs like the title; an undeclared one is only the parser's
        // fallback pick and never overrides the stored colour (stoat#20).
        var colorChanges = document.DeclaredColor is not null
                           && !string.Equals(document.DeclaredColor, plan.Color, StringComparison.OrdinalIgnoreCase);
        // A document IS the plan's word on its branch: absent means none, so importing one without a
        // branch clears it (stoat#100), where an absent colour is only the parser's fallback pick.
        var branchChanges = document.Branch != plan.Branch;
        // The repos' pin branches diff like the aliases (stoat#156): the document's word, absent means none.
        if (document.Title != plan.Title || document.Anchor != plan.Anchor || !sameRepos(document.Repos, plan.Repos)
            || !sameRepos(document.RepoBranches, plan.RepoBranches) || colorChanges || branchChanges)
        {
            events.Add(new PlanHeaderChanged(
                document.Title, document.Anchor, document.Repos, command.By, now,
                colorChanges ? document.DeclaredColor : null,
                branchChanges ? document.Branch ?? "" : null,
                document.RepoBranches));
        }

        // A document is the plan's word on its resources, like its branch: absent means none (stoat#101).
        var machineInDocument = machineScoped(document.MachineResources);
        if (!sameResources(document.Resources, plan.Resources) || !machineInDocument.SequenceEqual(machineScoped(plan.MachineResources)))
            events.Add(new PlanResourcesDeclared(document.Resources, command.By, now, machineInDocument.Count > 0 ? machineInDocument : null));

        // ...and on what its workers start with (stoat#178): absent means the defaults.
        if (document.Model != plan.Model || !document.Skills.SequenceEqual(plan.Skills, StringComparer.Ordinal))
            events.Add(new PlanWorkersDeclared(document.Model, document.Skills, command.By, now));

        var incoming = document.Nodes.ToDictionary(x => x.Id);
        foreach (var current in plan.Nodes)
        {
            if (!incoming.ContainsKey(current.Id)) events.Add(new NodeRemoved(current.Id, command.By, now));
        }

        foreach (var node in document.Nodes)
        {
            var current = plan.Nodes.FirstOrDefault(x => x.Id == node.Id);
            if (current is null) events.Add(new NodeAdded(node, command.By, now));
            else if (!PlanParser.SameNode(current, node)) events.Add(new NodeChanged(node, command.By, now));
        }

        return events.Count == 0
            ? new PlanCommandResult(plan, [], 0)
            : await decide(stream, plan, events, plans, ct);
    }

    /// <summary>
    /// Apply the candidate events to a working copy; append only if the result is a plan the
    /// derivation can read — in-plan rules from the parser, cross-plan references checked
    /// against the other active plans. The refusal messages are the parser's own.
    /// </summary>
    /// <summary>Validate the plan with <paramref name="events"/> applied and append them, or refuse: what every structural edit goes through.</summary>
    internal static Task<PlanCommandResult> Decide(
        IEventStream<PlanRecord> stream, PlanRecord plan, List<object> events, IPlanReader plans, CancellationToken ct)
        => decide(stream, plan, events, plans, ct);

    private static async Task<PlanCommandResult> decide(
        IEventStream<PlanRecord> stream, PlanRecord plan, List<object> events, IPlanReader plans, CancellationToken ct)
    {
        var candidate = plan.Clone();
        foreach (var e in events) apply(candidate, e);

        var errors = new List<string>();
        PlanParser.ValidateEdges(candidate.Nodes, errors);
        foreach (var node in candidate.Nodes) PlanParser.ValidateUses(node, candidate.Resources, errors);
        if (errors.Count == 0) PlanParser.SortByDependencies(candidate.Nodes, errors);
        if (errors.Count == 0 && candidate.Nodes.Any(n => n.DependsOn.Any(PlanRefs.IsQualified)))
        {
            validateCrossPlan(candidate, (await plans.LoadAsync(ct)).All(), errors);
        }
        if (errors.Count > 0) return new PlanCommandResult(null, errors, 0);

        stream.AppendMany(events);
        return new PlanCommandResult(candidate, [], events.Count);
    }

    /// <summary>Every qualified reference names a node in another ACTIVE plan, and the global
    /// graph with this candidate in place has no cycle.</summary>
    private static void validateCrossPlan(PlanRecord candidate, IReadOnlyList<RegisteredPlan> others, List<string> errors)
    {
        var graph = new Dictionary<string, string[]>();
        foreach (var other in others.Where(x => x.IsValid && x.Slug != candidate.Slug))
        {
            foreach (var n in other.Document!.Nodes)
            {
                graph[PlanRefs.Qualify(other.Slug, n.Id)] = n.DependsOn.Select(d => PlanRefs.Resolve(other.Slug, d)).ToArray();
            }
        }

        foreach (var n in candidate.Nodes)
        {
            graph[PlanRefs.Qualify(candidate.Slug, n.Id)] = n.DependsOn.Select(d => PlanRefs.Resolve(candidate.Slug, d)).ToArray();
        }

        foreach (var n in candidate.Nodes)
        {
            foreach (var dep in n.DependsOn.Where(PlanRefs.IsQualified))
            {
                var (plan, node) = PlanRefs.Split(dep);
                if (plan == candidate.Slug)
                    errors.Add($"node '{n.Id}': '{dep}' is in this plan — say '{node}'");
                else if (!graph.ContainsKey(dep))
                    errors.Add($"node '{n.Id}' depends on '{dep}', which is not a node in an active plan");
            }
        }

        if (errors.Count > 0) return;

        // Cycle check over the global graph, reported with its path.
        var done = new HashSet<string>();
        var inProgress = new List<string>();
        foreach (var key in graph.Keys)
        {
            if (!visit(key)) return;
        }

        bool visit(string key)
        {
            if (done.Contains(key)) return true;
            if (!graph.TryGetValue(key, out var deps)) return true;

            var cycleStart = inProgress.IndexOf(key);
            if (cycleStart >= 0)
            {
                errors.Add($"dependency cycle across plans: {string.Join(" -> ", inProgress.Skip(cycleStart).Append(key))}");
                return false;
            }

            inProgress.Add(key);
            foreach (var dep in deps)
            {
                if (!visit(dep)) return false;
            }
            inProgress.RemoveAt(inProgress.Count - 1);
            done.Add(key);
            return true;
        }
    }

    private static async Task<string> assignColor(string slug, IPlanReader plans, CancellationToken ct)
        => PlanColors.Assign(slug, (await plans.LoadAsync(ct)).All().Select(x => x.Document?.Color));

    private static PlanCommandResult commit(IEventStream<PlanRecord> stream, List<object> events, PlanRecord? from = null)
    {
        var candidate = from?.Clone() ?? new PlanRecord();
        foreach (var e in events) apply(candidate, e);

        stream.AppendMany(events);
        return new PlanCommandResult(candidate, [], events.Count);
    }

    private static void apply(PlanRecord record, object e)
    {
        switch (e)
        {
            case PlanCreated x: record.Apply(x); break;
            case PlanHeaderChanged x: record.Apply(x); break;
            case NodeAdded x: record.Apply(x); break;
            case NodeChanged x: record.Apply(x); break;
            case NodeRemoved x: record.Apply(x); break;
            case DependencyAdded x: record.Apply(x); break;
            case DependencyRemoved x: record.Apply(x); break;
            case NodeBound x: record.Apply(x); break;
            case PlanArchived x: record.Apply(x); break;
            case PlanLeadTaken x: record.Apply(x); break;
            case PlanLeadCleared x: record.Apply(x); break;
            case NodeApprovedForAgents x: record.Apply(x); break;
            case NodeApprovalWithdrawn x: record.Apply(x); break;
            case NodeExpedited x: record.Apply(x); break;
            case PlanAgentCapSet x: record.Apply(x); break;
            case NodeMarkedDone x: record.Apply(x); break;
            case NodePartialAccepted x: record.Apply(x); break;
            case NodePartialAcceptWithdrawn x: record.Apply(x); break;
            case NodeBumpPrRecorded x: record.Apply(x); break;
            case NodePrLinked x: record.Apply(x); break;
            case BaseFixProposed x: record.Apply(x); break;
            case PlanRealizeIssuesSet x: record.Apply(x); break;
            case NodeMarkedDoneWithdrawn x: record.Apply(x); break;
            case NodeExpediteWithdrawn x: record.Apply(x); break;
            case NodeMarkedForCloud x: record.Apply(x); break;
            case AgentAnswerRelayed x: record.Apply(x); break;
            case NodeQuestionRaised x: record.Apply(x); break;
            case NodeQuestionAnswered x: record.Apply(x); break;
            case NodeQuestionEscalated x: record.Apply(x); break;
            case NodeQuestionDismissed x: record.Apply(x); break;
            case NodeAnswerDelivered x: record.Apply(x); break;
            case NodeCloudMarkWithdrawn x: record.Apply(x); break;
            case GateAssertionsAllowed x: record.Apply(x); break;
            case GateAssertionsWithdrawn x: record.Apply(x); break;
            case GateReverifyRequested x: record.Apply(x); break;
            case GateStalePassAccepted x: record.Apply(x); break;
            case GateStalePassAcceptWithdrawn x: record.Apply(x); break;
            case PlanNoteAdded x: record.Apply(x); break;
            case PlanResourcesDeclared x: record.Apply(x); break;
            case PlanWorkersDeclared x: record.Apply(x); break;
            case NodeMergePolicyChanged x: record.Apply(x); break;
            case NodeMachineUseChanged x: record.Apply(x); break;
            default: throw new ArgumentOutOfRangeException(nameof(e), e.GetType().Name);
        }
    }

    private static bool sameResources(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b)
        => a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var v) && v == x.Value);

    /// <summary>The machine-scoped names a plan says (stoat#191), sorted, leaving out heavy, which is the machine's whatever is said.</summary>
    private static List<string> machineScoped(IEnumerable<string> names)
        => names.Where(x => x != Claims.MachineResources.Heavy).Distinct().Order(StringComparer.Ordinal).ToList();

    private static bool sameRepos(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
        => a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var v) && v == x.Value);
}
