using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using JasperFx.Events;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Sessions;

// Session-memory capture, metadata depth. What a session DID, captured as it happens from
// Claude Code's own hooks: it started (and why: a fresh start, a resume, a clear, a compaction), it
// ended (and why), it committed, it opened a pull request. Not a transcript — "metadata depth first"
// is the decision of record, because transcripts are huge and giant payloads faulting wires is a
// scar this codebase already has.
//
// The rest of a session's memory is already somewhere else and is JOINED, not copied, by
// SessionJournalView: its claims and their notes (the claim streams name the session), the decisions
// and notes it recorded (memories in Session scope), and its test runs (AgentRuns).
//
// HOOKED, not asserted: Claude Code reports these, not the agent, so an agent cannot misreport them
// and a crashed agent's last hook still stands.

/// <param name="Source">Claude Code's own word for why: startup, resume, clear or compact.</param>
public record SessionBegan(string SessionId, string? Source, string? Cwd, string? Model, DateTimeOffset At);

/// <param name="Reason">Claude Code's own word: clear, logout, prompt_input_exit, other… — see
/// <see cref="SessionEndReasons"/> for which of them mean the process is gone.</param>
public record SessionEnded(string SessionId, string? Reason, DateTimeOffset At);

public record SessionCommitted(string SessionId, string Sha, string? Branch, string Subject, string? Cwd, DateTimeOffset At);

/// <param name="Title">The title the session gave it on <c>gh pr create --title</c>, when it said one (critterstack#74).</param>
public record SessionOpenedPullRequest(string SessionId, string Url, DateTimeOffset At, string? Title = null);

/// <summary>One thing a session did, as the journal keeps it.</summary>
public record JournalEntry(string Kind, DateTimeOffset At, string Title, string? Detail, string? Link);

/// <summary>
/// A session's journal — the inline snapshot of <c>journal/{sessionId}</c>, self-aggregating like
/// <see cref="AgentDeclaration"/>. What it holds is the hook-captured half only.
/// </summary>
public class SessionJournal
{
    public static string KeyFor(string sessionId) => $"journal/{sessionId}";

    public string Id { get; set; } = null!;
    public string SessionId { get; set; } = null!;
    public List<JournalEntry> Entries { get; set; } = new();
    public List<string> Commits { get; set; } = new();
    public List<string> PullRequests { get; set; } = new();

    public void Apply(SessionBegan e)
    {
        SessionId = e.SessionId;
        Entries.Add(new JournalEntry(JournalKinds.Started, e.At,
            e.Source is null or "startup" ? "started" : $"started ({e.Source})", e.Model, null));
    }

    public void Apply(SessionEnded e)
    {
        SessionId = e.SessionId;
        Entries.Add(new JournalEntry(JournalKinds.Ended, e.At, e.Reason is null ? "ended" : $"ended ({e.Reason})", null, null));
    }

    public void Apply(SessionCommitted e)
    {
        SessionId = e.SessionId;
        Commits.Add(e.Sha);
        Entries.Add(new JournalEntry(JournalKinds.Commit, e.At, e.Subject,
            e.Branch is null ? e.Sha : $"{e.Sha} on {e.Branch}", null));
    }

    public void Apply(SessionOpenedPullRequest e)
    {
        SessionId = e.SessionId;
        PullRequests.Add(e.Url);
        Entries.Add(new JournalEntry(JournalKinds.PullRequest, e.At,
            $"opened {SessionHooks.PullRequestName(e.Url)}{(e.Title is { Length: > 0 } title ? $": {title}" : "")}", null, e.Url));
    }
}

public static class JournalKinds
{
    public const string Started = "started";
    public const string Ended = "ended";
    public const string Commit = "commit";
    public const string PullRequest = "pull-request";
    public const string Claim = "claim";
    public const string Memory = "memory";
    public const string Run = "run";
}

/// <summary>
/// Reads Claude Code's hook payload — posted verbatim, the way the sidecars are written — into the
/// journal events it carries. Pure, so every shape it accepts and every one it ignores has a test.
/// </summary>
/// <remarks>
/// <para>
/// Most hooks carry nothing for the journal, and that is the ordinary answer: a PostToolUse for a
/// <c>ls</c> is not news. Commits and pull requests are read off what Bash PRINTED, not what was
/// typed: <c>git commit</c> that commits nothing prints no <c>[branch sha]</c> line and is no commit,
/// and a <c>gh pr create</c> that fails prints no URL.
/// </para>
/// </remarks>
public static partial class SessionHooks
{
    [GeneratedRegex(@"^\[(?<branch>[^\s\]]+)(?: \(root-commit\))? (?<sha>[0-9a-f]{7,40})\] (?<subject>.+)$", RegexOptions.Multiline)]
    private static partial Regex commitLine();

