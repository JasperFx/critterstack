using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Progress;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.Timeline;

/// <summary>
/// One line of the Timeline page (critterstack#52): what an agent on this machine did or said, newest first.
/// </summary>
/// <param name="Kind"><c>progress</c>, <c>run</c>, <c>claim</c>, <c>gate</c>, <c>journal</c> (a commit or a PR a hook saw) or <c>question</c>.</param>
/// <param name="Provenance"><c>asserted</c> (an agent's or a person's word) or <c>observed</c>, as the plan's Activity says it.</param>
/// <param name="Session">The agent session behind the line, when known.</param>
/// <param name="Agent">That session's title (its name, else its short id), or whoever the line names.</param>
/// <param name="Link">Where the thing lives: a run's console page, a PR, a commit.</param>
/// <param name="Tone"><c>passed</c>, <c>failed</c> or <c>running</c> when the line has one.</param>
/// <param name="Progress">The progress a <c>progress</c> line is about, whose tree the page opens.</param>
public record AgentTimelineLine(
    DateTimeOffset At, string Kind, string Provenance, string Summary, string? Session = null, string? Agent = null,
    string? Repository = null, string? Plan = null, string? Node = null, string? Link = null, string? Tone = null,
    string? Progress = null, Guid? Run = null,
    // A run line's suite, so the page can fold a session's runs that follow one another into one line (critterstack#67).
    string? Suite = null,
    // The plans the line is tied to (critterstack#76), what the page's plan filter and colour stripe read: its own plan; a run's tagged
    // plan; else, for a session's line, the plans it holds a claim in or leads, as the supervisor stream's plan filter does (#25).
    IReadOnlyList<string>? Plans = null);

/// <summary>One plan's Activity lines with what the Timeline needs beside them: the plan, and each node's repository.</summary>
public record PlanActivity(string Plan, IReadOnlyList<TimelineEntry> Entries, IReadOnlyDictionary<string, string?> Repositories);

/// <summary>
/// The Timeline page (critterstack#52), pure: every agent's progress, runs, claims and reports, commits and PRs and questions, newest
/// first, each naming its agent, its repository and its plan node when it has them. Built from the same pieces as the plan page's
/// Activity (<see cref="PlanTimeline"/>) for claims and gate runs, so the two never disagree about a line they both show.
/// </summary>
public static class AgentTimeline
{
    public const int DefaultLimit = 500;

