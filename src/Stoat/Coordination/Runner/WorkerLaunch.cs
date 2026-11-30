namespace Stoat.Coordination.Runner;

/// <summary>Which model a worker asks for, and whose word that is (stoat#178).</summary>
/// <param name="Model">Null only for a launcher with no default of its own and nothing asked: the tool's own setting decides.</param>
/// <param name="Source"><c>node</c>, <c>--model</c>, <c>plan</c>, <c>default</c> (the launcher profile's), or <c>tool</c>.</param>
public record WorkerModelChoice(string? Model, string Source)
{
    /// <summary>What the launch line prints: "claude-sonnet-5-5", "claude-opus-5-5 (node)", "the tool's own model".</summary>
    public string Describe() => Model is null ? "the tool's own model" : Source == WorkerModel.DefaultSource ? Model : $"{Model} ({Source})";
}

/// <summary>
/// The worker's model (stoat#178). Before it, <c>run-plan</c> passed <c>--model</c> only when it was given one, so every
/// <c>claude -p</c> inherited the user's <c>~/.claude/settings.json</c> default: on 2026-10-26 that was Fable, for all eight
/// unattended attempts of a plan, and nothing said so. Now the most specific word wins: the node's <c>model:</c> (a hard node
/// asks for a bigger one), then the run's <c>--model</c>, then the plan's <c>model:</c>, then the launcher profile's documented
/// default — <see cref="Default"/> for Claude Code. A profile with no default and nothing asked leaves it to the tool.
/// </summary>
public static class WorkerModel
{
    /// <summary>Claude Code workers default to Sonnet 5.5: an unattended worker on one node of a plan does not need the model a
    /// person picked for their own interactive work. Overridden per run, per plan and per node, or in <c>~/.stoat/launchers.json</c>.</summary>
    public const string Default = "claude-sonnet-5-5";

    public const string DefaultSource = "default";

    public static WorkerModelChoice Resolve(string? node, string? run, string? plan, LauncherProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(node)) return new(node.Trim(), "node");
        if (!string.IsNullOrWhiteSpace(run)) return new(run.Trim(), "--model");
        if (!string.IsNullOrWhiteSpace(plan)) return new(plan.Trim(), "plan");
        if (!string.IsNullOrWhiteSpace(profile.DefaultModel)) return new(profile.DefaultModel.Trim(), DefaultSource);
        return new(null, "tool");
    }
}

/// <summary>The skills a lean worker is handed (stoat#178): a plugin directory to pass, and what is in it.</summary>
/// <param name="PluginDir">Null when there is nothing to hand it: no skill asked for is installed.</param>
public record LeanSkills(string? PluginDir, IReadOnlyList<string> Included, IReadOnlyList<string> Missing);

/// <summary>
/// The lean launch (stoat#178, <c>run-plan --lean</c>): a worker started without the user's own MCP servers, user settings,
/// user skills and user-enabled plugins, handed back only the skills it needs as one generated plugin.
/// </summary>
/// <remarks>
/// <para>
/// Measured on 2026-10-26 with Claude Code 2.1.310 (each first call of a plan's eight workers carried 107K-114K tokens): in an
/// empty directory a plain <c>claude -p</c> loaded 197 tools (166 of them MCP: claude.ai connectors and plugins' servers), 161
/// skills and 5 plugins. <c>--strict-mcp-config</c> leaves only the servers <c>--mcp-config</c> names (Stoat's): 28 tools.
/// <c>--setting-sources project,local</c> drops <c>~/.claude/settings.json</c> and with it the user's skills and the plugins it
/// enables: 22 skills left. The 22 are Claude Code's own and managed plugins'; no flag drops them short of
/// <c>--disable-slash-commands</c>, which drops every skill, the ones a worker needs included.
/// </para>
/// <para>
/// What it does NOT exclude: the repository's own <c>CLAUDE.md</c>, <c>.claude/settings.json</c> and <c>.claude/skills</c> (a
/// worker needs its repository's rules); Claude Code's built-in tools and bundled skills; auto memory. A repository's
/// <c>.mcp.json</c> IS excluded by <c>--strict-mcp-config</c>; even without it, the runner's <c>--mcp-config</c> server named
/// <c>stoat</c> wins over a project one of the same name (probed: only the <c>--mcp-config</c> URL was called). What dropping user settings also drops: the user's hooks (Stoat's own session hooks among them, so a lean worker's
/// permission prompts are not seen as awaiting-input — it runs with a posture that has none), permissions and the default model
/// (Stoat passes one).
/// </para>
/// </remarks>
public static class LeanWorkers
{
    /// <summary>The plugin a lean worker's skills arrive in, so <c>critterstack-sdd-code-from-specs</c> reads as
    /// <c>stoat-worker-skills:critterstack-sdd-code-from-specs</c> in the worker's skill list.</summary>
    public const string PluginName = "stoat-worker-skills";

