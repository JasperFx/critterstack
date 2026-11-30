using System.Text;
using System.Text.Json;
using Stoat.Coordination.Leads;

namespace Stoat.Coordination.Runner;

/// <summary>
/// A question parks the node, not the attempt (stoat#264): what an exited agent left open is kept on the plan, and an attempt that ended on
/// a person's question is given back. Every decision is <see cref="QuestionAttempts"/>'s; this is the HTTP.
/// </summary>
public partial class RunPlanCommand
{
    /// <summary>What a reaped agent's attempt was, until it is judged: what to give back if it ended on a person's question.</summary>
    private sealed record EndedAttempt(int Attempt, bool FollowUp, string? FollowUpKey, string? FollowUpCause = null);

    private readonly Dictionary<string, EndedAttempt> _ended = new(StringComparer.Ordinal);

    /// <summary>Where each question carried from an exited agent's claim waits (<c>lead</c> or <c>person</c>), until its attempt is judged.</summary>
    private readonly Dictionary<string, string> _carried = new(StringComparer.Ordinal);

    /// <summary>
    /// An agent that exits while parked on <c>ask_person</c> leaves its question on its claim, and a question dies with its claim (stoat#114).
    /// So before the runner releases the claim it keeps the question on the plan (stoat#230's <c>NodeQuestionRaised</c>), with the marking it
    /// was asked with and what resumes the agent: the node then waits for the answer, which resumes this session. Returns where it waits,
    /// or null when there was nothing open, or the server would not keep it.
    /// </summary>
    private async Task<string?> carryOpenQuestion(HttpClient http, RunPlanInput input, JsonElement? served, RunningAgent agent)
    {
        if (served is not { ValueKind: JsonValueKind.Object } node
            || text(node, "questionSource") != "claim" || text(node, "claimedBy") != input.AgentFlag) return null;
        if (!node.TryGetProperty("question", out var question) || question.ValueKind != JsonValueKind.Object
            || text(question, "answer") is not null || text(question, "text") is not { } asked) return null;

        var options = question.TryGetProperty("options", out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList()
            : null;
        var resume = _agents.GetValueOrDefault(agent.NodeId);
        var body = new
        {
            agent = input.AgentFlag, text = QuestionAttempts.CarriedText(asked, options, text(question, "recommended")), asked = true,
            session = resume?.Session ?? text(question, "session"), worktree = agent.Worktree, host = Environment.MachineName, resume = resume?.Command,
            needs = text(question, "needs")
        };
        try
        {
            using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{agent.NodeId}/agent-question",
                new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode)
            {
                System.Console.Error.WriteLine($"  could not keep the open question on '{agent.NodeId}' on the plan ({(int)response.StatusCode}) — it goes with the claim");
                return null;
            }
        }
        catch (HttpRequestException e)
        {
            System.Console.Error.WriteLine($"  could not keep the open question on '{agent.NodeId}' on the plan ({e.Message}) — it goes with the claim");
            return null;
        }

        var route = text(node, "questionRoute") ?? QuestionRoutes.Person;
        System.Console.WriteLine($"  ? '{agent.NodeId}': its agent exited with its question still open — kept on the plan for {(route == QuestionRoutes.Lead ? "the plan's lead" : "a person")}; the answer resumes it");
        return route;
    }

    /// <summary>The node as the status serves it as its agent exits, before the claim goes: what the reap reads (stoat#264, #265).</summary>
    private static async Task<JsonElement?> servedNode(HttpClient http, RunPlanInput input, string nodeId)
    {
        if (await fetchJson(http, $"api/plans/{input.PlanSlug}/status") is not { } status
            || !status.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array) return null;

        var node = nodes.EnumerateArray().FirstOrDefault(x => text(x, "id") == nodeId);
        return node.ValueKind == JsonValueKind.Object ? node : null;
    }

    /// <summary>
    /// Link the PRs an issue node's worker opened (stoat#265): the session's journal, else a final result naming exactly one PR in the node's
    /// repository (<see cref="PrLinks.ToLink"/>). A worker that passed <c>report_node</c>'s <c>pr</c> already did; the same PR appends nothing.
    /// </summary>
    private async Task linkPullRequests(HttpClient http, RunPlanInput input, JsonElement? served, RunningAgent agent, AgentReport? report)
    {
        if (served is not { ValueKind: JsonValueKind.Object } node || text(node, "kind") != "issue"
            || text(node, "ref") is not { } reference || reference.LastIndexOf('#') is not (> 0 and var hash)) return;

        var repo = reference[..hash];
        var session = report?.Session ?? _agents.GetValueOrDefault(agent.NodeId)?.Session;
        var opened = new List<string>();
        if (session is { Length: > 0 } && await fetchJson(http, $"api/agents/{Uri.EscapeDataString(session)}/journal") is { } journal
            && journal.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
        {
            opened.AddRange(lines.EnumerateArray().Where(x => text(x, "kind") == "pull-request").Select(x => text(x, "link")).OfType<string>());
        }

        foreach (var pr in PrLinks.ToLink(repo, opened, report?.Result))
        {
            try
            {
                using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{agent.NodeId}/linked-pr",
                    new StringContent(JsonSerializer.Serialize(new { number = pr.Number, repo = pr.Repo, url = pr.Url, by = input.AgentFlag }, Json),
                        Encoding.UTF8, "application/json"));
                if (response.IsSuccessStatusCode
                    && JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync()) is { ValueKind: JsonValueKind.Object } answer
                    && answer.TryGetProperty("changed", out var changed) && changed.ValueKind == JsonValueKind.True)
                    System.Console.WriteLine($"  ⇄ '{agent.NodeId}': linked {pr.Repo}#{pr.Number}, the PR its agent opened — its CI and merge policy are read now");
            }
            catch (HttpRequestException)
            {
                // The worker's report_node pr is the other way in; the PR is not lost, only unlinked.
            }
        }
    }

    /// <summary>An attempt that ended on a person's question spends nothing (stoat#264), exactly as a usage limit's does (stoat#144).</summary>
    private async Task giveBack(HttpClient http, RunPlanInput input, string nodeId, EndedAttempt? ended, Dictionary<string, int> attempts)
    {
        if (ended is null) return;
        if (ended.FollowUp)
        {
            await giveBackFix(http, input, nodeId, ended.FollowUpKey, ended.FollowUpCause);
        }
        else if (ended.Attempt > 0 && attempts.TryGetValue(nodeId, out var tried))
        {
            attempts[nodeId] = Math.Max(0, tried - 1);
        }

        System.Console.WriteLine($"  ⏸ '{nodeId}' ended on a question for a person — it waits for the answer; no attempt spent");
    }
}
