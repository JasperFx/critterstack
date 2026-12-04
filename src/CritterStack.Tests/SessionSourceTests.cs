using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// A throwaway <c>~/.claude</c>: the session files, transcripts and sub-agent sidecars the real
/// source reads, laid out the way Claude Code lays them out. The source's whole job is turning
/// this directory shape into observations, so the directory shape is what the tests drive it with —
/// the one thing a temp directory cannot fake is process liveness, which is exactly why
/// <see cref="IProcessProbe"/> is its own seam.
/// </summary>
public sealed class ClaudeDirectory : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "critterstack-claude-" + Guid.NewGuid().ToString("N"));

    private readonly Dictionary<int, bool> _alive = new();

    public ClaudeDirectory()
    {
        Directory.CreateDirectory(Path.Combine(Root, "sessions"));
        Directory.CreateDirectory(Path.Combine(Root, "projects"));
    }

    public IProcessProbe Probe => new FakeProbe(_alive);

    /// <summary>Write a <c>sessions/{pid}.json</c> and say whether that process is still there.</summary>
    public ClaudeDirectory Session(
        string sessionId, int pid, string cwd, bool alive, string? status = null, string? name = null,
        DateTimeOffset? startedAt = null, string? waitingFor = null)
    {
        _alive[pid] = alive;

        var json = JsonSerializer.Serialize(new
        {
            pid,
            sessionId,
            cwd,
            startedAt = (startedAt ?? DateTimeOffset.UtcNow.AddHours(-1)).ToUnixTimeMilliseconds(),
            procStart = "Fri Aug 28 09:00:00 2026",
            waitingFor,
            version = "2.1.238",
            kind = "interactive",
            entrypoint = "cli",
            name,
            status
        });

        File.WriteAllText(Path.Combine(Root, "sessions", $"{pid}.json"), json);
        return this;
    }

    /// <summary>Write the session's transcript, in the project directory Claude Code would use.</summary>
    public ClaudeDirectory Transcript(string sessionId, string cwd, params string[] lines)
    {
        var directory = Path.Combine(Root, "projects", ClaudeFileSessionSource.EncodeProjectDirectory(cwd));
        Directory.CreateDirectory(directory);
        File.WriteAllLines(Path.Combine(directory, $"{sessionId}.jsonl"), lines);
        return this;
    }

    /// <summary>Drop a sub-agent's meta + transcript beside the parent's, as a Task run does.</summary>
    public ClaudeDirectory SubAgent(string sessionId, string cwd, string agentId, string type, string description)
    {
        var directory = Path.Combine(
            Root, "projects", ClaudeFileSessionSource.EncodeProjectDirectory(cwd), sessionId, "subagents");
        Directory.CreateDirectory(directory);

        File.WriteAllText(Path.Combine(directory, $"agent-{agentId}.meta.json"),
            JsonSerializer.Serialize(new { agentType = type, description, toolUseId = "toolu_x", spawnDepth = 1 }));
        File.WriteAllText(Path.Combine(directory, $"agent-{agentId}.jsonl"), "{}");
        return this;
    }

    /// <summary>A real git working tree at <paramref name="path"/> — a <c>.git</c> directory is
    /// all <see cref="ClaudeFileSessionSource.LocateTree"/> looks for.</summary>
    public string Tree(string path, bool worktree = false)
    {
        var full = worktree
            ? Path.Combine(Root, "trees", path, ".claude", "worktrees", "wt")
            : Path.Combine(Root, "trees", path);

        Directory.CreateDirectory(full);
        if (worktree) File.WriteAllText(Path.Combine(full, ".git"), "gitdir: elsewhere");
        else Directory.CreateDirectory(Path.Combine(full, ".git"));

        return full;
    }

    public ClaudeFileSessionSource Source(TimeSpan? window = null)
        => new(Root, Probe, window ?? TimeSpan.FromMinutes(5), NullLogger<ClaudeFileSessionSource>.Instance);

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { }
    }

    private sealed class FakeProbe(Dictionary<int, bool> alive) : IProcessProbe
    {
        public bool IsAlive(int pid, string? procStart) => alive.GetValueOrDefault(pid);
    }
}