    /// <summary>The skill a slice is told to load when nothing says otherwise, so a lean worker keeps it when it is installed.</summary>
    public static readonly IReadOnlyList<string> PromptSkills = [WorkerSkills.CodeFromSpecs];

    /// <summary>Where the user's skills live: <c>$CLAUDE_CONFIG_DIR/skills</c>, else <c>~/.claude/skills</c>.</summary>
    public static string UserSkillsRoot(Func<string, string?> environment)
        => Path.Combine(environment("CLAUDE_CONFIG_DIR") is { Length: > 0 } config
            ? config
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), "skills");

    /// <summary>Where the runner writes a plan's lean plugin: <c>~/.stoat/worker-skills/{plan}</c>.</summary>
    public static string PluginRoot(string plan)
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".stoat", "worker-skills", plan);

    /// <summary>What a lean worker of this plan gets: every skill its nodes use (stoat#185), the installed ones only. Pure: no file
    /// is touched.</summary>
    public static (IReadOnlyList<string> Included, IReadOnlyList<string> Missing) Choose(
        IReadOnlyList<string> declared, string userSkills, Func<string, bool> installed)
    {
        var wanted = declared.Concat(PromptSkills).Distinct(StringComparer.Ordinal).ToList();
        var included = wanted.Where(x => installed(Path.Combine(userSkills, x))).Order(StringComparer.Ordinal).ToList();
        // A prompt skill that is not installed is not the plan's problem: the prompt then points at the repository instead.
        var missing = declared.Where(x => !included.Contains(x, StringComparer.Ordinal)).Order(StringComparer.Ordinal).ToList();
        return (included, missing);
    }

    /// <summary>
    /// Write the plan's lean plugin: <c>.claude-plugin/plugin.json</c> and one symbolic link per skill under <c>skills/</c>,
    /// replacing what was there, so a skill dropped from the plan is gone on the next launch. Null when no skill is installed.
    /// </summary>
    public static LeanSkills Prepare(string plan, IReadOnlyList<string> declared, string userSkills, string? pluginRoot = null)
    {
        var (included, missing) = Choose(declared, userSkills, path => Directory.Exists(path));
        if (included.Count == 0) return new LeanSkills(null, included, missing);

        var root = pluginRoot ?? PluginRoot(plan);
        var manifest = Path.Combine(root, ".claude-plugin");
        var skills = Path.Combine(root, "skills");
        Directory.CreateDirectory(manifest);
        File.WriteAllText(Path.Combine(manifest, "plugin.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            name = PluginName,
            version = "1.0.0",
            description = $"The skills Stoat's lean workers on plan '{plan}' get (run-plan --lean)."
        }));

        if (Directory.Exists(skills))
        {
            foreach (var entry in new DirectoryInfo(skills).EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is not null || entry is FileInfo) entry.Delete();
                else ((DirectoryInfo)entry).Delete(recursive: true);
            }
        }

        Directory.CreateDirectory(skills);
        foreach (var skill in included) Directory.CreateSymbolicLink(Path.Combine(skills, skill), Path.Combine(userSkills, skill));

        return new LeanSkills(root, included, missing);
    }
}

