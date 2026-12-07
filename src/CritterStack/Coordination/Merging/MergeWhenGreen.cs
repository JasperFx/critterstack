using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;

namespace CritterStack.Coordination.Merging;

/// <summary>A node's merge request as the card, <c>get_node</c> and <c>plan_status</c> carry it (critterstack#39).</summary>
/// <param name="State"><see cref="MergeRequestStates"/>: waiting, merging, merged, refused or withdrawn.</param>
/// <param name="Why">While waiting, what it waits for (<c>CI running on 1a2b3c4</c>), or that it merges on the next pass. Null otherwise.</param>
/// <param name="Reason">Why it was refused or withdrawn.</param>
/// <param name="Head">The head it merged, or tried to.</param>
public record MergeRequestView(
    string State, string By, DateTimeOffset RequestedAt, int? Pr, string? Why = null, string? Reason = null, string? Head = null,
    string? Method = null, DateTimeOffset? EndedAt = null)
{
    public static MergeRequestView Of(MergeRequestRecord record) => new(
        record.State, record.By, record.RequestedAt, record.AttemptedPr ?? record.Pr, Reason: record.Reason, Head: record.Head,
        Method: record.Method, EndedAt: record.EndedAt);
}

/// <summary>What merge-when-green does about one request, now.</summary>
public enum MergeStep
{
    /// <summary>Nothing to do: the request is over.</summary>
    None,

    /// <summary>Not yet: <see cref="MergeDecision.Why"/> says what it waits for.</summary>
    Wait,

    /// <summary>Merge <see cref="MergeDecision.Pr"/> at exactly <see cref="MergeDecision.Head"/>.</summary>
    Merge,

    /// <summary>The PR merged, by critterstack or anyone.</summary>
    Merged,

    /// <summary>Stop and hand it to a person: <see cref="MergeDecision.Why"/> says why.</summary>
    Refuse
}

public record MergeDecision(MergeStep Step, string? Why = null, string? Repository = null, int? Pr = null, string? Head = null, string? Method = null)
{
    public static MergeDecision Waiting(string why) => new(MergeStep.Wait, why);
    public static MergeDecision Refusing(string why, int? pr = null, string? head = null) => new(MergeStep.Refuse, why, Pr: pr, Head: head);
}

/// <summary>
/// Merge-when-green, decided (critterstack#39). Pure over a node's status, so the card's "why it waits" and the service's merge can never
/// disagree. A request merges only when every one of these holds: the node is merge-on-green (a person's word), its PR is open, not a draft
/// and mergeable, every check on its head is green (a check its repository lets be cancelled counts, critterstack#44; with CI off, a gate
/// standing in for it passed on that head), nobody asked for changes, every dependency is done, and no upstream PR in the merge order is
/// still open. A failing or running CI waits: a new push does not cancel the request, it waits for the new head. What can only be a
/// person's to sort out refuses: the node taken off merge-on-green, the PR closed, several open PRs and none named.
/// </summary>
public static class MergeWhenGreen
{
    /// <summary>The methods <c>gh pr merge</c> takes; a repository names its own, else <see cref="DefaultMethod"/>.</summary>
    public static readonly IReadOnlyList<string> Methods = ["merge", "squash", "rebase"];

    /// <summary>A merge commit: it keeps the PR's own commits and their authors.</summary>
    public const string DefaultMethod = "merge";