public static class Transcripts
{
    public static string Assistant(string text, DateTimeOffset at, string branch = "main")
        => JsonSerializer.Serialize(new
        {
            type = "assistant",
            timestamp = at,
            gitBranch = branch,
            message = new { content = new object[] { new { type = "text", text } } }
        });

    public static string ToolUse(string name, DateTimeOffset at, string branch = "main")
        => JsonSerializer.Serialize(new
        {
            type = "assistant",
            timestamp = at,
            gitBranch = branch,
            message = new { content = new object[] { new { type = "tool_use", id = "toolu_1", name } } }
        });

    public static string User(string text, DateTimeOffset at, string branch = "main")
        => JsonSerializer.Serialize(new
        {
            type = "user",
            timestamp = at,
            gitBranch = branch,
            message = new { content = new object[] { new { type = "text", text } } }
        });

    public static string Interrupted(DateTimeOffset at, string branch = "main")
        => User(TranscriptTail.InterruptMarker + "]", at, branch);

    /// <summary>The bookkeeping lines a real transcript is full of — no timestamp, no message.</summary>
    public static string Noise(string sessionId)
        => JsonSerializer.Serialize(new { type = "mode", mode = "normal", sessionId });
}

public class TranscriptTailTests
{
    private static readonly DateTimeOffset At = new(2026, 8, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void a_finished_assistant_turn_is_not_mid_turn()
    {
        var tail = TranscriptTail.Parse(
            string.Join('\n', Transcripts.User("go", At), Transcripts.Assistant("done", At)), dropFirstLine: false);

        tail.MidTurn.ShouldBeFalse();
        tail.Interrupted.ShouldBeFalse();
        tail.Branch.ShouldBe("main");
        tail.LastActivityAt.ShouldBe(At);
    }

    [Fact]
    public void an_outstanding_tool_call_is_mid_turn()
    {
        var tail = TranscriptTail.Parse(
            string.Join('\n', Transcripts.User("go", At), Transcripts.ToolUse("Bash", At)), dropFirstLine: false);

        tail.MidTurn.ShouldBeTrue();
    }

    [Fact]
    public void the_interrupt_marker_ends_the_turn_and_is_remembered()
    {
        var tail = TranscriptTail.Parse(
            string.Join('\n', Transcripts.ToolUse("Bash", At), Transcripts.Interrupted(At)), dropFirstLine: false);

        tail.Interrupted.ShouldBeTrue();
        tail.MidTurn.ShouldBeFalse();
    }

    [Fact]
    public void an_assistant_turn_after_an_interrupt_clears_it()
    {
        var tail = TranscriptTail.Parse(
            string.Join('\n', Transcripts.Interrupted(At), Transcripts.User("carry on", At), Transcripts.Assistant("ok", At)),
            dropFirstLine: false);

        tail.Interrupted.ShouldBeFalse();
        tail.MidTurn.ShouldBeFalse();
    }

    [Fact]
    public void bookkeeping_lines_do_not_make_a_session_look_mid_turn()
    {
        var tail = TranscriptTail.Parse(
            string.Join('\n', Transcripts.Assistant("done", At), Transcripts.Noise("s"), Transcripts.Noise("s")),
            dropFirstLine: false);

        tail.MidTurn.ShouldBeFalse();
    }

    [Fact]
    public void a_torn_line_costs_that_line_and_nothing_else()
    {
        var tail = TranscriptTail.Parse(
            string.Join('\n', Transcripts.Assistant("done", At), "{\"type\":\"assist"), dropFirstLine: false);

        tail.LastActivityAt.ShouldBe(At);
        tail.MidTurn.ShouldBeFalse();
    }

    [Fact]
    public void dropping_the_first_line_skips_the_fragment_a_tail_read_starts_on()
    {
        var tail = TranscriptTail.Parse(
            string.Join('\n', Transcripts.ToolUse("Bash", At), Transcripts.Assistant("done", At)), dropFirstLine: true);

        // The tool_use line was the fragment; only the completed turn is real.
        tail.MidTurn.ShouldBeFalse();
    }

    [Fact]
    public void nothing_readable_is_empty_rather_than_a_guess()
    {
        TranscriptTail.Parse("", dropFirstLine: false).IsEmpty.ShouldBeTrue();
        TranscriptTail.Parse("not json at all", dropFirstLine: false).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void reads_only_the_tail_of_a_long_transcript()
    {
        var path = Path.Combine(Path.GetTempPath(), "critterstack-tail-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var filler = Enumerable.Range(0, 4000).Select(_ => Transcripts.Noise("s"));
            File.WriteAllLines(path, filler.Append(Transcripts.Assistant("the last word", At)));

            new FileInfo(path).Length.ShouldBeGreaterThan(8 * 1024);

            var tail = TranscriptTail.Read(path, 8 * 1024);
            tail.LastActivityAt.ShouldBe(At);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class SessionSourceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public async Task a_busy_live_session_is_running()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("bobcat");

        claude.Session("s1", 100, tree, alive: true, status: "busy", name: "bobcat-work")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", Now));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();

        session.SessionId.ShouldBe("s1");
        session.State.ShouldBe(SessionStates.Running);
        session.StopCause.ShouldBeNull();
        session.Name.ShouldBe("bobcat-work");
        session.Branch.ShouldBe("main");
        session.Project.ShouldBe("bobcat");
        session.Tree.ShouldBe(tree);
        session.TreeExists.ShouldBeTrue();
    }

    [Fact]
    public async Task an_idle_live_session_is_idle()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("bobcat");

        claude.Session("s1", 100, tree, alive: true, status: "idle")
            .Transcript("s1", tree, Transcripts.Assistant("done", Now));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();
        session.State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public async Task a_session_killed_mid_tool_call_stopped_with_that_cause()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("marten");

        claude.Session("s1", 100, tree, alive: false, status: "busy")
            .Transcript("s1", tree, Transcripts.User("go", Now), Transcripts.ToolUse("Bash", Now));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();

        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.KilledMidTurn);
    }

    [Fact]
    public async Task a_session_a_user_stopped_is_distinguishable_from_one_that_crashed()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("marten");

        claude.Session("s1", 100, tree, alive: false, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", Now), Transcripts.Interrupted(Now));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();

        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.UserInterrupted);
    }

