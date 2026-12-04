using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CritterStack.Coordination.Sessions;

/// <summary>
/// The seam over "what are the Claude Code sessions on this box doing". An interface for the same
/// reason <c>IGitHubQueryClient</c> and <c>IBobcatRunsClient</c> are ones: the tests drive the
/// derivation, not the transport — and here the transport is a directory tree, which is
/// considerably easier to fake than to install.
///
/// <para>
/// It is also where the second implementation goes. This cut reads files only, which turns out to
/// reach further than expected (liveness, busy/idle, user interrupts, sub-agents), but it cannot
/// see a permission prompt — nothing writes one down. A hook-fed source
/// (<c>SessionStart</c>/<c>Notification</c>/<c>SessionEnd</c> dropping sidecars the poller reads,
/// Perch's pattern) is the way to <see cref="SessionStates.AwaitingInput"/> and to a clean
/// end-of-session reason. Adding it changes this file's neighbours and nothing downstream.
/// </para>
/// </summary>
public interface IClaudeSessionSource
{
    Task<IReadOnlyList<AgentSessionObservation>> ReadAsync(CancellationToken ct);

    /// <summary>How a session whose file has gone ended, read from what it left behind, or null when nothing says.</summary>
    string? StopCauseOf(AgentSessionObservation last) => null;
}

/// <summary>
/// Whether a process is still there. Its own seam because "is pid 92853 alive" is the one thing in
/// this source a temp directory cannot fake, and the entire stopped-with-cause story hangs off it.
/// </summary>
public interface IProcessProbe
{
    /// <summary><paramref name="procStart"/> is the session file's own record of when the process
    /// started, in the C <c>ctime</c> shape ("Wed Aug 26 21:15:37 2026").</summary>
    bool IsAlive(int pid, string? procStart);
}

