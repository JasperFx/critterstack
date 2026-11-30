using Stoat.Coordination.Gates;
using System.Text.Json;
using Stoat.Coordination.PlanRunners;

namespace Stoat.Coordination.Runner;

/// <summary>
/// How to start one kind of agent headlessly (stoat#69): a command and argument templates with
/// placeholders, so <c>run-plan</c> can launch any tool with a non-interactive mode rather than
/// Claude Code alone.
/// </summary>
/// <remarks>
/// <para>
/// Placeholders: <c>{prompt}</c> (required, in <see cref="Arguments"/>), <c>{budget}</c>,
/// <c>{model}</c> and <c>{session}</c>, each in its own optional argument list so a tool that
/// has no such thing simply leaves the list out — and asking for it then is refused, not ignored.
/// A spend cap the tool cannot enforce is the dangerous one to drop silently.
/// </para>
/// <para>
/// ⚠️ The honest limit, stated where the docs state it: Stoat can START a headless agent of any
/// tool that has a non-interactive mode, and OFFER work to running agents. It cannot push a task
/// into an interactive session of another tool that is already running — those pull, through the
/// ready board, REST, or the <c>await_*</c> tools.
/// </para>
/// </remarks>
/// <param name="ResumeArguments">How the tool reopens a session interactively, with <c>{session}</c>
/// (stoat#113): what a callout offers a person to answer an agent in its own context. Run from the
/// agent's worktree, since a session belongs to the directory it ran in.</param>
/// <param name="ResultArguments">Always passed, they make the tool print its final message as Claude Code's
/// <c>--output-format json</c> result (stoat#115), which the runner reads for a question to a person. A
/// profile without them reports nothing, and nothing is guessed from its text.</param>
/// <param name="Skills">The tool loads the critterstack-sdd skills, so the prompt can name one.
/// Without it the prompt points at the repository's own conventions instead.</param>
/// <param name="Verified">Someone has run this profile end to end. The unverified built-ins are
/// written from each tool's documented flags and say so when chosen.</param>
/// <param name="McpArguments">How the tool is handed an MCP server configuration, with <c>{mcp}</c> (stoat#129): the runner
/// gives every agent the Stoat host's own MCP server this way, so <c>ask_person</c> and the claim tools are there for it.
/// A profile without them launches agents with no Stoat tools, and the prompt says how to reach a person instead.</param>
/// <param name="Cloud">A cloud launcher (stoat#140): its command hands the prompt to a cloud agent (Claude Code's remote
/// agents, say) and returns, printing the session's URL if it has one. Chosen with <c>--cloud-launcher</c>, never as the
/// run's own launcher: what it starts runs elsewhere, takes no local slot and no worktree, and holds the node's claim itself.</param>
/// <param name="PostureFlags">The flags that choose how the tool handles permission prompts — the
/// run refuses to start with none of them in <c>--agent-args</c> (#28), because an agent that must
/// ask before every write cannot work unattended.</param>
/// <param name="DefaultModel">The model a worker asks for when neither the node, the run nor the plan names one (stoat#178).
/// Null: the tool's own setting decides, which for Claude Code is the user's interactive default — the reason it is set.</param>
/// <param name="LeanArguments">What <c>run-plan --lean</c> adds (stoat#178): start without the user's own MCP servers, settings,
/// skills and plugins. See <see cref="LeanWorkers"/> for what that does and does not exclude.</param>
/// <param name="SkillArguments">How a lean worker is handed the skills it keeps, with <c>{skills}</c> a plugin directory
/// (stoat#178).</param>
public record LauncherProfile(
    string Name,
    string Command,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string>? BudgetArguments = null,
    IReadOnlyList<string>? ModelArguments = null,
    IReadOnlyList<string>? SessionArguments = null,
    IReadOnlyList<string>? PostureFlags = null,
    bool Skills = false,
    bool Verified = false,
    string? Notes = null,
    IReadOnlyList<string>? ResumeArguments = null,
    IReadOnlyList<string>? ResultArguments = null,
    IReadOnlyList<string>? McpArguments = null,
    bool Cloud = false,
    string? DefaultModel = null,
    IReadOnlyList<string>? LeanArguments = null,
    IReadOnlyList<string>? SkillArguments = null)
{
    /// <summary>The tool can start a worker without the user's global context (stoat#178).</summary>
    public bool TakesLean => LeanArguments is { Count: > 0 };

    public bool TakesSession => SessionArguments is { Count: > 0 };

    /// <summary>A launched agent of this tool gets the Stoat MCP server (stoat#129).</summary>
    public bool TakesMcp => McpArguments is { Count: > 0 };

    /// <summary>The runner can resume an agent it launched, headless, in its own session (stoat#129, #132).</summary>
    public bool CanResume => TakesSession && ResumeArguments is { Count: > 0 };

    /// <summary>Its final message arrives as data (stoat#115), so the runner can read a question in it.</summary>
    public bool ReportsResult => ResultArguments is { Count: > 0 };
}