    [Fact]
    public async Task a_session_that_finished_and_exited_reads_as_an_ordinary_end()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("marten");

        claude.Session("s1", 100, tree, alive: false, status: "idle")
            .Transcript("s1", tree, Transcripts.Assistant("all done", Now));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();
        session.StopCause.ShouldBe(StopCauses.EndedIdle);
    }

    [Fact]
    public async Task a_dead_session_with_no_transcript_says_unknown_rather_than_inventing_a_cause()
    {
        using var claude = new ClaudeDirectory();
        claude.Session("s1", 100, claude.Tree("marten"), alive: false);

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();

        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.Unknown);
    }

    [Fact]
    public async Task a_live_session_with_no_status_falls_back_to_the_transcript()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("polecat");

        // The claude-desktop sessions carry no status field at all.
        claude.Session("busy", 100, tree, alive: true)
            .Transcript("busy", tree, Transcripts.ToolUse("Bash", Now));
        claude.Session("quiet", 101, tree, alive: true)
            .Transcript("quiet", tree, Transcripts.Assistant("done", Now));

        var sessions = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken))
            .ToDictionary(x => x.SessionId);

        sessions["busy"].State.ShouldBe(SessionStates.Running);
        sessions["quiet"].State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public async Task a_stale_mid_turn_transcript_is_not_running()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("polecat");

        claude.Session("s1", 100, tree, alive: true)
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", Now.AddHours(-3)));

        var session = (await claude.Source(TimeSpan.FromMinutes(1)).ReadAsync(TestContext.Current.CancellationToken)).Single();
        session.State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public async Task an_unreadable_session_says_unknown_never_idle()
    {
        using var claude = new ClaudeDirectory();

        // Alive, no status, and nothing to read: we have not earned "idle".
        claude.Session("s1", 100, claude.Tree("polecat"), alive: true);

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();
        session.State.ShouldBe(SessionStates.Unknown);
    }

    [Fact]
    public async Task a_worktree_is_its_own_tree_but_the_repository_it_belongs_to_is_the_project()
    {
        using var claude = new ClaudeDirectory();
        var main = claude.Tree("bobcat");
        var worktree = claude.Tree("bobcat", worktree: true);

        claude.Session("main", 100, main, alive: true, status: "busy");
        claude.Session("side", 101, worktree, alive: true, status: "busy");

        var sessions = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken))
            .ToDictionary(x => x.SessionId);

        sessions["main"].Tree.ShouldBe(main);
        sessions["side"].Tree.ShouldBe(worktree);
        sessions["side"].Tree.ShouldNotBe(sessions["main"].Tree);

        // …and both answer to the same repository, which is how a claim finds either of them.
        sessions["main"].Project.ShouldBe("bobcat");
        sessions["side"].Project.ShouldBe("bobcat");
    }

    [Fact]
    public async Task sub_agents_in_flight_ride_on_the_running_session()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");

        claude.Session("s1", 100, tree, alive: true, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Task", Now))
            .SubAgent("s1", tree, "a1c8ff", "Explore", "Map the store seam");

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();

        var agent = session.SubAgents.ShouldHaveSingleItem();
        agent.AgentId.ShouldBe("a1c8ff");
        agent.AgentType.ShouldBe("Explore");
        agent.Description.ShouldBe("Map the store seam");
        agent.Working.ShouldBeTrue();
    }

    [Fact]
    public async Task a_sub_agent_whose_transcript_went_quiet_is_no_longer_in_flight()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");

        claude.Session("s1", 100, tree, alive: true, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Task", Now))
            .SubAgent("s1", tree, "a1c8ff", "Explore", "Map the store seam");

        var jsonl = Path.Combine(
            claude.Root, "projects", ClaudeFileSessionSource.EncodeProjectDirectory(tree),
            "s1", "subagents", "agent-a1c8ff.jsonl");
        File.SetLastWriteTimeUtc(jsonl, DateTime.UtcNow.AddHours(-2));

        var session = (await claude.Source(TimeSpan.FromMinutes(1)).ReadAsync(TestContext.Current.CancellationToken)).Single();
        session.SubAgents.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_resumed_session_reports_from_its_newest_process()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");

        // Same session id, two pids: the old one is a leftover file, the new one is the truth —
        // and the live process wins even though enumeration order says nothing about which is which.
        claude.Session("s1", 100, tree, alive: false, status: "idle", startedAt: DateTimeOffset.UtcNow.AddHours(-2));
        claude.Session("s1", 101, tree, alive: true, status: "busy", startedAt: DateTimeOffset.UtcNow.AddHours(-1));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();
        session.Pid.ShouldBe(101);
        session.State.ShouldBe(SessionStates.Running);
    }

    [Fact]
    public async Task a_missing_claude_directory_is_no_sessions_not_a_failure()
    {
        var source = new ClaudeFileSessionSource(
            Path.Combine(Path.GetTempPath(), "critterstack-nope-" + Guid.NewGuid().ToString("N")),
            new ClaudeDirectory().Probe, TimeSpan.FromMinutes(5), NullLogger<ClaudeFileSessionSource>.Instance);

        (await source.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [Fact]
    public void the_project_directory_encoding_matches_what_claude_code_writes()
    {
        ClaudeFileSessionSource.EncodeProjectDirectory("/Users/jeremy/code/critterstack")
            .ShouldBe("-Users-jeremy-code-critterstack");

        ClaudeFileSessionSource.EncodeProjectDirectory("/Users/jeremy/code/bobcat/.claude/worktrees/keen-moser")
            .ShouldBe("-Users-jeremy-code-bobcat--claude-worktrees-keen-moser");
    }

    [Fact]
    public async Task the_transcript_is_found_even_when_the_encoding_guess_misses()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");

        claude.Session("s1", 100, tree, alive: false, status: "idle");

        // Somewhere else entirely under projects/ — a session id is unique, and being wrong about
        // an undocumented encoding must not cost us the cause.
        var elsewhere = Path.Combine(claude.Root, "projects", "-some-other-encoding");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllLines(Path.Combine(elsewhere, "s1.jsonl"), [Transcripts.Interrupted(Now)]);

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();
        session.StopCause.ShouldBe(StopCauses.UserInterrupted);
    }
}

