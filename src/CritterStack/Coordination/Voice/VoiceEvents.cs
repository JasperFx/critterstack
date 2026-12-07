using CritterStack.Coordination.Supervisor;

namespace CritterStack.Coordination.Voice;

/// <summary>One supervisor event as the voice says it.</summary>
public record SpokenEvent(string Kind, string Text, bool Urgent);

/// <summary>
/// The supervisor stream's events said aloud with no agent asking (critterstack#54), each kind a person turns on or off: CI finished on a PR,
/// a question for a person, a gate, a run or a progress that failed, a package published. A question and a failure go ahead of routine
/// reports. Pure: the event in, what to say out.
/// </summary>
public static class VoiceEvents
{
    public const string Ci = "ci";
    public const string Question = "question";
    public const string Failure = "failure";
    public const string Published = "published";

    /// <summary>Every kind, in the order the page lists them.</summary>
    public static readonly IReadOnlyList<string> Kinds = [Question, Failure, Ci, Published];

    /// <summary>What the voice says for an event, or null for one it never says.</summary>
    public static SpokenEvent? Of(SupervisorEvent e)
    {
        if (e.Type == SupervisorTypes.Snapshot) return null;

        return e.Kind switch
        {
            SupervisorKinds.ChecksPassed => new SpokenEvent(Ci, $"CI passed on {pr(e)}", false),
            SupervisorKinds.ChecksFailed => new SpokenEvent(Ci, $"CI failed on {pr(e)}", false),
            SupervisorKinds.NeedAppeared when e.Need == Plans.NodeNeeds.Question => new SpokenEvent(Question, $"a question for you on {node(e)}", true),
            SupervisorKinds.ProgressFinished when e.State == Progress.ProgressStates.Failed => new SpokenEvent(Failure, $"{e.Name ?? "a progress"} failed", true),
            SupervisorKinds.RunFinished when e.State is "failed" => new SpokenEvent(Failure, $"a test run failed{(e.Nodes.Count > 0 ? $" on {node(e)}" : "")}", true),
            SupervisorKinds.NodeStatus when e.State == "failed" => new SpokenEvent(Failure, $"{node(e)} failed", true),
            SupervisorKinds.MergeRefused => new SpokenEvent(Failure, $"critterstack did not merge {pr(e)}", true),
            SupervisorKinds.PackagePublished => new SpokenEvent(Published, $"{e.Package} {e.Version} published", false),
            _ => null
        };
    }

    /// <summary>"wolverine 6150": a repository's name and the PR's number, as a person would say them.</summary>
    private static string pr(SupervisorEvent e)
    {
        var repository = e.Repository?.Split('/').LastOrDefault() ?? "a pull request";
        return e.Pr is { } number ? $"{repository} {number}" : repository;
    }

    private static string node(SupervisorEvent e) => e.Nodes.FirstOrDefault() is { } first ? first.Node.Replace('-', ' ') : "a node";
}