/// <summary>A rendered launch: the executable and its arguments, ready for a ProcessStartInfo.</summary>
public record LaunchCommand(string Command, IReadOnlyList<string> Arguments);

public static class LauncherProfiles
{
    public const string DefaultName = "claude";

    /// <summary>
    /// The shipped profiles. Claude Code is today's behaviour and verified; Codex and Gemini CLI are
    /// written from their documented non-interactive flags and are NOT verified on any box yet.
    /// </summary>
    public static IReadOnlyDictionary<string, LauncherProfile> BuiltIn { get; } = new[]
    {
        new LauncherProfile(
            "claude", "claude", ["-p", "{prompt}"],
            BudgetArguments: ["--max-budget-usd", "{budget}"],
            ModelArguments: ["--model", "{model}"],
            SessionArguments: ["--session-id", "{session}"],
            ResumeArguments: ["--resume", "{session}"],
            ResultArguments: ["--output-format", "json"],
            McpArguments: ["--mcp-config", "{mcp}"],
            PostureFlags:
            [
                "--dangerously-skip-permissions", "--permission-mode", "--permission-prompt-tool",
                "--allowedTools", "--allowed-tools", "--disallowedTools", "--disallowed-tools",
            ],
            Skills: true, Verified: true,
            DefaultModel: WorkerModel.Default,
            LeanArguments: ["--strict-mcp-config", "--setting-sources", "project,local"],
            SkillArguments: ["--plugin-dir", "{skills}"],
            Notes: "Claude Code in print mode. A preset session id makes the claim, the roster and the agent's test runs link exactly."),

        new LauncherProfile(
            "codex", "codex", ["exec", "{prompt}"],
            ModelArguments: ["--model", "{model}"],
            PostureFlags: ["--full-auto", "--dangerously-bypass-approvals-and-sandbox", "--sandbox", "-s", "--ask-for-approval", "-a"],
            Notes: "OpenAI Codex CLI, non-interactive. No spend cap and no preset session id. Unverified."),

        new LauncherProfile(
            "gemini", "gemini", ["--prompt", "{prompt}"],
            ModelArguments: ["--model", "{model}"],
            PostureFlags: ["--yolo", "-y", "--approval-mode"],
            Notes: "Gemini CLI, non-interactive. No spend cap and no preset session id. Unverified."),
    }.ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The built-ins with a profiles file laid over them: a JSON array of profiles, where one named
    /// like a built-in replaces it. A missing file is just the built-ins.
    /// </summary>
    public static IReadOnlyDictionary<string, LauncherProfile> Load(string? path, List<string> errors)
    {
        var profiles = new Dictionary<string, LauncherProfile>(BuiltIn, StringComparer.OrdinalIgnoreCase);
        if (path is null || !File.Exists(path)) return profiles;

        try
        {
            foreach (var profile in JsonSerializer.Deserialize<LauncherProfile[]>(File.ReadAllText(path), json) ?? [])
            {
                var problems = Validate(profile);
                if (problems.Count > 0) errors.AddRange(problems.Select(p => $"{path}: {p}"));
                else profiles[profile.Name] = profile;
            }
        }
        catch (JsonException e)
        {
            errors.Add($"{path}: not a JSON array of launcher profiles — {e.Message}");
        }

        return profiles;
    }