public class SessionPollerTests
{
    [Fact]
    public async Task a_sweep_records_every_session_and_a_repeat_sweep_records_nothing()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: true, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow));

        var stores = ObservationStores.Empty();
        var poller = new SessionPoller(
            claude.Source(), new InMemoryObservationRecorder(stores), NullLogger<SessionPoller>.Instance);

        var ct = TestContext.Current.CancellationToken;
        (await poller.SweepAsync(ct)).ShouldBe(1);

        // Change detection is the whole reason a 5s poll does not become a keystroke log.
        (await poller.SweepAsync(ct)).ShouldBe(0);

        stores.Sessions.Find("s1")!.State.ShouldBe(SessionStates.Running);
    }

    [Fact]
    public async Task a_session_whose_files_vanish_is_closed_out_rather_than_left_running()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: true, status: "busy")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow));

        var stores = ObservationStores.Empty();
        var poller = new SessionPoller(
            claude.Source(), new InMemoryObservationRecorder(stores), NullLogger<SessionPoller>.Instance);

        var ct = TestContext.Current.CancellationToken;
        await poller.SweepAsync(ct);

        File.Delete(Path.Combine(claude.Root, "sessions", "100.json"));

        // One sweep's grace: an exit's last records land around the moment its file goes.
        (await poller.SweepAsync(ct)).ShouldBe(0);
        (await poller.SweepAsync(ct)).ShouldBe(1);

        var session = stores.Sessions.Find("s1")!;
        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.KilledMidTurn);

        // …and what it held is not forgotten along with its files.
        session.Tree.ShouldBe(tree);
        session.Project.ShouldBe("critterstack");
    }

    // -------------------------------------------------------------------
    [Fact]
    public async Task a_permission_prompt_reads_as_awaiting_input_from_the_session_file_alone()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: true, status: "waiting", waitingFor: "permission prompt")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();

        session.State.ShouldBe(SessionStates.AwaitingInput);
        session.WaitingFor.ShouldBe("permission prompt");
        AgentRoster.Assess(session).Reason.ShouldBe("the session holding this claim is waiting on a human: permission prompt");
    }

    [Fact]
    public async Task a_dialog_the_person_opened_is_never_awaiting_input()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: true, status: "waiting", waitingFor: "dialog open")
            .Transcript("s1", tree, Transcripts.Assistant("done", DateTimeOffset.UtcNow.AddMinutes(-5)));

        var session = (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single();

        session.State.ShouldBe(SessionStates.Idle);
        session.WaitingFor.ShouldBeNull();
    }

    [Fact]
    public async Task a_dead_session_is_never_awaiting_input_whatever_its_file_says()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: false, status: "waiting", waitingFor: "permission prompt")
            .Transcript("s1", tree, Transcripts.ToolUse("Bash", DateTimeOffset.UtcNow));

        (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single().State.ShouldBe(SessionStates.Stopped);
    }

    [Fact]
    public async Task a_session_that_exited_on_purpose_says_so_once_its_file_is_gone()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: true, status: "idle")
            .Transcript("s1", tree, Transcripts.Assistant("done", DateTimeOffset.UtcNow));

        var stores = ObservationStores.Empty();
        var poller = new SessionPoller(claude.Source(), new InMemoryObservationRecorder(stores), NullLogger<SessionPoller>.Instance);
        var ct = TestContext.Current.CancellationToken;
        await poller.SweepAsync(ct);

        // What a /exit does: the file goes, and the transcript's last record lands around the same moment.
        File.Delete(Path.Combine(claude.Root, "sessions", "100.json"));
        await poller.SweepAsync(ct);
        claude.Transcript("s1", tree, Transcripts.Assistant("done", DateTimeOffset.UtcNow), """{"type":"cost-state","totalCostUSD":0.01}""");
        await poller.SweepAsync(ct);

        stores.Sessions.Find("s1")!.StopCause.ShouldBe(StopCauses.Exited);
    }

    [Fact]
    public async Task a_killed_session_with_no_exit_record_never_reads_as_an_exit()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: false, status: "idle")
            .Transcript("s1", tree, Transcripts.Assistant("done", DateTimeOffset.UtcNow), """{"type":"atis-latch"}""");

        (await claude.Source().ReadAsync(TestContext.Current.CancellationToken)).Single().StopCause.ShouldBe(StopCauses.EndedIdle);
    }

    [Fact]
    public void a_vanished_session_never_loses_a_cause_already_derived()
    {
        var killed = new AgentSessionObservation("s1", null, "/code/x", "/code/x", "x", true, null, 100, null, null,
            SessionStates.Stopped, StopCauses.KilledMidTurn, null, null, [], DateTimeOffset.UtcNow);

        SessionPoller.Vanished(killed, DateTimeOffset.UtcNow).StopCause.ShouldBe(StopCauses.KilledMidTurn);
        SessionPoller.Vanished(killed, DateTimeOffset.UtcNow, StopCauses.EndedIdle).StopCause.ShouldBe(StopCauses.KilledMidTurn);
    }

    [Fact]
    public void a_session_that_vanished_with_nothing_to_read_is_still_unknown()
    {
        var live = new AgentSessionObservation("s1", null, "/code/x", "/code/x", "x", true, null, 100, null, null,
            SessionStates.Running, null, null, null, [], DateTimeOffset.UtcNow);

        SessionPoller.Vanished(live, DateTimeOffset.UtcNow).StopCause.ShouldBe(StopCauses.Unknown);
    }

    [Fact]
    public async Task a_session_back_within_the_grace_sweep_is_never_closed()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("s1", 100, tree, alive: true, status: "idle")
            .Transcript("s1", tree, Transcripts.Assistant("done", DateTimeOffset.UtcNow));

        var stores = ObservationStores.Empty();
        var poller = new SessionPoller(claude.Source(), new InMemoryObservationRecorder(stores), NullLogger<SessionPoller>.Instance);
        var ct = TestContext.Current.CancellationToken;
        await poller.SweepAsync(ct);

        var path = Path.Combine(claude.Root, "sessions", "100.json");
        var written = File.ReadAllText(path);
        File.Delete(path);
        await poller.SweepAsync(ct);
        File.WriteAllText(path, written);
        await poller.SweepAsync(ct);

        stores.Sessions.Find("s1")!.State.ShouldBe(SessionStates.Idle);
    }

    private sealed class StoredSessions(ObservationStores stores) : CritterStack.Coordination.Observations.IObservationReader
    {
        public Task<ObservationStores> LoadAsync(CancellationToken ct) => Task.FromResult(stores);
    }

    [Fact]
    public async Task a_session_gone_while_critterstack_was_down_is_never_reported_alive()
    {
        using var claude = new ClaudeDirectory();
        var tree = claude.Tree("critterstack");
        claude.Session("here", 100, tree, alive: true, status: "idle")
            .Transcript("here", tree, Transcripts.Assistant("done", DateTimeOffset.UtcNow));

        var stored = ObservationStores.Empty();
        var at = DateTimeOffset.UtcNow.AddDays(-3);
        var recorder = new InMemoryObservationRecorder(stored);
        var ct = TestContext.Current.CancellationToken;
        await recorder.RecordAsync(new AgentSessionObservation("ghost", null, tree, tree, "critterstack", true, null, 999, null, null,
            SessionStates.Running, null, null, null, [], at), ct);
        await recorder.RecordAsync(new AgentSessionObservation("declared", null, tree, tree, "critterstack", true, null, 998, null, null,
            SessionStates.Running, null, null, null, [], at, Provenance: SessionProvenance.Declared), ct);

        await new SessionPoller(claude.Source(), recorder, NullLogger<SessionPoller>.Instance, new StoredSessions(stored)).SweepAsync(ct);

        stored.Sessions.Find("ghost")!.State.ShouldBe(SessionStates.Stopped);
        stored.Sessions.Find("declared")!.State.ShouldBe(SessionStates.Running);
        stored.Sessions.Find("here")!.State.ShouldBe(SessionStates.Idle);
    }

    [Fact]
    public async Task an_unreadable_claude_directory_is_a_quiet_sweep_not_a_blanked_roster()
    {
        var stores = ObservationStores.Empty();
        var poller = new SessionPoller(
            new ThrowingSource(), new InMemoryObservationRecorder(stores), NullLogger<SessionPoller>.Instance);

        (await poller.SweepAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
        stores.Sessions.Count.ShouldBe(0);
    }

    private sealed class ThrowingSource : IClaudeSessionSource
    {
        public Task<IReadOnlyList<AgentSessionObservation>> ReadAsync(CancellationToken ct)
            => throw new IOException("no");
    }
}

