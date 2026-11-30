namespace Stoat.Coordination.Plans;

// The plan model as events (decided 2026-08-21, issue #5): plans are event-sourced in the
// coordination store, never YAML files in a repository. One stream per plan, fine-grained
// events, every one carrying WHO (an agent's name over MCP, a user string over REST, "file:…"
// for the directory feeder) and WHEN — so the plan's history reads as a record of decisions.
// YAML is an import/export format only; every planning step is an MCP tool and a REST endpoint.

/// <summary>
/// A person's decision, which the plan's live lead may relay over MCP (stoat#244): <see cref="By"/> names the person whose
/// decision it is, <see cref="RelayedBy"/> the lead that applied it, null when the person did it themselves. Stored on the
/// event, so the audit trail is Stoat's and not the caller's honesty; null on every event written before it existed.
/// </summary>
public interface IRelayedDecision
{
    string By { get; }

    string? RelayedBy { get; }
}

/// <summary>Color is the server-assigned plan colour (#rrggbb); null on events written before
/// colours existed, in which case <see cref="PlanRecord.Color"/> falls back to a stable pick.</summary>
public record PlanCreated(
    string Slug, string Title, string? Anchor, IReadOnlyDictionary<string, string> Repos, string By, DateTimeOffset At,
    string? Color = null, string? Branch = null, IReadOnlyDictionary<string, string>? RepoBranches = null);

/// <summary>Title / anchor / repo aliases replaced wholesale — a header is small. Color null = unchanged.
/// Branch null = unchanged, "" = cleared (stoat#100). RepoBranches, the branch each repository's pins are read
/// from by "org/name" (stoat#156), is replaced wholesale like Repos; null on events from before it existed.</summary>
public record PlanHeaderChanged(
    string Title, string? Anchor, IReadOnlyDictionary<string, string> Repos, string By, DateTimeOffset At,
    string? Color = null, string? Branch = null, IReadOnlyDictionary<string, string>? RepoBranches = null);

public record NodeAdded(PlanNode Node, string By, DateTimeOffset At);

/// <summary>The whole node replaced (dependencies included) — one event for "edit this node".</summary>
public record NodeChanged(PlanNode Node, string By, DateTimeOffset At);

public record NodeRemoved(string NodeId, string By, DateTimeOffset At);

public record DependencyAdded(string NodeId, string DependsOn, string By, DateTimeOffset At);

public record DependencyRemoved(string NodeId, string DependsOn, string By, DateTimeOffset At);

/// <summary>An unrealized issue/pr node bound to the real thing — the "materialize" step an
/// agent reports after creating the issue. Status stops being "unrealized" from here.</summary>
/// <param name="Realized">A runner created this issue from the node a person approved (stoat#193): the same work they read, so the go-ahead stands.</param>
public record NodeBound(string NodeId, string Repo, int? Issue, int? PullRequest, string By, DateTimeOffset At, bool Realized = false);

/// <summary>Out of the active set. The stream stays — history is the point.</summary>
public record PlanArchived(string By, DateTimeOffset At);