    /// <summary>The default profiles file: <c>~/.stoat/launchers.json</c>.</summary>
    public static string DefaultPath
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".stoat", "launchers.json");

    public static IReadOnlyList<string> Validate(LauncherProfile profile)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(profile.Name)) errors.Add("a profile needs a name");
        if (string.IsNullOrWhiteSpace(profile.Command)) errors.Add($"profile '{profile.Name}' needs a command");
        if (profile.Arguments is null || !profile.Arguments.Any(a => a.Contains("{prompt}")))
            errors.Add($"profile '{profile.Name}' never passes {{prompt}} — the agent would start with nothing to do");
        return errors;
    }

    /// <summary>
    /// Fill a profile's templates. Asking for a budget, model or session the tool has no way to take
    /// is an error rather than a silently dropped flag — an unenforced spend cap is not a cap.
    /// </summary>
    /// <param name="mcpConfig">The MCP configuration to hand the agent (<see cref="StoatMcpConfig"/>), through the profile's
    /// <see cref="LauncherProfile.McpArguments"/>; left out for a profile that takes none.</param>
    /// <param name="resume">Resume <paramref name="session"/> (stoat#129, #132) rather than start it: the profile's
    /// <see cref="LauncherProfile.ResumeArguments"/> in place of its session arguments, so the agent carries on in its own
    /// context with the new prompt.</param>
    /// <param name="lean">Start the worker lean (stoat#178): the profile's <see cref="LauncherProfile.LeanArguments"/>, and
    /// <paramref name="skillsDir"/> through its <see cref="LauncherProfile.SkillArguments"/> when it has skills to keep.</param>
    public static LaunchCommand Render(
        LauncherProfile profile, string prompt, double? budgetUsd, string? model, string? session,
        string? extraArguments, List<string> errors, string? mcpConfig = null, bool resume = false,
        bool lean = false, string? skillsDir = null)
    {
        var arguments = profile.Arguments.Select(a => a.Replace("{prompt}", prompt)).ToList();

        if (budgetUsd is { } budget)
        {
            if (profile.BudgetArguments is not { Count: > 0 } budgetArguments)
                errors.Add($"the '{profile.Name}' launcher has no spend cap, so --budget-usd (and --max-total-usd) cannot be enforced");
            else
                arguments.AddRange(budgetArguments.Select(a => a.Replace("{budget}", budget.ToString("0.##"))));
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            if (profile.ModelArguments is not { Count: > 0 } modelArguments)
                errors.Add($"the '{profile.Name}' launcher takes no model");
            else
                arguments.AddRange(modelArguments.Select(a => a.Replace("{model}", model)));
        }

        if (resume)
        {
            if (session is null || !profile.CanResume)
                errors.Add($"the '{profile.Name}' launcher cannot resume an agent's session");
            else
                arguments.AddRange(profile.ResumeArguments!.Select(a => a.Replace("{session}", session)));
        }
        else if (session is not null && profile.SessionArguments is { Count: > 0 } sessionArguments)
        {
            arguments.AddRange(sessionArguments.Select(a => a.Replace("{session}", session)));
        }

        if (mcpConfig is not null && profile.McpArguments is { Count: > 0 } mcpArguments)
        {
            arguments.AddRange(mcpArguments.Select(a => a.Replace("{mcp}", mcpConfig)));
        }

        if (lean)
        {
            if (!profile.TakesLean)
            {
                errors.Add($"the '{profile.Name}' launcher has no lean mode, so --lean cannot be honoured");
            }
            else
            {
                arguments.AddRange(profile.LeanArguments!);
                if (skillsDir is not null && profile.SkillArguments is { Count: > 0 } skillArguments)
                    arguments.AddRange(skillArguments.Select(a => a.Replace("{skills}", skillsDir)));
            }
        }

        if (profile.ResultArguments is { Count: > 0 } resultArguments) arguments.AddRange(resultArguments);

        arguments.AddRange(ShellWords.Split(extraArguments, errors));

        return new LaunchCommand(profile.Command, arguments);
    }

    /// <summary>
    /// How a person resumes the agent a launch started (stoat#113), or null when there is no way to:
    /// no preset session, or a tool with no resume. The worktree comes first because a session belongs to
    /// the directory it ran in.
    /// </summary>
    public static AgentResume? Resume(LauncherProfile profile, string? session, string worktree)
    {
        if (session is null || !profile.TakesSession || profile.ResumeArguments is not { Count: > 0 } resume) return null;

        var command = string.Join(' ', resume.Select(a => shellWord(a.Replace("{session}", session))).Prepend(shellWord(profile.Command)));
        return new AgentResume(session, worktree, $"cd {shellWord(worktree)} && {command}");
    }

    /// <summary>
    /// The MCP configuration every launched agent gets (stoat#129): one HTTP server, <c>stoat</c>, at the host the runner
    /// itself talks to, <c>{url}/api/mcp</c>. Inline JSON rather than a file, so nothing is written into a worktree and
    /// nothing outlives the run. Without it a headless agent has no <c>ask_person</c>, and "ask a person" in its prompt
    /// is an instruction it cannot follow.
    /// </summary>
    /// <remarks>The URL asks for the <see cref="Stoat.Coordination.McpProfiles.Worker"/> profile (stoat#178): the tools a worker
    /// uses, not the 71 a supervising session has. Every one of those schemas rode every call a worker made.</remarks>
    public static string StoatMcpConfig(string stoatUrl, string? profile = Stoat.Coordination.McpProfiles.Worker)
        => System.Text.Json.JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["stoat"] = new { type = "http", url = $"{stoatUrl.TrimEnd('/')}/api/mcp{(profile is null ? "" : $"?profile={profile}")}" }
            }
        });

    /// <summary>A word as a POSIX shell reads it: bare when it is safe, else single-quoted.</summary>
    private static string shellWord(string word)
        => word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || "-_./:=@%+,".Contains(c))
            ? word
            : $"'{word.Replace("'", "'\\''")}'";

    /// <summary>Does <c>--agent-args</c> choose how this tool handles permission prompts? (#28)</summary>
    public static bool NamesAPermissionPosture(LauncherProfile profile, string? agentArgs)
    {
        if (string.IsNullOrWhiteSpace(agentArgs) || profile.PostureFlags is not { Count: > 0 } flags) return false;

        return ShellWords.Split(agentArgs, [])
            .Any(argument => flags.Any(flag =>
                argument.Equals(flag, StringComparison.OrdinalIgnoreCase)
                || argument.StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase)));
    }
}