/// <summary>
/// The pid-reuse guard. It exists because session files outlive their processes by days — and it
/// nearly cost the whole roster: <c>procStart</c> is UTC and <see cref="Process.StartTime"/> is
/// local, and reading one as the other declares every live agent on the box dead.
/// </summary>
public class ProcessProbeTests
{
    // 2026-08-21 05:31:32 in a -05:00 zone — 10:31:32 UTC, which is what Claude Code writes down.
    private static readonly DateTime StartTime =
        new DateTimeOffset(2026, 8, 21, 5, 31, 32, TimeSpan.FromHours(-5)).LocalDateTime;

    [Fact]
    public void a_utc_procStart_matches_a_local_start_time()
        => ProcessProbe.Matches(StartTime, "Fri Aug 21 10:31:32 2026").ShouldBeTrue();

    [Fact]
    public void a_local_procStart_matches_too_rather_than_risking_the_whole_roster()
        => ProcessProbe.Matches(StartTime, StartTime.ToString("ddd MMM d HH:mm:ss yyyy")).ShouldBeTrue();

    [Fact]
    public void a_recycled_pid_that_started_at_a_different_time_does_not_match()
        => ProcessProbe.Matches(StartTime, "Fri Aug 21 18:04:11 2026").ShouldBeFalse();

    [Fact]
    public void a_single_digit_day_is_padded_by_ctime_and_still_parses()
        => ProcessProbe.Matches(
            new DateTimeOffset(2026, 8, 6, 4, 0, 0, TimeSpan.FromHours(-5)).LocalDateTime,
            "Thu Aug  6 09:00:00 2026").ShouldBeTrue();

    [Fact]
    public void an_unparseable_or_absent_procStart_leaves_the_process_alive()
    {
        // The pid answered, which is the primary evidence; a start time we cannot read is not a
        // reason to bury a running agent.
        ProcessProbe.Matches(StartTime, null).ShouldBeTrue();
        ProcessProbe.Matches(StartTime, "whenever").ShouldBeTrue();
    }
}