    [GeneratedRegex(@"https://github\.com/[\w.-]+/[\w.-]+/pull/\d+")]
    private static partial Regex pullRequestUrl();

    [GeneratedRegex(@"(^|[\s;&|(])git\s+(-C\s+\S+\s+)?commit\b")]
    private static partial Regex gitCommit();

    [GeneratedRegex(@"(^|[\s;&|(])gh\s+pr\s+create\b")]
    private static partial Regex ghPrCreate();

    // The title typed on `gh pr create`: --title "…", --title '…', -t "…" or --title=… (critterstack#74).
    [GeneratedRegex(@"(?:--title|-t)(?:\s+|=)(?:""(?<t>[^""]*)""|'(?<t>[^']*)'|(?<t>[^\s""'-][^\s]*))")]
    private static partial Regex prTitle();

    /// <summary>The session the payload is about, or null when it names none.</summary>
    public static string? SessionOf(JsonNode? payload) => text(payload, "session_id");

    public static IReadOnlyList<object> Read(JsonNode? payload, DateTimeOffset now)
    {
        var session = SessionOf(payload);
        if (session is null) return [];

        var cwd = text(payload, "cwd");
        switch (text(payload, "hook_event_name"))
        {
            case "SessionStart":
                return [new SessionBegan(session, text(payload, "source"), cwd, text(payload, "model"), now)];

            case "SessionEnd":
                return [new SessionEnded(session, text(payload, "reason"), now)];

            case "PostToolUse" when text(payload, "tool_name") == "Bash":
            {
                var command = payload?["tool_input"]?["command"] is JsonValue c && c.TryGetValue<string>(out var typed) ? typed : "";
                var output = outputOf(payload?["tool_response"]);
                var events = new List<object>();

                if (gitCommit().IsMatch(command))
                {
                    events.AddRange(commitLine().Matches(output).Select(m => (object)new SessionCommitted(
                        session, m.Groups["sha"].Value, m.Groups["branch"].Value, m.Groups["subject"].Value.Trim(), cwd, now)));
                }

                if (ghPrCreate().IsMatch(command))
                {
                    var title = prTitle().Match(command) is { Success: true } said ? said.Groups["t"].Value.Trim() : null;
                    events.AddRange(pullRequestUrl().Matches(output).Select(m => m.Value).Distinct()
                        .Select(url => (object)new SessionOpenedPullRequest(session, url, now, title is { Length: > 0 } ? title : null)));
                }

                return events;
            }

            default:
                return [];
        }
    }

    /// <summary>"owner/repo#n" for a pull request URL — what the journal names it.</summary>
    public static string PullRequestName(string url)
    {
        var parts = new Uri(url).AbsolutePath.Trim('/').Split('/');
        return parts is [var owner, var repo, "pull", var number] ? $"{owner}/{repo}#{number}" : url;
    }

    // A Bash response is an object with stdout and stderr in the payloads seen so far; a plain string
    // is read as the output itself rather than dropped.
    private static string outputOf(JsonNode? response) => response switch
    {
        JsonValue value when value.TryGetValue<string>(out var s) => s,
        JsonObject obj => string.Join("\n", new[] { text(obj, "stdout"), text(obj, "stderr"), text(obj, "output") }.Where(x => x is not null)),
        _ => ""
    };

    private static string? text(JsonNode? node, string name)
        => node?[name] is JsonValue value && value.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
}

/// <summary>A Claude Code hook payload, verbatim. <c>SessionJournalId</c> is the stream key, named so
/// by convention, so <c>[WriteModel]</c> finds it without being told.</summary>
public record RecordSessionHook(string SessionId, string Payload)
{
    public string SessionJournalId => SessionJournal.KeyFor(SessionId);
}

/// <summary>How many journal events a hook appended — zero is the common, correct answer.</summary>
public record SessionHookRecorded(int Appended);

public static class SessionJournalHandler
{
    public static SessionHookRecorded Handle(
        RecordSessionHook command,
        [WriteModel(Required = false)] IEventStream<SessionJournal> stream,
        DateTimeOffset now)
    {
        JsonNode? payload;
        try
        {
            payload = JsonNode.Parse(command.Payload);
        }
        catch (System.Text.Json.JsonException)
        {
            return new SessionHookRecorded(0);
        }

        var journal = stream.Aggregate;

        // A commit or pull request already in the journal is not news: the same output can reach
        // two hooks (a `git commit && git push` read twice), and a journal that listed it twice
        // would be wrong about what the session did.
        var news = SessionHooks.Read(payload, now).Where(e => e switch
        {
            SessionCommitted c => journal?.Commits.Contains(c.Sha) != true,
            SessionOpenedPullRequest p => journal?.PullRequests.Contains(p.Url) != true,
            _ => true
        }).ToList();

        foreach (var e in news) stream.AppendOne(e);
        return new SessionHookRecorded(news.Count);
    }
}
