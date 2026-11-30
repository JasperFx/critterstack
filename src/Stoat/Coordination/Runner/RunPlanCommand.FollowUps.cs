using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Stoat.Coordination.Bobcat;

namespace Stoat.Coordination.Runner;

/// <summary>
/// The follow-up paths past a resume (#248): a person's reply on a <c>fix</c> callout granting one more attempt (stoat#263), and a fresh
/// <c>resolve</c> worker for a conflicting PR whose agent cannot be resumed (stoat#266). Every decision is <see cref="FollowUps"/>'s; this is
/// the orchestration.
/// </summary>
public partial class RunPlanCommand
{
    /// <summary>A person's reply on a node's <c>fix</c> callout (stoat#263), until the attempt it grants starts or nothing needs it any more.</summary>
    private readonly Dictionary<string, FixGrant> _granted = new(StringComparer.Ordinal);

    /// <summary>What each issue node's follow-up was last decided from, so a reply on its callout is judged by the same rule.</summary>
    private readonly Dictionary<string, FollowUpState> _followUpStates = new(StringComparer.Ordinal);

    /// <summary>Each PR's head branch when it is in the node's repository, null on a fork (stoat#266): asked of GitHub once per PR.</summary>
    private readonly Dictionary<string, string?> _headBranches = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The runner holds a <c>fix</c> callout for the node: a person's reply there is taken as one more attempt (stoat#263).</summary>
    private bool awaitsFixReply(string nodeId) => _followUps.GetValueOrDefault(nodeId)?.NeedsPerson is not null;

    /// <summary>Why a person's reply cannot re-drive the node now (stoat#263): <see cref="FollowUps.WhyNotGrant"/> on what it was last decided from.</summary>
    private string? whyNotGrant(IReadOnlyList<RunnerNode> nodes, string nodeId, RunPlanInput input)
        => nodes.FirstOrDefault(x => x.Id == nodeId) is not { } node || !_followUpStates.TryGetValue(nodeId, out var state)
            ? $"this run is not following up a pull request on '{nodeId}'"
            : FollowUps.WhyNotGrant(node, state, input.MaxFixAttemptsFlag, input.MaxRebasesFlag);

    /// <summary>
    /// Take a person's reply on a <c>fix</c> callout (stoat#263): one more attempt, theirs, with their words as the brief. It is spent by this
    /// poll's follow-ups like any resume, so the budget, the claim and the record are the same path; the conversation keeps both sides.
    /// </summary>
    private string grantFix(AnswerForAgent answer)
    {
        var why = _followUps.GetValueOrDefault(answer.Node)?.NeedsPerson ?? "the runner stopped fixing its pull request";
        _granted[answer.Node] = new FixGrant(answer.By, answer.Text);
        _conversations[answer.Node] = new Stoat.Coordination.PlanRunners.AgentConversation(answer.Node, why, answer.Text, answer.By, DateTimeOffset.UtcNow, Running: true);
        System.Console.WriteLine($"  ↻ '{answer.Node}': {answer.By} replied on its fix callout — one more attempt, with their words as the brief");
        return $"resuming the agent on '{answer.Node}' with {answer.By}'s reply: one more attempt, granted by {answer.By}";
    }

    /// <summary>
    /// Spent before the start, so a resume that cannot start is not tried again on the same head. Against the budget of its cause (stoat#262), and
    /// recorded on the node's claim stream so a restarted runner starts from it; a restart for a stall spends nothing. A person's grant (stoat#263)
    /// is recorded even on a head already spent, as theirs.
    /// </summary>
    private async Task spendFix(HttpClient http, RunPlanInput input, FollowUp followUp)
    {
        (followUp.BaseMoved ? _rebases : _fixAttempts)[followUp.NodeId] = followUp.Attempt;
        if (!_resumedHeads.TryGetValue(followUp.NodeId, out var heads)) _resumedHeads[followUp.NodeId] = heads = new HashSet<string>(StringComparer.Ordinal);
        if ((heads.Add(followUp.Key) || followUp.GrantedBy is not null) && !followUp.Restart) await reportFixAttempt(http, input, followUp);
    }

    private static string followUpVerb(FollowUp followUp) => followUp.Kind switch
    {
        FollowUpKind.Rebase => "rebase it",
        FollowUpKind.TestResolution => "test its resolution",
        _ => "fix it"
    };