    /// <param name="upstream">The node's nearest upstream nodes with an open PR, as <see cref="MergeOrder.OpenUpstream"/> finds them, each with its PR.</param>
    /// <param name="method">The repository's declared merge method, or null for <see cref="DefaultMethod"/>.</param>
    public static MergeDecision Decide(MergeRequestRecord request, NodeStatusView node, IReadOnlyList<(string Node, int Pr)> upstream, string? method)
    {
        if (!MergeRequestStates.IsOpen(request.State)) return new MergeDecision(MergeStep.None);

        var (pr, problem) = pick(request, node);
        if (pr?.State == "merged") return new MergeDecision(MergeStep.Merged, Pr: pr.Number, Head: pr.HeadSha);

        // A merge in flight is the service's own: only a merge that landed or a person's word changes it.
        if (request.State == MergeRequestStates.Merging) return MergeDecision.Waiting($"merging #{request.AttemptedPr}");

        if (node.Merge != PlanWire.ToWire(MergePolicy.MergeOnGreen))
            return MergeDecision.Refusing($"{node.Id} is not set to merge-on-green: only a node a person set to merge-on-green is merged when green");
        if (problem is not null) return problem;
        if (pr is null) return MergeDecision.Waiting("no open PR yet");

        MergeDecision wait(string why) => new(MergeStep.Wait, why, Pr: pr.Number, Head: pr.HeadSha);

        if (pr.State == "closed") return MergeDecision.Refusing($"#{pr.Number} was closed without merging", pr.Number);
        if (pr.State == "draft") return wait($"#{pr.Number} is a draft");
        if (pr.HeadSha is not { } head) return wait($"#{pr.Number}'s head is not observed yet");

        var at = Short(head);
        if (pr.Conflicts) return wait($"#{pr.Number} conflicts with {pr.Base ?? "its base"}");
        if (pr.Mergeable is null) return wait($"GitHub is still working out whether #{pr.Number} can merge");

        if (ciWait(node, pr, head, at) is { } ci) return wait(ci);
        if (pr.Review == "changes_requested") return wait($"changes requested on #{pr.Number}");
        if (node.Unmet is { Count: > 0 } unmet) return wait($"waits on {string.Join(", ", unmet)}");
        if (upstream.Count > 0)
            return wait($"after {string.Join(", ", upstream.Select(x => $"#{x.Pr} ({x.Node})"))}: an upstream PR is still open");

        return new MergeDecision(MergeStep.Merge, $"#{pr.Number} is green at {at}: merging", RepositoryOf(pr.Url), pr.Number, head,
            method ?? DefaultMethod);
    }

    /// <summary>The view the status carries: the request as stored, with what it waits for while it waits.</summary>
    public static MergeRequestView View(MergeRequestRecord request, MergeDecision decision)
        => MergeRequestView.Of(request) with
        {
            Pr = request.AttemptedPr ?? request.Pr ?? decision.Pr,
            Why = request.State == MergeRequestStates.Waiting && decision.Step is MergeStep.Wait or MergeStep.Merge or MergeStep.Refuse
                ? decision.Why
                : null
        };

    /// <summary>How long a request that ended (merged or withdrawn) stays on its card.</summary>
    public static readonly TimeSpan ShownAfterEnding = TimeSpan.FromDays(1);

    /// <summary>A request is on its card while open, refused (until a person withdraws it or a new request replaces it) or for a day after it
    /// merged or was withdrawn.</summary>
    public static bool Shows(MergeRequestRecord request, DateTimeOffset now)
        => MergeRequestStates.IsOpen(request.State) || request.State == MergeRequestStates.Refused
           || request.EndedAt is { } ended && now - ended < ShownAfterEnding;

    /// <summary>A refused request is a person's to look at while the node still has a PR to land.</summary>
    public static bool Owes(NodeStatusView node)
        => node.MergeRequest is { State: MergeRequestStates.Refused } && node.Status != "done" && node.Prs?.Any(x => x.IsOpen) == true;

    /// <summary>"owner/name" from a PR's URL.</summary>
    public static string? RepositoryOf(string url)
        => url.Split('/') is [_, _, _, var owner, var name, "pull", ..] ? $"{owner}/{name}" : null;

    public static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;

    private static (PullRequestView? Pr, MergeDecision? Problem) pick(MergeRequestRecord request, NodeStatusView node)
    {
        var prs = node.Prs ?? [];
        var wanted = request.AttemptedPr ?? request.Pr;
        if (wanted is { } number)
        {
            return prs.FirstOrDefault(x => x.Number == number) is { } named
                ? (named, null)
                : (null, MergeDecision.Waiting($"#{number} is not one of {node.Id}'s PRs yet"));
        }

        var open = prs.Where(x => x.IsOpen).ToList();
        return open.Count switch
        {
            1 => (open[0], null),
            0 => (prs.FirstOrDefault(x => x.State == "merged"), null),
            _ => (null, MergeDecision.Refusing($"{node.Id} has {open.Count} open PRs ({string.Join(", ", open.Select(x => $"#{x.Number}"))}): ask again naming one"))
        };
    }

    private static string? ciWait(NodeStatusView node, PullRequestView pr, string head, string at)
    {
        if (node.CiOff is not null)
        {
            if (pr.ResolvedUntested) return $"#{pr.Number} resolved a conflict at {at} that no gate has tested";
            var stands = node.LocalGates?.Where(x => x.StandsIn).ToList() ?? [];
            if (stands.Any(x => x.State == Gates.LocalGateStates.Passed && string.Equals(x.Commit, head, StringComparison.OrdinalIgnoreCase))) return null;
            return stands.Count == 0
                ? $"CI is off for its repository and no gate stands in for it"
                : $"CI is off and {string.Join(" or ", stands.Select(x => x.Name))} has not passed on {at}";
        }

        return pr.Checks switch
        {
            "success" => null,
            "pending" or "expected" => $"CI running on {at}",
            "failure" or "error" => $"CI failing on {at}{(pr.FailedChecks is { Count: > 0 } failed ? $" ({FailedCheckWords.Of(failed)})" : "")}",
            _ => $"no CI on {at} yet"
        };
    }
}
