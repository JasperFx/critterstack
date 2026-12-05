using System.Text.Json.Nodes;
using Shouldly;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// session-memory capture at metadata depth. The hook reader decides what in Claude Code's
/// own payload is a fact about the session, and most payloads are not — each test is named for the
/// wrong answer it refuses.
/// </summary>
public class SessionJournalTests
{
    private static readonly DateTimeOffset now = new(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<object> read(object payload)
        => SessionHooks.Read(JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(payload)), now);

    private static object bash(string command, string stdout, string? session = "s1")
        => new
        {
            session_id = session, hook_event_name = "PostToolUse", cwd = "/code/critterstack", tool_name = "Bash",
            tool_input = new { command }, tool_response = new { stdout, stderr = "", interrupted = false }
        };

    [Fact]
    public void a_start_and_an_end_carry_claude_codes_own_reason()
    {
        read(new { session_id = "s1", hook_event_name = "SessionStart", source = "compact", cwd = "/code/critterstack", model = "claude-opus-5-5" })
            .ShouldBe([new SessionBegan("s1", "compact", "/code/critterstack", "claude-opus-5-5", now)]);

        read(new { session_id = "s1", hook_event_name = "SessionEnd", reason = "prompt_input_exit" })
            .ShouldBe([new SessionEnded("s1", "prompt_input_exit", now)]);
    }

    [Fact]
    public void a_commit_is_read_off_what_git_printed()
    {
        var events = read(bash("git add -A && git commit -q -F - <<'EOF'\nx\nEOF",
            "[main 0c2e2aa] Resident runners: registry (closes #77)\n 14 files changed"));

        events.ShouldBe([new SessionCommitted("s1", "0c2e2aa", "main", "Resident runners: registry (closes #77)", "/code/critterstack", now)]);
    }

    [Fact]
    public void a_git_commit_that_commits_nothing_is_no_commit()
    {
        read(bash("git commit -m wip", "On branch main\nnothing to commit, working tree clean")).ShouldBeEmpty();
    }

    [Fact]
    public void a_commit_line_printed_by_anything_but_git_commit_is_not_a_commit()
    {
        // `git log` output can look exactly like a commit line; only a commit makes one.
        read(bash("git show --oneline -s HEAD", "[main 0c2e2aa] an old subject")).ShouldBeEmpty();
    }

    [Fact]
    public void a_pull_request_is_the_url_gh_printed()
    {
        read(bash("gh pr create --title x --body-file -", "https://github.com/JasperFx/critterstack/pull/86\n"))
            .ShouldBe([new SessionOpenedPullRequest("s1", "https://github.com/JasperFx/critterstack/pull/86", now, "x")]);

        read(bash("gh pr create --title x", "pull request create failed: GraphQL: No commits")).ShouldBeEmpty();
    }

    [Fact]
    public void a_pull_request_carries_the_title_it_was_given_when_the_command_says_one()
    {
        // critterstack#74: the Timeline's "opened JasperFx/wolverine#6179" gave only the number.
        const string url = "https://github.com/JasperFx/wolverine/pull/6179\n";
        read(bash("gh pr create --title \"Inbox partitioning regression\" --body-file -", url)).Cast<SessionOpenedPullRequest>().Single().Title
            .ShouldBe("Inbox partitioning regression");
        read(bash("gh pr create -t 'Fix the inbox'", url)).Cast<SessionOpenedPullRequest>().Single().Title.ShouldBe("Fix the inbox");
        read(bash("gh pr create --fill", url)).Cast<SessionOpenedPullRequest>().Single().Title.ShouldBeNull();
    }

    [Fact]
    public void every_other_hook_records_nothing()
    {
        read(bash("ls -la", "total 0")).ShouldBeEmpty();
        read(new { session_id = "s1", hook_event_name = "PostToolUse", tool_name = "Edit", tool_input = new { file_path = "a" } }).ShouldBeEmpty();
        read(new { session_id = "s1", hook_event_name = "Notification", message = "Claude needs your permission" }).ShouldBeEmpty();
        read(new { hook_event_name = "SessionStart", source = "startup" }).ShouldBeEmpty(); // names no session
    }

    [Fact]
    public void a_response_given_as_plain_text_is_still_read()
    {
        read(new
        {
            session_id = "s1", hook_event_name = "PostToolUse", tool_name = "Bash",
            tool_input = new { command = "git commit -am fix" }, tool_response = "[fix-x 1a2b3c4] Fix the thing"
        }).ShouldHaveSingleItem().ShouldBeOfType<SessionCommitted>().Sha.ShouldBe("1a2b3c4");
    }

    [Fact]
    public void a_pull_request_is_named_owner_repo_and_number()
    {
        SessionHooks.PullRequestName("https://github.com/JasperFx/critterstack/pull/86").ShouldBe("JasperFx/critterstack#86");
    }

    [Fact]
    public void the_journal_joins_claims_memories_and_runs_in_time_order_and_says_where_each_came_from()
    {
        var journal = new SessionJournal();
        journal.Apply(new SessionBegan("s1", "startup", "/code/critterstack", null, now));
        journal.Apply(new SessionCommitted("s1", "0c2e2aa", "main", "A commit", "/code/critterstack", now.AddMinutes(20)));

        var claims = new[]
        {
            new NodeClaim { Id = "p/n", Plan = "p", NodeId = "n", Agent = "a", Session = "s1", ClaimedAt = now.AddMinutes(5), Note = "on it" },
            new NodeClaim { Id = "p/m", Plan = "p", NodeId = "m", Agent = "b", Session = "someone-else", ClaimedAt = now.AddMinutes(6) },
        };
        var memories = new[] { new MemoryRecord { Id = "d", MemoryId = "d", Title = "Chose SSE", Kind = MemoryKind.Decision, CreatedAt = now.AddMinutes(10) } };
        var runs = new[] { new AgentRunView(new LaneRunView(Guid.NewGuid(), "CritterStack.Specs", "main", "passed", 3, 0, now.AddMinutes(15), now.AddMinutes(16)), "session") };

        var view = SessionJournals.For("s1", journal, claims, memories, runs);

        view.Lines.Select(l => (l.Kind, l.Source)).ShouldBe([
            (JournalKinds.Started, "hook"),
            (JournalKinds.Claim, "claim"),
            (JournalKinds.Memory, "memory"),
            (JournalKinds.Run, "run"),
            (JournalKinds.Commit, "hook"),
        ]);
        view.Lines[1].Detail.ShouldBe("on it");
        view.Lines[2].Detail.ShouldBe("decision");
    }
}
