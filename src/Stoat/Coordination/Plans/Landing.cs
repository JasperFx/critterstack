namespace Stoat.Coordination.Plans;

/// <summary>An issue node that reads done while a PR closing it is still open (stoat#261): the PR that is landing.</summary>
/// <param name="Pr">The open PR's number, in the node's repository: the first open one in GitHub's order.</param>
public record NodeLanding(int Pr);

/// <summary>
/// Landing (stoat#261, design #248 case 1.5): an issue node whose issue closed some other way, or that a person accepted as partial, while a
/// PR that closes it is still open. The node itself reads done, and its card says so; its DEPENDENTS read it as not done until the PR merges or
/// a person closes it, so they are never cut from a branch without its work (gotcha 24: <c>weasel-tfm</c> accepted with weasel#790 open, five
/// dependents cut from master without it). Pure.
/// </summary>
public static class Landing
{
    /// <summary>The PR a done issue node is still landing, or null.</summary>
    public static NodeLanding? Of(NodeStatusView view)
        => view is { Kind: "issue", Status: "done" } && view.Prs?.FirstOrDefault(x => x.IsOpen) is { } open ? new NodeLanding(open.Number) : null;

    /// <summary>Done as a dependency: done, and nothing still landing. What readiness, <see cref="NodeStatusView.Unmet"/> and a waiting card's
    /// blockers read; the node's own status stays done.</summary>
    public static bool Done(NodeStatusView view) => view.Status == "done" && view.Landing is null;

    /// <summary>"landing #790": the words a card, a readiness sentence and a stance carry.</summary>
    public static string Words(NodeLanding landing) => $"landing #{landing.Pr}";
}