/// <summary>
/// The real probe. The start-time check is not belt-and-braces: session files outlive their
/// processes by days (nothing deletes them), pids wrap, and a stale file matching a recycled pid
/// would render a long-dead agent as running — the exact failure this whole source exists to
/// prevent, arrived at from the other direction.
/// </summary>
public sealed class ProcessProbe : IProcessProbe
{
    public bool IsAlive(int pid, string? procStart)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            // The documented "no such process" answer, and the only one that means dead.
            return false;
        }
        catch
        {
            // We failed to look, which is not the same as the agent being gone. Erring toward
            // alive keeps a live session in the roster; erring the other way would delete a
            // working agent from the board over a permissions error on the process table.
            return true;
        }

        using (process)
        {
            try
            {
                if (process.HasExited) return false;

                return Matches(process.StartTime, procStart);
            }
            catch
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Whether a running process's start time is the one the session file recorded — the pid-reuse
    /// guard, factored out because it is the whole of the logic and it is not testable through a
    /// real <see cref="Process"/>.
    ///
    /// <para>
    /// Claude Code writes <c>procStart</c> in UTC while <see cref="Process.StartTime"/> is local, and
    /// getting that backwards reads EVERY live session as stopped — a systematic failure the tool
    /// cannot detect in itself, which is why both readings are accepted here. The cost is that a
    /// recycled pid would have to have started exactly one UTC offset away from the original to slip
    /// through; the cost of being strict and wrong is the entire roster.
    /// </para>
    /// </summary>
    public static bool Matches(DateTime startTime, string? procStart)
    {
        if (parseProcStart(procStart) is not { } recorded) return true;

        return close(startTime.ToUniversalTime(), recorded) || close(startTime, recorded);
    }

    private static bool close(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) <= 2;

    private static DateTime? parseProcStart(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        // ctime pads a single-digit day with a second space ("Thu Aug  6 …"); collapse runs so one
        // format string covers both.
        var collapsed = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        return DateTime.TryParseExact(
            collapsed, "ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed)
            ? parsed
            : null;
    }
}

/// <summary>
/// Reads <c>~/.claude</c> — the fourth observed source, and the only one that is a filesystem
/// rather than a wire. Three things are read per sweep:
///
/// <list type="bullet">
/// <item><c>sessions/{pid}.json</c> — the roster Claude Code keeps for itself: session id, cwd,
/// pid, the process start time, version, entrypoint, name, and a live busy/idle status.</item>
/// <item><c>projects/{encoded-cwd}/{sessionId}.jsonl</c> — the transcript, read from the TAIL
/// only, for the branch, the last activity, and the shape of the last turn (which is what
/// distinguishes an interrupted agent from a killed one from a finished one).</item>
/// <item><c>projects/{encoded-cwd}/{sessionId}/subagents/agent-*.meta.json</c> — the flock.</item>
/// </list>
///
/// <para>
/// Nothing here is written, and nothing asks the agent anything. That is the point: a crashed
/// agent's claim expires on its lease either way, and this is what makes the expiry
/// <em>explainable</em>.
/// </para>
/// </summary>
public sealed class ClaudeFileSessionSource : IClaudeSessionSource
{
    public const string ConfigPathKey = "CritterStack:ClaudeConfigPath";
    public const string ConfigDirVariable = "CLAUDE_CONFIG_DIR";

    /// <summary>How recently a transcript must have been touched to read as activity. Covers the
    /// gap between "thinking about a long tool call" and "went away" — generous, because calling a
    /// working agent idle is the more expensive mistake.</summary>
    public static readonly TimeSpan DefaultActivityWindow = TimeSpan.FromSeconds(90);

    private static readonly JsonDocumentOptions jsonOptions = new() { AllowTrailingCommas = true };

    private const int TailBytes = 64 * 1024;

    private readonly string _root;
    private readonly IProcessProbe _probe;
    private readonly TimeSpan _activityWindow;
    private readonly ILogger<ClaudeFileSessionSource> _logger;

    // Parsed tails, keyed by transcript path and invalidated on (length, mtime). A running
    // session's transcript is megabytes and a sweep is seconds apart; re-parsing an unchanged tail
    // every time would be the most expensive thing this source does, for nothing.
    private readonly Dictionary<string, (long Length, DateTime Written, TranscriptTail Tail)> _tails = new();

    private readonly global::Bobcat.Ui.Repositories.IRepositoryIdentity _repositories;

    public ClaudeFileSessionSource(
        string root, IProcessProbe probe, TimeSpan activityWindow, ILogger<ClaudeFileSessionSource> logger,
        global::Bobcat.Ui.Repositories.IRepositoryIdentity? repositories = null)
    {
        _root = root;
        _probe = probe;
        _activityWindow = activityWindow;
        _logger = logger;
        _repositories = repositories ?? new global::Bobcat.Ui.Repositories.GitRepositoryIdentity();
    }

    /// <summary><c>CritterStack:ClaudeConfigPath</c> wins; then <c>CLAUDE_CONFIG_DIR</c> — the variable
    /// Claude Code itself honours, so a box configured for one is configured for both — then
    /// <c>~/.claude</c>.</summary>
    public static string ResolveRoot(IConfiguration configuration)
        => configuration[ConfigPathKey]
           ?? Environment.GetEnvironmentVariable(ConfigDirVariable)
           ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public static TimeSpan ResolveActivityWindow(IConfiguration configuration)
        => TimeSpan.FromSeconds(configuration.GetValue(
            "CritterStack:SessionActivitySeconds", DefaultActivityWindow.TotalSeconds));

    public Task<IReadOnlyList<AgentSessionObservation>> ReadAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var sessionsDir = Path.Combine(_root, "sessions");
        if (!Directory.Exists(sessionsDir))
        {
            return Task.FromResult<IReadOnlyList<AgentSessionObservation>>([]);
        }

        // Keyed by session id: a session that has been resumed leaves a file per pid it ran under,
        // and only one of them is the truth. A LIVE process wins outright — a resumed session's
        // predecessor is by definition dead — and between two files in the same state, the one that
        // started later.
        var observed = new Dictionary<string, AgentSessionObservation>();

        foreach (var file in Directory.EnumerateFiles(sessionsDir, "*.json"))
        {
            ct.ThrowIfCancellationRequested();

            if (readSessionFile(file) is not { } session) continue;

            var observation = observe(session, now);
            if (!observed.TryGetValue(observation.SessionId, out var existing) || supersedes(observation, existing))
            {
                observed[observation.SessionId] = observation;
            }
        }

        return Task.FromResult<IReadOnlyList<AgentSessionObservation>>(
            observed.Values.OrderBy(x => x.SessionId, StringComparer.Ordinal).ToArray());
    }

    public string? StopCauseOf(AgentSessionObservation last)
        => locateTranscript(last.SessionId, last.Cwd) is { } transcript && deriveStopCause(readTail(transcript)) is var cause && cause != StopCauses.Unknown
            ? cause
            : null;

    private static bool supersedes(AgentSessionObservation candidate, AgentSessionObservation held)
    {
        var candidateAlive = SessionStates.IsAlive(candidate.State) || candidate.State == SessionStates.Unknown;
        var heldAlive = SessionStates.IsAlive(held.State) || held.State == SessionStates.Unknown;

        if (candidateAlive != heldAlive) return candidateAlive;

        return (candidate.StartedAt ?? DateTimeOffset.MinValue) > (held.StartedAt ?? DateTimeOffset.MinValue);
    }

    // ---------------------------------------------------------------------------------------------

    private AgentSessionObservation observe(SessionFile session, DateTimeOffset now)
    {
        var alive = _probe.IsAlive(session.Pid, session.ProcStart);
        var transcript = locateTranscript(session.SessionId, session.Cwd);
        var tail = transcript is null ? TranscriptTail.Empty : readTail(transcript);

        var fresh = tail.LastActivityAt is { } last && now - last <= _activityWindow;
        var state = deriveState(session, alive, tail, fresh);
        var cause = state == SessionStates.Stopped ? deriveStopCause(tail) : null;

        var (tree, project, treeExists) = LocateTree(session.Cwd);

        return new AgentSessionObservation(
            session.SessionId,
            session.Name,
            session.Cwd,
            tree,
            project,
            treeExists,
            tail.Branch,
            session.Pid,
            session.Version,
            session.Entrypoint,
            state,
            cause,
            session.StartedAt,
            tail.LastActivityAt,
            state == SessionStates.Running && transcript is not null
                ? readSubAgents(transcript, now)
                : [],
            now,
            Repository: _repositories.SlugFor(tree),
            WaitingFor: state == SessionStates.AwaitingInput ? session.WaitingFor : null,
            LastSaid: tail.LastSaid);
    }

    private static string deriveState(SessionFile session, bool alive, TranscriptTail tail, bool fresh)
    {
        if (!alive) return SessionStates.Stopped;

        // Claude Code's own answer, when it gave one. Anything else — including the "shell" state
        // and the sessions that carry no status at all — falls through rather than being mapped to
        // a guess.
        switch (session.Status)
        {
            case "busy": return SessionStates.Running;
            case "idle": return SessionStates.Idle;

            // Blocked on a person, which needs no hook. A dialog a person opened themselves is not that: they are using
            // the session, not being waited on, so it reads as whatever the transcript says.
            case "waiting" when session.WaitingFor != DialogOpen: return SessionStates.AwaitingInput;
        }

        if (tail.IsEmpty) return SessionStates.Unknown;

        return tail.MidTurn && fresh ? SessionStates.Running : SessionStates.Idle;
    }

    private static string deriveStopCause(TranscriptTail tail)
    {
        if (tail.IsEmpty) return StopCauses.Unknown;
        if (tail.Interrupted) return StopCauses.UserInterrupted;
        if (tail.MidTurn) return StopCauses.KilledMidTurn;

        return tail.CleanExit ? StopCauses.Exited : StopCauses.EndedIdle;
    }

    // ---------------------------------------------------------------------------------------------
    // sessions/{pid}.json
    // ---------------------------------------------------------------------------------------------

    /// <summary>The <c>waitingFor</c> of a dialog the person opened themselves. The others seen in Claude Code 2.1.314 are all a
    /// session waiting on a person: <c>permission prompt</c> (observed live), <c>input needed</c>, <c>sandbox request</c>,
    /// <c>worker request</c>, <c>goal proposal</c>.</summary>
    public const string DialogOpen = "dialog open";

    private sealed record SessionFile(
        string SessionId, int Pid, string Cwd, string? Name, string? Version,
        string? Entrypoint, string? Status, string? ProcStart, DateTimeOffset? StartedAt, string? WaitingFor);

    private SessionFile? readSessionFile(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path), jsonOptions);
            var root = document.RootElement;

            if (text(root, "sessionId") is not { Length: > 0 } sessionId) return null;
            if (!root.TryGetProperty("pid", out var pid) || pid.ValueKind != JsonValueKind.Number) return null;

            return new SessionFile(
                sessionId,
                pid.GetInt32(),
                text(root, "cwd") ?? "",
                text(root, "name"),
                text(root, "version"),
                text(root, "entrypoint"),
                text(root, "status"),
                text(root, "procStart"),
                root.TryGetProperty("startedAt", out var started) && started.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeMilliseconds(started.GetInt64())
                    : null,
                text(root, "waitingFor"));
        }
        catch (Exception e)
        {
            // A session file being written as we read it is normal; skipping it costs one sweep.
            _logger.LogDebug(e, "Could not read Claude session file {Path}", path);
            return null;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // projects/{encoded-cwd}/{sessionId}.jsonl
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Claude Code names a project directory after the cwd with the separators and dots flattened
    /// to hyphens (<c>/Users/x/code/bobcat/.claude/worktrees/y</c> →
    /// <c>-Users-x-code-bobcat--claude-worktrees-y</c>). That encoding is undocumented, so the
    /// computed path is a fast path and a search across the projects directory is the fallback —
    /// a session id is unique, and being wrong about the encoding must not cost us the transcript.
    /// </summary>
    private string? locateTranscript(string sessionId, string cwd)
    {
        var projects = Path.Combine(_root, "projects");
        if (!Directory.Exists(projects)) return null;

        var direct = Path.Combine(projects, EncodeProjectDirectory(cwd), $"{sessionId}.jsonl");
        if (File.Exists(direct)) return direct;

        try
        {
            return Directory
                .EnumerateFiles(projects, $"{sessionId}.jsonl", SearchOption.AllDirectories)
                .FirstOrDefault();
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Could not search for the transcript of session {Session}", sessionId);
            return null;
        }
    }

    public static string EncodeProjectDirectory(string cwd)
    {
        var builder = new StringBuilder(cwd.Length);
        foreach (var c in cwd)
        {
            builder.Append(c is '/' or '\\' or '.' or ':' ? '-' : c);
        }

        return builder.ToString();
    }

    private TranscriptTail readTail(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (_tails.TryGetValue(path, out var cached)
                && cached.Length == info.Length && cached.Written == info.LastWriteTimeUtc)
            {
                return cached.Tail;
            }

            var tail = TranscriptTail.Read(path, TailBytes);
            _tails[path] = (info.Length, info.LastWriteTimeUtc, tail);
            return tail;
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Could not read the transcript tail at {Path}", path);
            return TranscriptTail.Empty;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // {sessionId}/subagents/
    // ---------------------------------------------------------------------------------------------

    private IReadOnlyList<SubAgentObservation> readSubAgents(string transcript, DateTimeOffset now)
    {
        var directory = Path.Combine(
            Path.GetDirectoryName(transcript)!,
            Path.GetFileNameWithoutExtension(transcript),
            "subagents");

        if (!Directory.Exists(directory)) return [];

        var agents = new List<SubAgentObservation>();

        foreach (var meta in Directory.EnumerateFiles(directory, "agent-*.meta.json"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(meta), jsonOptions);
                var root = document.RootElement;

                var name = Path.GetFileName(meta);
                var agentId = name["agent-".Length..^".meta.json".Length];

                // No marker says a sub-agent finished (that is a SubagentStop hook, which this
                // source does not have), so silence is the signal: an agent whose transcript has
                // not moved inside the activity window is no longer running.
                var jsonl = Path.Combine(directory, $"agent-{agentId}.jsonl");
                var working = File.Exists(jsonl)
                              && now - new DateTimeOffset(File.GetLastWriteTimeUtc(jsonl), TimeSpan.Zero) <= _activityWindow;

                if (!working) continue;

                agents.Add(new SubAgentObservation(
                    agentId,
                    text(root, "agentType") ?? "agent",
                    text(root, "description"),
                    root.TryGetProperty("spawnDepth", out var depth) && depth.ValueKind == JsonValueKind.Number
                        ? depth.GetInt32()
                        : 1,
                    true));
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Could not read the sub-agent metadata at {Path}", meta);
            }
        }

        return agents.OrderBy(x => x.AgentId, StringComparer.Ordinal).ToArray();
    }

    // ---------------------------------------------------------------------------------------------
    // Trees
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The working tree above a cwd, the repository it belongs to, and whether it is still there.
    /// A git worktree carries a <c>.git</c> FILE rather than a directory, so it resolves as its own
    /// tree — which is exactly right: two agents in two worktrees of one repository are not sharing
    /// anything, and the day this was needed the tool could not tell them apart.
    /// </summary>
    public static (string? Tree, string? Project, bool Exists) LocateTree(string cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return (null, null, false);

        DirectoryInfo? directory;
        try
        {
            directory = new DirectoryInfo(cwd);
        }
        catch
        {
            return (null, null, false);
        }

        var exists = directory.Exists;

        for (var current = directory; current is not null; current = current.Parent)
        {
            var git = Path.Combine(current.FullName, ".git");
            if (!File.Exists(git) && !Directory.Exists(git)) continue;

            return (current.FullName, ProjectOf(current.FullName), true);
        }

        // No repository above it — still a tree the session occupies, just not a git one.
        return (directory.FullName, ProjectOf(directory.FullName), exists);
    }

    /// <summary>
    /// The repository a tree belongs to. For <c>…/bobcat/.claude/worktrees/keen-moser</c> that is
    /// <c>bobcat</c>, not <c>keen-moser</c> — a claim on a node in <c>JasperFx/bobcat</c> has to
    /// find the agent working it whichever worktree that agent is sitting in.
    /// </summary>
    public static string? ProjectOf(string tree)
    {
        var segments = tree.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;

        for (var i = 1; i < segments.Length - 1; i++)
        {
            if (segments[i] == ".claude" && segments[i + 1] == "worktrees")
            {
                return segments[i - 1];
            }
        }

        return segments[^1];
    }

    private static string? text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