    /// <summary>The PR's head branch when the head is in its own repository (stoat#266); null on a fork, or when GitHub cannot say.</summary>
    private string? headBranchOf(string pullRequest)
    {
        if (_headBranches.TryGetValue(pullRequest, out var known)) return known;

        var (repo, number) = splitPullRequest(pullRequest);
        var (exit, output, _) = gh("pr", "view", number, "--repo", repo, "--json", "headRefName,isCrossRepository");
        if (exit != 0) return null;
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(output);
            // A fork's head is not the node's repository, so never the runner's branch, whatever it is called.
            var sameRepository = json.TryGetProperty("isCrossRepository", out var cross) && cross.ValueKind == JsonValueKind.False;
            return _headBranches[pullRequest] = sameRepository ? text(json, "headRefName") : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A fresh worker of kind <c>resolve</c> for a PR whose agent cannot be resumed (stoat#266): claimed like any launch, in a worktree checked out
    /// at the PR's head branch, which <see cref="FollowUps.Decide"/> has checked is the runner's own <c>stoat/{plan}/{node}</c>, with the rebase brief.
    /// The runner itself resolves nothing and pushes nothing: the worker pushes the rebase to that branch, and only that one.
    /// </summary>
    private async Task<RunningAgent?> resolveWorker(HttpClient http, RunPlanInput input, LauncherProfile profile, string projectDir,
        IReadOnlyList<RunnerNode> nodes, FollowUp followUp)
    {
        var branch = branchFor(input.PlanSlug, followUp.NodeId);
        var worktree = worktreeFor(projectDir, followUp.NodeId);
        var session = profile.TakesSession ? Guid.NewGuid().ToString() : null;

        using (var claimed = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{followUp.NodeId}/claim",
                   new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag, session }, Json), Encoding.UTF8, "application/json")))
        {
            if (!claimed.IsSuccessStatusCode)
            {
                System.Console.WriteLine($"  could not claim '{followUp.NodeId}' for a resolve worker ({(int)claimed.StatusCode}) — trying again next round");
                return null;
            }
        }

        if (checkoutHeadBranch(projectDir, worktree, branch) is { } cannot)
        {
            System.Console.Error.WriteLine($"  no resolve worker for '{followUp.NodeId}': {cannot}");
            await release(http, input, followUp.NodeId);
            return null;
        }

        await spendFix(http, input, followUp);

        var since = _launched.GetValueOrDefault(followUp.NodeId);
        var mergedSince = FollowUps.MergedSince(nodes.SelectMany(x => x.Prs ?? []), followUp.PullRequest, followUp.Pr, since)
            .Select(x => $"#{x.Number}")
            .ToList();
        var text = FollowUps.Prompt(followUp, worktree, branch, mergedSince)
                   + $"\n{PersonChannel(_stoatUrl, input.PlanSlug, followUp.NodeId, input.AgentFlag, session, _mcpConfig is not null)}";
        if (profile.ReportsResult) text += $"\n{AgentFinalMessage.AskInstruction}";

        var errors = new List<string>();
        var model = modelFor(input, profile, followUp.NodeId);
        var launch = LauncherProfiles.Render(profile, text, input.BudgetUsdFlag, model.Model, session, input.AgentArgsFlag, errors, _mcpConfig,
            lean: input.LeanFlag, skillsDir: _lean?.PluginDir);
        if (errors.Count > 0)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"  cannot launch a resolve worker for '{followUp.NodeId}': {error}");
            await release(http, input, followUp.NodeId);
            return null;
        }

        var start = new ProcessStartInfo(launch.Command)
        {
            WorkingDirectory = worktree,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var (key, value) in AgentEnvironment.For(input.AgentEnvFlag, input.PlanSlug, followUp.NodeId, worktree)) start.Environment[key] = value;
        start.Environment[RunTag.Variable] = RunTag.For(input.PlanSlug, followUp.NodeId);
        publishesToStoat(start, worktree);
        foreach (var argument in launch.Arguments) start.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            System.Console.Error.WriteLine($"  could not start '{launch.Command}' as a resolve worker for '{followUp.NodeId}': {e.Message}");
            process = null;
        }

        if (process is null)
        {
            await release(http, input, followUp.NodeId);
            return null;
        }

        _questions.Remove(followUp.NodeId);
        _reports.Remove(followUp.NodeId);
        var log = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-agent-{followUp.NodeId}.log");
        var report = pipe(process, log, profile.ReportsResult, watch(followUp.NodeId));
        System.Console.WriteLine($"  ↻ '{followUp.NodeId}': {followUp.Problem} — its agent cannot be resumed, so a resolve worker rebases it on {branch} "
                                 + $"({followUp.Budget}{(followUp.GrantedBy is { } grantedBy ? $", granted by {grantedBy}" : "")}) · {model.Describe()} · in {worktree} · log: {log}");
        await declare(http, input, session, worktree, branch, $"resolve '{followUp.NodeId}' of plan '{input.PlanSlug}'");
        // This worker is the node's agent now: a later follow-up resumes it, where the launcher can.
        if (LauncherProfiles.Resume(profile, session, worktree) is { } resume) _agents[followUp.NodeId] = resume;
        return new RunningAgent(followUp.NodeId, followUp.Attempt, process, worktree, branch, report, FollowUp: true, Answered: followUp.GrantedBy is not null,
            Log: log, FollowUpKey: followUp.Key, Model: model.Model, FollowUpCause: followUp.Cause,
            Kind: followUp.WorkerKind, Session: session, MaxFixAttempts: followUp.MaxAttempts);
    }

    /// <summary>
    /// The node's worktree on the PR's head branch, at the PR's head (stoat#266), or why not. Only ever fast-forwards: a local branch or worktree
    /// with commits the PR lacks, or uncommitted changes, is left as it is for a person, since moving it would lose work.
    /// </summary>
    private static string? checkoutHeadBranch(string projectDir, string worktree, string branch)
    {
        var remote = $"origin/{branch}";
        if (!git(projectDir, $"fetch origin +refs/heads/{branch}:refs/remotes/{remote}")) return $"could not fetch {branch} from origin";

        if (Directory.Exists(worktree))
        {
            if (gitOutput(worktree, "rev-parse --abbrev-ref HEAD") != branch) return $"its worktree {worktree} is not on {branch}";
            if (gitOutput(worktree, "status --porcelain") is not "") return $"its worktree {worktree} has uncommitted changes";
            return git(worktree, $"merge --ff-only {remote}") ? null : $"its worktree has commits on {branch} the pull request's head lacks";
        }

        if (IntegrationBranch.BranchExists(projectDir, branch))
        {
            if (!git(projectDir, $"merge-base --is-ancestor {branch} {remote}")) return $"the local {branch} has commits the pull request's head lacks";
            if (!git(projectDir, $"worktree add \"{worktree}\" {branch}")) return $"could not check {branch} out at {worktree}";
            return git(worktree, $"merge --ff-only {remote}") ? null : $"could not move {branch} up to the pull request's head";
        }

        return git(projectDir, $"worktree add --track -b {branch} \"{worktree}\" {remote}") ? null : $"could not check {remote} out at {worktree}";
    }
}