    public static IReadOnlyList<AgentTimelineLine> Build(
        IReadOnlyList<PlanActivity> plans,
        IEnumerable<ProgressRecord> progress,
        IEnumerable<BobcatRun> runs,
        IEnumerable<NodeClaim> claims,
        IEnumerable<SessionJournal> journals,
        IEnumerable<AgentSessionObservation> sessions,
        Func<string, string?>? repositoryOfRun = null,
        int limit = DefaultLimit,
        // A pull request's title as the GitHub sweep last read it, by "owner/repo#n" (critterstack#74): what an "opened" line says when the
        // hook did not see the title typed.
        Func<string, string?>? prTitleOf = null,
        // The active plans' slugs, to read a run's tag; and each session's plans (it holds a claim in them or leads them).
        IReadOnlySet<string>? activePlans = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? sessionPlans = null)
    {
        var known = sessions.GroupBy(x => x.SessionId).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        // A session the roster knows is its name, else its short id; one it never saw is no name at all (critterstack#67): the page says
        // "unknown session" with the id in its tip, where a raw id read as an agent's name.
        string? agentOf(string? session, string? fallback = null)
            => session is null ? fallback
                : known.GetValueOrDefault(session) is { } seen ? seen.Name ?? fallback ?? shortId(session)
                : fallback;
        string? repositoryOf(string? session) => session is null ? null : known.GetValueOrDefault(session)?.Repository;

        var lines = new List<AgentTimelineLine>();

        // Claims, releases, reports and gate runs: the plan's own Activity lines, with the plan and the node's repository.
        foreach (var plan in plans)
        {
            foreach (var entry in plan.Entries.Where(x => x.Source is "claim" or "gate"))
            {
                lines.Add(new AgentTimelineLine(entry.At, entry.Source, entry.Provenance, entry.Summary, entry.Session,
                    agentOf(entry.Session, entry.By), entry.Node is { } node ? plan.Repositories.GetValueOrDefault(node) : null,
                    plan.Plan, entry.Node, entry.Link, entry.Tone, Run: entry.Run));
            }
        }

        // Questions asked and answered, on the claim that carries them.
        foreach (var claim in claims)
        {
            var repository = plans.FirstOrDefault(x => x.Plan == claim.Plan)?.Repositories.GetValueOrDefault(claim.NodeId);
            foreach (var question in claim.Questions)
            {
                lines.Add(new AgentTimelineLine(question.AskedAt, "question", "asserted", $"asked: {question.Text}", question.Session,
                    agentOf(question.Session, question.Agent), repository ?? repositoryOf(question.Session), claim.Plan, claim.NodeId));
                if (question is { AnsweredAt: { } answered, Answer: { } answer })
                {
                    lines.Add(new AgentTimelineLine(answered, "question", "asserted",
                        $"answered{(question.AnsweredByLead ? " by the lead" : "")}: {answer}", question.Session,
                        question.AnsweredBy ?? agentOf(question.Session), repository ?? repositoryOf(question.Session), claim.Plan, claim.NodeId));
                }
            }
        }

        // Bobcat runs, with the session that started them: one line at the start saying where it stands now.
        foreach (var run in runs.Where(x => x.StartedAt is not null))
        {
            var state = NodeRuns.StateOf(run);
            var summary = state switch
            {
                "running" => $"{run.Suite} running",
                "passed" => $"{run.Suite} passed",
                RunVerdicts.Empty => $"{run.Suite}: {RunVerdicts.NothingRan}",
                "orphaned" => $"{run.Suite} stopped without finishing",
                _ => $"{run.Suite} failed{(run.Failed is > 0 ? $" ({run.Failed} failed)" : "")}"
            };
            lines.Add(new AgentTimelineLine(run.StartedAt!.Value, "run", "observed", summary + (run.Tag is { } tag ? $" · {tag}" : ""), run.Session,
                agentOf(run.Session), repositoryOfRun?.Invoke(run.RunId.ToString()) ?? repositoryOf(run.Session), null, null,
                NodeRuns.Href(run.RunId), state == "orphaned" ? "failed" : state, Run: run.RunId, Suite: run.Suite));
        }

        // Progress: its start, each step starting and finishing, its messages and its finish. An agent's word, or its script's.
        foreach (var record in progress)
        {
            var agent = agentOf(record.Session, record.By);
            var repository = record.Repository ?? repositoryOf(record.Session);
            AgentTimelineLine line(DateTimeOffset at, string summary, string? tone = null)
                => new(at, "progress", "asserted", summary, record.Session, agent, repository, record.Plan, record.Node, null, tone, record.ProgressId);

            lines.Add(line(record.StartedAt, $"{record.Name} started ({record.Steps.Count} steps)", "running"));
            foreach (var step in record.Steps)
            {
                if (step.StartedAt is { } started && step.FinishedAt != started) lines.Add(line(started, $"{record.Name}: {step.Title} started", "running"));
                if (step.FinishedAt is { } finished)
                {
                    lines.Add(line(finished, $"{record.Name}: {step.Title} {step.State}{(step.Note is { } note ? $" ({note})" : "")}",
                        step.State == ProgressStates.Failed ? "failed" : "passed"));
                }
            }

            foreach (var said in record.Lines.Where(x => x.At != record.FinishedAt || x.Step is not null))
            {
                var about = said.Step is { } id ? record.Step(id)?.Title ?? id : null;
                lines.Add(line(said.At, $"{record.Name}{(about is null ? "" : $": {about}")}: “{said.Message}”"));
            }

            if (record.FinishedAt is { } done)
            {
                // Only the finish's own message: an earlier one is a line of its own.
                var said = record.Lines.LastOrDefault(x => x.At == done && x.Step is null)?.Message;
                lines.Add(line(done, $"{record.Name} finished {record.State}{(said is { } m ? $": {m}" : "")}",
                    record.State == ProgressStates.Done ? "passed" : "failed"));
            }
        }

        // Commits and pull requests, from the session journals (the hooks saw them).
        foreach (var journal in journals.Where(x => x.SessionId is not null))
        {
            foreach (var entry in journal.Entries.Where(x => x.Kind is JournalKinds.Commit or JournalKinds.PullRequest))
            {
                var summary = entry.Kind == JournalKinds.Commit ? $"committed {entry.Detail ?? ""}: {entry.Title}".Replace("committed : ", "committed: ")
                    : !entry.Title.Contains(": ") && entry.Link is { } url && prTitleOf?.Invoke(SessionHooks.PullRequestName(url)) is { Length: > 0 } title
                        ? $"{entry.Title}: {title}"
                        : entry.Title;
                lines.Add(new AgentTimelineLine(entry.At, "journal", "observed", summary, journal.SessionId, agentOf(journal.SessionId),
                    repositoryOf(journal.SessionId), Link: entry.Link));
            }
        }

        var tags = runs.ToDictionary(x => x.RunId, x => x.Tag);
        IReadOnlyList<string>? plansOf(AgentTimelineLine line)
        {
            if (line.Plan is { } own) return [own];
            if (line.Run is { } run && tags.GetValueOrDefault(run) is { } tag && tag.Split('/')[0] is var slug && activePlans?.Contains(slug) == true)
                return [slug];
            return line.Session is { } session && sessionPlans?.GetValueOrDefault(session) is { Count: > 0 } held ? held : null;
        }

        return lines.OrderByDescending(x => x.At).Take(limit).Select(x => x with { Plans = plansOf(x) }).ToList();
    }

    private static string shortId(string session) => session.Length > 8 ? session[..8] : session;
}