/// <summary>
/// A person's go-ahead for the agent loop to claim this node (stoat#68). It is the second human
/// checkpoint beside the merge: an issue is open-ended work, and the loop may not start on one
/// unattended until someone has said it may. Recorded on the plan's stream with who and when.
/// </summary>
/// <remarks>
/// ⚠️ A person's by construction: a REST endpoint and a button, and over MCP only the plan's live lead relaying a person's
/// word (stoat#244, <see cref="RelayedBy"/>). An agent able to approve the work it is about to be launched against is no checkpoint.
/// </remarks>
public record NodeApprovedForAgents(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// A person set how an issue or pr node's pull request lands: reviewed by a person, or merged by the
/// runner once its CI is green. One click on the plan page, per node. Not a <see cref="NodeChanged"/>,
/// because that clears the node's go-ahead and asserted grant, and how a PR lands says nothing about
/// whether an agent may start on the work.
/// </summary>
public record NodeMergePolicyChanged(string NodeId, MergePolicy Merge, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// A person marks a node heavy (stoat#191) or exclusive (stoat#221) from its card (stoat#236): the node's <c>uses</c> and
/// <c>exclusive</c> as they now stand. Its own event, not a <see cref="NodeChanged"/>, which would clear the go-ahead and
/// the asserted grant: how much of the machine a node takes says nothing about whether an agent may start on it.
/// </summary>
public record NodeMachineUseChanged(string NodeId, IReadOnlyList<string> Uses, string? Exclusive, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// A person allowed a test-run gate to be decided by an agent's ASSERTED result (stoat#98). Without
/// it an asserted result is recorded and never moves the gate: status is observed. Kept with the
/// plan like the go-ahead, never in the YAML, and cleared when the node changes.
/// </summary>
public record GateAssertionsAllowed(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>The plan's shared resources and their capacities, replaced whole (stoat#101). Empty: none. <paramref name="Machine"/> names the ones
/// every plan on the machine shares (stoat#191); null on events written before it, which declared none.</summary>
public record PlanResourcesDeclared(IReadOnlyDictionary<string, int> Resources, string By, DateTimeOffset At, IReadOnlyList<string>? Machine = null);

/// <summary>What the plan's workers start with (stoat#178), replaced whole: the model run-plan asks for (null: the run's or the
/// launcher's default) and the user skills a lean worker gets. Like the resources, the YAML's <c>model:</c> and <c>skills:</c>.</summary>
public record PlanWorkersDeclared(string? Model, IReadOnlyList<string> Skills, string By, DateTimeOffset At);

/// <summary>
/// A person's note on the plan, or on one node (stoat#119): a fact no poll can see ("merged by hand", "that PR replaces
/// this", "waiting on X outside the plan"). ASSERTED, by a person, or relayed by the plan's live lead (stoat#244); a worker's
/// notes ride its claim. It never moves derived status.
/// </summary>
public record PlanNoteAdded(string? NodeId, string Text, IReadOnlyList<string>? Links, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person asked for a done gate to be verified again (stoat#124): a pass from before this no longer
/// counts. Clears nothing else. People only, like the go-ahead.</summary>
public record GateReverifyRequested(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// A person accepted a gate's stale pass as it stands (stoat#256): one on a dirty tree, or behind the branch it releases from, which
/// otherwise reads <c>stale</c>. It counts for the pass it was made on, so a newer run replaces it. <paramref name="Commit"/> is the
/// commit that pass proved, said on the Activity. People only, relayed by the plan's live lead (stoat#244); never exported.
/// </summary>
public record GateStalePassAccepted(string NodeId, string By, DateTimeOffset At, string? Commit = null, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person took an acceptance of a stale pass back (stoat#256): the gate reads stale again.</summary>
public record GateStalePassAcceptWithdrawn(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

public record GateAssertionsWithdrawn(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>The go-ahead taken back. The loop stops offering the node; an agent already on it is
/// not stopped — its claim is the mechanism, and the lease or a release ends it.</summary>
public record NodeApprovalWithdrawn(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// A person asked for a node to run NEXT (stoat#131): the plan runner launches it ahead of every other
/// launchable node, whatever its leverage. Operational, like the go-ahead: kept beside the nodes, never in the
/// YAML, and recorded with who and when.
/// </summary>
/// <remarks>
/// ⚠️ A person's by construction, the go-ahead's twin: a REST endpoint and the card's ⇡, and over MCP only the plan's live
/// lead relaying a person's word (stoat#244). An agent that could expedite its own node would jump the queue the person is ordering. It stops counting
/// once the node is done (the status derivation drops it), so a finished node never holds the head of the queue.
/// </remarks>
public record NodeExpedited(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person let, or stopped letting, the plan's runners create issues (stoat#193). Issues can be public, so it is theirs to turn on.</summary>
public record PlanRealizeIssuesSet(bool On, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person accepted a node's reported partial work as enough (stoat#200). Dependents go on, and what was left out stays said.</summary>
public record NodePartialAccepted(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person sent accepted partial work back (stoat#229): the node reads partial again and its dependents wait.</summary>
public record NodePartialAcceptWithdrawn(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// The runner opened, or found open, the pin-bump PR that moves a consume node's pin (stoat#226). ASSERTED by the runner, never by an
/// agent: no MCP twin, never exported. The sweep then observes the PR, so the node's merge policy applies to it like an issue's.
/// </summary>
public record NodeBumpPrRecorded(string NodeId, string Repo, int Number, string Url, string By, DateTimeOffset At);

/// <summary>The pin-bump PR a consume node's pin rides (stoat#226).</summary>
public record BumpPr(string Repo, int Number, string Url, string By, DateTimeOffset At);

/// <summary>
/// A PR attached to an issue node however its body is worded (stoat#265): the sweep finds a node's PRs only through GitHub's closing keywords,
/// so a "Part of #n" PR never attached and sat green for two hours. ASSERTED: by the worker holding the node (<c>report_node</c>'s <c>pr</c>),
/// or by the runner from what its worker opened. The sweep then observes it like a pr node's, and it rides the card, follow-ups and
/// merge-on-green. ⚠️ It never closes the node: the issue does. Never exported.
/// </summary>
public record NodePrLinked(string NodeId, string Repo, int Number, string Url, string By, DateTimeOffset At);

/// <summary>A PR linked to an issue node (stoat#265).</summary>
public record LinkedPr(string Repo, int Number, string Url, string By, DateTimeOffset At);

/// <summary>A person marked a node of theirs done (stoat#199). ASSERTED, and only ever for a person's node.</summary>
public record NodeMarkedDone(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person took that back (stoat#199).</summary>
public record NodeMarkedDoneWithdrawn(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person set a plan's agent cap, or cleared it with null (stoat#181). People only, and never exported.</summary>
public record PlanAgentCapSet(int? Cap, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>A person took an expedite back (stoat#131): the node goes back to leverage order.</summary>
public record NodeExpediteWithdrawn(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// A person marked a node for a cloud agent (stoat#140): the plan runner never takes a local slot for it, and hands it to
/// a cloud agent when it has a cloud launcher. Operational, like the expedite: kept beside the nodes, never in the YAML
/// (the YAML's own word is <c>agent: cloud</c>), recorded with who and when.
/// </summary>
/// <remarks>⚠️ People only, like the expedite: a REST endpoint and the card's ☁, and the live lead's relay (stoat#244).</remarks>
public record NodeMarkedForCloud(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// A person answered the question an exited agent left in its final message (stoat#141), from Stoat's chat, and the plan
/// runner was asked to resume that agent's session with it. ASSERTED, a person's word (or a lead relaying one, which
/// <paramref name="By"/> says); the conversation and the Activity read it. It never moves derived status.
/// </summary>
public record AgentAnswerRelayed(string NodeId, string Question, string Answer, string By, DateTimeOffset At);

/// <summary>
/// An agent's attempt ended on words for a person (stoat#230): a question in the agreed form (<paramref name="Asked"/>), or its
/// closing words on a node that did not go done. Recorded by the plan runner on the agent's behalf, ASSERTED, with what resumes
/// the agent: its session, worktree, host and the resume command. Kept on the plan, not in the runner, so a runner that
/// restarts loses nothing. Never exported.
/// </summary>
public record NodeQuestionRaised(
    string NodeId, string QuestionId, string Text, bool Asked, string Agent, string? Session, string? Worktree, string? Host, string? Resume,
    string Needs, DateTimeOffset At);

/// <summary>A person, or the plan's live lead for a question marked for an agent, answered a node's question (stoat#230).</summary>
public record NodeQuestionAnswered(string NodeId, string QuestionId, string Answer, string By, bool ByLead, DateTimeOffset At);

/// <summary>The plan's lead handed a node's question to a person (stoat#230), as <c>escalate_question</c> does a claim's.</summary>
public record NodeQuestionEscalated(string NodeId, string QuestionId, string By, string? Reason, DateTimeOffset At);

/// <summary>A person let a node's question go unanswered (stoat#230): the node is free to run again.</summary>
public record NodeQuestionDismissed(string NodeId, string QuestionId, string By, DateTimeOffset At);

/// <summary>A runner handed a node's answer to the agent (stoat#230): <c>resumed</c>, its own session took it, or <c>prompt</c>, a
/// new attempt's prompt carries the question and answer.</summary>
public record NodeAnswerDelivered(string NodeId, string QuestionId, string How, string By, DateTimeOffset At);

/// <summary>A person took a cloud mark back (stoat#140): the node is the local runner's again.</summary>
public record NodeCloudMarkWithdrawn(string NodeId, string By, DateTimeOffset At, string? RelayedBy = null) : IRelayedDecision;

/// <summary>
/// An agent session took the lead of the plan's run (stoat#120): the first responder for its workers' questions marked
/// <c>agent</c>. ASSERTED, by the lead itself over <c>lead_plan</c>, and refused while another lead's session is alive.
/// It holds no checkpoint of its own: it may RELAY a person's go-ahead, merge policy and the rest (stoat#244), each recorded
/// with the person's name and its own.
/// </summary>
public record PlanLeadTaken(string Session, string Agent, DateTimeOffset At);

/// <summary>The plan has no lead again (stoat#120): the lead stepped down, or a person cleared it.</summary>
public record PlanLeadCleared(string? Reason, string By, DateTimeOffset At);

/// <summary>
/// A fix node proposed for a default branch a node's merge turned red (stoat#260, design #248 3.3): appended right after its
/// <see cref="NodeAdded"/>. A runner proposes one on its own (<c>runner:{agent}</c>), a person from the <c>fix-base</c> need's button.
/// </summary>
/// <param name="BrokenBy">The node, in this plan, whose merge turned <paramref name="Branch"/> red.</param>
public record BaseFixProposed(string NodeId, string Repo, string Branch, string Commit, string BrokenBy, string By, DateTimeOffset At,
    string? RelayedBy = null) : IRelayedDecision;

/// <summary>A base-fix proposal as the plan keeps it (stoat#260). <see cref="Touched"/> once anyone but its proposer changed, bound,
/// approved, linked or noted the node: from then on it is a person's too, and its proposer never withdraws it.</summary>
public record BaseFixProposal(string Repo, string Branch, string Commit, string BrokenBy, string By, DateTimeOffset At, bool Touched = false,
    string? TouchedBy = null);

/// <summary>The session leading a plan's run, as the plan keeps it (stoat#120).</summary>
public record PlanLead(string Session, string Agent, DateTimeOffset Since);

/// <summary>Who gave a node's go-ahead, and when.</summary>
public record AgentApproval(string By, DateTimeOffset At, string? RelayedBy = null);

/// <summary>
/// One plan, as both the write model the plan handler decides against and the inline snapshot
/// the read side loads. Holds the typed nodes; <see cref="ToDocument"/> is what the status
/// derivation consumes, and it is always valid — the handler validates the would-be document
/// before it appends anything, so an invalid edit never reaches the stream.
/// </summary>
public class PlanRecord
{
    public static string KeyFor(string slug) => $"plan/{slug}";

    /// <summary>"plan/{slug}" — the stream key.</summary>
    public string Id { get; set; } = null!;

    public string Slug { get; set; } = null!;
    public string Title { get; set; } = null!;
    public string? Anchor { get; set; }
    public Dictionary<string, string> Repos { get; set; } = new();

    /// <summary>The branch each repository's pins are read from, by "org/name" (stoat#156); empty for the default branch.</summary>
    public Dictionary<string, string> RepoBranches { get; set; } = new();

    /// <summary>#rrggbb as stored; null for plans created before colours existed.</summary>
    public string? Color { get; set; }

    /// <summary>The plan's integration branch (stoat#100), or null: where run-plan lands each finished
    /// node's work. Never the default branch; the PR from it to main stays a person's.</summary>
    public string? Branch { get; set; }

    public string EffectiveColor => Color ?? PlanColors.Fallback(Slug);

    public List<PlanNode> Nodes { get; set; } = new();

    /// <summary>
    /// Nodes a person has approved for the agent loop (stoat#68), by node id. Kept BESIDE the nodes,
    /// not on them: it is a decision about the work, not part of the plan's structure, so it never
    /// rides an export and an import never clears it. A change to the node itself does — the
    /// go-ahead was for what the person saw.
    /// </summary>
    public Dictionary<string, AgentApproval> Approvals { get; set; } = new();

    /// <summary>Nodes a person expedited (stoat#131), by node id: who and when. Like <see cref="Approvals"/>, never
    /// exported; removed with the node and when it is bound to other work, but kept through a change to it, since
    /// asking for a node to go next is about its turn, not about what it says.</summary>
    public Dictionary<string, AgentApproval> Expedited { get; set; } = new();

    /// <summary>Nodes a person marked for a cloud agent (stoat#140), by node id. Kept like <see cref="Expedited"/>: never
    /// exported, removed with the node and when it is bound to other work, kept through a change to it.</summary>
    public Dictionary<string, AgentApproval> CloudMarks { get; set; } = new();

    /// <summary>Gates a person allowed asserted results on (stoat#98), by node id. Like
    /// <see cref="Approvals"/>: who and when, cleared by a change to the node, never exported.</summary>
    public Dictionary<string, AgentApproval> AssertionsAllowed { get; set; } = new();

    /// <summary>Each gate's latest re-verify request (stoat#124).</summary>
    public Dictionary<string, AgentApproval> ReverifyRequested { get; set; } = new();

    /// <summary>Stale gate passes a person accepted as they stand (stoat#256), by node id. Never exported; removed with the node.</summary>
    public Dictionary<string, AgentApproval> StalePassAccepted { get; set; } = new();

    /// <summary>The plan's shared resources and their capacities (stoat#101).</summary>
    public Dictionary<string, int> Resources { get; set; } = new();

    /// <summary>The resources among <see cref="Resources"/> the whole machine shares (stoat#191).</summary>
    public List<string> MachineResources { get; set; } = new();

    /// <summary>The model the plan's workers ask for (stoat#178), or null.</summary>
    public string? Model { get; set; }

    /// <summary>The user skills a lean worker gets (stoat#178).</summary>
    public List<string> Skills { get; set; } = new();

    /// <summary>A person lets the plan's runners create the issue for an approved unbound node (stoat#193).</summary>
    public bool RealizeIssues { get; set; }

    /// <summary>Partial work a person accepted (stoat#200), by node id. Never exported; removed with the node and when it is rebound.</summary>
    public Dictionary<string, AgentApproval> PartialAccepted { get; set; } = new();

    /// <summary>A person's nodes they marked done (stoat#199), by node id. Never exported, and removed with the node.</summary>
    public Dictionary<string, AgentApproval> MarkedDone { get; set; } = new();

    /// <summary>The pin-bump PR each consume node rides (stoat#226), by node id. Never exported, and removed with the node.</summary>
    public Dictionary<string, BumpPr> BumpPrs { get; set; } = new();

    /// <summary>The PRs linked to each issue node (stoat#265), oldest first. Never exported; removed with the node and when it is rebound.</summary>
    public Dictionary<string, List<LinkedPr>> LinkedPrs { get; set; } = new();

    /// <summary>How many agents may hold claims on this plan at once (stoat#181), or null for no cap.</summary>
    public int? AgentCap { get; set; }

    /// <summary>The fix nodes proposed for a red default branch (stoat#260), by node id. Never exported; removed with the node.</summary>
    public Dictionary<string, BaseFixProposal> BaseFixes { get; set; } = new();

    /// <summary>People's notes, oldest first (stoat#119). The plan's own have no node.</summary>
    public List<PlanNote> Notes { get; set; } = new();

    /// <summary>Each node's latest question from an agent's final message (stoat#230), by node id, answered and closed ones
    /// included until a newer one replaces it. Never exported; removed with the node and when it is rebound.</summary>
    public Dictionary<string, NodeQuestion> Questions { get; set; } = new();

    /// <summary>The agent session leading the plan's run, or null (stoat#120). Whether it is alive is the session
    /// probe's answer, read with the status, never stored.</summary>
    public PlanLead? Lead { get; set; }

    public bool Archived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string LastChangedBy { get; set; } = null!;

    /// <summary>How many events the stream holds — a cheap "has it changed" and a count in history.</summary>
    public int Version { get; set; }

    public void Apply(PlanCreated e)
    {
        Id = KeyFor(e.Slug);
        Slug = e.Slug;
        Title = e.Title;
        Anchor = e.Anchor;
        Repos = new Dictionary<string, string>(e.Repos);
        RepoBranches = new Dictionary<string, string>(e.RepoBranches ?? new Dictionary<string, string>());
        Color = e.Color;
        Branch = e.Branch;
        Nodes = new List<PlanNode>();
        Archived = false;
        CreatedAt = e.At;
        touch(e.By, e.At);
    }

    public void Apply(PlanHeaderChanged e)
    {
        Title = e.Title;
        Anchor = e.Anchor;
        Repos = new Dictionary<string, string>(e.Repos);
        RepoBranches = new Dictionary<string, string>(e.RepoBranches ?? new Dictionary<string, string>());
        if (e.Color is not null) Color = e.Color;
        if (e.Branch is not null) Branch = e.Branch.Length == 0 ? null : e.Branch;
        touch(e.By, e.At);
    }

    public void Apply(NodeAdded e)
    {
        Nodes.Add(e.Node);
        touch(e.By, e.At);
    }

    public void Apply(NodeChanged e)
    {
        touchFix(e.Node.Id, e.By);
        var index = Nodes.FindIndex(x => x.Id == e.Node.Id);
        if (index >= 0) Nodes[index] = e.Node;
        else Nodes.Add(e.Node);
        Approvals.Remove(e.Node.Id);
        AssertionsAllowed.Remove(e.Node.Id);
        touch(e.By, e.At);
    }

    public void Apply(NodeRemoved e)
    {
        Nodes.RemoveAll(x => x.Id == e.NodeId);
        Approvals.Remove(e.NodeId);
        MarkedDone.Remove(e.NodeId);
        BumpPrs.Remove(e.NodeId);
        LinkedPrs.Remove(e.NodeId);
        PartialAccepted.Remove(e.NodeId);
        Expedited.Remove(e.NodeId);
        CloudMarks.Remove(e.NodeId);
        AssertionsAllowed.Remove(e.NodeId);
        StalePassAccepted.Remove(e.NodeId);
        Questions.Remove(e.NodeId);
        BaseFixes.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(BaseFixProposed e)
    {
        BaseFixes[e.NodeId] = new BaseFixProposal(e.Repo, e.Branch, e.Commit, e.BrokenBy, e.By, e.At);
        touch(e.By, e.At);
    }

    public void Apply(NodeApprovedForAgents e)
    {
        touchFix(e.NodeId, e.By);
        Approvals[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(NodeApprovalWithdrawn e)
    {
        Approvals.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(NodeExpedited e)
    {
        touchFix(e.NodeId, e.By);
        Expedited[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(NodeExpediteWithdrawn e)
    {
        Expedited.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(AgentAnswerRelayed e) => touch(e.By, e.At);

    public void Apply(NodeQuestionRaised e)
    {
        Questions[e.NodeId] = new NodeQuestion(e.QuestionId, e.NodeId, e.Text, e.Asked, e.Agent, e.Session, e.Worktree, e.Host, e.Resume, e.Needs, e.At);
        touch(e.Agent, e.At);
    }

    public void Apply(NodeQuestionAnswered e)
    {
        if (Questions.GetValueOrDefault(e.NodeId) is { } question && question.Id == e.QuestionId)
            Questions[e.NodeId] = question with { Answer = e.Answer, AnsweredBy = e.By, AnsweredAt = e.At, AnsweredByLead = e.ByLead };
        touch(e.By, e.At);
    }

    public void Apply(NodeQuestionEscalated e)
    {
        if (Questions.GetValueOrDefault(e.NodeId) is { } question && question.Id == e.QuestionId)
            Questions[e.NodeId] = question with { Needs = Claims.QuestionNeeds.Person, EscalatedBy = e.By, EscalationReason = e.Reason };
        touch(e.By, e.At);
    }

    public void Apply(NodeQuestionDismissed e)
    {
        if (Questions.GetValueOrDefault(e.NodeId) is { } question && question.Id == e.QuestionId)
            Questions[e.NodeId] = question with { DismissedBy = e.By, DismissedAt = e.At };
        touch(e.By, e.At);
    }

    public void Apply(NodeAnswerDelivered e)
    {
        if (Questions.GetValueOrDefault(e.NodeId) is { } question && question.Id == e.QuestionId)
            Questions[e.NodeId] = question with { DeliveredHow = e.How, DeliveredAt = e.At };
        touch(e.By, e.At);
    }

    public void Apply(NodeMarkedForCloud e)
    {
        touchFix(e.NodeId, e.By);
        CloudMarks[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(NodeCloudMarkWithdrawn e)
    {
        CloudMarks.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(GateAssertionsAllowed e)
    {
        AssertionsAllowed[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(PlanResourcesDeclared e)
    {
        Resources = new Dictionary<string, int>(e.Resources);
        MachineResources = (e.Machine ?? []).ToList();
        touch(e.By, e.At);
    }

    public void Apply(PlanRealizeIssuesSet e)
    {
        RealizeIssues = e.On;
        touch(e.By, e.At);
    }

    public void Apply(NodePartialAccepted e)
    {
        PartialAccepted[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(NodeBumpPrRecorded e)
    {
        BumpPrs[e.NodeId] = new BumpPr(e.Repo, e.Number, e.Url, e.By, e.At);
        touch(e.By, e.At);
    }

    public void Apply(NodePrLinked e)
    {
        if (!LinkedPrs.TryGetValue(e.NodeId, out var linked)) LinkedPrs[e.NodeId] = linked = [];
        linked.Add(new LinkedPr(e.Repo, e.Number, e.Url, e.By, e.At));
        touch(e.By, e.At);
    }

    public void Apply(NodePartialAcceptWithdrawn e)
    {
        PartialAccepted.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(NodeMarkedDone e)
    {
        MarkedDone[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(NodeMarkedDoneWithdrawn e)
    {
        MarkedDone.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(PlanAgentCapSet e)
    {
        AgentCap = e.Cap;
        touch(e.By, e.At);
    }

    public void Apply(PlanWorkersDeclared e)
    {
        Model = e.Model;
        Skills = e.Skills.ToList();
        touch(e.By, e.At);
    }

    public void Apply(PlanNoteAdded e)
    {
        if (e.NodeId is { } noted) touchFix(noted, e.By);
        Notes.Add(new PlanNote(e.NodeId, e.Text, e.Links ?? [], e.By, e.At, e.RelayedBy));
        touch(e.By, e.At);
    }

    public void Apply(GateReverifyRequested e)
    {
        ReverifyRequested[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(GateStalePassAccepted e)
    {
        StalePassAccepted[e.NodeId] = new AgentApproval(e.By, e.At, e.RelayedBy);
        touch(e.By, e.At);
    }

    public void Apply(GateStalePassAcceptWithdrawn e)
    {
        StalePassAccepted.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(PlanLeadTaken e)
    {
        Lead = new PlanLead(e.Session, e.Agent, e.At);
        touch(e.Agent, e.At);
    }

    public void Apply(PlanLeadCleared e)
    {
        Lead = null;
        touch(e.By, e.At);
    }

    public void Apply(GateAssertionsWithdrawn e)
    {
        AssertionsAllowed.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(NodeMergePolicyChanged e)
    {
        touchFix(e.NodeId, e.By);
        var index = Nodes.FindIndex(x => x.Id == e.NodeId);
        if (index >= 0) Nodes[index] = Nodes[index] with { Merge = e.Merge };
        touch(e.By, e.At);
    }

    public void Apply(NodeMachineUseChanged e)
    {
        touchFix(e.NodeId, e.By);
        var index = Nodes.FindIndex(x => x.Id == e.NodeId);
        if (index >= 0) Nodes[index] = Nodes[index] with { Uses = [.. e.Uses], Exclusive = e.Exclusive };
        touch(e.By, e.At);
    }

    public void Apply(DependencyAdded e)
    {
        touchFix(e.NodeId, e.By);
        touchFix(e.DependsOn, e.By);
        var index = Nodes.FindIndex(x => x.Id == e.NodeId);
        if (index >= 0 && !Nodes[index].DependsOn.Contains(e.DependsOn))
        {
            Nodes[index] = Nodes[index] with { DependsOn = [.. Nodes[index].DependsOn, e.DependsOn] };
        }
        touch(e.By, e.At);
    }

    public void Apply(DependencyRemoved e)
    {
        touchFix(e.NodeId, e.By);
        touchFix(e.DependsOn, e.By);
        var index = Nodes.FindIndex(x => x.Id == e.NodeId);
        if (index >= 0)
        {
            Nodes[index] = Nodes[index] with { DependsOn = Nodes[index].DependsOn.Where(x => x != e.DependsOn).ToArray() };
        }
        touch(e.By, e.At);
    }

    public void Apply(NodeBound e)
    {
        touchFix(e.NodeId, e.By);
        var index = Nodes.FindIndex(x => x.Id == e.NodeId);
        if (index >= 0)
        {
            Nodes[index] = Nodes[index] with { Repo = e.Repo, Issue = e.Issue, PullRequest = e.PullRequest };
        }

        if (e.Realized)
        {
            touch(e.By, e.At);
            return;
        }

        // Bound to a different issue is a different piece of work.
        Approvals.Remove(e.NodeId);
        LinkedPrs.Remove(e.NodeId);
        PartialAccepted.Remove(e.NodeId);
        Questions.Remove(e.NodeId);
        Expedited.Remove(e.NodeId);
        CloudMarks.Remove(e.NodeId);
        touch(e.By, e.At);
    }

    public void Apply(PlanArchived e)
    {
        Archived = true;
        touch(e.By, e.At);
    }

    /// <summary>Anyone but its proposer acting on a proposed base fix makes it theirs too (stoat#260): its proposer never withdraws it after.</summary>
    private void touchFix(string nodeId, string by)
    {
        if (BaseFixes.GetValueOrDefault(nodeId) is { Touched: false } fix && !string.Equals(fix.By, by, StringComparison.OrdinalIgnoreCase))
            BaseFixes[nodeId] = fix with { Touched = true, TouchedBy = by };
    }

    private void touch(string by, DateTimeOffset at)
    {
        LastChangedBy = by;
        UpdatedAt = at;
        Version++;
    }

    /// <summary>A working copy the handler applies candidate events to before deciding.</summary>
    public PlanRecord Clone() => new()
    {
        Id = Id,
        Slug = Slug,
        Title = Title,
        Anchor = Anchor,
        Repos = new Dictionary<string, string>(Repos),
        RepoBranches = new Dictionary<string, string>(RepoBranches),
        Color = Color,
        Branch = Branch,
        Nodes = new List<PlanNode>(Nodes),
        Approvals = new Dictionary<string, AgentApproval>(Approvals),
        Expedited = new Dictionary<string, AgentApproval>(Expedited),
        CloudMarks = new Dictionary<string, AgentApproval>(CloudMarks),
        AssertionsAllowed = new Dictionary<string, AgentApproval>(AssertionsAllowed),
        ReverifyRequested = new Dictionary<string, AgentApproval>(ReverifyRequested),
        StalePassAccepted = new Dictionary<string, AgentApproval>(StalePassAccepted),
        Notes = new List<PlanNote>(Notes),
        Questions = new Dictionary<string, NodeQuestion>(Questions),
        Resources = new Dictionary<string, int>(Resources),
        MachineResources = new List<string>(MachineResources),
        Model = Model,
        Skills = new List<string>(Skills),
        AgentCap = AgentCap,
        MarkedDone = new Dictionary<string, AgentApproval>(MarkedDone),
        PartialAccepted = new Dictionary<string, AgentApproval>(PartialAccepted),
        BumpPrs = new Dictionary<string, BumpPr>(BumpPrs),
        LinkedPrs = LinkedPrs.ToDictionary(x => x.Key, x => x.Value.ToList()),
        BaseFixes = new Dictionary<string, BaseFixProposal>(BaseFixes),
        RealizeIssues = RealizeIssues,
        Lead = Lead,
        Archived = Archived,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        LastChangedBy = LastChangedBy,
        Version = Version
    };

    /// <summary>
    /// The document the status derivation reads. Throws if the nodes do not order — which the
    /// handler's validation makes impossible for anything that reached the stream.
    /// </summary>
    public PlanDocument ToDocument()
    {
        var errors = new List<string>();
        var ordered = PlanParser.SortByDependencies(Nodes, errors);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"plan '{Slug}' is not orderable: {string.Join("; ", errors)}");
        }

        return new PlanDocument
        {
            Schema = 1,
            Plan = Slug,
            Title = Title,
            Anchor = Anchor,
            Repos = Repos,
            RepoBranches = RepoBranches,
            Color = EffectiveColor,
            Branch = Branch,
            Resources = new SortedDictionary<string, int>(Resources, StringComparer.Ordinal),
            // heavy is the machine's whatever the event said (stoat#191).
            MachineResources = new SortedSet<string>(MachineResources.Concat(Resources.Keys.Where(x => x == Claims.MachineResources.Heavy)), StringComparer.Ordinal),
            Model = Model,
            Skills = Skills.ToArray(),
            AgentCap = AgentCap,
            MarkedDone = new Dictionary<string, AgentApproval>(MarkedDone),
            PartialAccepted = new Dictionary<string, AgentApproval>(PartialAccepted),
            BumpPrs = new Dictionary<string, BumpPr>(BumpPrs),
            LinkedPrs = LinkedPrs.ToDictionary(x => x.Key, x => (IReadOnlyList<LinkedPr>)x.Value.ToList()),
            BaseFixes = new Dictionary<string, BaseFixProposal>(BaseFixes),
            RealizeIssues = RealizeIssues,
            Nodes = Nodes.ToArray(),
            InDependencyOrder = ordered,
            AgentApprovals = new Dictionary<string, AgentApproval>(Approvals),
            Expedited = new Dictionary<string, AgentApproval>(Expedited),
            CloudMarks = new Dictionary<string, AgentApproval>(CloudMarks),
            AssertionsAllowed = new Dictionary<string, AgentApproval>(AssertionsAllowed),
            ReverifyRequested = new Dictionary<string, AgentApproval>(ReverifyRequested),
            StalePassAccepted = new Dictionary<string, AgentApproval>(StalePassAccepted),
            Notes = Notes.ToList(),
            Questions = new Dictionary<string, NodeQuestion>(Questions),
            Lead = Lead
        };
    }

    public RegisteredPlan ToRegisteredPlan()
        => new(Slug, PlanSource.Store, ToDocument(), null, UpdatedAt, []);
}

/// <summary>A person's note (stoat#119), as the plan keeps it.</summary>
public record PlanNote(string? NodeId, string Text, IReadOnlyList<string> Links, string By, DateTimeOffset At, string? RelayedBy = null);
