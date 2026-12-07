namespace CritterStack.Coordination.Merging;

// Merge-when-green (critterstack#39): an agent asks critterstack to merge a node's pull request once its checks are green. critterstack
// never merges on its own initiative: only at an agent's request, only a node a person set to merge-on-green, and through the `gh`
// command line with the current user's own permissions. One stream per node (`merge/{plan}/{node}`), folded into an inline
// MergeRequestRecord: the request and its withdrawal are ASSERTED (an agent's word), the attempt and its outcome are what critterstack did.

/// <summary>An agent asks for the node's PR to be merged once it is green. <paramref name="Pr"/> names one when the node has several.</summary>
public record MergeRequested(string Plan, string Node, int? Pr, string By, string? Session, DateTimeOffset At);

/// <summary>The request is taken back, by the agent or a person.</summary>
public record MergeRequestWithdrawn(string By, DateTimeOffset At);

/// <summary>critterstack ran the merge: exactly <paramref name="Head"/>, the head that went green, with the repository's <paramref name="Method"/>.</summary>
public record MergeAttempted(string Repository, int Pr, string Head, string Method, DateTimeOffset At);

/// <summary>The merge went through.</summary>
public record MergeSucceeded(int Pr, string Head, DateTimeOffset At);

/// <summary>
/// critterstack stopped: the merge command refused, or what the request was for no longer holds (a person took the node off merge-on-green,
/// the PR closed). It never retries: a person looks, and a new request starts again.
/// </summary>
public record MergeRefused(string Reason, DateTimeOffset At, int? Pr = null, string? Head = null);

/// <summary>Where a merge request stands.</summary>
public static class MergeRequestStates
{
    /// <summary>Asked for, and waiting for the PR to be green, mergeable and first in the merge order.</summary>
    public const string Waiting = "waiting";

    /// <summary>The merge command is running.</summary>
    public const string Merging = "merging";

    public const string Merged = "merged";

    /// <summary>Stopped, with the reason: a person's to look at.</summary>
    public const string Refused = "refused";

    public const string Withdrawn = "withdrawn";

    public static bool IsOpen(string state) => state is Waiting or Merging;
}

/// <summary>One node's merge request as it stands. The latest request replaces whatever came before it.</summary>
public class MergeRequestRecord
{
    public static string KeyFor(string plan, string node) => $"merge/{plan}/{node}";

    /// <summary>"merge/{plan}/{node}": the stream key.</summary>
    public string Id { get; set; } = null!;

    public string Plan { get; set; } = null!;
    public string Node { get; set; } = null!;
    public int? Pr { get; set; }
    public string By { get; set; } = null!;
    public string? Session { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public string State { get; set; } = MergeRequestStates.Waiting;

    /// <summary>Why it was refused or withdrawn; null otherwise.</summary>
    public string? Reason { get; set; }

    /// <summary>The PR, head and method of the last attempt; null before one.</summary>
    public string? Repository { get; set; }
    public int? AttemptedPr { get; set; }
    public string? Head { get; set; }
    public string? Method { get; set; }
    public DateTimeOffset? AttemptedAt { get; set; }

    /// <summary>When it reached merged, refused or withdrawn.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    public int Version { get; set; }

    public void Apply(MergeRequested e)
    {
        Id = KeyFor(e.Plan, e.Node);
        Plan = e.Plan;
        Node = e.Node;
        Pr = e.Pr;
        By = e.By;
        Session = e.Session;
        RequestedAt = e.At;
        State = MergeRequestStates.Waiting;
        Reason = null;
        Repository = null;
        AttemptedPr = null;
        Head = null;
        Method = null;
        AttemptedAt = null;
        EndedAt = null;
        Version++;
    }

    public void Apply(MergeRequestWithdrawn e)
    {
        State = MergeRequestStates.Withdrawn;
        Reason = $"withdrawn by {e.By}";
        EndedAt = e.At;
        Version++;
    }

    public void Apply(MergeAttempted e)
    {
        State = MergeRequestStates.Merging;
        Repository = e.Repository;
        AttemptedPr = e.Pr;
        Head = e.Head;
        Method = e.Method;
        AttemptedAt = e.At;
        Version++;
    }

    public void Apply(MergeSucceeded e)
    {
        State = MergeRequestStates.Merged;
        AttemptedPr = e.Pr;
        Head = e.Head;
        EndedAt = e.At;
        Version++;
    }

    public void Apply(MergeRefused e)
    {
        State = MergeRequestStates.Refused;
        Reason = e.Reason;
        AttemptedPr = e.Pr ?? AttemptedPr;
        Head = e.Head ?? Head;
        EndedAt = e.At;
        Version++;
    }
}