/// <summary>How a runner writes an issue it creates (stoat#193). The marker is the one thing that must never change: it is how a later poll finds the issue, so
/// it is plain text in the body, where GitHub's search can see it, rather than an HTML comment.</summary>
public static class RealizedIssues
{
    public static string Marker(string plan, string node) => $"stoat-node:{plan}/{node}";

    public static string Body(string plan, string node, string? brief)
        => $"{brief ?? "From a Stoat plan."}\n\n---\nCreated by `stoat run-plan` for node `{node}` of plan `{plan}`, after a person approved it.\n\n{Marker(plan, node)}";

    /// <summary>The issue number off what <c>gh</c> printed: a URL from <c>create</c>, a bare number from the search, or nothing.</summary>
    public static int? NumberFrom(string? output)
        => output?.Trim().Split('/').LastOrDefault() is { Length: > 0 } last && int.TryParse(last, out var number) ? number : null;
}

/// <summary>
/// Which skills a node's work uses (stoat#185), the one place that is decided: the node's own, else the plan's, else a default
/// for its kind. <see cref="PlanStatus"/> stamps the answer on <see cref="NodeStatusView.Skills"/>, so <c>claim_node</c>,
/// <c>next_ready_nodes</c>, <c>get_node</c> and the runner all read one answer. A worker is TOLD, never forced: Claude Code can force
/// only one skill per launch, and only by giving up the prompt to it.
/// </summary>
public static class WorkerSkills
{
    public const string CodeFromSpecs = "critterstack-sdd-code-from-specs";

    /// <summary>What a kind of work uses when nobody said. Kept small on purpose: the prompt is thin, and the pack's taxonomy is the
    /// pack's. A slice is the one kind Stoat itself knows the method for.</summary>
    public static IReadOnlyList<string> DefaultFor(PlanNodeKind kind) => kind == PlanNodeKind.Slice ? [CodeFromSpecs] : [];

    public static IReadOnlyList<string> For(PlanNode node, IReadOnlyList<string> planSkills)
    {
        if (!Plans.CloudAgent.Takes(node.Kind)) return [];
        if (node.Skills.Count > 0) return node.Skills;
        return planSkills.Count > 0 ? planSkills : DefaultFor(node.Kind);
    }

    /// <summary>Which of a node's skills a session can load. A <c>plugin:skill</c> name can't be looked for on disk, so it is named
    /// and left to the tool. Pure: the caller says what is installed.</summary>
    public static (IReadOnlyList<string> Named, IReadOnlyList<string> Missing) Installed(IReadOnlyList<string> skills, Func<string, bool> installed)
    {
        var missing = skills.Where(x => !x.Contains(':') && !installed(x)).ToList();
        return (skills.Except(missing, StringComparer.Ordinal).ToList(), missing);
    }

    /// <summary>The prompt's sentence, or empty for a node that uses none.</summary>
    public static string Instruction(IReadOnlyList<string> skills)
        => skills.Count == 0 ? ""
            : skills.Count == 1 ? $"Load the {skills[0]} skill before you start, and follow it."
            : $"Load these skills before you start, and follow them: {string.Join(", ", skills)}.";
}

/// <summary>
/// How the runner puts a worker it launched on the agent roster (stoat#178, lessons item 27): the endpoint's own request, so the
/// runner can never send a shape the endpoint does not read. Before it, a worker's <c>report_activity</c> was refused "session
/// has no agent declaration", since nothing had declared it.
/// </summary>
public static class WorkerDeclaration
{
    /// <summary>The longest lease a declaration takes: a worker renews it only when it says something.</summary>
    public static Stoat.Coordination.Sessions.DeclareAgentRequest For(string agent, string host, string worktree, string? repository,
        string branch, string intent)
        => new(agent, host, worktree, repository, branch, intent, null, Stoat.Coordination.Sessions.AgentDeclaration.MaxLease.TotalMinutes);
}
