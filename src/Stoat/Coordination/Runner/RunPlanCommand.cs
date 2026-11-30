using Stoat.Coordination.Gates;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using JasperFx.CommandLine;
using Stoat.Console.Hosting;
using Stoat.Console.Repositories;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Plans;

namespace Stoat.Coordination.Runner;

public class RunPlanInput
{
    [Description("Plan slug whose slice, test-run-gate and approved issue nodes to work")]
    public string PlanSlug { get; set; } = string.Empty;

    [Description("The target application's repository directory — worktrees are created as siblings")]
    public string ProjectDir { get; set; } = string.Empty;

    [Description("Base URL of the Stoat host; defaults to http://localhost:5526")]
    [FlagAlias("url", 'u')]
    public string UrlFlag { get; set; } = "http://localhost:5526";

    [Description("Agents to run in parallel (default 2)")]
    public int ParallelFlag { get; set; } = 2;

    [Description("Let a node a person expedited on the plan page take one slot past --parallel instead of waiting for a running agent to exit (stoat#131)")]
    public bool ExpediteSlotFlag { get; set; }

    [Description("Attempts per node before giving up loudly (default 2)")]
    public int MaxAttemptsFlag { get; set; } = 2;

    [Description("Per-attempt spend cap, passed through the launcher's budget flag")]
    public double? BudgetUsdFlag { get; set; }

    [Description("Extra arguments appended to every agent invocation, e.g. permission flags — the runner deliberately sets none itself")]
    public string? AgentArgsFlag { get; set; }

    [Description("Agent identity for claims (default stoat-runner)")]
    public string AgentFlag { get; set; } = "stoat-runner";

    [Description("Seconds between agent spawns — simultaneous starts race (default 5)")]
    public int StaggerSecondsFlag { get; set; } = 5;

    [Description("Seconds between status polls (default 15)")]
    public int PollSecondsFlag { get; set; } = 15;

    [Description("Which launcher profile starts the agents: claude (default), codex, gemini, or one from --launchers (stoat#69)")]
    public string LauncherFlag { get; set; } = LauncherProfiles.DefaultName;

    [Description("A cloud launcher profile from --launchers (\"cloud\": true) that hands nodes marked for a cloud agent to one, taking no local slot (stoat#140)")]
    public string? CloudLauncherFlag { get; set; }

    [Description("The Stoat URL a cloud agent can reach, for its claim's renewals (default --url)")]
    public string? CloudUrlFlag { get; set; }

    [Description("A JSON file of launcher profiles laid over the built-ins (default ~/.stoat/launchers.json)")]
    public string? LaunchersFlag { get; set; }

    [Description("Override the launcher profile's executable, e.g. a wrapper script")]
    public string? AgentCommandFlag { get; set; }

    [Description("The model every worker asks for, over the plan's model: (a node's own model: still wins). Default: the launcher's documented one, claude-sonnet-5-5 for claude, never your interactive default (stoat#178)")]
    public string? ModelFlag { get; set; }

    [Description("Start each worker lean: without your own MCP servers, user settings, user skills and plugins, keeping the plan's skills: and the skill the prompt names (stoat#178)")]
    public bool LeanFlag { get; set; }

    [Description("Stay resident: when nothing is left to do, wait for new ready work instead of exiting (stoat#68)")]
    public bool WatchFlag { get; set; }

    [Description("Start paused: register with Stoat and wait for a person's Start on the plan page (needs --watch, stoat#102)")]
    public bool PausedFlag { get; set; }

    [Description("Stop claiming once this run passes this total: the per-attempt budgets handed out with --budget-usd, else what the agents reported they cost (stoat#178)")]
    public double? MaxTotalUsdFlag { get; set; }

    [Description("Stop claiming after this many minutes; agents already running finish")]
    public int? MaxMinutesFlag { get; set; }

    [Description("Stop claiming after this many attempts in a row get nowhere")]
    public int? MaxConsecutiveFailuresFlag { get; set; }

    [Description("Times the runner may resume a node's own agent to fix its own PR's trouble (red CI, an owed gate, a conflict it made) before a person is called (default 2; stoat#129, #132, #262)")]
    public int MaxFixAttemptsFlag { get; set; } = FollowUps.DefaultMaxAttempts;

    [Description("Times the runner may resume a node's own agent to rebase a PR that other PRs' merges made conflict or fall behind, one per PR head and base tip, before a person is called (default 5; stoat#262)")]
    public int MaxRebasesFlag { get; set; } = FollowUps.DefaultMaxRebases;

    [Description("Minutes an agent may hold its PR's red CI or conflict with no push before it counts as stalled and is restarted once, then a person is called (default 20, 0 never; stoat#143)")]
    public int FixStallMinutesFlag { get; set; } = (int)FollowUps.DefaultStallAfter.TotalMinutes;

    [Description("Seconds to let an exited agent's work become observable before judging it (default 180)")]
    public int SettleSecondsFlag { get; set; } = 180;

    [Description("Launch only these node ids — every other node takes part through readiness alone (stoat#88)")]
    public IEnumerable<string> NodeFlag { get; set; } = [];

    [Description("Never launch these node ids, e.g. slices known to be unpassable (stoat#88)")]
    [FlagAlias("skip", 'k')]
    public IEnumerable<string> SkipFlag { get; set; } = [];

    [Description("Launch the --node nodes even while an upstream is not done — the plan's own status is unchanged")]
    public bool IgnoreDependenciesFlag { get; set; }

    [Description("KEY=VALUE set in each agent's environment, filled per node: {plan} {node} {ident} {worktree} — e.g. a database or schema per agent (stoat#90)")]
    [FlagAlias("agent-env", 'E')]
    public IEnumerable<string> AgentEnvFlag { get; set; } = [];

    [Description("A command run in each new worktree, with the agent's environment, before the agent starts — e.g. creating its database (stoat#90)")]
    [FlagAlias("agent-setup", 'S')]
    public string? AgentSetupFlag { get; set; }

    [Description("Where a plan's integration branch is cut from when it does not exist yet, and an issue's worktree (or any node's, with no integration branch or repos: branch); default: the remote's default branch after a fetch, never the checkout's HEAD (stoat#106, #255)")]
    [FlagAlias("base", 'B')]
    public string? BaseFlag { get; set; }

    [Description("A command that re-runs a done slice's specs (or a gate's suite) on its committed branch before it is called mergeable; {specs} expands to a slice's spec identities (stoat#87)")]
    public string? VerifyCommandFlag { get; set; }

    // Explicit short forms, because the derived ones collide: two flags starting "allow-" both
    // want -a, and an ambiguous alias is not resolved, it is dropped — `-a` prints usage and the
    // run does not start, which reads like a malformed command rather than a naming clash.
    [Description("Start even though --agent-args names no permission posture — agents may stall on their first write")]
    [FlagAlias("allow-prompting", 'p')]
    public bool AllowPromptingFlag { get; set; }

    [Description("Start even though no slice's specs or gate's runs can be observed — nothing will ever derive done")]
    [FlagAlias("allow-unprovable", 'e')]
    public bool AllowUnprovableFlag { get; set; }
}

/// <summary>
/// <c>stoat run-plan &lt;slug&gt; &lt;projectDir&gt;</c> — work a plan's ready nodes unattended
/// (issue #24, widened by stoat#68 and stoat#97): for each ready slice and test-run gate — and each issue a person has given the
/// go-ahead — claim it, spawn an agent in its own git worktree with the claim NAMED in the prompt,
/// and let evidence decide done: a slice's spec-identity gate (#23), a gate's tagged run, an issue's closing. The
/// runner never asserts anything: an agent exiting cleanly moves no status — evidence does.
/// </summary>
/// <remarks>
/// The operational rules are the ones the K9DatingApp orchestrator paid to learn: one worktree
/// per agent (shared trees lose updates), staggered spawns, per-attempt budget caps, bounded
/// retry with a loud give-up, a prompt that fences off the SHARED MACHINE the worktree cannot
/// (#28), a stop file (<c>.stoat-stop</c> in the project dir) that halts
/// NEW claims without touching in-flight work — and no automatic merging: a green gate proves
/// the specs pass in the worktree, not that the merge composes, so finishing prints the merge
/// command and leaves the decision to a human (or a later iteration behind an explicit flag).
/// Decisions live in <see cref="ChapterRun"/> and are unit-tested; what remains here is process
/// and HTTP orchestration, deliberately thin.
/// </remarks>
[Description("Work a plan's ready slice, test-run-gate and approved issue nodes unattended: claim, spawn an agent per node in its own worktree, and let evidence decide done", Name = "run-plan")]
public partial class RunPlanCommand : JasperFxAsyncCommand<RunPlanInput>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // The plan's integration branch (stoat#100) and the worktree this runner owns for it; null for a
    // plan that names none, which keeps the plain shape: a merge command printed for a person.
    private string? _integration;
    private string? _integrationWorktree;

    // Why each node is not mergeable, in words, for the plan page's callouts (stoat#102).
    private readonly Dictionary<string, string> _unmergeableWhy = new(StringComparer.Ordinal);

    // Merge-on-green: why a node's PR is waiting on a person, and which PRs a merge was already tried
    // for, so a refusal is said once and not retried every poll (a restart-node clears both).
    private readonly Dictionary<string, string> _mergeHeld = new(StringComparer.Ordinal);

    /// <summary>The agent last launched on each node, and how a person resumes it (stoat#113). In memory,
    /// like the give-ups it explains: a runner that restarts has launched nothing yet.</summary>
    private readonly Dictionary<string, Stoat.Coordination.PlanRunners.AgentResume> _agents = new(StringComparer.Ordinal);

    /// <summary>What each node's last exited agent said on its way out, until the attempt is judged (stoat#115).</summary>
    private readonly Dictionary<string, AgentReport> _reports = new(StringComparer.Ordinal);

    /// <summary>What an agent left for a person, per node (stoat#115), ONLY when the server would not keep it on the plan (one predating
    /// stoat#230): cleared when the node is launched again, restarted, or a person dismisses it. An ASKED one holds the node
    /// (<see cref="RunnerConfig.AwaitingAnswer"/>). Normally the plan keeps it, and a restart of this runner loses nothing.</summary>
    private readonly Dictionary<string, AgentQuestion> _questions = new(StringComparer.Ordinal);

    /// <summary>Answers kept on the plan that this runner has handed to an agent (stoat#230), by question id, so one is delivered once
    /// even when recording the delivery fails.</summary>
    private readonly HashSet<string> _delivered = new(StringComparer.Ordinal);

    /// <summary>Answers whose session cannot be resumed here (stoat#230), by node: the node's next attempt carries them in its prompt.</summary>
    private readonly Dictionary<string, Plans.NodeQuestion> _answerInPrompt = new(StringComparer.Ordinal);

    /// <summary>The nodes whose resume line this runner has tried to rebuild from their latest claim (stoat#230), once each.</summary>
    private readonly HashSet<string> _resumeRebuilt = new(StringComparer.Ordinal);

    /// <summary>Each node's brief (stoat#123), from the plan detail the loop reads every round.</summary>
    private Dictionary<string, string> _briefs = new(StringComparer.Ordinal);

    /// <summary>The plan's shared resources and what each node uses (stoat#101), from the plan detail.</summary>
    private Dictionary<string, int> _resources = new(StringComparer.Ordinal);

    private Dictionary<string, IReadOnlyList<string>> _uses = new(StringComparer.Ordinal);

    /// <summary>What this round held back for a full resource, said once per change.</summary>
    private IReadOnlyDictionary<string, IReadOnlyList<string>>? _waiting;

    /// <summary>The gates that re-verify on branch change (stoat#124), from the plan detail.</summary>
    private HashSet<string> _reverify = new(StringComparer.Ordinal);

    /// <summary>What this runner reports stale this round (stoat#124).</summary>
    private IReadOnlyList<Stoat.Coordination.PlanRunners.StaleGate> _stale = [];

    /// <summary>How far each done gate's proof is behind the release branch this round (stoat#228).</summary>
    private IReadOnlyList<Stoat.Coordination.PlanRunners.GateProofBehind> _proofs = [];

    /// <summary>The branch this checkout's gates release from (stoat#228): the integration branch, else the repository's branch in
    /// the plan, else the remote default branch, fetched every <see cref="DriftEvery"/>. Null when none can be told.</summary>
    private string? _releaseRef;

    private DateTimeOffset _releaseCheckedAt = DateTimeOffset.MinValue;

    /// <summary>Commit counts by commit and release tip, so a poll asks git only about what moved.</summary>
    private readonly Dictionary<string, int?> _behindMemo = new(StringComparer.Ordinal);

    /// <summary>The base against the integration branch (stoat#118), checked every <see cref="DriftEvery"/>.</summary>
    private Stoat.Coordination.PlanRunners.BaseDrift? _drift;

    private DateTimeOffset _driftCheckedAt = DateTimeOffset.MinValue;

    /// <summary>A fetch and a merge-tree are cheap, but not every-poll cheap.</summary>
    private static readonly TimeSpan DriftEvery = TimeSpan.FromMinutes(5);

    /// <summary>Each re-armed gate, as node and the commit it had passed on, so it is reset once per re-arm.</summary>
    private readonly HashSet<string> _rearmed = new(StringComparer.Ordinal);

    /// <summary>Each node's done dependencies at the last poll (stoat#270): when they grow, its attempts start over.</summary>
    private IReadOnlyDictionary<string, IReadOnlySet<string>>? _doneDependencies;

    /// <summary>The held nodes whose "awaiting an answer" skip has been said, so a node held again later says it again.</summary>
    private readonly HashSet<string> _heldSaid = new(StringComparer.Ordinal);

    /// <summary>The reds (<c>repo@commit</c>) this runner has asked Stoat to add a fix for (stoat#260), and the proposals it has asked to
    /// withdraw, so each is asked once and not every poll.</summary>
    private readonly HashSet<string> _baseFixAsked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _baseFixWithdrawn = new(StringComparer.Ordinal);

    /// <summary>The base fixes whose merging agent's session this runner has tried to resume (stoat#260, decision 10), once each: a
    /// later attempt is a fresh worker.</summary>
    private readonly HashSet<string> _baseFixResumeTried = new(StringComparer.Ordinal);

    // stoat#108: each done upstream issue's merge commit ("" when its issue closed with no merged PR), and
    // why one that could not be taken onto the integration branch is holding its dependents.
    private readonly Dictionary<string, string> _issueMerges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _upstreamHeld = new(StringComparer.Ordinal);
    // "node|pr|head": a merge tried on that head (stoat#132). "node|pr": a refusal that is a person's, held until a restart.
    private readonly HashSet<string> _mergeTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mergeRefused = new(StringComparer.OrdinalIgnoreCase);

    internal sealed record SliceInfo(string? Slice, string? Pattern, string? Domain, IReadOnlyList<string> Specs);

    /// <param name="Report">What the agent said on its way out (stoat#115), complete once both its streams have
    /// closed; null from a launcher that reports no result, or a result that would not parse.</param>
    /// <param name="Answered">Resumed with a person's answer to the question it left (stoat#141).</param>
    /// <param name="Kind">Why it runs, as the status reports it (stoat#271): one of <see cref="Stoat.Coordination.PlanRunners.RunnerWorkerKinds"/>.</param>
    /// <param name="Session">The session its claim was made with, or null from a launcher that takes none.</param>
    /// <param name="MaxFixAttempts">On a follow-up: the budget <paramref name="Attempt"/> is a fix attempt of.</param>
    private sealed record RunningAgent(string NodeId, int Attempt, Process Process, string Worktree, string Branch, Task<AgentReport?> Report,
        bool FollowUp = false, bool Answered = false, string? Log = null, string? FollowUpKey = null, string? Model = null, string? FollowUpCause = null,
        string Kind = Stoat.Coordination.PlanRunners.RunnerWorkerKinds.Launch, string? Session = null, int? MaxFixAttempts = null)
    {
        public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;

        public Stoat.Coordination.PlanRunners.RunnerAgent ToWorker()
            => new(NodeId, Kind, Attempt, Worktree, StartedAt, Session, Model, MaxFixAttempts, Log);
    }

    /// <summary>A person's answer to each node's exited agent, and what the agent did with it (stoat#141). In memory, like
    /// the questions: cleared by a restart of the node.</summary>
    private readonly Dictionary<string, Stoat.Coordination.PlanRunners.AgentConversation> _conversations = new(StringComparer.Ordinal);

    // stoat#129, #132: an issue agent's PR is still this run's to look after once it opens. The nodes an agent of this run
    // worked; the fix attempts spent per node (CI fixes and rebases share one budget); the PR heads each was resumed on
    // (once per head); and what each follow-up says now — handed to its agent, or needing a person.
    private readonly Dictionary<string, DateTimeOffset> _launched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _fixAttempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _resumedHeads = new(StringComparer.Ordinal);
    // stoat#262: the rebases other PRs' merges cost each node (its own budget); the head each PR was last seen mergeable on, and since when;
    // and the nodes whose budgets and LaunchedHere were taken back from the store after a restart (once each).
    private readonly Dictionary<string, int> _rebases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Head, DateTimeOffset Since)> _lastMergeable = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _followUpsRebuilt = new(StringComparer.Ordinal);
    private Dictionary<string, FollowUpDecision> _followUps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>?> _conflictingFiles = new(StringComparer.Ordinal);

    // stoat#143: since when each node's problem has been in an alive agent's hands on the same PR head (a stall is a long one);
    // the nodes held because their base was red, to rebase once it is green; and the PR heads found never tested against
    // their base's tip before a merge-on-green merge, with how far behind.
    private readonly Dictionary<string, (string Key, DateTimeOffset Since)> _inHandSince = new(StringComparer.Ordinal);
    private readonly HashSet<string> _heldForBase = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _behindBase = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool?> _mergeQueues = new(StringComparer.OrdinalIgnoreCase);

    // stoat#144: when each node stopped by a usage limit is resumed, and the agents found alive on a limit message, stopped to be.
    private readonly Dictionary<string, DateTimeOffset> _limited = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UsageLimit> _hungOnLimit = new(StringComparer.Ordinal);

    /// <summary>An agent quiet this long on a usage-limit message is hung on it, not working (stoat#144).</summary>
    private static readonly TimeSpan HungOnLimitAfter = TimeSpan.FromMinutes(2);

    // Nodes handed to a cloud agent (stoat#140), and when; the Stoat URL those agents renew their claims at.
    private readonly Dictionary<string, DateTimeOffset> _inCloud = new(StringComparer.Ordinal);

    /// <summary>A cloud agent's lease: the longest a claim takes, since it renews itself from somewhere nothing here sees.</summary>
    internal static readonly int CloudLeaseMinutes = (int)Stoat.Coordination.Claims.NodeClaim.MaxLease.TotalMinutes;
    private string _cloudUrl = "";

    // The MCP configuration handed to every agent (stoat#129), or null for a launcher that takes none.
    private string? _mcpConfig;

    // stoat#178: the plan's and each node's worker model, from the plan detail every round; the plan's lean skills, and the plugin
    // they were last written to; what this run's agents reported they cost.
    private string? _planModel;
    private Dictionary<string, string> _nodeModels = new(StringComparer.Ordinal);
    private IReadOnlyList<string> _planSkills = [];
    private readonly HashSet<string> _skillsSaid = new(StringComparer.Ordinal);
    private LeanSkills? _lean;
    private double _spentUsd;
    private int _costedAttempts;
    private string _stoatUrl = "";
    private LauncherProfile? _profile;

    public RunPlanCommand()
    {
        Usage("Build a plan's slices").Arguments(x => x.PlanSlug, x => x.ProjectDir);
    }

    public override async Task<bool> Execute(RunPlanInput input)
    {
        var projectDir = Path.GetFullPath(input.ProjectDir);
        if (!Directory.Exists(projectDir))
        {
            System.Console.Error.WriteLine($"No directory at {projectDir}");
            return false;
        }

        // Which tool starts the agents (stoat#69). Everything tool-specific comes from the profile.
        var profileErrors = new List<string>();
        var profiles = LauncherProfiles.Load(input.LaunchersFlag ?? LauncherProfiles.DefaultPath, profileErrors);
        foreach (var error in profileErrors) System.Console.Error.WriteLine(error);
        if (!profiles.TryGetValue(input.LauncherFlag, out var profile))
        {
            System.Console.Error.WriteLine($"No launcher profile '{input.LauncherFlag}'. Known: {string.Join(", ", profiles.Keys.Order())}.");
            return false;
        }

        if (profile.Cloud)
        {
            System.Console.Error.WriteLine($"'{profile.Name}' is a cloud launcher: pass it as --cloud-launcher, beside a local --launcher (stoat#140).");
            return false;
        }

        // The cloud launcher (stoat#140): nodes marked for a cloud agent go to it, taking no local slot.
        LauncherProfile? cloudProfile = null;
        if (input.CloudLauncherFlag is { Length: > 0 } cloudName)
        {
            if (!profiles.TryGetValue(cloudName, out cloudProfile) || !cloudProfile.Cloud)
            {
                System.Console.Error.WriteLine(cloudProfile is null
                    ? $"No launcher profile '{cloudName}' for --cloud-launcher. Known: {string.Join(", ", profiles.Keys.Order())}."
                    : $"'{cloudName}' is not a cloud launcher — a profile in {input.LaunchersFlag ?? LauncherProfiles.DefaultPath} with \"cloud\": true.");
                return false;
            }
        }

        if (input.AgentCommandFlag is { Length: > 0 } command) profile = profile with { Command = command };
        if (!profile.Verified)
        {
            System.Console.WriteLine($"⚠ The '{profile.Name}' launcher is not marked verified — nobody has run it end to end yet. Watch the first agent's log.");
        }

        // Refuse the run that cannot work rather than spawning agents that each stall on their
        // first file write (#28). The runner still sets no posture itself — choosing one is the
        // operator's call and a consequential one — but starting without any is never the
        // intent, and the failure it produces looks like a hung agent rather than a missing flag.
        // A malformed --agent-args says so first, rather than reading as a missing posture (stoat#89).
        var argumentErrors = new List<string>();
        ShellWords.Split(input.AgentArgsFlag, argumentErrors);
        if (argumentErrors.Count > 0)
        {
            foreach (var error in argumentErrors) System.Console.Error.WriteLine(error);
            return false;
        }

        if (!input.AllowPromptingFlag && !LauncherProfiles.NamesAPermissionPosture(profile, input.AgentArgsFlag))
        {
            System.Console.Error.WriteLine(
                "--agent-args names no permission posture, so every agent will stop and ask before its first file write "
                + "and the run will make no progress unattended.");
            System.Console.Error.WriteLine(
                $"  The '{profile.Name}' launcher's posture flags: {string.Join(", ", profile.PostureFlags ?? [])} (read the shared-machine note in the docs first),");
            System.Console.Error.WriteLine(
                "  or --allow-prompting to start anyway.");
            return false;
        }

        // A spend limit that cannot be enforced is not a limit — refuse it up front, not mid-run.
        var renderErrors = new List<string>();
        LauncherProfiles.Render(profile, "probe", input.BudgetUsdFlag, WorkerModel.Resolve(null, input.ModelFlag, null, profile).Model, null,
            input.AgentArgsFlag, renderErrors, lean: input.LeanFlag);
        renderErrors.AddRange(AgentEnvironment.Validate(input.AgentEnvFlag));
        foreach (var (flag, operatorCommand) in new[] { ("--agent-setup", input.AgentSetupFlag), ("--verify-command", input.VerifyCommandFlag) })
        {
            if (operatorCommand is null) continue;
            var commandErrors = new List<string>();
            if (ShellWords.Split(operatorCommand, commandErrors).Count == 0 && commandErrors.Count == 0) commandErrors.Add("is empty");
            renderErrors.AddRange(commandErrors.Select(x => $"{flag}: {x.Replace("--agent-args ", "")}"));
        }
        // Without --budget-usd, --max-total-usd counts what the agents REPORTED they cost (stoat#178). That needs a launcher whose
        // result carries a cost; one that reports nothing would never reach the cap, and an unenforced cap is not a cap.
        if (input.MaxTotalUsdFlag is not null && input.BudgetUsdFlag is null && !profile.ReportsResult)
        {
            renderErrors.Add($"--max-total-usd without --budget-usd counts the cost each agent reports, and the '{profile.Name}' launcher reports none — pass --budget-usd");
        }

        if (renderErrors.Count > 0)
        {
            foreach (var error in renderErrors) System.Console.Error.WriteLine(error);
            return false;
        }

        using var http = new HttpClient { BaseAddress = new Uri(input.UrlFlag.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(15) };

        // Every agent gets this host's MCP server (stoat#129): ask_person and the claim tools are how it reaches a person.
        _profile = profile;
        _stoatUrl = input.UrlFlag.TrimEnd('/');
        _mcpConfig = profile.TakesMcp ? LauncherProfiles.StoatMcpConfig(_stoatUrl) : null;

        if (await fetchJson(http, $"api/plans/{input.PlanSlug}") is null)
        {
            System.Console.Error.WriteLine($"No plan '{input.PlanSlug}' at {input.UrlFlag} — is the Stoat host running?");
            return false;
        }

        // The checkout's own repository: an issue is only this run's to fix if it lives here.
        var projectRepository = GitRemotes.FindRoot(projectDir) is { } root ? GitRemotes.SlugForRoot(root) : null;

        var only = input.NodeFlag.ToHashSet(StringComparer.Ordinal);
        var config = new RunnerConfig(input.ParallelFlag, input.MaxAttemptsFlag, projectRepository, input.AgentFlag,
            only.Count > 0 ? only : null,
            input.SkipFlag.Any() ? input.SkipFlag.ToHashSet(StringComparer.Ordinal) : null,
            input.IgnoreDependenciesFlag, ExpediteSlot: input.ExpediteSlotFlag, CloudLauncher: cloudProfile is not null);
        _cloudUrl = (input.CloudUrlFlag ?? input.UrlFlag).TrimEnd('/');
        if (cloudProfile is not null)
        {
            System.Console.WriteLine($"  nodes marked for a cloud agent go to the '{cloudProfile.Name}' cloud launcher, taking no local slot; they renew their claims at {_cloudUrl}.");
            if (Uri.TryCreate(_cloudUrl, UriKind.Absolute, out var reachable) && reachable.IsLoopback)
                System.Console.WriteLine("  ⚠ a cloud agent cannot reach a localhost Stoat: pass --cloud-url with an address it can, or its claim lapses after four hours.");
            if (input.BudgetUsdFlag is not null && cloudProfile.BudgetArguments is not { Count: > 0 })
                System.Console.WriteLine($"  ⚠ the '{cloudProfile.Name}' cloud launcher takes no spend cap: --budget-usd does not bound cloud agents.");
        }
        var limits = new LoopLimits(
            input.MaxTotalUsdFlag,
            input.MaxMinutesFlag is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            input.MaxConsecutiveFailuresFlag);
        var settle = TimeSpan.FromSeconds(input.SettleSecondsFlag);
        var started = DateTimeOffset.UtcNow;

        var attempts = new Dictionary<string, int>();
        var running = new List<RunningAgent>();
        var verifying = new Dictionary<string, Process>();
        var branchSaid = new Dictionary<string, BranchVerdict>();
        var verified = new Dictionary<string, bool>();
        var unmergeable = new HashSet<string>();
        var elsewhere = new HashSet<string>();

        // Slices already done when the run starts are not this run's to vouch for: their branches were
        // merged, or never existed, and judging them would flag every finished slice in the plan.
        var doneAtStart = new HashSet<string>();
        var settling = new Dictionary<string, DateTimeOffset>();
        var succeeded = new HashSet<string>();
        var gaveUp = new List<GiveUp>();
        var launchedUsd = 0.0;
        var consecutiveFailures = 0;
        string? stopReason = null;
        var failedOut = false;
        var waitingSaid = false;

        // Every node whose give-up or skip has been printed. Fed back to Decide so each is said
        // exactly once (#27): the attempt count cannot carry that fact, because it stops at
        // MaxAttempts and every later poll looks identical to the one that first hit it.
        var announced = new HashSet<string>();
        var stopFile = Path.Combine(projectDir, ".stoat-stop");

        if (input.PausedFlag && !input.WatchFlag)
        {
            System.Console.Error.WriteLine("--paused needs --watch: a paused run waits for a person's Start, so it has to stay resident to hear it.");
            return false;
        }

        // Resident, it registers as a plan runner so a person can start, pause, resume it and restart a
        // node from the plan page (stoat#102). The runner is the client, whether a terminal or the page's Start (stoat#245) launched it.
        var resident = ResidentState.Starting(input.PausedFlag, DateTimeOffset.UtcNow);
        await using var link = input.WatchFlag
            ? new PlanRunnerLink(new Uri(input.UrlFlag.TrimEnd('/') + "/"), new Stoat.Coordination.PlanRunners.PlanRunnerRegistration(
                $"{input.PlanSlug}-{Guid.NewGuid().ToString("N")[..8]}", input.PlanSlug, projectDir,
                GitRemotes.FindRoot(projectDir) is { } checkout ? GitRemotes.SlugForRoot(checkout) : null,
                Environment.MachineName, Environment.ProcessId, input.PausedFlag, Stoat.Coordination.Gates.GateExec.ProcessStartedAt(),
                input.ParallelFlag, input.LauncherFlag, input.AgentArgsFlag))
            : null;
        if (link is not null)
        {
            if (await link.RegisterAsync(CancellationToken.None))
            {
                link.Listen();
                System.Console.WriteLine($"  registered as plan runner '{link.RunnerId}' — start, pause, resume and restart nodes from the plan page{(input.PausedFlag ? "; waiting for a person's Start" : "")}.");
            }
            else if (link.Refusal is { } refusal)
            {
                System.Console.Error.WriteLine($"Not starting: {refusal}");
                return false;
            }
            else
            {
                System.Console.WriteLine("  ⚠ could not register with Stoat as a plan runner — the run goes on, but the plan page cannot steer it");
                link.Listen();
            }
        }

        // Checked on the FIRST status, not before the loop: the runner has to see the plan's own
        // view of its evidence, and that only exists once the host has answered.
        var checkedEvidence = false;

        System.Console.WriteLine(
            $"Running plan '{input.PlanSlug}' with the '{profile.Name}' launcher — {input.ParallelFlag} agent(s) in parallel"
            + $"{(projectRepository is null ? ", no git remote here so no issue nodes" : $", issues in {projectRepository}")}"
            + $"{(input.WatchFlag ? ", resident" : "")}"
            + $"{(config.Only is not null ? $", only {string.Join(", ", config.Only.Order())}" : "")}"
            + $"{(config.Skip is not null ? $", skipping {string.Join(", ", config.Skip.Order())}" : "")}"
            + $"{(config.IgnoreDependencies ? " (ignoring their dependencies)" : "")}.");
        if (input.VerifyCommandFlag is null)
        {
            System.Console.WriteLine(
                "  no --verify-command: a done slice's or gate's branch is checked for committed work, but nothing is re-run on it.");
        }

        // stoat#178: say which model the workers get, and whose word that is, before any of them starts.
        var runModel = WorkerModel.Resolve(null, input.ModelFlag, null, profile);
        System.Console.WriteLine($"  workers ask for {runModel.Describe()}{(input.ModelFlag is null ? " unless the plan or a node names one" : " unless a node names one")}"
                                 + $"{(input.LeanFlag ? "; lean: no user MCP servers, settings, skills or plugins" : "")}.");
        if (input.MaxTotalUsdFlag is { } cap && input.BudgetUsdFlag is null)
            System.Console.WriteLine($"  --max-total-usd ${cap:0.##} counts what agents report as they exit: agents still running can carry the total past it.");

        while (true)
        {
            await renewClaims(http, input, running);

            // Reap finished agents first: release the claim whatever happened — evidence, not
            // the exit code, is the verdict, and it is read once the work has had time to show.
            foreach (var agent in running.Where(x => x.Process.HasExited).ToList())
            {
                running.Remove(agent);
                settling[agent.NodeId] = DateTimeOffset.UtcNow;
                _ended[agent.NodeId] = new EndedAttempt(agent.Attempt, agent.FollowUp, agent.FollowUpKey, agent.FollowUpCause);
                // A question it was parked on would die with the claim (stoat#114): kept on the plan first, so it holds the node and
                // its answer resumes this session (stoat#264).
                var served = await servedNode(http, input, agent.NodeId);
                if (await carryOpenQuestion(http, input, served, agent) is { } carried) _carried[agent.NodeId] = carried;
                else _carried.Remove(agent.NodeId);
                await release(http, input, agent.NodeId);

                // Both streams close with the process; a grandchild holding one open is not worth waiting on.
                var report = await agent.Report.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(x => x.IsCompletedSuccessfully ? x.Result : null);
                if (report is not null) _reports[agent.NodeId] = report;
                else _reports.Remove(agent.NodeId);

                // The PR it opened is the node's, whatever its body says (stoat#265).
                await linkPullRequests(http, input, served, agent, report);

                // What it cost (stoat#178): this run's total for --max-total-usd, and the node's on the plan page.
                if (report?.CostUsd is { } cost)
                {
                    _spentUsd += cost;
                    _costedAttempts++;
                    await reportCost(http, input, agent.NodeId, report, agent.Model, agent.Worktree);
                }

                // Stopped by its usage limit (stoat#144): not a failure, not a question, not a stall. It is resumed in its own
                // session once the limit resets, and the attempt it was on is given back.
                var exitedAt = DateTimeOffset.UtcNow;
                var limit = _hungOnLimit.Remove(agent.NodeId, out var hung)
                    ? hung
                    : UsageLimits.Find($"{report?.Result}\n{(_output.TryGetValue(agent.NodeId, out var printed) ? printed.Recent : "")}", exitedAt);
                _output.TryRemove(agent.NodeId, out _);
                if (limit is not null)
                {
                    settling.Remove(agent.NodeId);
                    _reports.Remove(agent.NodeId);
                    _ended.Remove(agent.NodeId);
                    _carried.Remove(agent.NodeId);
                    _limited[agent.NodeId] = UsageLimits.ResumeAt(limit, exitedAt);
                    if (agent.FollowUp)
                    {
                        await giveBackFix(http, input, agent.NodeId, agent.FollowUpKey, agent.FollowUpCause);
                    }
                    else if (agent.Attempt > 0 && attempts.TryGetValue(agent.NodeId, out var tried))
                    {
                        attempts[agent.NodeId] = Math.Max(0, tried - 1);
                    }

                    System.Console.WriteLine($"  ⏸ '{agent.NodeId}' stopped on a usage limit ({limit.Message}) — resuming it at {UsageLimits.Describe(_limited[agent.NodeId])}; no attempt spent");
                    agent.Process.Dispose();
                    continue;
                }
                // A resumed session reports its id; should the tool have forked it, the next resume follows the new one.
                if (report?.Session is { Length: > 0 } reported && _agents.TryGetValue(agent.NodeId, out var known) && known.Session != reported
                    && LauncherProfiles.Resume(profile, reported, known.Worktree) is { } followed)
                {
                    _agents[agent.NodeId] = followed;
                }
                // An agent resumed with a person's answer (stoat#141): its final message is its reply in the conversation.
                if (agent.Answered && _conversations.TryGetValue(agent.NodeId, out var talk))
                    _conversations[agent.NodeId] = talk with { Running = false, Reply = report?.Result, RepliedAt = DateTimeOffset.UtcNow, Tail = tailOf(agent.Log) };
                var summary = report is null ? "" : AgentFinalMessage.Summary(report) is { Length: > 0 } said ? $", {said}" : "";
                System.Console.WriteLine($"  agent for '{agent.NodeId}' exited ({agent.Process.ExitCode}{summary}) — the evidence will say what it did"
                                         + (report?.CostUsd is not null ? $"; this run's agents have reported ${_spentUsd:0.00} over {_costedAttempts} attempt(s)" : ""));
                // A resident runner launches agents for hours: let each one's pipes go when it is reaped.
                agent.Process.Dispose();
            }

            // Re-read every round: in a resident loop the plan grows, and a node can gain its go-ahead.
            var detail = await fetchJson(http, $"api/plans/{input.PlanSlug}");
            var status = await fetchJson(http, $"api/plans/{input.PlanSlug}/status");
            if (detail is null || status is null)
            {
                System.Console.Error.WriteLine("Stoat host unreachable — waiting");
                await Task.Delay(TimeSpan.FromSeconds(input.PollSecondsFlag));
                continue;
            }

            var slices = sliceInfo(detail.Value);
            _briefs = briefs(detail.Value);
            _planModel = text(detail.Value, "model");
            _nodeModels = detail.Value.TryGetProperty("nodes", out var modelled)
                ? modelled.EnumerateArray().Where(x => text(x, "model") is { Length: > 0 })
                    .ToDictionary(x => x.GetProperty("id").GetString()!, x => text(x, "model")!, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            // Every skill the plan's nodes use (stoat#185), the plan's own among them: a lean worker's plugin is per plan.
            var planSkills = status.Value.GetProperty("nodes").EnumerateArray().SelectMany(nodeSkills)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (input.LeanFlag && (_lean is null || !planSkills.SequenceEqual(_planSkills, StringComparer.Ordinal)))
            {
                _planSkills = planSkills;
                _lean = LeanWorkers.Prepare(input.PlanSlug, _planSkills, LeanWorkers.UserSkillsRoot(Environment.GetEnvironmentVariable));
                System.Console.WriteLine(_lean.Included.Count > 0
                    ? $"  lean workers keep these skills: {string.Join(", ", _lean.Included)} (in {_lean.PluginDir})"
                    : "  lean workers keep no user skills: none the plan's nodes use is installed");
                if (_lean.Missing.Count > 0)
                    System.Console.WriteLine($"  ⚠ the plan names skills not installed in {LeanWorkers.UserSkillsRoot(Environment.GetEnvironmentVariable)}: {string.Join(", ", _lean.Missing)}");
            }
            _resources = detail.Value.TryGetProperty("resources", out var declared) && declared.ValueKind == JsonValueKind.Object
                ? declared.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetInt32(), StringComparer.Ordinal)
                : new Dictionary<string, int>(StringComparer.Ordinal);
            _uses = detail.Value.TryGetProperty("nodes", out var usedBy)
                ? usedBy.EnumerateArray()
                    .Where(x => x.TryGetProperty("uses", out var u) && u.ValueKind == JsonValueKind.Array)
                    .ToDictionary(x => x.GetProperty("id").GetString()!,
                        x => (IReadOnlyList<string>)x.GetProperty("uses").EnumerateArray().Select(u => u.GetString()!).ToList(), StringComparer.Ordinal)
                : new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            _reverify = detail.Value.TryGetProperty("nodes", out var defined)
                ? defined.EnumerateArray().Where(x => text(x, "reverify") == ReverifyPolicy.OnBranchChange)
                    .Select(x => x.GetProperty("id").GetString()!).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            var nodes = runnerNodes(status.Value, repos(detail.Value));
            _repoBranches = detail.Value.TryGetProperty("repoBranches", out var repoBranches) && repoBranches.ValueKind == JsonValueKind.Object
                ? repoBranches.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.String)
                    .ToDictionary(x => x.Name, x => x.Value.GetString()!, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (!checkedEvidence)
            {
                checkedEvidence = true;
                if (ChapterRun.ScopeErrors(nodes, config) is { Count: > 0 } scopeErrors)
                {
                    foreach (var error in scopeErrors) System.Console.Error.WriteLine(error);
                    return false;
                }

                _integration = text(detail.Value, "branch");
                if (_integration is not null)
                {
                    _integrationWorktree = Path.Combine(Path.GetDirectoryName(projectDir)!, $"{Path.GetFileName(projectDir)}-{input.PlanSlug}-integration");
                    var integrationErrors = new List<string>();
                    if (!IntegrationBranch.Prepare(projectDir, _integration, _integrationWorktree, integrationErrors, out var cutFrom, input.BaseFlag))
                    {
                        foreach (var error in integrationErrors) System.Console.Error.WriteLine(error);
                        return false;
                    }

                    System.Console.WriteLine(cutFrom is null
                        ? $"  integration branch '{_integration}' already exists; using it as it is."
                        : $"  created integration branch '{_integration}' from {cutFrom}.");

                    System.Console.WriteLine($"  finished nodes land on '{_integration}' in {_integrationWorktree} (rebase first, a merge commit if the rebase conflicts); never on main.");
                }

                // With an integration branch, a node done before this run whose work never landed is
                // still this run's to land, or every node downstream of it would wait forever.
                doneAtStart.UnionWith(nodes
                    .Where(x => ChapterRun.IsProvedByRuns(x.Kind) && x.Status == "done")
                    .Where(x => _integration is null || !awaitsIntegration(projectDir, input.PlanSlug, x.Id))
                    .Select(x => x.Id));
                if (doneAtStart.Count > 0) System.Console.WriteLine($"  {doneAtStart.Count} slice(s) and gate(s) already done before this run.");

                if (!input.AllowUnprovableFlag && EvidenceIsBlind(nodes) is { } why)
                {
                    System.Console.Error.WriteLine(why);
                    System.Console.Error.WriteLine(
                        $"  Is this Stoat receiving runs on {RunReceiver.Resolve(Environment.GetEnvironmentVariable)} (STOAT_RUN_RECEIVER_URL)? run-plan adds it to its agents' BOBCAT_MONITOR_URL. Or --allow-unprovable to start anyway.");
                    return false;
                }
            }

            // A person's commands from the plan page (stoat#102), applied before anything is decided.
            if (link is not null)
            {
                foreach (var asked in link.Drain())
                {
                    // stoat#141: only an exited agent that left a question, whose session this run can resume, takes an answer.
                    // stoat#263: a reply on a `fix` callout is a person's one more attempt, taken when no question is waiting on the node.
                    string? cannotAnswer(string node)
                        => !_questions.ContainsKey(node) && !awaitsFixReply(node)
                            ? $"no question from an agent or fix callout is waiting on '{node}' — it was answered, dismissed, or never asked"
                            : running.Any(x => x.NodeId == node)
                                ? $"an agent is on '{node}' right now"
                                : _limited.Any(x => x.Value > DateTimeOffset.UtcNow)
                                    ? $"the account's usage limit has not reset yet (until {UsageLimits.Describe(_limited.Values.Max())}): the agent would stop on its first request"
                                : !_questions.ContainsKey(node)
                                    ? whyNotGrant(nodes, node, input)
                                : !profile.CanResume || !_agents.ContainsKey(node)
                                    ? $"this run cannot resume the agent on '{node}' (its launcher takes no session) — resume it by hand"
                                    : null;

                    var applied = ResidentControl.Apply(resident, asked, nodes.Select(x => x.Id).ToList(), cannotAnswer);
                    resident = applied.State;
                    var ack = applied.Ack;
                    if (applied.Answer is { } answer && !_questions.ContainsKey(answer.Node))
                    {
                        ack = ack with { Reason = grantFix(answer) };
                    }
                    else if (applied.Answer is { } toAgent)
                    {
                        var answered = await answerAgent(http, input, profile, projectDir, toAgent);
                        if (answered is null) ack = ack with { Accepted = false, Reason = $"could not resume the agent on '{toAgent.Node}' — see the runner's output" };
                        else running.Add(answered);
                    }
                    System.Console.WriteLine($"  ↪ {asked.Kind}{(asked.Node is not null ? $" '{asked.Node}'" : "")} from {asked.By}: {applied.Ack.Reason}");

                    if (applied.RestartNode is { } restart)
                    {
                        if (running.FirstOrDefault(x => x.NodeId == restart) is { } agent)
                        {
                            try { agent.Process.Kill(entireProcessTree: true); }
                            catch (InvalidOperationException) { }
                            running.Remove(agent);
                            agent.Process.Dispose();
                        }

                        if (verifying.Remove(restart, out var verification))
                        {
                            try { verification.Kill(entireProcessTree: true); }
                            catch (InvalidOperationException) { }
                            verification.Dispose();
                        }

                        await release(http, input, restart);
                        attempts.Remove(restart);
                        announced.Remove(restart);
                        gaveUp.RemoveAll(x => x.NodeId == restart);
                        settling.Remove(restart);
                        branchSaid.Remove(restart);
                        verified.Remove(restart);
                        unmergeable.Remove(restart);
                        _unmergeableWhy.Remove(restart);
                        succeeded.Remove(restart);
                        _mergeHeld.Remove(restart);
                        _agents.Remove(restart);
                        _questions.Remove(restart);
                        _reports.Remove(restart);
                        _issueMerges.Remove(restart);
                        _upstreamHeld.Remove(restart);
                        _mergeTried.RemoveWhere(x => x.StartsWith($"{restart}|", StringComparison.Ordinal));
                        _mergeRefused.RemoveWhere(x => x.StartsWith($"{restart}|", StringComparison.Ordinal));
                        _fixAttempts.Remove(restart);
                        _rebases.Remove(restart);
                        _resumedHeads.Remove(restart);
                        // The node starts over (stoat#262): its budgets on the store too, or a restarted runner would take them back.
                        await clearFixAttempts(http, input, restart, asked.By);
                        _followUps.Remove(restart);
                        _granted.Remove(restart);
                        _inCloud.Remove(restart);
                        _limited.Remove(restart);
                        _hungOnLimit.Remove(restart);
                        _inHandSince.Remove(restart);
                        _heldForBase.Remove(restart);
                        _conversations.Remove(restart);
                        _answerInPrompt.Remove(restart);
                        // A restart starts the node over (stoat#230): whatever its last agent asked is about an attempt that is over.
                        await dismissQuestion(http, input, restart, asked.By);
                    }

                    if (applied.DismissQuestion is { } dismissed)
                    {
                        _questions.Remove(dismissed);
                        await dismissQuestion(http, input, dismissed, asked.By);
                    }

                    await link.AckAsync(ack, CancellationToken.None);
                }
            }

            // A node handed to a cloud agent (stoat#140) is out there while its claim is held under this run's identity. Once the
            // claim goes (released, or the lease lapsed) or the node is done, its attempt is judged like an exited agent's.
            foreach (var (nodeId, _) in _inCloud.ToList())
            {
                var node = nodes.FirstOrDefault(x => x.Id == nodeId);
                if (node is not null && node.Status != "done" && node.ClaimedBy == input.AgentFlag) continue;
                _inCloud.Remove(nodeId);
                settling[nodeId] = DateTimeOffset.UtcNow;
                System.Console.WriteLine($"  ☁ the cloud agent on '{nodeId}' {(node?.Status == "done" ? "is done" : "no longer holds its claim")} — the evidence will say what it did");
            }

            // An agent alive but sitting on a usage-limit message (stoat#144) is not working: stopped, and resumed at the reset.
            foreach (var agent in running.Where(x => !x.Process.HasExited && !_hungOnLimit.ContainsKey(x.NodeId)))
            {
                if (!_output.TryGetValue(agent.NodeId, out var seen) || DateTimeOffset.UtcNow - seen.At < HungOnLimitAfter) continue;
                if (UsageLimits.Find(seen.Recent, DateTimeOffset.UtcNow) is not { } hungOn) continue;

                _hungOnLimit[agent.NodeId] = hungOn;
                System.Console.WriteLine($"  ⏸ '{agent.NodeId}': its agent has sat on a usage limit for {(int)(DateTimeOffset.UtcNow - seen.At).TotalMinutes} minutes — stopping it to resume at the reset");
                try { agent.Process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }

            // The branch the gates release from (stoat#228): the integration branch, else fetched now and then.
            if (_integration is not null) _releaseRef = _integration;
            else if (DateTimeOffset.UtcNow - _releaseCheckedAt >= DriftEvery)
            {
                _releaseCheckedAt = DateTimeOffset.UtcNow;
                _releaseRef = releaseBranch(projectDir, input, config);
            }

            // How far each done gate's proof is behind it (stoat#228), and the re-verifying gates it moved past (stoat#124):
            // reported so status says so and reads stale, and re-armed once each here, with fresh attempts and a fresh
            // worktree cut from the branch as it is now.
            if (_releaseRef is not null && gitOutput(projectDir, $"rev-parse --verify --quiet {_releaseRef}") is { Length: > 0 } releaseTip)
            {
                int? behindOf(string commit)
                {
                    var key = $"{commit}|{releaseTip}";
                    if (_behindMemo.TryGetValue(key, out var known)) return known;
                    return _behindMemo[key] = int.TryParse(gitOutput(projectDir, $"rev-list --count {commit}..{releaseTip}"), out var count) ? count : null;
                }

                _proofs = GateProofs.For(nodes, GateProofs.Named(_releaseRef), behindOf);
                _stale = GateStaleness.For(nodes, _reverify, _releaseRef,
                    commit => gitOutput(projectDir, $"rev-parse --verify --quiet {commit}^{{tree}}"),
                    releaseTip, behindOf);

                foreach (var node in nodes.Where(x => x.Kind == "test-run-gate" && x.Status == "stale"))
                {
                    if (!_rearmed.Add(GateStaleness.RearmKey(node))) continue;
                    attempts.Remove(node.Id);
                    announced.Remove(node.Id);
                    System.Console.WriteLine($"  ↻ '{node.Id}' is {node.Detail ?? "stale"} — verifying it again from '{GateProofs.Named(_releaseRef)}' as it is now");
                    retireLandedWorktree(projectDir, input.PlanSlug, node.Id, _releaseRef);
                }
            }

            // Has the base moved in a way that matters (stoat#118)? Only with an integration branch: without one there is
            // nothing to drift. Looked at, never merged.
            if (DateTimeOffset.UtcNow - _driftCheckedAt >= DriftEvery)
            {
                _driftCheckedAt = DateTimeOffset.UtcNow;
                var was = _drift;
                _drift = IntegrationBranch.Drift(projectDir, _integration, input.BaseFlag);
                if (_drift is { Conflicted: true } && was?.Conflicts.SequenceEqual(_drift.Conflicts) != true)
                    System.Console.WriteLine($"  ⚠ '{_integration}': {RunnerCallouts.DriftDetail(_drift)}");
            }

            // Judge each settled attempt by its evidence — what the consecutive-failure stop counts.
            foreach (var (nodeId, exited) in settling.Where(x => DateTimeOffset.UtcNow - x.Value >= settle).ToList())
            {
                settling.Remove(nodeId);
                var ended = _ended.Remove(nodeId, out var endedAttempt) ? endedAttempt : null;
                // Where a question carried from its claim as it exited waits (stoat#264): it is the question this attempt ended on.
                var raisedRoute = _carried.Remove(nodeId, out var carriedRoute) ? carriedRoute : null;
                if (nodes.FirstOrDefault(x => x.Id == nodeId) is not { } node) continue;

                // What it left for a person (stoat#115), judged with the evidence, never instead of it.
                if (_reports.Remove(nodeId, out var report) && AgentFinalMessage.QuestionFrom(report, ChapterRun.Succeeded(node)) is { } question)
                {
                    // Kept on the plan (stoat#230), so it survives this runner; memory only when the server cannot keep it. A question
                    // already carried from the claim is the one it ended on: its closing words are said, not raised over it.
                    if (raisedRoute is null)
                    {
                        var needs = await raiseQuestion(http, input, projectDir, nodeId, question);
                        if (needs is null) _questions[nodeId] = question;
                        if (question.Flagged) raisedRoute = QuestionAttempts.RouteOfRaised(needs);
                    }
                    System.Console.WriteLine(question.Flagged
                        ? $"  ? '{nodeId}': its agent asked a person — holding it until someone answers:"
                        : $"  ? '{nodeId}' is not done; its agent's closing words:");
                    foreach (var line in question.Words.Split('\n')) System.Console.WriteLine($"      {line}");
                    if (_agents.TryGetValue(nodeId, out var answerable)) System.Console.WriteLine($"      to answer it in its own context: {answerable.Command}");
                }

                // A question parks the node, never the budget (stoat#264): one waiting on a person is no failure and spends no attempt.
                switch (QuestionAttempts.Judge(node, raisedRoute))
                {
                    case AttemptOutcome.Succeeded:
                        consecutiveFailures = 0;
                        break;
                    case AttemptOutcome.AwaitingPerson:
                        await giveBack(http, input, nodeId, ended, attempts);
                        break;
                    default:
                        consecutiveFailures++;
                        break;
                }
            }

            // A finished verification decides whether its slice is mergeable.
            foreach (var (nodeId, verification) in verifying.Where(x => x.Value.HasExited).ToList())
            {
                verifying.Remove(nodeId);
                verified[nodeId] = verification.ExitCode == 0;
                verification.Dispose();
            }

            foreach (var node in nodes.Where(x => ChapterRun.IsLaunchable(x.Kind) && config.InScope(x.Id)))
            {
                // A gate is judged like a slice (stoat#97): both derive done from a run, and neither can
                // see which TREE ran green, so both need the committed-branch check (#87).
                if (ChapterRun.IsProvedByRuns(node.Kind))
                {
                    if (node.Status != "done")
                    {
                        doneAtStart.Remove(node.Id);
                        // It left done (a red verification run, a later failing run): judge it afresh next time.
                        branchSaid.Remove(node.Id);
                        verified.Remove(node.Id);
                        succeeded.Remove(node.Id);
                        unmergeable.Remove(node.Id);
                        elsewhere.Remove(node.Id);
                        continue;
                    }

                    if (doneAtStart.Contains(node.Id) || succeeded.Contains(node.Id) || verifying.ContainsKey(node.Id)) continue;
                    judgeSlice(input, projectDir, config, node, slices.GetValueOrDefault(node.Id), running, verifying, branchSaid, verified, succeeded, unmergeable, elsewhere);
                    continue;
                }

                if (succeeded.Contains(node.Id) || !ChapterRun.Succeeded(node)) continue;
                succeeded.Add(node.Id);
                System.Console.WriteLine(node.Kind == "review"
                    ? node.Status == "done"
                        ? $"✓ '{node.Id}' is done — a person decided every finding, and the accepted fixes are done."
                        : $"✓ '{node.Id}' has its findings — {node.Detail ?? "a person decides each one on the plan page"}."
                    : UpstreamIssues.IsLanding(node)
                        ? $"✓ '{node.Id}' is done, landing #{node.OpenPrNumbers?.FirstOrDefault()} — what depends on it waits until that PR merges."
                    : node.Status == "done"
                        ? $"✓ '{node.Id}' is done — its issue is closed."
                        : $"✓ '{node.Id}' has a PR open to close its issue — it is done when a person merges it.");
            }

            var stopped = File.Exists(stopFile);
            // A slice being verified holds its worktree exactly like a running agent does.
            var busy = running.Select(x => x.NodeId).Concat(verifying.Keys).ToHashSet();
            // A node is not launched while an upstream it depends on is done but not yet on the
            // integration branch: its worktree is cut from that branch (stoat#100).
            var unintegrated = _integration is null
                ? null
                : nodes.Where(x => ChapterRun.IsProvedByRuns(x.Kind) && x.Status == "done" && awaitsIntegration(projectDir, input.PlanSlug, x.Id))
                    .Select(x => x.Id)
                    // A done issue whose merge the integration branch does not carry yet holds its dependents too (stoat#108).
                    .Concat(takeUpstreamIssues(projectDir, nodes, config))
                    .ToHashSet();
            // An answer kept on the plan (stoat#230): resume the agent's own session with it, or carry it into the next attempt.
            var deferred = await deliverAnswers(http, input, profile, projectDir, nodes, config, busy, running);
            rebuildResumeLines(profile, projectDir, nodes, input.AgentFlag);
            rebuildFollowUps(nodes, input.AgentFlag, config.ProjectRepository);
            var awaitingAnswer = _questions.Where(x => x.Value.Flagged).Select(x => x.Key).Concat(deferred).ToHashSet(StringComparer.Ordinal);
            // A node let go of (dismissed or restarted) may be held again later, so its skip is said again too.
            announced.RemoveWhere(x => _heldSaid.Contains(x) && !awaitingAnswer.Contains(x));
            _heldSaid.Clear();
            _heldSaid.UnionWith(awaitingAnswer);
            // More of what a node depends on is done (stoat#270): a red gate whose accepted fixes landed starts over, given up or not.
            var doneDependencies = AttemptResets.DoneDependencies(nodes);
            foreach (var grown in AttemptResets.Due(_doneDependencies, doneDependencies, attempts))
            {
                AttemptResets.Apply(grown, attempts, announced, gaveUp);
                System.Console.WriteLine($"  ↻ '{grown}': more of what it depends on is done — its attempts start over");
            }
            _doneDependencies = doneDependencies;
            // A node stopped on a usage limit waits for its reset like an exit settles: never relaunched past it (stoat#144).
            var decision = ChapterRun.Decide(nodes, busy, attempts, announced,
                config with { Unintegrated = unintegrated, AwaitingAnswer = awaitingAnswer, Resources = _resources, Uses = _uses,
                    InCloud = _inCloud.Keys.ToHashSet(StringComparer.Ordinal), PlanSlots = planSlots(status.Value, config.ProjectRepository),
                    RealizeIssues = status.Value.TryGetProperty("realizeIssues", out var realizes) && realizes.ValueKind == JsonValueKind.True },
                settling.Keys.Concat(_limited.Keys).ToHashSet());
            var limitedNow = _limited.Any(x => x.Value > DateTimeOffset.UtcNow);
            var waitsSaid = (decision.Waiting ?? new Dictionary<string, IReadOnlyList<string>>())
                .Select(x => $"{x.Key} on {string.Join(", ", x.Value)}").Order(StringComparer.Ordinal).ToList();
            if (!waitsSaid.SequenceEqual((_waiting ?? new Dictionary<string, IReadOnlyList<string>>())
                    .Select(x => $"{x.Key} on {string.Join(", ", x.Value)}").Order(StringComparer.Ordinal)))
            {
                if (waitsSaid.Count > 0) System.Console.WriteLine($"  ⧗ waiting for a shared resource: {string.Join("; ", waitsSaid)}");
            }
            _waiting = decision.Waiting;

            foreach (var skip in decision.Skipped)
            {
                announced.Add(skip.NodeId);
                System.Console.WriteLine($"  ⚠ {skip}");
            }

            foreach (var quit in decision.GiveUps)
            {
                gaveUp.Add(quit);
                announced.Add(quit.NodeId);
                System.Console.WriteLine($"  ✗ giving up on '{quit.NodeId}' after {quit.Attempts} attempt(s) — last status {quit.LastStatus}. Its worktree is left in place.");
                if (_agents.TryGetValue(quit.NodeId, out var last)) System.Console.WriteLine($"      its last agent, in its own context: {last.Command}");
            }

            // A stop is about what to START. Agents already out there always finish.
            var limitReason = LoopStop.Reason(limits, new LoopProgress(launchedUsd, DateTimeOffset.UtcNow - started, consecutiveFailures, _spentUsd), input.BudgetUsdFlag);
            if (limitReason is not null && stopReason is null)
            {
                stopReason = limitReason;

                // A spend or time limit is the operator's own ceiling; failing in a row is the
                // environment telling them something, and the exit code says so.
                failedOut = input.MaxConsecutiveFailuresFlag is { } most && consecutiveFailures >= most;
                System.Console.WriteLine($"■ Stopping: {limitReason}. No new claims; {running.Count} agent(s) still running will finish.");
            }

            // A pause stops new claims and nothing else: unlike a stop, it never ends the loop.
            var halted = stopped || stopReason is not null || resident.Paused;

            // The package train (stoat#217-#220): packs, pin commits and the replay, under the same pause as a claim.
            stepPackageTrain(projectDir, input, nodes, config, halted, busy);
            await recordBumpPrs(http, input);
            // A red default branch this checkout's node caused (stoat#260): its fix as a node, and our own proposal taken back once green.
            if (!stopped && stopReason is null) await proposeBaseFixes(http, input, nodes, config);
            if ((stopped || stopReason is not null) && busy.Count == 0 && _packs.Count == 0) break;

            // An agent's PR is still its work (stoat#129, #132): red CI or a conflict resumes the agent that opened it.
            // Decided every poll, so merge-on-green's hold and the callouts say what is happening to it.
            _followUps = decideFollowUps(nodes, config, running.Select(x => x.NodeId).Concat(settling.Keys).ToHashSet(StringComparer.Ordinal),
                running.Select(x => x.NodeId).ToHashSet(StringComparer.Ordinal), input.MaxFixAttemptsFlag,
                input.FixStallMinutesFlag > 0 ? TimeSpan.FromMinutes(input.FixStallMinutesFlag) : null, input.MaxRebasesFlag, input.PlanSlug);

            // Merge-on-green: land each green PR whose node says so. Held, like claims, while paused or
            // stopping: a person who paused the run wants nothing else to move.
            if (!halted) mergeGreenPullRequests(nodes, config);

            // Resume the agents whose PR needs them, under the same stop rules as a launch: a resume is work started. Not while the
            // account is over its usage limit (stoat#144): every request would fail.
            if (!halted && !limitedNow)
            {
                foreach (var followUp in _followUps.Values.Select(x => x.Resume).OfType<FollowUp>())
                {
                    if (LoopStop.Reason(limits, new LoopProgress(launchedUsd, DateTimeOffset.UtcNow - started, consecutiveFailures, _spentUsd), input.BudgetUsdFlag) is not null) break;

                    // Stalled on the fix (stoat#143): its agent is alive but has pushed nothing for too long. Stopped and resumed in
                    // its own session, once; it held a slot already, so it takes no new one.
                    if (followUp.Restart && running.FirstOrDefault(x => x.NodeId == followUp.NodeId) is { } stalled)
                    {
                        try { stalled.Process.Kill(entireProcessTree: true); }
                        catch (InvalidOperationException) { }
                        running.Remove(stalled);
                        stalled.Process.Dispose();
                        System.Console.WriteLine($"  ⏸ '{followUp.NodeId}': {followUp.Problem} — stopping it to resume it");
                    }
                    else if (running.Count >= input.ParallelFlag) break;

                    _inHandSince.Remove(followUp.NodeId);
                    _heldForBase.Remove(followUp.NodeId);

                    // An agent that cannot be resumed gets a fresh resolve worker on the runner's own branch (stoat#266).
                    var resumed = followUp.Fresh
                        ? await resolveWorker(http, input, profile, projectDir, nodes, followUp)
                        : await resumeAgent(http, input, profile, projectDir, nodes, followUp);
                    if (resumed is null) continue;
                    _granted.Remove(followUp.NodeId);
                    launchedUsd += input.BudgetUsdFlag ?? 0;
                    running.Add(resumed);
                }
            }

            // The limit has reset (stoat#144): each agent it stopped is resumed where it stopped, staggered, within --parallel, and
            // spending no attempt. One that cannot be resumed (no session) is simply launched again, its attempt given back.
            if (!halted)
            {
                foreach (var due in UsageLimits.Due(_limited, DateTimeOffset.UtcNow))
                {
                    if (running.Count >= input.ParallelFlag) break;
                    _limited.Remove(due);
                    if (!profile.CanResume || !_agents.ContainsKey(due)) continue;

                    var continued = await continueAgent(http, input, profile, projectDir, due);
                    if (continued is null) continue;
                    running.Add(continued);
                    await Task.Delay(TimeSpan.FromSeconds(input.StaggerSecondsFlag));
                }
            }

            if (link is not null)
            {
                var unmergeableNow = unmergeable.ToDictionary(x => x,
                    x => _unmergeableWhy.GetValueOrDefault(x, "done, but its branch is not mergeable — see the runner's output"), StringComparer.Ordinal);
                foreach (var (node, why) in _upstreamHeld) unmergeableNow.TryAdd(node, why);
                // A resumed agent's log as it goes (stoat#141), so the chat shows it working with the answer.
                foreach (var answering in running.Where(x => x.Answered))
                {
                    if (_conversations.TryGetValue(answering.NodeId, out var talk)) _conversations[answering.NodeId] = talk with { Tail = tailOf(answering.Log) };
                }

                await link.ReportAsync(new Stoat.Coordination.PlanRunners.PlanRunnerStatus(
                        resident.Paused ? "paused" : stopped || stopReason is not null ? "stopping" : limitedNow ? "limited"
                            : busy.Count > 0 || _packs.Count > 0 ? "running" : decision.Finished ? "waiting" : "running",
                        busy.Concat(_packs.Keys).Distinct().Order(StringComparer.Ordinal).ToList(),
                        [.. RunnerCallouts.For(nodes, config, gaveUp, unmergeableNow, stopReason, DateTimeOffset.UtcNow, _mergeHeld, _agents, _questions, _drift,
                            _followUps), .. RunnerCallouts.UsageLimit(_limited, DateTimeOffset.UtcNow) is { } limitCallout ? [limitCallout] : Array.Empty<Stoat.Coordination.PlanRunners.PlanRunnerCallout>()],
                        limitedNow ? $"paused for a usage limit — resumes at {UsageLimits.Describe(_limited.Values.Max())}" : null,
                        Stale: _stale.Count > 0 ? _stale : null, Base: _drift, Waiting: _waiting,
                        Conversations: _conversations.Count > 0 ? _conversations.Values.OrderBy(x => x.Node, StringComparer.Ordinal).ToList() : null,
                        Integration: _integration is not null && _integrationWorktree is not null
                            ? new Stoat.Coordination.PlanRunners.IntegrationCheckout(_integration, _integrationWorktree)
                            : null,
                        Paused: resident.Paused ? resident.PausedBy : null,
                        Pins: _localPins.Count > 0 ? _localPins : null,
                        Proofs: _proofs.Count > 0 ? _proofs : null,
                        Workers: Stoat.Coordination.PlanRunners.RunnerWorkers.For(running.Select(x => x.ToWorker()), attempts, input.MaxAttemptsFlag)),
                    TimeSpan.FromSeconds(30), CancellationToken.None);
            }

            if (decision.Finished && !input.WatchFlag) break;
            if (decision.Finished && busy.Count == 0 && !waitingSaid)
            {
                waitingSaid = true;
                System.Console.WriteLine("  nothing to do right now — waiting for ready work (touch .stoat-stop to end the loop)");
            }

            // Hand cloud-marked nodes to a cloud agent (stoat#140): no slot, no worktree, under the same stop rules as a launch.
            if (!halted && cloudProfile is not null)
            {
                foreach (var spawn in decision.Cloud ?? [])
                {
                    if (LoopStop.Reason(limits, new LoopProgress(launchedUsd, DateTimeOffset.UtcNow - started, consecutiveFailures, _spentUsd), input.BudgetUsdFlag) is not null) break;
                    if (!await launchCloud(http, input, cloudProfile, projectDir, spawn, nodes.First(x => x.Id == spawn.NodeId))) continue;
                    waitingSaid = false;
                    attempts[spawn.NodeId] = spawn.Attempt;
                    _inCloud[spawn.NodeId] = DateTimeOffset.UtcNow;
                }
            }

            if (!halted && !limitedNow)
            {
                foreach (var nodeId in decision.Realize ?? []) await realizeIssue(http, input, nodes.First(x => x.Id == nodeId));

                foreach (var spawn in decision.Spawn)
                {
                    if (LoopStop.Reason(limits, new LoopProgress(launchedUsd, DateTimeOffset.UtcNow - started, consecutiveFailures, _spentUsd), input.BudgetUsdFlag) is not null) break;

                    var node = nodes.First(x => x.Id == spawn.NodeId);
                    if (node.ExpeditedBy is { } expeditedBy)
                        System.Console.WriteLine($"  ⇡ '{node.Id}' is expedited by {expeditedBy} — launching next");
                    // A base fix (stoat#260, decision 10): the agent that merged the change knows it, so its session is resumed once when it can be here.
                    var resumeFrom = node.BaseFix is not null && _baseFixResumeTried.Add(node.Id)
                        ? Plans.BaseFixes.ResumeOf(node, nodes, input.AgentFlag, profile.CanResume, id => worktreeFor(projectDir, id), Directory.Exists,
                            transcriptAt, busy)
                        : null;
                    var agent = await claimAndSpawn(http, input, profile, projectDir, spawn, config, node, slices.GetValueOrDefault(spawn.NodeId), resumeFrom);
                    if (agent is not null)
                    {
                        waitingSaid = false;
                        attempts[spawn.NodeId] = spawn.Attempt;
                        launchedUsd += input.BudgetUsdFlag ?? 0;
                        running.Add(agent);
                        await Task.Delay(TimeSpan.FromSeconds(input.StaggerSecondsFlag));
                    }
                }

                // A publish whose repository has no recorded way of packing (stoat#217): an agent works it out once, and records it.
                var occupied = running.Select(x => x.NodeId).Concat(settling.Keys).Concat(_packs.Keys).ToHashSet(StringComparer.Ordinal);
                foreach (var step in packsByAgent(nodes, config, occupied, attempts, _repoBranches, _integration))
                {
                    if (running.Count >= input.ParallelFlag) break;
                    if (LoopStop.Reason(limits, new LoopProgress(launchedUsd, DateTimeOffset.UtcNow - started, consecutiveFailures, _spentUsd), input.BudgetUsdFlag) is not null) break;

                    var spawn = new SpawnAgent(step.NodeId, attempts.GetValueOrDefault(step.NodeId) + 1);
                    if (startPointFor(projectDir, step.Branch) is { } from) _packStart[step.NodeId] = from;
                    System.Console.WriteLine($"  📦 '{step.NodeId}': {config.ProjectRepository} has no recorded way of packing — an agent works it out and records it");
                    var agent = await claimAndSpawn(http, input, profile, projectDir, spawn, config, nodes.First(x => x.Id == step.NodeId), null);
                    if (agent is null) continue;
                    waitingSaid = false;
                    attempts[spawn.NodeId] = spawn.Attempt;
                    launchedUsd += input.BudgetUsdFlag ?? 0;
                    running.Add(agent);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(input.PollSecondsFlag));
        }

        if (link is not null)
        {
            await link.ReportAsync(new Stoat.Coordination.PlanRunners.PlanRunnerStatus("stopped", [], [], stopReason, Workers: []), TimeSpan.Zero, CancellationToken.None);
        }

        System.Console.WriteLine();
        System.Console.WriteLine(
            $"Run finished: {succeeded.Count} node(s) done or awaiting a merge, {gaveUp.Count} given up"
            + $"{(unmergeable.Count > 0 ? $", {unmergeable.Count} green but with no mergeable branch ({string.Join(", ", unmergeable.Order())})" : "")}"
            + $"{(elsewhere.Count > 0 ? $", {elsewhere.Count} done by a run outside this one ({string.Join(", ", elsewhere.Order())})" : "")}"
            + $"{(stopReason is not null ? $" — stopped because {stopReason}" : "")}.");
        if (_integration is not null)
        {
            System.Console.WriteLine($"Finished work is on '{_integration}'. Open the PR from it to main when the plan is done; that merge stays a person's.");
        }

        return gaveUp.Count == 0 && unmergeable.Count == 0 && !failedOut;
    }

    // ------------------------------------------------------------------------------------------

    private async Task<RunningAgent?> claimAndSpawn(
        HttpClient http, RunPlanInput input, LauncherProfile profile, string projectDir, SpawnAgent spawn,
        RunnerConfig config, RunnerNode node, SliceInfo? info, Plans.BaseFixResume? baseFixResume = null)
    {
        // A base fix whose merging agent can be resumed here (stoat#260, decision 10) runs in THAT agent's own worktree, where Claude Code
        // finds its session, moved to a new branch cut from the fresh base. Prepared before anything is claimed: a worktree that is not
        // clean, or will not move, is a fresh worker, never a failed attempt.
        var resumed = baseFixResume is { } wanted ? prepareResume(projectDir, input, config, node, spawn.NodeId, wanted) : null;
        var resumeFrom = resumed?.Session;

        // A preset session id, where the tool takes one: the claim names it, the roster links the
        // agent exactly, and its test runs carry it (bobcat#389) — no inference anywhere. A resumed base fix takes the merging agent's.
        var session = resumeFrom ?? (profile.TakesSession ? Guid.NewGuid().ToString() : null);

        // The runner claims BEFORE spawning, and the prompt names the claim — an agent left to
        // re-derive "the next ready node" finds a different one and orphans the claim it holds.
        using var response = await http.PostAsync(
            $"api/plans/{input.PlanSlug}/nodes/{spawn.NodeId}/claim",
            new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag, session, repository = GitRemotes.FindRoot(projectDir) is { } root ? GitRemotes.SlugForRoot(root) : null }, Json), Encoding.UTF8, "application/json"));

        if (!response.IsSuccessStatusCode)
        {
            System.Console.WriteLine($"  could not claim '{spawn.NodeId}' ({(int)response.StatusCode}) — skipping this round");
            return null;
        }

        var branch = resumed?.Branch ?? branchFor(input.PlanSlug, spawn.NodeId);
        var worktree = resumed?.Worktree ?? worktreeFor(projectDir, spawn.NodeId);
        var created = resumed is null && !Directory.Exists(worktree);

        // Every kind starts from a fresh base (stoat#255; issues since stoat#143), never this checkout's HEAD, which can be far
        // behind (a local main nobody pulls) or on someone else's branch. A pack is of the repository's branch in the plan (stoat#217).
        var baseErrors = new List<string>();
        var startPoint = resumed?.StartPoint
                         ?? (node.Kind == "publish" ? _packStart.GetValueOrDefault(node.Id) : null)
                         ?? startFor(projectDir, input, config, node, baseErrors);
        if (startPoint is null)
        {
            foreach (var error in baseErrors) System.Console.Error.WriteLine($"  cannot cut a worktree for '{spawn.NodeId}': {error}");
            await release(http, input, spawn.NodeId);
            return null;
        }

        var startSha = WorktreeStart.ShortSha(projectDir, startPoint);
        if (resumed is not null)
        {
            // Already moved to its new branch, before the claim.
        }
        else if (created)
        {
            // A branch left without its worktree (removed by hand) is checked out again and treated as the re-claim it is.
            var branchLeft = IntegrationBranch.BranchExists(projectDir, branch);
            if (!git(projectDir, branchLeft ? $"worktree add \"{worktree}\" {branch}" : $"worktree add \"{worktree}\" -b {branch} {startPoint}"))
            {
                await release(http, input, spawn.NodeId);
                return null;
            }

            if (branchLeft) refreshWorktree(spawn.NodeId, worktree, startPoint);
            else System.Console.WriteLine($"      cut from {startPoint} ({startSha})");
        }
        else
        {
            // Re-claimed (stoat#255): an earlier attempt's worktree with nothing of its own moves up to the base first.
            refreshWorktree(spawn.NodeId, worktree, startPoint);
        }

        // The agent's own resources (stoat#90): a worktree isolates files and nothing else.
        var environment = AgentEnvironment.For(input.AgentEnvFlag, input.PlanSlug, spawn.NodeId, worktree);

        if (created && input.AgentSetupFlag is { } setup)
        {
            var setupLog = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-setup-{spawn.NodeId}.log");
            var exit = await runCommand(setup, worktree, environment, input.PlanSlug, spawn.NodeId, [], setupLog);
            if (exit != 0)
            {
                System.Console.Error.WriteLine($"  --agent-setup failed for '{spawn.NodeId}' (exit {exit}, log: {setupLog}) — not starting its agent");
                await release(http, input, spawn.NodeId);
                return null;
            }
        }

        var skills = skillsFor(node, profile, input, worktree);
        var text = node.Kind switch
        {
            "issue" => issuePrompt(input.PlanSlug, spawn, node, worktree, branch, environment, _briefs.GetValueOrDefault(spawn.NodeId), skills),
            "test-run-gate" => gatePrompt(input.PlanSlug, spawn, node, worktree, branch, environment, _integration, _briefs.GetValueOrDefault(spawn.NodeId), skills),
            "review" => reviewPrompt(input.PlanSlug, spawn, node, worktree, branch, environment, _integration, _briefs.GetValueOrDefault(spawn.NodeId), skills),
            "publish" => packPrompt(input.PlanSlug, spawn, node, worktree, node.Pack?.Repository, _briefs.GetValueOrDefault(spawn.NodeId)),
            _ => prompt(input.PlanSlug, spawn, info, worktree, branch, skills, environment, _integration, _briefs.GetValueOrDefault(spawn.NodeId))
        };

        if (resumeFrom is not null && node.BaseFix is { } fix) text = $"{Plans.BaseFixes.ResumeOpening(fix, worktree, branch)}\n\n{text}";

        // The previous agent's question and its answer, when its session could not take them (stoat#230).
        var answered = _answerInPrompt.GetValueOrDefault(spawn.NodeId);
        if (answered is not null) text += $"\n{Plans.NodeQuestions.PromptSection(answered)}";
        text += $"\n{PersonChannel(_stoatUrl, input.PlanSlug, spawn.NodeId, input.AgentFlag, session, _mcpConfig is not null)}";
        // Only where the final message arrives as data is an asked question recognised (stoat#115).
        if (profile.ReportsResult) text += $"\n{AgentFinalMessage.AskInstruction}";

        var errors = new List<string>();
        var model = modelFor(input, profile, spawn.NodeId);
        var launch = LauncherProfiles.Render(profile, text, input.BudgetUsdFlag, model.Model, session, input.AgentArgsFlag, errors, _mcpConfig,
            resume: resumeFrom is not null, lean: input.LeanFlag, skillsDir: _lean?.PluginDir);
        if (errors.Count > 0)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"  cannot launch '{spawn.NodeId}': {error}");
            await release(http, input, spawn.NodeId);
            return null;
        }

        var start = new ProcessStartInfo(launch.Command)
        {
            WorkingDirectory = worktree,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // Stamp this agent's spec runs with the node they belong to (issue #29). Every agent runs
        // the WHOLE suite from a worktree holding only its own slice's work, so without a tag each
        // one reports on every other slice's identities from a tree that does not contain their
        // fixes — and the last agent to finish decides the plan. Bobcat's publisher reads this
        // variable with no configuration, and the gate reads it back through RunTag.For.
        foreach (var (key, value) in environment) start.Environment[key] = value;
        start.Environment[RunTag.Variable] = RunTag.For(input.PlanSlug, spawn.NodeId);
        publishesToStoat(start, worktree);
        foreach (var argument in launch.Arguments) start.ArgumentList.Add(argument);

        var log = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-agent-{spawn.NodeId}.log");
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            System.Console.Error.WriteLine($"  could not start '{launch.Command}' for '{spawn.NodeId}': {e.Message}");
            process = null;
        }

        if (process is null)
        {
            await release(http, input, spawn.NodeId);
            return null;
        }

        // A new agent on the node: whatever the last one left for a person is about an attempt that is over.
        _questions.Remove(spawn.NodeId);
        if (answered is not null && _answerInPrompt.Remove(spawn.NodeId))
        {
            _delivered.Add(answered.Id);
            await answerDelivered(http, input, spawn.NodeId, answered.Id, "prompt");
        }
        _reports.Remove(spawn.NodeId);
        var report = pipe(process, log, profile.ReportsResult, watch(spawn.NodeId));
        _launched.TryAdd(spawn.NodeId, DateTimeOffset.UtcNow);
        // The model is on the line (stoat#178): a worker that silently inherited someone's interactive default cost a plan $95.
        // And the base it started from (stoat#255): a gate run on a stale tree looked exactly like one run on main.
        if (resumeFrom is not null)
            System.Console.WriteLine($"  ↻ '{spawn.NodeId}': resuming the session that merged '{node.BaseFix?.BrokenBy}' ({resumeFrom}) — it knows the change that turned the base red");
        System.Console.WriteLine($"  → attempt {spawn.Attempt} on '{spawn.NodeId}' · {model.Describe()}{(input.LeanFlag ? " · lean" : "")} · from {startPoint} ({startSha}) · in {worktree} · log: {log}");
        await declare(http, input, session, worktree, branch, $"attempt {spawn.Attempt} on '{spawn.NodeId}' of plan '{input.PlanSlug}'");
        if (LauncherProfiles.Resume(profile, session, worktree) is { } resume)
        {
            _agents[spawn.NodeId] = resume;
            System.Console.WriteLine($"      to answer it in its own context: {resume.Command}");
        }
        else
        {
            _agents.Remove(spawn.NodeId);
        }
        foreach (var (key, value) in environment) System.Console.WriteLine($"      {key}={value}");
        return new RunningAgent(spawn.NodeId, spawn.Attempt, process, worktree, branch, report, Log: log, Model: model.Model,
            Kind: resumeFrom is not null ? Stoat.Coordination.PlanRunners.RunnerWorkerKinds.BaseFix : Stoat.Coordination.PlanRunners.RunnerWorkerKinds.Launch,
            Session: session);
    }

    /// <summary>
    /// Deliberately thin: the claim, the worktree, and what done means. The HOW lives in the
    /// installed skills — the runner works for any repository that carries them, and teaches
    /// nothing of its own.
    /// </summary>
    internal static string prompt(string plan, SpawnAgent spawn, SliceInfo? info, string worktree, string branch, IReadOnlyList<string>? skills = null,
        IReadOnlyDictionary<string, string>? environment = null, string? integration = null, string? brief = null)
    {
        // The HOW: the node's skills where the tool loads skills, the repository's own agent instructions where it does not
        // (stoat#69), or where none it names is installed.
        var how = WorkerSkills.Instruction(skills ?? WorkerSkills.DefaultFor(PlanNodeKind.Slice)) is { Length: > 0 } load
            ? $"{load} Use it for this slice pattern."
            : "Follow the repository's own agent instructions (CLAUDE.md or AGENTS.md) and its existing code for this slice pattern.";

        var specs = info?.Specs is { Count: > 0 } bound
            ? string.Join("; ", bound)
            : "(none bound — stop and report that the slice cannot be proven)";

        return $"""
            You are building exactly one Event Modeling slice for coordination plan '{plan}'.
            The Stoat node '{spawn.NodeId}' is ALREADY CLAIMED for you — work only this node; do not pick or derive other work.
            Slice: {info?.Slice ?? spawn.NodeId} (pattern: {info?.Pattern ?? "unknown"}{(info?.Domain is { } d ? $", domain: {d}" : "")}).{Brief(brief)}
            Work in this directory only: {worktree} (branch {branch}).
            Done means exactly this, and nothing else: these Bobcat specification identities pass — {specs}.
            {how}
            Run the repository's Bobcat spec suite until those identities are green, then commit with a clear message.
            Only the COMMITTED branch counts: the runner checks it, not your run, so leave nothing uncommitted and
            revert any temporary probe before you finish — a green run of code the branch does not carry proves nothing.
            Do NOT push, do NOT merge, do NOT touch other branches or other slices' files.{Integration(integration)}
            BOBCAT_RUN_TAG is already set in your environment and is how this slice's gate finds your run.
            Do NOT set, change or override it, and do not pass a tag of your own when you run the specs —
            a run under any other tag is invisible to the gate, so the slice you just finished reports as
            unproven and runs to give-up with the work done.
            {Isolation(environment)}
            {SharedMachineFence}
            """;
    }

    /// <summary>
    /// How an issue's worker closes it (stoat#200). <c>Fixes</c> closes the issue whatever was delivered, and three green PRs in one night
    /// closed issues they only partly did, so the prompt no longer tells a worker to write it regardless. The scope sentence is there because
    /// one of those was caused by a brief that listed only the small additions.
    /// </summary>
    /// <summary>The commit gate a worker owes (stoat#189), with the exact command: a pass counts on the commit it recorded, so the worker's word moves nothing.</summary>
    internal static string LocalGateLine(string plan, string nodeId, RunnerNode node)
    {
        // With CI off (stoat#224) the worker runs the part of the commit gate its change needs, which FollowUps.Watch says instead.
        if (node.CiOff is not null) return "";
        var gates = (node.LocalGates ?? []).Where(x => x is { Role: Gates.RepositoryGateRoles.Commit, Primary: false }).ToList();
        return gates.Count == 0
            ? ""
            : $"\nThe node isn't finished until the repository's commit gate ({string.Join(", ", gates.Select(x => x.Name))}) passed on your final commit. Commit, then run: stoat gate run {plan}/{nodeId}\n"
              + "It records the commit it ran on, so run it again after any further commit, rebase or amend. Never run the gate's command by hand: only this records it.\n"
              + GateWait;
    }

    /// <summary>A gate run has no result until it prints its exit code (stoat#204): a worker read the start line as a pass, reported, and exited with
    /// the gate 534 tests into 3054.</summary>
    internal const string GateWait =
        "It says it is running when it starts and prints its exit code when it finishes: until then the gate has no result. Wait for it in the foreground, "
        + "never in the background, before you report or finish. It may first wait for room if another node holds a machine resource it uses (heavy), and says who.";

    internal static string Scope(string issue)
        => $"Write \"Fixes {issue}\" in its description only if every item of the issue is done. Otherwise write \"Part of {issue}\", list what is left, "
           + "and pass the same list to report_node as leftOut, with scopeDone and scopeTotal counting the issue's items. The issue's scope stands whatever "
           + "a brief lists: a brief adds to the issue, it does not shrink it. A partial with its gaps named is a good result, and an issue closed with work missing is not. "
           + "Once the pull request is open, pass its number to report_node as pr: that attaches it to this node whatever its description says (stoat#265).";

    /// <summary>What a prompt says about the node's skills (stoat#185): empty when it uses none.</summary>
    internal static string Skills(IReadOnlyList<string>? skills)
        => skills is { Count: > 0 } ? $"\n{WorkerSkills.Instruction(skills)}" : "";

    /// <summary>The node's skills this worker can load (stoat#185): from the user's skills, or a lean worker's plugin, or the
    /// repository's own <c>.claude/skills</c>, which every worker keeps. Missing ones are said once and left out of the prompt, since a
    /// worker told to load a skill it does not have is told to fail. None at all for a tool that loads no skills (stoat#69).</summary>
    private IReadOnlyList<string> skillsFor(RunnerNode node, LauncherProfile profile, RunPlanInput input, string worktree)
    {
        if (!profile.Skills) return [];

        var user = LeanWorkers.UserSkillsRoot(Environment.GetEnvironmentVariable);
        var (named, missing) = WorkerSkills.Installed(node.Skills ?? [], skill =>
            (input.LeanFlag ? _lean?.Included.Contains(skill, StringComparer.Ordinal) == true : Directory.Exists(Path.Combine(user, skill)))
            || Directory.Exists(Path.Combine(worktree, ".claude", "skills", skill)));
        if (missing.Count > 0 && _skillsSaid.Add(node.Id))
            System.Console.WriteLine($"  ⚠ '{node.Id}' names skills not installed here, so its prompt leaves them out: {string.Join(", ", missing)}");
        return named;
    }

    /// <summary>
    /// The plan author's brief for the node (stoat#123), under the statement of the work — empty when there
    /// is none. Fenced, so the agent reads it as the author's instructions and not as the runner's own lines,
    /// and said to leave done unchanged: a brief tells the agent how, the evidence still decides when.
    /// </summary>
    internal static string Brief(string? brief)
        => brief is null
            ? ""
            : "\nThe plan author's brief for this node — follow it as part of the work (it never changes what done means):"
              + $"\n<brief>\n{brief}\n</brief>";

    /// <summary>
    /// What a prompt says about the plan's integration branch (stoat#100) — empty when there is none.
    /// Said, because an agent that sees the branch might "help" by rebasing onto it or merging into it,
    /// and landing work is the runner's job, done only once the work is proven.
    /// </summary>
    internal static string Integration(string? integration)
        => integration is null
            ? ""
            : $"\nYour branch starts from this plan's integration branch '{integration}', so it already carries the finished work you build on. "
              + "The runner lands your committed work on it once it is proven — do NOT rebase onto it, merge into it, or check it out yourself.";

    /// <summary>
    /// What the prompt says about the agent's own environment (stoat#90) — empty when there is none.
    /// Named in the prompt, not just set, because an agent that sees a connection string in the
    /// repository's config will otherwise "fix" the one it was given.
    /// </summary>
    internal static string Isolation(IReadOnlyDictionary<string, string>? environment)
    {
        if (environment is not { Count: > 0 }) return "";

        var lines = string.Join("\n", environment.Select(x => $"  {x.Key}={x.Value}"));
        return $"""

            These are already set in your environment and are YOURS alone — other agents running in parallel have their own:
            {lines}
            Do NOT set, change or override them, and do not point your spec runs at any other database or schema:
            the shared one is in use by other agents right now, and a reset of it wipes their arranged history mid-run.

            """;
    }

    /// <summary>
    /// The fence every prompt carries (#28): the worktree bounds file edits and nothing else, so the
    /// agent has to bound the rest itself on a machine other agents are using right now.
    /// </summary>
    internal const string SharedMachineFence =
        """
        This machine is SHARED — other agents and other repositories' builds are running on it right now.
        The worktree bounds your file edits; it bounds nothing else, so bound the rest yourself:
        do NOT kill processes you did not start (no pkill/killall of testhost, MSBuild, dotnet or node),
        do NOT stop, restart or remove containers, and do NOT run any machine-wide cleanup
        (no `dotnet build-server shutdown`, no `docker compose down`, no clearing shared caches).
        An unscoped cleanup here has already destroyed another session's work. Scope every command to this worktree.
        """;

    /// <summary>Who merges an issue's PR, by the node's merge policy — never the agent either way.</summary>
    internal static string LandingSentence(string? merge, bool ciOff = false)
        => merge != MergeOnGreen.Policy ? "A person reviews and merges; that is when the issue closes and the node is done."
            : ciOff ? "This node is merge-on-green and the repository's CI is off: the runner merges your PR once it is open and mergeable, which closes the issue and makes the node done. Never merge it yourself."
            : "This node is merge-on-green: the runner merges your PR once its CI is green, which closes the issue and makes the node done. Keep CI green; never merge it yourself.";

    /// <summary>
    /// An issue node's prompt (stoat#68). The agent's work ends at an open PR that closes the issue:
    /// done is GitHub observing the issue closed, which only a person merging can cause, so the merge
    /// is a checkpoint the agent cannot skip however it is told to finish.
    /// </summary>
    internal static string issuePrompt(string plan, SpawnAgent spawn, RunnerNode node, string worktree, string branch,
        IReadOnlyDictionary<string, string>? environment = null, string? brief = null, IReadOnlyList<string>? skills = null)
    {
        var number = node.Ref is { } bound && bound.LastIndexOf('#') is var hash and >= 0 ? bound[(hash + 1)..] : "?";
        return $"""
            You are working exactly one GitHub issue for coordination plan '{plan}': {node.Ref} (node '{spawn.NodeId}').
            The Stoat node '{spawn.NodeId}' is ALREADY CLAIMED for you, and a person approved it for agents — work only this issue; do not pick or derive other work.
            Read the issue first (gh issue view {number} --repo {node.Repo}) and do what it asks — no more. If it is unclear or too big for one change, say so in a PR comment and stop.{Brief(brief)}
            Work in this directory only: {worktree} (branch {branch}).
            Follow the repository's own agent instructions (CLAUDE.md or AGENTS.md), and run its tests before you finish.{Skills(skills)}
            Finish by committing, pushing branch {branch}, and opening a pull request. {Scope($"#{number}")}{LocalGateLine(plan, spawn.NodeId, node)}
            Do NOT merge it, do NOT push to the default branch, do NOT touch other branches. {LandingSentence(node.Merge, node.CiOff is not null)}
            {FollowUps.Watch(node)}
            BOBCAT_RUN_TAG is already set in your environment; leave it as it is.
            {Isolation(environment)}
            {SharedMachineFence}
            """;
    }

    /// <summary>
    /// A test-run gate's prompt (stoat#97). The node's title is the whole statement of the work, and
    /// done is a run under the node's own tag finishing green — so the prompt's job is to make the tag
    /// impossible to lose, the same way the slice prompt does.
    /// </summary>
    internal static string gatePrompt(string plan, SpawnAgent spawn, RunnerNode node, string worktree, string branch,
        IReadOnlyDictionary<string, string>? environment = null, string? integration = null, string? brief = null, IReadOnlyList<string>? skills = null)
    {
        var tag = RunTag.For(plan, spawn.NodeId);
        var steps = GateSteps(node.Steps);
        // Decision 7 of #248 (stoat#270): with no integration branch nothing committed on a gate's branch is ever landed, so a fix made
        // there is lost. That worker diagnoses and records findings, and changes no code.
        var work = integration is null
            ? """
              Run the test suite(s) the gate names, following the repository's own agent instructions (CLAUDE.md or AGENTS.md).
              Do NOT change, commit or push any code: this plan has no integration branch, so nothing committed on a gate's branch
              is ever landed, and a fix made here is lost. A red gate is diagnosed and recorded as findings (below); the fixes are
              a person's to accept into the plan.
              """
            : """
              Make the change that gate describes, following the repository's own agent instructions (CLAUDE.md or AGENTS.md),
              then run the test suite(s) it names until they pass, and commit with a clear message. Fix only what is plainly in
              this gate's own scope: a failure caused anywhere else is a finding (below), never a change of yours.
              """;
        var committed = integration is null
            ? "Leave the branch as you found it, and revert any temporary probe before you finish."
            : """
              Only the COMMITTED branch counts: the runner checks it, not your run, so leave nothing uncommitted and
              revert any temporary probe before you finish — a green run of code the branch does not carry proves nothing.
              """;
        return $"""
            You are working exactly one test-run gate for coordination plan '{plan}': node '{spawn.NodeId}'.
            The Stoat node '{spawn.NodeId}' is ALREADY CLAIMED for you — work only this node; do not pick or derive other work.
            The gate, as the plan states it: {node.Title ?? spawn.NodeId}{Brief(brief)}
            Work in this directory only: {worktree} (branch {branch}).
            {work}{Skills(skills)}
            Done means exactly this, and nothing else: a test run tagged {tag} finishes green and is observed by Stoat.{steps}
            Run the suites so they report to the Bobcat monitor (the Bobcat supervisor or the suite's Bobcat publisher).
            A suite that reports to no Bobcat monitor goes through `stoat gate exec -- <command>` instead, which Stoat
            watches exit; it picks up this gate from BOBCAT_RUN_TAG. A passing run that reports nowhere proves nothing,
            and the gate stays waiting.
            {committed}
            Do NOT push, do NOT merge, do NOT touch other branches or other nodes' work.{Integration(integration)}
            BOBCAT_RUN_TAG={tag} is already set in your environment and is how this gate finds your run.
            Do NOT set, change or override it, and do not pass a tag of your own — a run under any other tag is
            invisible to the gate, so the work you finished reports as unproven and runs to give-up.
            {GateDiagnosis(plan, spawn.NodeId, node, integration)}
            {Isolation(environment)}
            {SharedMachineFence}
            """;
    }

    /// <summary>
    /// What a gate's worker does with a red step (stoat#270, design #248 case 2.3): stop re-running the whole gate and diagnose, then
    /// record each cause as one finding with <c>submit_review</c>, for a person to accept into fix work. On Marten a gate held five
    /// causes at once, the runner retried it twice, and the lead spent an hour running suites by hand to tell them apart. The red steps
    /// are named when the worker starts on one.
    /// </summary>
    internal static string GateDiagnosis(string plan, string nodeId, RunnerNode node, string? integration)
    {
        var red = (node.Steps ?? []).Where(x => x.State is "failed" or "mismatch" or "abandoned" or "timeout").Select(x => $"{x.Id} ({x.State})").ToList();
        var now = red.Count > 0
            ? $"\nRed now: {string.Join(", ", red)}. Start by diagnosing {(red.Count == 1 ? "it" : "them")}, not by running the whole gate again."
            : node.Status == "failed" ? "\nThe gate is red now. Start by diagnosing it, not by running it whole again." : "";
        var fixes = integration is null
            ? "Record each group as ONE finding"
            : "Fix a group only when it is plainly within this gate's own scope; record every other group as ONE finding";
        return $"""
            When a step (or the gate) is red, stop re-running the whole gate: the same run again tells nobody anything new. Diagnose it:{now}
              - re-run the failing test classes alone, with no tag so a partial run never stands in for the gate, e.g.
                `env -u BOBCAT_RUN_TAG dotnet test --project <project> --filter-class "*<Class>"`;
              - compare target frameworks, when the suite runs on more than one;
              - read the failures with the Stoat failing_tests and failing_spec tools, and flaky_ledger for tests that pass only on a retry;
              - group the failures by cause.
            {fixes} with the Stoat submit_review tool for plan '{plan}', node '{nodeId}': a title; a brief for whoever fixes it;
            its cause, one of product (a real break: name the repository), test (an expectation that changed on purpose upstream),
            environment (an SDK, Xcode, a service), tooling (the build script), flaky, or lane-clash (passes alone, fails under the
            gate's lanes); the repository you suggest the fix goes to; fixKind person for an environment only a person can set up;
            and evidence: the failing tests, the step, the framework and what the re-run alone showed.
            A person accepts each finding into fix work or rejects it; you do not decide them. Once submit_review has recorded your
            findings you are done: the gate waits for its fixes and is run again when they are.
            """;
    }

    /// <summary>
    /// A review node's prompt (stoat#125): review the integration branch as a whole, record findings as data, change nothing.
    /// The gates verified what the plan's author thought to test; the review is where a defect BETWEEN nodes is found.
    /// </summary>
    internal static string reviewPrompt(string plan, SpawnAgent spawn, RunnerNode node, string worktree, string branch,
        IReadOnlyDictionary<string, string>? environment = null, string? integration = null, string? brief = null, IReadOnlyList<string>? skills = null)
    {
        var under = integration ?? "this branch";
        return $"""
            You are reviewing coordination plan '{plan}' as a whole: node '{spawn.NodeId}', a review. {node.Title ?? ""}{Brief(brief)}
            The Stoat node '{spawn.NodeId}' is ALREADY CLAIMED for you — review only; do not pick or derive other work.
            Work in this directory only: {worktree} (branch {branch}, cut from {under}). Review {under} against its base
            (`git merge-base origin/HEAD HEAD` .. HEAD, or the branch the plan forked from).
            Look for, in this order: correctness — anything that loses data, messages or work, or is wrong under concurrency or
            failure; regressions outside the feature — callers and behaviour the change altered without saying; the security of
            anything new — endpoints, inputs, credentials. Read across node boundaries: the defects worth finding live BETWEEN
            the pieces each node's gate tested. Run what you need to be sure; a finding you could not confirm says so.{Skills(skills)}
            Do NOT change, commit or push any code. Record what you found with the Stoat submit_review tool for plan '{plan}',
            node '{spawn.NodeId}': one finding per real problem, each with a title and a brief telling the agent who fixes it
            what to change and how to prove it (steps, when you know them). Leave out matters of taste.
            A person accepts, edits or rejects each finding; you do not decide them, and an empty review is still theirs to sign off.
            When submit_review has recorded your findings, you are done. BOBCAT_RUN_TAG is already set; leave it as it is.
            {Isolation(environment)}
            {SharedMachineFence}
            """;
    }

    /// <summary>
    /// What the gate prompt says about declared steps (stoat#99) — empty when there are none. Each
    /// step's command is given already wrapped, so the agent cannot run a step in a way the gate
    /// cannot see; a step already passed is named as such, so a retry does not redo it.
    /// </summary>
    internal static string GateSteps(IReadOnlyList<RunnerStep>? steps)
    {
        if (steps is not { Count: > 0 }) return "";

        // The step's cwd, env and timeout ride the same line (stoat#154): gate exec applies them, Stoat stamps the tag.
        var lines = string.Join("\n", steps.Select(x =>
            $"  - {x.Id}{(x.Title is { } title ? $" ({title})" : "")}: "
            + (x.State == "passed" ? "already passed — leave it unless your change touches it" : "")
            + (x.State != "passed" && x.Run is { } run ? $"stoat gate exec --step {x.Id}{Gates.GateExec.Flags(x.Cwd, x.Env, x.Timeout)} -- {run}" : "")
            + (x.State != "passed" && x.Run is null ? $"run it through `stoat gate exec --step {x.Id}{Gates.GateExec.Flags(x.Cwd, x.Env, x.Timeout)} -- <command>`" : "")));

        // stoat#167: `stoat gate run` (stoat#155) runs exactly those lines from the plan's own declaration, so it is offered
        // for the steps still to pass that declare a command. It takes the gate from BOBCAT_RUN_TAG like exec does.
        var runnable = steps.Where(x => x.State != "passed" && x.Run is not null).Select(x => x.Id).ToList();
        var gateRun = runnable.Count == 0 ? "" : $"""

            `stoat gate run{(runnable.Count == steps.Count ? "" : string.Concat(runnable.Select(x => $" --step {x}")))}` runs {(runnable.Count == 1 ? "that step" : "those steps")} exactly as above (add `--parallel <n>` to run them side by side).
            A step whose command runs a Bobcat Gate publishes one run per unit under the step; every unit must pass.
            {GateWait}
            """;

        // A step a re-verify reset reads pending, and one whose pass went stale reads stale (stoat#256, #257): named outright, since a
        // worker that read an earlier pass as done exited with nothing run, twice, and the runner gave up (net11 gotcha 18).
        var unproven = steps.Where(x => x.State != "passed").ToList();
        var still = unproven.Count == 0 ? "" : $"""

            Not proven yet, so run {(unproven.Count == 1 ? "it" : "each")} even if an earlier attempt passed it: {string.Join(", ", unproven.Select(x => x.State == "stale" ? $"{x.Id} (its pass is stale)" : x.Id))}.
            """;

        return $"""

            This gate is {steps.Count} declared steps, and it is done only when EVERY one has passed under its own --step:
            {lines}{still}{gateRun}
            """;
    }

    /// <summary>
    /// Does this <c>--agent-args</c> string choose how the agent handles permission prompts?
    /// Any of the posture-setting flags counts — the runner takes no view on WHICH, only that
    /// one was chosen, because an agent that must ask before every write cannot build a slice
    /// unattended (#28).
    /// </summary>
    /// <summary>
    /// Why this run cannot possibly finish, or null if it can (issue #29). A slice derives done
    /// from Bobcat evidence and nothing else, so if EVERY slice reports "unknown" because the
    /// evidence source has not answered, the agents will each do their work correctly and the plan
    /// will still loop every one of them to give-up.
    /// </summary>
    /// <remarks>
    /// Every slice, not any: one unknown slice is ordinary — its specs have not run yet — while
    /// all of them unknown is the evidence source itself being absent. The two usual causes are no
    /// Bobcat viewer running and a spec suite that publishes to none, and neither announces itself:
    /// both present as agents working and nothing ever going green, which is the most expensive
    /// failure this runner can have.
    /// </remarks>
    internal static string? EvidenceIsBlind(IReadOnlyList<RunnerNode> nodes)
    {
        // Gates too (stoat#97): a gate reads the same run evidence, and all of them unknown is the
        // same absent source.
        var proved = nodes.Where(x => ChapterRun.IsProvedByRuns(x.Kind) && x.Status != "unrealized").ToList();
        if (proved.Count == 0) return null;
        if (proved.Any(x => x.Status != "unknown")) return null;

        var reason = proved.Select(x => x.Detail).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        return $"No slice's specs or gate's runs can be observed ({reason ?? "no evidence yet"}), so nothing will ever derive done "
               + $"and all {proved.Count} of them would run to give-up having done the work.";
    }

    internal static bool NamesAPermissionPosture(string? agentArgs)
        => LauncherProfiles.NamesAPermissionPosture(LauncherProfiles.BuiltIn[LauncherProfiles.DefaultName], agentArgs);

    /// <summary>Each node's brief from the plan's own definition (stoat#123), read every round like the rest of it.</summary>
    private static Dictionary<string, string> briefs(JsonElement detail)
        => detail.TryGetProperty("nodes", out var nodes)
            ? nodes.EnumerateArray()
                .Where(x => text(x, "brief") is { Length: > 0 })
                .ToDictionary(x => x.GetProperty("id").GetString()!, x => text(x, "brief")!, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

    private static Dictionary<string, SliceInfo> sliceInfo(JsonElement detail)
    {
        var result = new Dictionary<string, SliceInfo>();
        if (!detail.TryGetProperty("nodes", out var nodes)) return result;

        foreach (var node in nodes.EnumerateArray())
        {
            if (node.GetProperty("kind").GetString() != "slice") continue;

            result[node.GetProperty("id").GetString()!] = new SliceInfo(
                text(node, "slice"), text(node, "pattern"), text(node, "domain"),
                node.TryGetProperty("specs", out var specs) && specs.ValueKind == JsonValueKind.Array
                    ? specs.EnumerateArray().Select(x => x.GetString()!).ToList()
                    : []);
        }

        return result;
    }

    /// <summary>
    /// Merge every merge-on-green PR whose CI Stoat observes green, once each. The node goes done the
    /// usual way: GitHub observes its issue closed or its PR merged. Anything that needs a person is
    /// kept in <see cref="_mergeHeld"/> for the plan page's callouts.
    /// </summary>
    private void mergeGreenPullRequests(IReadOnlyList<RunnerNode> nodes, RunnerConfig config)
    {
        var deciding = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes.Where(x => config.InScope(x.Id)))
        {
            if (MergeOnGreen.Decide(node, nodes) is not { } step) continue;
            deciding.Add(node.Id);

            // A merge is tried once per PR head (stoat#132): a refusal about the branch itself (a conflict, a stale base)
            // re-arms when the agent pushes. Any other refusal holds for a person until the node is restarted.
            var refused = _mergeRefused.Contains($"{node.Id}|{step.PullRequest}");
            var tried = refused || _mergeTried.Contains($"{node.Id}|{step.PullRequest}|{step.HeadSha}");
            if (step.Action == MergeAction.Wait)
            {
                if (!tried) _mergeHeld.Remove(node.Id);
                continue;
            }

            if (step.Action == MergeAction.Hold)
            {
                // A branch GitHub cannot merge, or red CI, is its agent's to fix, and the hold says where that stands
                // (stoat#129, #132): being handed back, in hand, or a person's now.
                var why = _followUps.GetValueOrDefault(node.Id) switch
                {
                    { Resume: { } resume } =>
                        $"{resume.Problem} — resuming its agent to {(resume.Kind == FollowUpKind.Rebase ? "rebase" : "fix it")} ({resume.Budget})",
                    { InHand: { } inHand } => inHand,
                    { NeedsPerson: { } person } => person,
                    _ => step.Blocked is not null ? step.Why + " — a person rebases it" : step.Why
                };
                if (_mergeHeld.TryGetValue(node.Id, out var said) && said == why) continue;
                _mergeHeld[node.Id] = why;
                System.Console.WriteLine($"  ⚠ '{node.Id}' is merge-on-green, but {why}");
                continue;
            }

            if (tried) continue;

            var (repo, number) = splitPullRequest(step.PullRequest!);

            // A merge race (stoat#143): green alone is not green against what merged since. Merge only a head that contains its
            // base's tip, or join the base's merge queue, which tests the merge itself; otherwise its agent rebases first.
            var headPr = node.Prs?.FirstOrDefault(x => x.Number.ToString() == number);
            var baseBranch = headPr?.Base;
            var queue = baseBranch is null ? false : mergeQueueFor(repo, baseBranch);
            int? behindBy = baseBranch is not null && step.HeadSha is not null && queue != true ? behindOf(repo, baseBranch, step.HeadSha) : null;
            var route = MergeRace.Decide(queue, behindBy, baseBranch is not null && step.HeadSha is not null);
            if (route is MergeRoute.Behind or MergeRoute.Unknown)
            {
                var held = route == MergeRoute.Behind
                    ? $"{step.PullRequest} is green but was never tested against {baseBranch}'s latest ({behindBy} commit{(behindBy == 1 ? "" : "s")} behind) — it is rebased first so CI runs on what it merges into"
                    : $"could not ask GitHub whether {step.PullRequest} is up to date with {baseBranch} — asking again next poll rather than merging blind";
                if (route == MergeRoute.Behind) _behindBase[FollowUps.KeyFor(step.PullRequest!, step.HeadSha!)] = behindBy!.Value;
                if (_mergeHeld.TryGetValue(node.Id, out var heldSaid) && heldSaid == held) continue;
                _mergeHeld[node.Id] = held;
                System.Console.WriteLine($"  ⚠ '{node.Id}' is merge-on-green, but {held}");
                continue;
            }

            if (!_mergeTried.Add($"{node.Id}|{step.PullRequest}|{step.HeadSha}")) continue;

            // A direct merge through the API, never `--auto`: GitHub's native auto-merge is off in some repositories
            // (JasperFx/bobcat has allow_auto_merge: false), and merge-on-green is the runner's own decision anyway. A base with
            // a merge queue takes the PR into its queue, with no method: the queue's own settings decide it.
            var merged = route == MergeRoute.Queue
                ? gh("pr", "merge", number, "--repo", repo)
                : gh("pr", "merge", number, "--repo", repo, $"--{mergeMethodFor(repo)}");
            if (merged.Exit == 0)
            {
                _mergeHeld.Remove(node.Id);
                System.Console.WriteLine($"✓ merged {step.PullRequest} for '{node.Id}' — merge-on-green, and {step.Why}.");
            }
            else if (MergeOnGreen.RefusalClearsOnPush(merged.Error) && step.HeadSha is not null)
            {
                _mergeHeld[node.Id] = $"GitHub refused to merge {step.PullRequest}: {firstLine(merged.Error)} — tried again once its head changes";
                System.Console.WriteLine($"  ✗ '{node.Id}': {_mergeHeld[node.Id]}");
            }
            else
            {
                _mergeRefused.Add($"{node.Id}|{step.PullRequest}");
                _mergeHeld[node.Id] = $"GitHub refused to merge {step.PullRequest}: {firstLine(merged.Error)} — a person merges it";
                System.Console.WriteLine($"  ✗ '{node.Id}': {_mergeHeld[node.Id]}");
            }
        }

        // A node that left merge-on-green, or whose PR closed, has nothing held any more.
        foreach (var gone in _mergeHeld.Keys.Where(x => !deciding.Contains(x)).ToList()) _mergeHeld.Remove(gone);
    }

    /// <summary>
    /// What each issue node's open PR needs from its agent this poll (stoat#129, #132), and the changes worth saying: a
    /// resume is said when it happens, a hand-off to a person once, when it first appears.
    /// </summary>
    private Dictionary<string, FollowUpDecision> decideFollowUps(IReadOnlyList<RunnerNode> nodes, RunnerConfig config,
        IReadOnlySet<string> busy, IReadOnlySet<string> alive, int maxAttempts, TimeSpan? stallAfter, int maxRebases, string plan)
    {
        var decisions = new Dictionary<string, FollowUpDecision>(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var everyPr = nodes.SelectMany(x => x.Prs ?? []).ToList();
        foreach (var node in nodes.Where(x => x.Kind == "issue" && config.InScope(x.Id)))
        {
            // The PR head the problem is about: a stall is measured on one head, and a push starts it again.
            var open = (node.Prs ?? []).Where(x => x.IsOpen).ToList();
            var headKey = open is [{ HeadSha: { } openHead } onlyPr] && node.Repo is not null ? FollowUps.KeyFor($"{node.Repo}#{onlyPr.Number}", openHead) : null;
            var inHand = headKey is not null && _inHandSince.TryGetValue(node.Id, out var since) && since.Key == headKey ? now - since.Since : (TimeSpan?)null;

            // The head GitHub last called this PR mergeable on, and since when (stoat#262): a conflict on that same head after other PRs merged is
            // the base moving, not the agent. A new head starts it again.
            string? lastMergeableHead = null;
            IReadOnlyList<Stoat.Coordination.GitHub.PullRequestView>? mergedSince = null;
            if (open is [{ HeadSha: { } singleHead } single] && node.Repo is not null)
            {
                var pullRequest = $"{node.Repo}#{single.Number}";
                if (single is { Mergeable: "mergeable", Conflicts: false, Behind: false }
                    && (!_lastMergeable.TryGetValue(pullRequest, out var known) || known.Head != singleHead))
                    _lastMergeable[pullRequest] = (singleHead, now);
                if (_lastMergeable.TryGetValue(pullRequest, out var mergeable))
                {
                    lastMergeableHead = mergeable.Head;
                    mergedSince = FollowUps.MergedSince(everyPr, pullRequest, single, mergeable.Since);
                }
            }

            // Resumable only where its worktree still is (stoat#266): a session with nowhere to run is an agent this machine cannot resume.
            var canResume = _profile?.CanResume == true && _agents.TryGetValue(node.Id, out var resumable) && Directory.Exists(resumable.Worktree);
            var state = new FollowUpState(
                _launched.ContainsKey(node.Id),
                canResume,
                busy.Contains(node.Id),
                _fixAttempts.GetValueOrDefault(node.Id),
                _resumedHeads.GetValueOrDefault(node.Id) ?? [],
                Alive: alive.Contains(node.Id),
                InHandFor: inHand,
                HeldForBase: _heldForBase.Contains(node.Id),
                BehindBy: headKey is not null && _behindBase.TryGetValue(headKey, out var behind) ? behind : null,
                Rebases: _rebases.GetValueOrDefault(node.Id),
                LastMergeableHead: lastMergeableHead,
                MergedSince: mergedSince,
                Granted: _granted.GetValueOrDefault(node.Id),
                // Asked of GitHub only for a PR whose agent cannot be resumed (stoat#266), once per PR.
                HeadBranch: !canResume && _launched.ContainsKey(node.Id) && open is [{ } onlyOpen] && node.Repo is not null
                    ? headBranchOf($"{node.Repo}#{onlyOpen.Number}")
                    : null,
                OwnBranch: branchFor(plan, node.Id));
            _followUpStates[node.Id] = state;

            var decision = FollowUps.Decide(node, state, maxAttempts, stallAfter, maxRebases);
            // A person's grant (stoat#263) waits while an agent is on the node, and goes once nothing on the PR needs one.
            if (decision.Resume is null && decision.InHand is null) _granted.Remove(node.Id);

            // How long an alive agent has had it, on this head; a red base is not the agent's to fix, so not a stall.
            if (decision.InHand is not null && decision.BaseRed is null && alive.Contains(node.Id) && headKey is not null)
            {
                if (inHand is null) _inHandSince[node.Id] = (headKey, now);
            }
            else if (decision.Resume is not { Restart: true })
            {
                _inHandSince.Remove(node.Id);
            }

            if (decision.BaseRed is not null)
            {
                if (_heldForBase.Add(node.Id)) System.Console.WriteLine($"  ⏸ '{node.Id}': {decision.InHand}");
            }
            else if (decision == FollowUpDecision.Nothing)
            {
                _heldForBase.Remove(node.Id);
            }

            if (decision == FollowUpDecision.Nothing) continue;

            // An agent that asked a person something is held for them (stoat#115), not resumed past the question.
            if (decision.Resume is not null && _questions.TryGetValue(node.Id, out var asked) && asked.Flagged) continue;

            // A conflict a person must take over is said with the files it is in (stoat#132), worked out once per head.
            if (decision.NeedsPerson is { } stuck && (node.Prs ?? []).SingleOrDefault(x => x.IsOpen) is { Conflicts: true, HeadSha: { } head } pr
                && _agents.TryGetValue(node.Id, out var agent))
            {
                var key = FollowUps.KeyFor($"{node.Repo}#{pr.Number}", head);
                if (!_conflictingFiles.TryGetValue(key, out var files))
                    _conflictingFiles[key] = files = pr.Base is { } @base && Directory.Exists(agent.Worktree)
                        ? IntegrationBranch.ConflictingFiles(agent.Worktree, @base)
                        : null;
                if (files is { Count: > 0 })
                    decision = decision with { NeedsPerson = $"{stuck}; it conflicts in {string.Join(", ", files.Take(8))}{(files.Count > 8 ? $" and {files.Count - 8} more" : "")}" };
            }

            if (decision.NeedsPerson is { } person && _followUps.GetValueOrDefault(node.Id)?.NeedsPerson != person)
                System.Console.WriteLine($"  ✗ '{node.Id}': {person}");
            decisions[node.Id] = decision;
        }

        return decisions;
    }

    /// <summary>
    /// Resume the agent that opened a PR, in its own session and worktree, to fix its CI or rebase it (stoat#129, #132).
    /// The node is claimed again first, with the same session, so <c>ask_person</c> works for it and the board shows it
    /// taken; the exit is reaped and released like any launch.
    /// </summary>
    private async Task<RunningAgent?> resumeAgent(HttpClient http, RunPlanInput input, LauncherProfile profile, string projectDir,
        IReadOnlyList<RunnerNode> nodes, FollowUp followUp)
    {
        if (!_agents.TryGetValue(followUp.NodeId, out var agent)) return null;

        using (var claimed = await http.PostAsync(
                   $"api/plans/{input.PlanSlug}/nodes/{followUp.NodeId}/claim",
                   new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag, session = agent.Session }, Json), Encoding.UTF8, "application/json")))
        {
            if (!claimed.IsSuccessStatusCode)
            {
                System.Console.WriteLine($"  could not claim '{followUp.NodeId}' to resume its agent ({(int)claimed.StatusCode}) — trying again next round");
                return null;
            }
        }

        // Spent before the start, so a resume that cannot start is not tried again on the same head. Against the budget of its cause
        // (stoat#262), and recorded on the node's claim stream so a restarted runner starts from it; a restart for a stall spends nothing.
        await spendFix(http, input, followUp);

        var branch = branchFor(input.PlanSlug, followUp.NodeId);
        var since = _launched.GetValueOrDefault(followUp.NodeId);
        var mergedSince = FollowUps.MergedSince(nodes.SelectMany(x => x.Prs ?? []), followUp.PullRequest, followUp.Pr, since)
            .Select(x => $"#{x.Number}")
            .ToList();

        var text = FollowUps.Prompt(followUp, agent.Worktree, branch, mergedSince)
                   + $"\n{PersonChannel(_stoatUrl, input.PlanSlug, followUp.NodeId, input.AgentFlag, agent.Session, _mcpConfig is not null)}";
        if (profile.ReportsResult) text += $"\n{AgentFinalMessage.AskInstruction}";

        var errors = new List<string>();
        var launch = LauncherProfiles.Render(profile, text, input.BudgetUsdFlag, modelFor(input, profile, followUp.NodeId).Model, agent.Session, input.AgentArgsFlag, errors,
            _mcpConfig, resume: true, lean: input.LeanFlag, skillsDir: _lean?.PluginDir);
        if (errors.Count > 0)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"  cannot resume '{followUp.NodeId}': {error}");
            await release(http, input, followUp.NodeId);
            return null;
        }

        var start = new ProcessStartInfo(launch.Command)
        {
            WorkingDirectory = agent.Worktree,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var (key, value) in AgentEnvironment.For(input.AgentEnvFlag, input.PlanSlug, followUp.NodeId, agent.Worktree)) start.Environment[key] = value;
        start.Environment[RunTag.Variable] = RunTag.For(input.PlanSlug, followUp.NodeId);
        foreach (var argument in launch.Arguments) start.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            System.Console.Error.WriteLine($"  could not start '{launch.Command}' to resume '{followUp.NodeId}': {e.Message}");
            process = null;
        }

        if (process is null)
        {
            await release(http, input, followUp.NodeId);
            return null;
        }

        _questions.Remove(followUp.NodeId);
        _reports.Remove(followUp.NodeId);
        var log = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-agent-{followUp.NodeId}.log");
        var report = pipe(process, log, profile.ReportsResult, watch(followUp.NodeId));
        var verb = followUpVerb(followUp);
        System.Console.WriteLine(
            $"  ↻ '{followUp.NodeId}': {followUp.Problem}{(mergedSince.Count > 0 && followUp.Kind == FollowUpKind.Rebase ? $" after {string.Join(", ", mergedSince)} merged" : "")} — resuming its agent to {verb} ({followUp.Budget}{(followUp.GrantedBy is { } grantedBy ? $", granted by {grantedBy}" : "")}) (log: {log})");
        await declare(http, input, agent.Session, agent.Worktree, branch, $"{verb} on '{followUp.NodeId}' of plan '{input.PlanSlug}'");
        // A person's grant (stoat#263) is a reply in the node's conversation: the agent's final message is its answer.
        return new RunningAgent(followUp.NodeId, followUp.Attempt, process, agent.Worktree, branch, report, FollowUp: true, Answered: followUp.GrantedBy is not null,
            Log: log, FollowUpKey: followUp.Key, Model: modelFor(input, profile, followUp.NodeId).Model, FollowUpCause: followUp.Restart ? null : followUp.Cause,
            Kind: followUp.WorkerKind, Session: agent.Session, MaxFixAttempts: followUp.MaxAttempts);
    }

    /// <summary>
    /// Resume the agent that left a question with a person's answer (stoat#141): the same session, in its worktree, claimed
    /// again with that session so the board shows it taken. Its exit is reaped like any launch; what it says last is its reply.
    /// </summary>
    private async Task<RunningAgent?> answerAgent(HttpClient http, RunPlanInput input, LauncherProfile profile, string projectDir, AnswerForAgent answer)
    {
        if (!_agents.TryGetValue(answer.Node, out var agent) || !_questions.TryGetValue(answer.Node, out var question)) return null;

        var started = await resumeSession(http, input, profile, projectDir, answer.Node, agent,
            AgentFinalMessage.AnswerPrompt(question.Words, answer.Text, answer.By), $"hand its agent {answer.By}'s answer");
        if (started is not { } resumed) return null;

        // The callout clears as the agent takes the answer; the conversation keeps both sides.
        _questions.Remove(answer.Node);
        _conversations[answer.Node] = new Stoat.Coordination.PlanRunners.AgentConversation(
            answer.Node, question.Words, answer.Text, answer.By, DateTimeOffset.UtcNow, Running: true);
        System.Console.WriteLine($"  ↻ '{answer.Node}': {answer.By} answered its agent's question — resuming it with the answer (log: {resumed.Log})");
        return new RunningAgent(answer.Node, 0, resumed.Process, agent.Worktree, branchFor(input.PlanSlug, answer.Node), resumed.Report,
            Answered: true, Log: resumed.Log, Model: modelFor(input, profile, answer.Node).Model,
            Kind: Stoat.Coordination.PlanRunners.RunnerWorkerKinds.Answer, Session: agent.Session);
    }

    /// <summary>
    /// Record the words an agent's attempt ended on, on the plan (stoat#230), with what resumes it, and return how the server marked it
    /// (stoat#264). Null when the server would not keep it (one predating stoat#230, or unreachable): the runner then holds it in memory as before.
    /// </summary>
    private async Task<string?> raiseQuestion(HttpClient http, RunPlanInput input, string projectDir, string nodeId, AgentQuestion question)
    {
        var agent = _agents.GetValueOrDefault(nodeId);
        var body = new
        {
            agent = input.AgentFlag, text = question.Words, asked = question.Flagged, session = agent?.Session,
            worktree = agent?.Worktree ?? worktreeFor(projectDir, nodeId), host = Environment.MachineName, resume = agent?.Command
        };
        try
        {
            using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{nodeId}/agent-question",
                new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"));
            // Where it waits (stoat#264): marked for the lead only while one is alive.
            if (response.IsSuccessStatusCode)
            {
                var kept = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
                return kept.ValueKind == JsonValueKind.Object ? text(kept, "needs") ?? Claims.QuestionNeeds.Person : Claims.QuestionNeeds.Person;
            }
            System.Console.Error.WriteLine($"  could not keep the question on '{nodeId}' on the plan ({(int)response.StatusCode}) — held in this runner's memory only");
        }
        catch (HttpRequestException e)
        {
            System.Console.Error.WriteLine($"  could not keep the question on '{nodeId}' on the plan ({e.Message}) — held in this runner's memory only");
        }

        return null;
    }

    /// <summary>Let a node's kept question go (stoat#230): a person dismissed it, or restarted the node.</summary>
    private async Task dismissQuestion(HttpClient http, RunPlanInput input, string nodeId, string by)
    {
        try
        {
            using var response = await http.DeleteAsync($"api/plans/{input.PlanSlug}/nodes/{nodeId}/agent-question?by={Uri.EscapeDataString(by)}");
        }
        catch (HttpRequestException)
        {
            // The plan keeps the question; a person can dismiss it from the page.
        }
    }

    private async Task answerDelivered(HttpClient http, RunPlanInput input, string nodeId, string questionId, string how)
    {
        try
        {
            using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{nodeId}/agent-question/delivered",
                new StringContent(JsonSerializer.Serialize(new { questionId, how, by = input.AgentFlag }, Json), Encoding.UTF8, "application/json"));
        }
        catch (HttpRequestException)
        {
            // Delivered all the same; _delivered keeps this runner from doing it twice.
        }
    }

    /// <summary>
    /// Hand each answer kept on the plan to its agent (stoat#230), for the nodes of this checkout: resume the agent's own session in its
    /// worktree when it is this machine's and the launcher can, else carry the question and answer into the node's next attempt. Returns
    /// the nodes to hold this round because their session is to be resumed and cannot be yet (a usage limit, a refused claim).
    /// </summary>
    private async Task<IReadOnlyList<string>> deliverAnswers(
        HttpClient http, RunPlanInput input, LauncherProfile profile, string projectDir, IReadOnlyList<RunnerNode> nodes, RunnerConfig config,
        IReadOnlySet<string> busy, List<RunningAgent> running)
    {
        var deferred = new List<string>();
        var limited = _limited.Any(x => x.Value > DateTimeOffset.UtcNow);
        foreach (var node in nodes)
        {
            if (node.AgentQuestion is not { AwaitingDelivery: true } question || _delivered.Contains(question.Id)) continue;
            if (!ChapterRun.IsLaunchable(node.Kind) || !config.InScope(node.Id) || busy.Contains(node.Id)) continue;
            if (node.Repo is { } repository && !string.Equals(repository, config.ProjectRepository, StringComparison.OrdinalIgnoreCase)) continue;

            var delivery = Plans.NodeQuestions.Delivery(question, Environment.MachineName, profile.CanResume, Directory.Exists, node.Status == "done");
            if (delivery == Plans.AnswerDelivery.None)
            {
                // stoat#258: a done node takes no claim and has no next attempt. Closed once, never retried every poll.
                _delivered.Add(question.Id);
                _answerInPrompt.Remove(node.Id);
                await answerDelivered(http, input, node.Id, question.Id, Plans.NodeQuestions.NodeDone);
                System.Console.WriteLine($"  ↻ '{node.Id}' is done, so {question.AnsweredBy ?? "a person"}'s answer to its agent's question has nobody to go to — closed undelivered");
                continue;
            }

            if (delivery == Plans.AnswerDelivery.Prompt)
            {
                if (_answerInPrompt.TryAdd(node.Id, question))
                    System.Console.WriteLine($"  ↻ '{node.Id}': {question.AnsweredBy} answered its agent's question, and its session cannot be resumed here — the next attempt carries the answer");
                continue;
            }

            if (limited)
            {
                deferred.Add(node.Id);
                continue;
            }

            var agent = new Stoat.Coordination.PlanRunners.AgentResume(question.Session!, question.Worktree!, question.Resume ?? "");
            var by = question.AnsweredBy ?? "a person";
            var started = await resumeSession(http, input, profile, projectDir, node.Id, agent,
                AgentFinalMessage.AnswerPrompt(question.Text, question.Answer!, by), $"hand its agent {by}'s answer");
            if (started is not { } resumed)
            {
                deferred.Add(node.Id);
                continue;
            }

            _delivered.Add(question.Id);
            await answerDelivered(http, input, node.Id, question.Id, "resumed");
            if (LauncherProfiles.Resume(profile, question.Session, question.Worktree!) is { } resume) _agents[node.Id] = resume;
            _conversations[node.Id] = new Stoat.Coordination.PlanRunners.AgentConversation(
                node.Id, question.Text, question.Answer!, by, DateTimeOffset.UtcNow, Running: true);
            System.Console.WriteLine($"  ↻ '{node.Id}': {by} answered its agent's question — resuming it with the answer (log: {resumed.Log})");
            running.Add(new RunningAgent(node.Id, 0, resumed.Process, question.Worktree!, branchFor(input.PlanSlug, node.Id), resumed.Report,
                Answered: true, Log: resumed.Log, Model: modelFor(input, profile, node.Id).Model,
                Kind: Stoat.Coordination.PlanRunners.RunnerWorkerKinds.Answer, Session: question.Session));
        }

        return deferred;
    }

    /// <summary>
    /// The resume line of each node an agent of this runner identity last claimed (stoat#230), rebuilt from the claim's recorded session
    /// and the node's worktree, so a callout still says how to resume it after this runner restarts. Tried once per node.
    /// </summary>
    private void rebuildResumeLines(LauncherProfile profile, string projectDir, IReadOnlyList<RunnerNode> nodes, string agentIdentity)
    {
        foreach (var node in nodes)
        {
            if (_agents.ContainsKey(node.Id) || !_resumeRebuilt.Add(node.Id)) continue;
            if (node.LastClaimAgent != agentIdentity || node.LastClaimSession is not { } session) continue;

            var worktree = worktreeFor(projectDir, node.Id);
            if (Directory.Exists(worktree) && LauncherProfiles.Resume(profile, session, worktree) is { } resume) _agents[node.Id] = resume;
        }
    }

    /// <summary>
    /// What a restarted runner takes back for each issue node, once (stoat#262, <see cref="FollowUps.Rebuild"/>): a PR its agent opened is still
    /// this runner's to look after, and the fix budgets are the ones the store kept, never zero. Memory stays the record during the run.
    /// </summary>
    private void rebuildFollowUps(IReadOnlyList<RunnerNode> nodes, string agentIdentity, string? projectRepository)
    {
        foreach (var node in nodes.Where(x => x.Kind == "issue"))
        {
            if (!_followUpsRebuilt.Add(node.Id)) continue;

            var rebuilt = FollowUps.Rebuild(node, agentIdentity, projectRepository);
            if (rebuilt.LaunchedHere) _launched.TryAdd(node.Id, rebuilt.Since ?? DateTimeOffset.UtcNow);
            if (_fixAttempts.ContainsKey(node.Id) || _rebases.ContainsKey(node.Id) || _resumedHeads.ContainsKey(node.Id)) continue;
            if (rebuilt.Used > 0) _fixAttempts[node.Id] = rebuilt.Used;
            if (rebuilt.Rebases > 0) _rebases[node.Id] = rebuilt.Rebases;
            if (rebuilt.Spent.Count > 0) _resumedHeads[node.Id] = rebuilt.Spent.ToHashSet(StringComparer.Ordinal);
        }
    }

    /// <summary>A resume spent on the node's fix budget (stoat#262), kept on its claim stream. A Stoat that cannot take it costs the record (and a
    /// restart's memory of it), never the run.</summary>
    private async Task reportFixAttempt(HttpClient http, RunPlanInput input, FollowUp followUp)
    {
        try
        {
            using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{followUp.NodeId}/fix-attempt", new StringContent(JsonSerializer.Serialize(new
            {
                cause = followUp.Cause,
                attempt = followUp.Attempt,
                max = followUp.MaxAttempts,
                head = followUp.Pr.HeadSha,
                pullRequest = followUp.PullRequest,
                // An attempt a person granted past the budget is theirs (stoat#263); a lead's relay names both.
                by = followUp.GrantedBy ?? input.AgentFlag,
                baseTip = followUp.BaseTip
            }, Json), Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode)
                System.Console.WriteLine($"      ⚠ Stoat did not record '{followUp.NodeId}''s {followUp.Budget} ({(int)response.StatusCode}) — a restart would not know it was spent");
        }
        catch (HttpRequestException e)
        {
            System.Console.WriteLine($"      ⚠ Stoat did not record '{followUp.NodeId}''s {followUp.Budget}: {e.Message}");
        }
    }

    /// <summary>A resume that spent nothing after all (stoat#144, #264): its attempt goes back to the budget of its cause, here and on the store.
    /// A restart for a stall spent nothing, so it gives nothing back.</summary>
    private async Task giveBackFix(HttpClient http, RunPlanInput input, string nodeId, string? key, string? cause)
    {
        if (cause is null) return;

        var budget = cause == Claims.FixCauses.BaseMoved ? _rebases : _fixAttempts;
        budget[nodeId] = Math.Max(0, budget.GetValueOrDefault(nodeId) - 1);
        if (key is null) return;
        _resumedHeads.GetValueOrDefault(nodeId)?.Remove(key);
        await deleteFixAttempts(http, input, nodeId, $"key={Uri.EscapeDataString(key)}&by={Uri.EscapeDataString(input.AgentFlag)}");
    }

    /// <summary>A person restarted the node (stoat#262): it starts over, its fix budgets on the store included.</summary>
    private Task clearFixAttempts(HttpClient http, RunPlanInput input, string nodeId, string by)
        => deleteFixAttempts(http, input, nodeId, $"by={Uri.EscapeDataString(by)}");

    private async Task deleteFixAttempts(HttpClient http, RunPlanInput input, string nodeId, string query)
    {
        try
        {
            using var response = await http.DeleteAsync($"api/plans/{input.PlanSlug}/nodes/{nodeId}/fix-attempt?{query}");
            if (!response.IsSuccessStatusCode)
                System.Console.WriteLine($"      ⚠ Stoat did not give back '{nodeId}''s fix attempt ({(int)response.StatusCode})");
        }
        catch (HttpRequestException e)
        {
            System.Console.WriteLine($"      ⚠ Stoat did not give back '{nodeId}''s fix attempt: {e.Message}");
        }
    }

    /// <summary>The plan status as the runner reads it (stoat#262's restart tests read the store through it).</summary>
    internal static IReadOnlyList<RunnerNode> RunnerNodesFor(JsonElement status, IReadOnlyDictionary<string, string> repos) => runnerNodes(status, repos);

    /// <summary>
    /// Resume an agent a usage limit stopped (stoat#144), once the limit has reset: its own session, worktree and claim, told to
    /// carry on where it stopped. A limit is not a failure, so no attempt is spent.
    /// </summary>
    private async Task<RunningAgent?> continueAgent(HttpClient http, RunPlanInput input, LauncherProfile profile, string projectDir, string nodeId)
    {
        if (!_agents.TryGetValue(nodeId, out var agent)) return null;

        var started = await resumeSession(http, input, profile, projectDir, nodeId, agent, UsageLimits.ContinuePrompt, "resume it after its usage limit");
        if (started is not { } resumed) return null;

        System.Console.WriteLine($"  ↻ '{nodeId}': its usage limit has reset — resuming its agent where it stopped (log: {resumed.Log})");
        return new RunningAgent(nodeId, 0, resumed.Process, agent.Worktree, branchFor(input.PlanSlug, nodeId), resumed.Report, Log: resumed.Log,
            Model: modelFor(input, profile, nodeId).Model, Kind: Stoat.Coordination.PlanRunners.RunnerWorkerKinds.Continue, Session: agent.Session);
    }

    /// <summary>Claim the node again with the agent's own session and start that session with <paramref name="prompt"/>, in its
    /// worktree (stoat#141, #144). Null, with the claim released, when it could not start.</summary>
    private async Task<(Process Process, Task<AgentReport?> Report, string Log)?> resumeSession(
        HttpClient http, RunPlanInput input, LauncherProfile profile, string projectDir, string nodeId, Stoat.Coordination.PlanRunners.AgentResume agent,
        string prompt, string what)
    {
        using (var claimed = await http.PostAsync(
                   $"api/plans/{input.PlanSlug}/nodes/{nodeId}/claim",
                   new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag, session = agent.Session }, Json), Encoding.UTF8, "application/json")))
        {
            if (!claimed.IsSuccessStatusCode)
            {
                System.Console.WriteLine($"  could not claim '{nodeId}' to {what} ({(int)claimed.StatusCode})");
                return null;
            }
        }

        var text = prompt + $"\n{PersonChannel(_stoatUrl, input.PlanSlug, nodeId, input.AgentFlag, agent.Session, _mcpConfig is not null)}";
        if (profile.ReportsResult) text += $"\n{AgentFinalMessage.AskInstruction}";

        var errors = new List<string>();
        var launch = LauncherProfiles.Render(profile, text, input.BudgetUsdFlag, modelFor(input, profile, nodeId).Model, agent.Session, input.AgentArgsFlag, errors,
            _mcpConfig, resume: true, lean: input.LeanFlag, skillsDir: _lean?.PluginDir);
        if (errors.Count > 0)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"  cannot resume '{nodeId}': {error}");
            await release(http, input, nodeId);
            return null;
        }

        var start = new ProcessStartInfo(launch.Command)
        {
            WorkingDirectory = agent.Worktree,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var (key, value) in AgentEnvironment.For(input.AgentEnvFlag, input.PlanSlug, nodeId, agent.Worktree)) start.Environment[key] = value;
        start.Environment[RunTag.Variable] = RunTag.For(input.PlanSlug, nodeId);
        publishesToStoat(start, agent.Worktree);
        foreach (var argument in launch.Arguments) start.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            System.Console.Error.WriteLine($"  could not start '{launch.Command}' to resume '{nodeId}': {e.Message}");
            process = null;
        }

        if (process is null)
        {
            await release(http, input, nodeId);
            return null;
        }

        _reports.Remove(nodeId);
        var log = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-agent-{nodeId}.log");
        await declare(http, input, agent.Session, agent.Worktree, branchFor(input.PlanSlug, nodeId), $"{what} on '{nodeId}' of plan '{input.PlanSlug}'");
        return (process, pipe(process, log, profile.ReportsResult, watch(nodeId)), log);
    }

    /// <summary>The model a node's worker asks for (stoat#178): its own, the run's, the plan's, the launcher's default.</summary>
    private WorkerModelChoice modelFor(RunPlanInput input, LauncherProfile profile, string nodeId)
        => WorkerModel.Resolve(_nodeModels.GetValueOrDefault(nodeId), input.ModelFlag, _planModel, profile);

    /// <summary>
    /// Put a launched worker on the agent roster (stoat#178, lessons item 27): the runner knows its session, worktree and node,
    /// and a worker told it can heartbeat with <c>report_activity</c> was refused "session has no agent declaration" when nothing
    /// had declared it. The longest lease, since the worker renews it only when it says something; a failure is said and
    /// changes nothing about the launch.
    /// </summary>
    private async Task declare(HttpClient http, RunPlanInput input, string? session, string worktree, string branch, string intent)
    {
        if (session is null) return;
        try
        {
            var request = WorkerDeclaration.For(input.AgentFlag, Environment.MachineName, worktree,
                GitRemotes.FindRoot(worktree) is { } root ? GitRemotes.SlugForRoot(root) : null, branch, intent);
            using var response = await http.PostAsync($"api/agents/{session}/declare",
                new StringContent(JsonSerializer.Serialize(request, Json), Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode)
                System.Console.WriteLine($"      ⚠ could not put session {session} on the agent roster ({(int)response.StatusCode}): its report_activity will be refused");
        }
        catch (HttpRequestException e)
        {
            System.Console.WriteLine($"      ⚠ could not put session {session} on the agent roster: {e.Message}");
        }
    }

    /// <summary>A base fix's merging agent, its worktree moved to the fix's resume branch (stoat#260).</summary>
    private sealed record ResumedWorktree(string Session, string Worktree, string Branch, string StartPoint);

    /// <summary>
    /// Move the merging agent's own worktree to a new branch cut from the fresh base, so its session resumes where Claude Code keeps it
    /// (stoat#260, decision 10). Only a clean worktree is moved; its old branch keeps its commits. Null, said, when it cannot be: the node
    /// then gets a fresh worker, and nothing was claimed or launched, so no attempt is spent.
    /// </summary>
    private ResumedWorktree? prepareResume(string projectDir, RunPlanInput input, RunnerConfig config, RunnerNode node, string nodeId, Plans.BaseFixResume resume)
    {
        var errors = new List<string>();
        var from = startFor(projectDir, input, config, node, errors);
        var branch = Plans.BaseFixes.ResumeBranch(branchFor(input.PlanSlug, nodeId));
        string? why = from is null ? string.Join("; ", errors)
            : IntegrationBranch.git(resume.Worktree, "status", "--porcelain").Output.Length > 0 ? $"{resume.Worktree} has uncommitted changes"
            : IntegrationBranch.git(resume.Worktree, "checkout", "-B", branch, from) is { Exit: not 0 } moved ? $"git would not move {resume.Worktree}: {moved.Error}"
            : null;
        if (why is not null)
        {
            System.Console.WriteLine($"  '{nodeId}': the session that merged '{resume.BrokenBy}' cannot be resumed ({why}) — a fresh worker instead");
            return null;
        }

        System.Console.WriteLine($"      moved {resume.Worktree} to {branch}, cut from {from} ({WorktreeStart.ShortSha(resume.Worktree, from!)})");
        return new ResumedWorktree(resume.Session, resume.Worktree, branch, from!);
    }

    /// <summary>Whether a session's transcript is where <c>claude --resume</c> run in <paramref name="worktree"/> looks for it.</summary>
    private static bool transcriptAt(string worktree, string session)
    {
        var claudeRoot = Path.GetDirectoryName(LeanWorkers.UserSkillsRoot(Environment.GetEnvironmentVariable))!;
        return File.Exists(Path.Combine(claudeRoot, "projects", Stoat.Coordination.Sessions.ClaudeFileSessionSource.EncodeProjectDirectory(worktree),
            $"{session}.jsonl"));
    }

    /// <summary>
    /// A default branch this checkout's node turned red (stoat#260, decisions 8 and 9): ask Stoat to add its fix node, as this runner, once
    /// per red, and take back this runner's own proposal once the branch went green another way and nobody touched it. Both decided by
    /// <see cref="Plans.BaseFixes"/>; the server decides again, so a stale read can never add a second fix or remove a person's.
    /// </summary>
    private async Task proposeBaseFixes(HttpClient http, RunPlanInput input, IReadOnlyList<RunnerNode> nodes, RunnerConfig config)
    {
        var by = Plans.BaseFixes.RunnerBy(input.AgentFlag);
        foreach (var nodeId in Plans.BaseFixes.ToPropose(nodes, config.ProjectRepository))
        {
            var red = nodes.First(x => x.Id == nodeId).BrokeBase!;
            if (!_baseFixAsked.Add($"{red.Repo}@{red.Commit}")) continue;

            try
            {
                using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{nodeId}/base-fix",
                    new StringContent(JsonSerializer.Serialize(new { by, fromRunner = true }, Json), Encoding.UTF8, "application/json"));
                var body = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    System.Console.WriteLine($"  ⚠ '{nodeId}' turned {red.Branch} red, and Stoat would not add its fix ({(int)response.StatusCode}): {firstLine(body)}");
                    continue;
                }

                var answer = JsonSerializer.Deserialize<BaseFixAnswer>(body, Json);
                if (answer is { Added: true })
                    System.Console.WriteLine($"  ⚑ '{nodeId}''s merge turned {red.Branch} red at {red.Commit[..Math.Min(7, red.Commit.Length)]} — proposed '{answer.Node}' to fix it"
                                             + (answer.Held.Count > 0 ? $", ahead of {string.Join(", ", answer.Held)}" : "")
                                             + "; it waits for a person's go-ahead");
            }
            catch (HttpRequestException e)
            {
                _baseFixAsked.Remove($"{red.Repo}@{red.Commit}");
                System.Console.Error.WriteLine($"  could not ask Stoat to add a fix for '{nodeId}''s red {red.Branch}: {e.Message}");
            }
        }

        foreach (var fixId in Plans.BaseFixes.ToWithdraw(nodes, by))
        {
            if (!_baseFixWithdrawn.Add(fixId)) continue;
            var fix = nodes.First(x => x.Id == fixId).BaseFix!;
            var why = $"{fix.Branch} went green without it, and nobody had touched it";
            try
            {
                using var response = await http.DeleteAsync(
                    $"api/plans/{input.PlanSlug}/nodes/{fixId}/base-fix?by={Uri.EscapeDataString(by)}&why={Uri.EscapeDataString(why)}");
                System.Console.WriteLine(response.IsSuccessStatusCode
                    ? $"  ↺ withdrew '{fixId}': {why}"
                    : $"  '{fixId}' stays ({(int)response.StatusCode}): {firstLine(await response.Content.ReadAsStringAsync())}");
            }
            catch (HttpRequestException e)
            {
                _baseFixWithdrawn.Remove(fixId);
                System.Console.Error.WriteLine($"  could not withdraw '{fixId}': {e.Message}");
            }
        }
    }

    /// <summary>
    /// Create the issue for an approved unbound node and bind it (stoat#193). The title and brief are the author's, so a person isn't left copying them into GitHub
    /// to unblock a machine. The marker is what stops a duplicate: a runner that dies between creating and binding finds its issue on the next poll.
    /// </summary>
    private async Task realizeIssue(HttpClient http, RunPlanInput input, RunnerNode node)
    {
        var marker = RealizedIssues.Marker(input.PlanSlug, node.Id);
        var (searched, found, searchError) = gh("issue", "list", "--repo", node.Repo!, "--state", "all", "--search", $"\"{marker}\" in:body", "--json", "number", "--jq", ".[0].number");
        if (searched != 0)
        {
            System.Console.WriteLine($"  ⚠ could not look for '{node.Id}'s issue: {searchError}");
            return;
        }

        var number = RealizedIssues.NumberFrom(found);
        if (number is null)
        {
            var (created, url, error) = gh("issue", "create", "--repo", node.Repo!, "--title", node.Title ?? node.Id,
                "--body", RealizedIssues.Body(input.PlanSlug, node.Id, _briefs.GetValueOrDefault(node.Id)));
            number = created == 0 ? RealizedIssues.NumberFrom(url) : null;
            if (number is null)
            {
                System.Console.WriteLine($"  ⚠ could not create an issue for '{node.Id}': {error}");
                return;
            }
        }

        try
        {
            using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{node.Id}/realize",
                new StringContent(JsonSerializer.Serialize(new { issue = number, by = input.AgentFlag }, Json), Encoding.UTF8, "application/json"));
            System.Console.WriteLine(response.IsSuccessStatusCode
                ? $"  ＋ created {node.Repo}#{number} for '{node.Id}'"
                : $"  ⚠ {node.Repo}#{number} exists for '{node.Id}', but Stoat would not bind it ({(int)response.StatusCode}): the next poll tries again");
        }
        catch (HttpRequestException e)
        {
            System.Console.WriteLine($"  ⚠ {node.Repo}#{number} exists for '{node.Id}', but Stoat did not answer ({e.Message}): the next poll finds it and binds it");
        }
    }

    private readonly Dictionary<string, DateTimeOffset> _claimRenewed = new(StringComparer.Ordinal);

    /// <summary>Keep the claim of every agent still running (stoat#201). A claim gone since, restarted or taken, just answers a conflict, and a
    /// Stoat that can't be reached costs a round: the agent carries on regardless.</summary>
    private async Task renewClaims(HttpClient http, RunPlanInput input, IReadOnlyList<RunningAgent> running)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var gone in _claimRenewed.Keys.Except(running.Select(x => x.NodeId)).ToList()) _claimRenewed.Remove(gone);

        foreach (var agent in running.Where(x => !x.Process.HasExited))
        {
            if (!_claimRenewed.TryGetValue(agent.NodeId, out var last))
            {
                _claimRenewed[agent.NodeId] = now;
                continue;
            }

            if (!ClaimRenewals.Due(last, now)) continue;

            _claimRenewed[agent.NodeId] = now;
            try
            {
                using var _ = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{agent.NodeId}/report",
                    new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag }, Json), Encoding.UTF8, "application/json"));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                System.Console.WriteLine($"      ⚠ could not renew the claim on '{agent.NodeId}': {e.Message}");
            }
        }
    }

    /// <summary>What the plan's agent cap has free across every runner (stoat#181), or null when it has none.</summary>
    /// <remarks>Session limits count here too (stoat#197), so <c>--parallel</c> is a request: a limit lowered while a runner is up takes effect at its next launch.</remarks>
    internal static int? planSlots(JsonElement status, string? repository = null)
    {
        var free = status.TryGetProperty("agentCap", out var cap) && cap.ValueKind == JsonValueKind.Object
            ? cap.GetProperty("cap").GetInt32() - cap.GetProperty("inUse").GetInt32()
            : (int?)null;

        if (status.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
        {
            foreach (var limit in limits.EnumerateArray())
            {
                var scope = limit.GetProperty("scope").GetString();
                if (scope != Stoat.Coordination.Claims.SessionLimit.Machine && !string.Equals(scope, repository, StringComparison.OrdinalIgnoreCase)) continue;

                var room = limit.GetProperty("limit").GetInt32() - limit.GetProperty("inUse").GetInt32();
                free = free is { } known ? Math.Min(known, room) : room;
            }
        }

        return free;
    }

    /// <summary>What an attempt cost (stoat#178), recorded on the node so the plan page totals it. A Stoat that cannot take it
    /// costs the record, never the run.</summary>
    private async Task reportCost(HttpClient http, RunPlanInput input, string nodeId, AgentReport report, string? model, string worktree)
    {
        var claudeRoot = Path.GetDirectoryName(LeanWorkers.UserSkillsRoot(Environment.GetEnvironmentVariable))!;
        var firstCall = report.Session is { } session
            ? AgentFinalMessage.FirstCallTokens(Path.Combine(claudeRoot, "projects", Stoat.Coordination.Sessions.ClaudeFileSessionSource.EncodeProjectDirectory(worktree), $"{session}.jsonl"))
            : null;

        try
        {
            using var response = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{nodeId}/cost", new StringContent(JsonSerializer.Serialize(new
            {
                agent = input.AgentFlag,
                costUsd = report.CostUsd,
                session = report.Session,
                turns = report.Turns,
                model,
                usage = report.Usage,
                firstCallTokens = firstCall
            }, Json), Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode)
                System.Console.WriteLine($"      ⚠ Stoat did not record what '{nodeId}' cost ({(int)response.StatusCode})");
        }
        catch (HttpRequestException e)
        {
            System.Console.WriteLine($"      ⚠ Stoat did not record what '{nodeId}' cost: {e.Message}");
        }
    }

    /// <summary>
    /// What each running agent last printed and when (stoat#144): a limit message it is sitting on, alive, is a hang, not a fix
    /// in progress. Both streams, the last lines only.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, string Recent)> _output = new(StringComparer.Ordinal);

    private Action<string> watch(string nodeId)
    {
        _output[nodeId] = (DateTimeOffset.UtcNow, "");
        return line => _output.AddOrUpdate(nodeId, _ => (DateTimeOffset.UtcNow, line),
            (_, known) => (DateTimeOffset.UtcNow, known.Recent.Length > 4000 ? known.Recent[^2000..] + "\n" + line : known.Recent + "\n" + line));
    }

    /// <summary>The end of an agent's log for the chat (stoat#141): the last 1.5 KB, read without locking the writer out.</summary>
    internal static string? tailOf(string? log)
    {
        if (log is null || !File.Exists(log)) return null;
        try
        {
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var keep = (int)Math.Min(1536, stream.Length);
            stream.Seek(-keep, SeekOrigin.End);
            var buffer = new byte[keep];
            stream.ReadExactly(buffer);
            var text = Encoding.UTF8.GetString(buffer).TrimEnd();
            return text.Length == 0 ? null : text;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Hand a node to a cloud agent (stoat#140): claim it under this run's identity with <c>where: cloud</c> and the longest
    /// lease, run the cloud launcher with the prompt, and record the session's URL it prints as the claim's link. The cloud
    /// agent renews the claim itself; nothing here waits on it, releases it on exit, or counts it against <c>--parallel</c>.
    /// </summary>
    private async Task<bool> launchCloud(HttpClient http, RunPlanInput input, LauncherProfile cloudProfile, string projectDir,
        SpawnAgent spawn, RunnerNode node)
    {
        using (var claimed = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{spawn.NodeId}/claim",
                   new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag, where = AgentPlacement.Cloud, leaseMinutes = CloudLeaseMinutes }, Json),
                       Encoding.UTF8, "application/json")))
        {
            if (!claimed.IsSuccessStatusCode)
            {
                System.Console.WriteLine($"  could not claim '{spawn.NodeId}' for a cloud agent ({(int)claimed.StatusCode}) — skipping this round");
                return false;
            }
        }

        var text = CloudPrompt(input.PlanSlug, spawn, node, branchFor(input.PlanSlug, spawn.NodeId), input.AgentFlag, _cloudUrl,
            _briefs.GetValueOrDefault(spawn.NodeId), cloudProfile.Skills ? node.Skills : null);
        var errors = new List<string>();
        var launch = LauncherProfiles.Render(cloudProfile, text,
            cloudProfile.BudgetArguments is { Count: > 0 } ? input.BudgetUsdFlag : null,
            cloudProfile.ModelArguments is { Count: > 0 } ? modelFor(input, cloudProfile, spawn.NodeId).Model : null, null, null, errors);
        if (errors.Count > 0)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"  cannot hand '{spawn.NodeId}' to a cloud agent: {error}");
            await release(http, input, spawn.NodeId);
            return false;
        }

        var start = new ProcessStartInfo(launch.Command)
        {
            WorkingDirectory = projectDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in launch.Arguments) start.ArgumentList.Add(argument);
        start.Environment.Remove("CLAUDE_CODE_SESSION_ID");

        var log = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-cloud-{spawn.NodeId}.log");
        string output;
        int exit;
        try
        {
            using var process = Process.Start(start)!;
            using var stdout = process.StandardOutput;
            using var stderr = process.StandardError;
            var printed = stdout.ReadToEndAsync();
            var complained = stderr.ReadToEndAsync();
            // A cloud launcher hands off and returns; one still going after five minutes is stuck, not working.
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }

            output = $"{await printed}\n{await complained}".Trim();
            exit = process.HasExited ? process.ExitCode : -1;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            output = e.Message;
            exit = -1;
        }

        await File.AppendAllTextAsync(log, output + "\n");
        if (exit != 0)
        {
            System.Console.Error.WriteLine($"  the '{cloudProfile.Name}' cloud launcher failed for '{spawn.NodeId}' (exit {exit}, log: {log}) — releasing it");
            await release(http, input, spawn.NodeId);
            return false;
        }

        var link = CloudLink(output);
        if (link is not null)
        {
            try
            {
                using var _ = await http.PostAsync($"api/plans/{input.PlanSlug}/nodes/{spawn.NodeId}/report",
                    new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag, link, leaseMinutes = CloudLeaseMinutes }, Json),
                        Encoding.UTF8, "application/json"));
            }
            catch (HttpRequestException)
            {
                // The card goes without a link; the claim is still held.
            }
        }

        System.Console.WriteLine($"  ☁ attempt {spawn.Attempt} on '{spawn.NodeId}' handed to a cloud agent{(link is not null ? $": {link}" : "")} (log: {log})");
        return true;
    }

    /// <summary>The first http(s) URL a cloud launcher printed (stoat#140): the session a person watches. Null for none.</summary>
    internal static string? CloudLink(string output)
        => System.Text.RegularExpressions.Regex.Match(output, @"https?://[^\s""'<>)\]]+") is { Success: true } match ? match.Value.TrimEnd('.', ',') : null;

    /// <summary>
    /// A cloud agent's prompt (stoat#140): the issue prompt's conventions — the claim named, the PR that says <c>Fixes</c>,
    /// the merge left to its policy, the PR watched through — with what differs in the cloud. It has its own clone rather than
    /// a worktree, nothing on the Stoat machine can see it, so it renews its own lease, and it reaches Stoat over REST.
    /// </summary>
    internal static string CloudPrompt(string plan, SpawnAgent spawn, RunnerNode node, string branch, string agent, string stoatUrl, string? brief = null, IReadOnlyList<string>? skills = null)
    {
        var number = node.Ref is { } bound && bound.LastIndexOf('#') is var hash and >= 0 ? bound[(hash + 1)..] : "?";
        var nodeUrl = $"{stoatUrl.TrimEnd('/')}/api/plans/{plan}/nodes/{spawn.NodeId}";
        return $$"""
            You are a cloud agent working exactly one GitHub issue for coordination plan '{{plan}}': {{node.Ref}} (node '{{spawn.NodeId}}').
            The Stoat node '{{spawn.NodeId}}' is ALREADY CLAIMED for you as agent '{{agent}}' (where: cloud), and a person approved it for agents — work only this issue; do not pick or derive other work.
            Read the issue first (gh issue view {{number}} --repo {{node.Repo}}) and do what it asks — no more. If it is unclear or too big for one change, say so in a PR comment and stop.{{Brief(brief)}}
            Work in your own clone of {{node.Repo}}, on a branch named {{branch}}.
            Follow the repository's own agent instructions (CLAUDE.md or AGENTS.md), and run its tests before you finish.{{Skills(skills)}}
            Finish by pushing branch {{branch}} and opening a pull request. {{Scope($"{node.Repo}#{number}")}}
            Do NOT merge it, do NOT push to the default branch, do NOT touch other branches. {{LandingSentence(node.Merge, node.CiOff is not null)}}
            {{FollowUps.Watch(node)}}
            Nothing on the machine Stoat runs on can see you, so your claim's lease is your only sign of life. Renew it at least every
            three hours while you work, and say this session's URL so a person can watch you:
              POST {{nodeUrl}}/report with JSON {"agent": "{{agent}}", "note": "<one line: where you are>", "leaseMinutes": {{CloudLeaseMinutes}}, "link": "<this session's URL>"}
            (report_node does the same, if you have the Stoat MCP server). A lapsed lease reads as an agent that stopped.
            To ask a person: POST {{nodeUrl}}/questions with JSON {"agent": "{{agent}}", "text": "<your question>"} (it does not wait), then end your run
            with the question as a paragraph starting "{{AgentFinalMessage.Marker}}".
            When your pull request is open, green and mergeable, release the claim: POST {{nodeUrl}}/release with JSON {"agent": "{{agent}}"}.
            """;
    }

    /// <summary>
    /// How a launched agent reaches a person (stoat#129), said in every prompt. With the Stoat MCP server handed to it, the
    /// claim's own identity to pass to <c>ask_person</c>; without one (a launcher that takes no MCP configuration), the REST
    /// twin, which does not wait, and the final-message form the runner holds the node for.
    /// </summary>
    internal static string PersonChannel(string stoatUrl, string plan, string node, string agent, string? session, bool mcp)
    {
        var identity = $"plan '{plan}', node '{node}', agent '{agent}'{(session is not null ? $", session '{session}'" : "")}";
        return mcp
            ? $"The Stoat MCP server is connected to you as 'stoat'. Your claim on this node is held as {identity}: pass exactly those to "
              + "ask_person (and report_node) when you need a person."
            : $"You have no Stoat MCP tools. To ask a person, POST {stoatUrl}/api/plans/{plan}/nodes/{node}/questions with JSON "
              + $"{{\"agent\": \"{agent}\", \"text\": \"<your question>\"{(session is not null ? $", \"session\": \"{session}\"" : "")}}} "
              + $"(it does not wait for the answer), then end your run with the question as a paragraph starting \"{AgentFinalMessage.Marker}\".";
    }

    /// <summary>
    /// stoat#108: make sure the integration branch carries every done upstream issue's merge, and return
    /// the issues whose merge it still lacks, so their dependents wait. A merge commit not fetched yet is
    /// fetched once; a merge that conflicts holds its dependents with a callout and is never resolved here.
    /// </summary>
    private IEnumerable<string> takeUpstreamIssues(string projectDir, IReadOnlyList<RunnerNode> nodes, RunnerConfig config)
    {
        var lacking = new List<string>();
        var fetched = false;
        var upstream = UpstreamIssues.ToIntegrate(nodes, config);

        foreach (var gone in _upstreamHeld.Keys.Where(x => upstream.All(n => n.Id != x)).ToList()) _upstreamHeld.Remove(gone);

        foreach (var issue in upstream)
        {
            if (!_issueMerges.TryGetValue(issue.Id, out var commit))
            {
                commit = mergeCommitFor(issue);
                if (commit is null)
                {
                    _upstreamHeld[issue.Id] = $"could not ask GitHub which PR closed {issue.Ref} — its dependents wait until it answers";
                    lacking.Add(issue.Id);
                    continue;
                }

                _issueMerges[issue.Id] = commit;
            }

            // Closed with nothing merged: there is nothing of it to carry.
            if (commit.Length == 0) continue;

            if (!IntegrationBranch.HasCommit(projectDir, commit) && !fetched)
            {
                fetched = true;
                git(projectDir, "fetch --quiet origin");
            }

            var taken = IntegrationBranch.TakeUpstream(_integrationWorktree!, _integration!, commit,
                $"Bring in {issue.Ref ?? issue.Id} ('{issue.Id}') for the nodes that build on it");
            if (taken.Landed)
            {
                _upstreamHeld.Remove(issue.Id);
                if (taken.Outcome != IntegrationOutcome.AlreadyIntegrated)
                    System.Console.WriteLine($"✓ '{_integration}' now carries '{issue.Id}' ({issue.Ref}): {taken.Detail}.");
                continue;
            }

            if (!_upstreamHeld.ContainsKey(issue.Id))
                System.Console.WriteLine($"  ✗ '{issue.Id}' is done, but '{_integration}' could not take its merge: {taken.Detail}. Its dependents wait for a person.");
            _upstreamHeld[issue.Id] = $"done, but '{_integration}' could not take its merge: {taken.Detail} — its dependents wait";
            lacking.Add(issue.Id);
        }

        return lacking;
    }

    /// <summary>The merge commit of the PR that closed <paramref name="issue"/>'s issue: "" when it closed
    /// with nothing merged, null when GitHub could not be asked.</summary>
    private string? mergeCommitFor(RunnerNode issue)
    {
        if (issue.Ref is not { } bound || bound.LastIndexOf('#') is not (> 0 and var hash)) return "";
        var repo = bound[..hash];
        if (!int.TryParse(bound[(hash + 1)..], out var number) || repo.Split('/') is not [var owner, var name]) return "";

        var asked = gh("api", "graphql",
            "-f", $"query=query {{ repository(owner: \"{owner}\", name: \"{name}\") {{ issue(number: {number}) {{ " +
                  "closedByPullRequestsReferences(first: 10, includeClosedPrs: true) { nodes { merged mergeCommit { oid } } } } } }");
        if (asked.Exit != 0) return null;

        try
        {
            using var json = JsonDocument.Parse(asked.Output);
            foreach (var pr in json.RootElement.GetProperty("data").GetProperty("repository").GetProperty("issue")
                         .GetProperty("closedByPullRequestsReferences").GetProperty("nodes").EnumerateArray())
            {
                if (pr.TryGetProperty("merged", out var merged) && merged.ValueKind == JsonValueKind.True
                    && pr.TryGetProperty("mergeCommit", out var mergeCommit) && mergeCommit.ValueKind == JsonValueKind.Object)
                    return mergeCommit.GetProperty("oid").GetString() ?? "";
            }

            return "";
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private readonly Dictionary<string, string> _mergeMethods = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Does the base branch have a merge queue (stoat#143)? Asked once per repository and branch; null when GitHub
    /// could not be asked, which is asked again next time.</summary>
    private bool? mergeQueueFor(string repo, string @base)
    {
        var key = $"{repo}@{@base}";
        if (_mergeQueues.TryGetValue(key, out var known) && known is not null) return known;
        if (repo.Split('/') is not [var owner, var name]) return false;

        var asked = gh("api", "graphql", "-f",
            $"query=query {{ repository(owner: \"{owner}\", name: \"{name}\") {{ mergeQueue(branch: \"{@base}\") {{ id }} }} }}",
            "--jq", ".data.repository.mergeQueue.id // \"\"");
        bool? queue = asked.Exit == 0 ? asked.Output.Length > 0 : null;
        _mergeQueues[key] = queue;
        return queue;
    }

    /// <summary>How many commits on the base the PR's head does not contain (stoat#143), or null when GitHub could not be asked.</summary>
    private int? behindOf(string repo, string @base, string head)
    {
        var compared = gh("api", $"repos/{repo}/compare/{Uri.EscapeDataString(@base)}...{head}", "--jq", ".behind_by");
        return compared.Exit == 0 && int.TryParse(compared.Output, out var behind) ? behind : null;
    }

    /// <summary>The repository's own allowed merge method, squash first. Asked once per repository.</summary>
    private string mergeMethodFor(string repo)
    {
        if (_mergeMethods.TryGetValue(repo, out var known)) return known;

        var method = "squash";
        var view = gh("repo", "view", repo, "--json", "squashMergeAllowed,mergeCommitAllowed,rebaseMergeAllowed");
        if (view.Exit == 0)
        {
            try
            {
                using var json = JsonDocument.Parse(view.Output);
                bool allowed(string name) => json.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
                method = allowed("squashMergeAllowed") ? "squash" : allowed("mergeCommitAllowed") ? "merge" : allowed("rebaseMergeAllowed") ? "rebase" : "squash";
            }
            catch (JsonException) { }
        }

        return _mergeMethods[repo] = method;
    }

    private static (string Repo, string Number) splitPullRequest(string pullRequest)
    {
        var hash = pullRequest.LastIndexOf('#');
        return (pullRequest[..hash], pullRequest[(hash + 1)..]);
    }

    private static string firstLine(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "no reason given";

    /// <summary>The GitHub CLI's executable: <c>gh</c> on the PATH, or a stub a test puts in its place.</summary>
    internal string GhExecutable { get; init; } = "gh";

    /// <summary>The GitHub CLI, never prompting: there is nobody at it.</summary>
    private (int Exit, string Output, string Error) gh(params string[] arguments)
    {
        var start = new ProcessStartInfo(GhExecutable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["GH_PROMPT_DISABLED"] = "1";

        try
        {
            using var process = Process.Start(start)!;
            // The redirected streams are the caller's to dispose (see IntegrationBranch.git).
            using var stdout = process.StandardOutput;
            using var stderr = process.StandardError;
            var output = stdout.ReadToEndAsync();
            var error = stderr.ReadToEndAsync();
            process.WaitForExit();
            return (process.ExitCode, output.Result.Trim(), error.Result.Trim());
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return (-1, "", $"the gh CLI could not be started ({e.Message})");
        }
    }

    /// <summary>The skills the server resolved for a node (stoat#185): the runner never decides them itself.</summary>
    private static IReadOnlyList<string> nodeSkills(JsonElement node)
        => node.TryGetProperty("skills", out var skills) && skills.ValueKind == JsonValueKind.Array
            ? skills.EnumerateArray().Select(x => x.GetString()!).ToList()
            : [];

    /// <summary>The fix nodes of a gate's (or review's) accepted findings (stoat#270), from the status's <c>review</c>.</summary>
    private static IReadOnlyList<string>? fixNodesOf(JsonElement node)
    {
        if (!node.TryGetProperty("review", out var review) || review.ValueKind != JsonValueKind.Object
            || !review.TryGetProperty("findings", out var findings) || findings.ValueKind != JsonValueKind.Array) return null;
        var fixes = findings.EnumerateArray()
            .Where(f => text(f, "decision") == Reviews.ReviewFinding.Accepted && text(f, "nodeId") is not null)
            .Select(f => text(f, "nodeId")!)
            .ToList();
        return fixes.Count > 0 ? fixes : null;
    }

    private static IReadOnlyList<RunnerNode> runnerNodes(JsonElement status, IReadOnlyDictionary<string, string> repos)
        => status.GetProperty("nodes").EnumerateArray()
            .Select(x => new RunnerNode(
                x.GetProperty("id").GetString()!,
                x.GetProperty("kind").GetString()!,
                x.GetProperty("status").GetString()!,
                x.GetProperty("ready").GetBoolean(),
                text(x, "slice"),
                text(x, "detail"),
                repos.GetValueOrDefault(x.GetProperty("id").GetString()!),
                Approved: x.TryGetProperty("approvedForAgents", out var approved) && approved.ValueKind == JsonValueKind.Object,
                OpenPrs: x.TryGetProperty("openPrs", out var prs) && prs.ValueKind == JsonValueKind.Array ? prs.GetArrayLength() : 0,
                Merge: text(x, "merge"),
                Unblocks: x.TryGetProperty("unblocks", out var unblocks) && unblocks.ValueKind == JsonValueKind.Number ? unblocks.GetInt32() : 0,
                Checks: text(x, "checks"),
                OpenPrNumbers: x.TryGetProperty("openPrs", out var numbers) && numbers.ValueKind == JsonValueKind.Array
                    ? numbers.EnumerateArray().Select(n => n.GetInt32()).ToList()
                    : null,
                ClaimedBy: text(x, "claimedBy"),
                Ref: text(x, "ref"),
                Title: text(x, "title"),
                ProvenAt: text(x, "provenAt"),
                ProofCommit: x.TryGetProperty("proof", out var proof) && proof.ValueKind == JsonValueKind.Object ? text(proof, "commit") : null,
                ExpeditedBy: x.TryGetProperty("expedited", out var expedited) && expedited.ValueKind == JsonValueKind.Object ? text(expedited, "by") : null,
                Cloud: x.TryGetProperty("cloud", out var cloud) && cloud.ValueKind == JsonValueKind.Object,
                Skills: nodeSkills(x),
                ForPerson: x.TryGetProperty("forPerson", out var forPerson) && forPerson.ValueKind == JsonValueKind.True,
                LocalGates: x.TryGetProperty("localGates", out var localGates) && localGates.ValueKind == JsonValueKind.Array
                    ? localGates.Deserialize<List<Gates.LocalGateView>>(Json)
                    : null,
                Pack: x.TryGetProperty("pack", out var pack) && pack.ValueKind == JsonValueKind.Object ? pack.Deserialize<NuGet.LocalPackView>(Json) : null,
                Pin: x.TryGetProperty("pin", out var pin) && pin.ValueKind == JsonValueKind.Object ? pin.Deserialize<NuGet.ConsumePinView>(Json) : null,
                BumpDue: text(x, "bumpDue"),
                CiOff: x.TryGetProperty("ciOff", out var ciOff) && ciOff.ValueKind == JsonValueKind.Object ? ciOff.Deserialize<Repositories.CiOffView>(Json) : null,
                Reserved: x.TryGetProperty("launch", out var launch) && launch.ValueKind == JsonValueKind.Object
                          && text(launch, "reason") is LaunchReasons.Exclusive or LaunchReasons.Draining or LaunchReasons.MachineResource
                    ? text(launch, "detail")
                    : null,
                Package: x.TryGetProperty("pin", out var pinned) && pinned.ValueKind == JsonValueKind.Object ? text(pinned, "package")
                    : text(x, "ref") is { } reference && reference.IndexOf('/') is var slash and > 0 ? reference[(slash + 1)..] : null,
                Prs: x.TryGetProperty("prs", out var pullRequests) && pullRequests.ValueKind == JsonValueKind.Array
                    ? pullRequests.Deserialize<List<Stoat.Coordination.GitHub.PullRequestView>>(Json)
                    : null,
                DependsOn: x.TryGetProperty("dependsOn", out var dependsOn) && dependsOn.ValueKind == JsonValueKind.Array
                    ? dependsOn.EnumerateArray().Select(d => d.GetString()!).ToList()
                    : null,
                Unmet: x.TryGetProperty("unmet", out var unmet) && unmet.ValueKind == JsonValueKind.Array
                    ? unmet.EnumerateArray().Select(d => d.GetString()!).ToList()
                    : null,
                FixNodes: fixNodesOf(x),
                AgentQuestion: x.TryGetProperty("agentQuestion", out var agentQuestion) && agentQuestion.ValueKind == JsonValueKind.Object
                    ? agentQuestion.Deserialize<Plans.NodeQuestion>(Json)
                    : null,
                LastClaimAgent: text(x, "lastClaimAgent"),
                LastClaimSession: text(x, "lastClaimSession"),
                QuestionRoute: text(x, "questionRoute"),
                QuestionSource: text(x, "questionSource"),
                FixBudget: x.TryGetProperty("fixBudget", out var fixBudget) && fixBudget.ValueKind == JsonValueKind.Object
                    ? fixBudget.Deserialize<Claims.FixBudgetView>(Json)
                    : null,
                LastClaimAt: text(x, "lastClaimAt") is { } claimedAt && DateTimeOffset.TryParse(claimedAt, out var lastClaimAt) ? lastClaimAt : null,
                BrokeBase: x.TryGetProperty("brokeBase", out var brokeBase) && brokeBase.ValueKind == JsonValueKind.Object
                    ? brokeBase.Deserialize<Stoat.Coordination.GitHub.BrokeBaseView>(Json)
                    : null,
                BaseFix: x.TryGetProperty("baseFix", out var baseFix) && baseFix.ValueKind == JsonValueKind.Object
                    ? baseFix.Deserialize<Plans.BaseFixView>(Json)
                    : null,
                ObservedAt: text(x, "observedAt") is { } observed && DateTimeOffset.TryParse(observed, out var observedAt) ? observedAt : null,
                Steps: x.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array
                    ? steps.EnumerateArray()
                        .Select(s => new RunnerStep(s.GetProperty("id").GetString()!, text(s, "title"), text(s, "run"), text(s, "state") ?? "pending",
                            text(s, "cwd"), environment(s), Gates.Durations.Parse(text(s, "timeout"))))
                        .ToList()
                    : null))
            .ToList();

    /// <summary>A step's declared environment (stoat#154), as the status serializes it: an object of strings, or nothing.</summary>
    private static IReadOnlyDictionary<string, string>? environment(JsonElement step)
    {
        if (!step.TryGetProperty("env", out var env) || env.ValueKind != JsonValueKind.Object) return null;
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in env.EnumerateObject())
        {
            if (pair.Value.ValueKind == JsonValueKind.String) result[pair.Name] = pair.Value.GetString()!;
        }

        return result.Count > 0 ? result : null;
    }

    /// <summary>Each node's repository, from the plan's own definition (alias-resolved).</summary>
    private static IReadOnlyDictionary<string, string> repos(JsonElement detail)
    {
        var result = new Dictionary<string, string>();
        if (!detail.TryGetProperty("nodes", out var nodes)) return result;
        foreach (var node in nodes.EnumerateArray())
        {
            if (text(node, "repo") is { } repo) result[node.GetProperty("id").GetString()!] = repo;
        }

        return result;
    }

    private static string? text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string branchFor(string plan, string nodeId) => $"stoat/{plan}/{nodeId}";

    /// <summary>Done by the evidence, with a branch of this plan's naming, and not on the integration branch.</summary>
    private bool awaitsIntegration(string projectDir, string plan, string nodeId)
    {
        var branch = branchFor(plan, nodeId);
        return IntegrationBranch.BranchExists(projectDir, branch) && !IntegrationBranch.IsIntegrated(projectDir, branch, _integration!);
    }

    /// <summary>
    /// A re-armed gate's old worktree goes when it is clean and its branch already landed (stoat#124): left in place, the
    /// next attempt would verify the tree it already passed on rather than the branch as it is now. A worktree with work in
    /// it is kept, and said, because removing it would lose that work.
    /// </summary>
    private void retireLandedWorktree(string projectDir, string plan, string nodeId, string release)
    {
        var worktree = worktreeFor(projectDir, nodeId);
        var branch = branchFor(plan, nodeId);
        if (!Directory.Exists(worktree)) return;

        var dirty = gitOutput(worktree, "status --porcelain") is { Length: > 0 };
        var landed = git(projectDir, $"merge-base --is-ancestor {branch} {release}");
        if (dirty || !landed)
        {
            System.Console.WriteLine($"      keeping {worktree}: {(dirty ? "it has uncommitted changes" : $"{branch} has not landed on '{GateProofs.Named(release)}'")} — the next attempt starts there");
            return;
        }

        if (git(projectDir, $"worktree remove \"{worktree}\"")) git(projectDir, $"branch -D {branch}");
    }

    /// <summary>
    /// The branch this checkout's gates release from with no integration branch (stoat#228): the repository's branch in the plan's
    /// <c>repos:</c> (its freshest copy, <see cref="IntegrationBranch.Freshest"/>, stoat#255), else <c>--base</c>, else the remote default branch. Fetched first, so
    /// "behind" counts what the remote has. Null when none can be told; nothing is measured then.
    /// </summary>
    private string? releaseBranch(string projectDir, RunPlanInput input, RunnerConfig config)
    {
        var errors = new List<string>();
        if (repoBranch(config) is { } named) return IntegrationBranch.Freshest(projectDir, named);

        return IntegrationBranch.FreshBase(projectDir, input.BaseFlag, errors);
    }

    /// <summary>This checkout's repository's branch in the plan's <c>repos:</c>, or null.</summary>
    private string? repoBranch(RunnerConfig config)
        => config.ProjectRepository is { } repository && _repoBranches.TryGetValue(repository, out var named) ? named : null;

    /// <summary>
    /// The ref a node's worktree starts from (stoat#255, <see cref="WorktreeStart.For"/>): never this checkout's HEAD. Null, with
    /// the reason, when there is none. <paramref name="fetch"/> false names the same ref from what is already fetched.
    /// </summary>
    private string? startFor(string projectDir, RunPlanInput input, RunnerConfig config, RunnerNode node, List<string> errors, bool fetch = true)
        => WorktreeStart.For(projectDir, node.Kind, _integration, repoBranch(config), input.BaseFlag, errors, fetch);

    /// <summary>A re-claimed node's existing worktree (stoat#255): moved up to its base when it has nothing of its own, else said.</summary>
    private static void refreshWorktree(string nodeId, string worktree, string start)
    {
        var refresh = WorktreeStart.Refresh(worktree, start);
        System.Console.WriteLine(refresh.Outcome switch
        {
            WorktreeRefreshOutcome.FastForwarded or WorktreeRefreshOutcome.Current => $"      reusing '{nodeId}''s worktree: {refresh.Detail}",
            _ => $"  ⚠ reusing '{nodeId}''s worktree: {refresh.Detail} — the next attempt starts there"
        });
    }

    private static string worktreeFor(string projectDir, string nodeId)
        => Path.Combine(Path.GetDirectoryName(projectDir)!, $"{Path.GetFileName(projectDir)}-{nodeId}");

    /// <summary>
    /// A slice or gate derived done: say whether there is anything to merge, and start re-running its specs on
    /// the committed branch when <c>--verify-command</c> asks (stoat#87). Each verdict is said once, and
    /// said again only if it changes — an uncommitted tree an operator then commits becomes mergeable.
    /// </summary>
    private void judgeSlice(
        RunPlanInput input, string projectDir, RunnerConfig config, RunnerNode node, SliceInfo? info, List<RunningAgent> running,
        Dictionary<string, Process> verifying, Dictionary<string, BranchVerdict> branchSaid,
        Dictionary<string, bool> verified, HashSet<string> succeeded, HashSet<string> unmergeable, HashSet<string> elsewhere)
    {
        var worktree = worktreeFor(projectDir, node.Id);
        var branch = branchFor(input.PlanSlug, node.Id);
        var exists = Directory.Exists(worktree);

        // Beyond the base the worktree was cut from (stoat#255), never this checkout's HEAD: a gate cut from a fresh origin/main
        // is "ahead" of a stale HEAD by every commit main has, and "behind" it by nothing at all.
        var @base = startFor(projectDir, input, config, node, [], fetch: false) ?? _integration ?? "HEAD";
        var facts = new BranchFacts(
            AgentRunning: running.Any(x => x.NodeId == node.Id),
            Exists: exists,
            Dirty: exists && gitOutput(worktree, "status --porcelain") is { Length: > 0 },
            CommitsAhead: exists && int.TryParse(gitOutput(projectDir, $"rev-list --count {@base}..{branch}"), out var ahead) ? ahead : 0,
            ProvenAtTip: exists && node.ProvenAt is not null
                && SliceBranch.ProvenAtTip(gitOutput(projectDir, $"rev-parse --verify --quiet {branch}"), node.ProvenAt),
            Gate: node.Kind == "test-run-gate");

        var verdict = SliceBranch.Judge(facts);
        if (verdict == BranchVerdict.NotYet) return;

        // What proved it: a slice's bound specs, or a gate's run under its tag (stoat#97).
        var proofIsGreen = node.Kind == "test-run-gate" ? "its tagged run is green" : "its specs are green";
        var proofPlural = node.Kind == "test-run-gate" ? "its suite does" : "its specs do";

        if (verdict == BranchVerdict.Committed && input.VerifyCommandFlag is { } verify && !verified.ContainsKey(node.Id))
        {
            var log = Path.Combine(Path.GetDirectoryName(projectDir)!, $"stoat-verify-{node.Id}.log");
            var environment = AgentEnvironment.For(input.AgentEnvFlag, input.PlanSlug, node.Id, worktree);
            var process = startCommand(verify, worktree, environment, input.PlanSlug, node.Id, info?.Specs ?? [], log);
            if (process is not null)
            {
                verifying[node.Id] = process;
                System.Console.WriteLine($"  '{node.Id}' is green and its branch has committed work — re-running {(node.Kind == "test-run-gate" ? "its suite" : "its specs")} on the committed tree (log: {log})");
                return;
            }

            verified[node.Id] = false;
        }

        if (branchSaid.TryGetValue(node.Id, out var said) && said == verdict) return;
        branchSaid[node.Id] = verdict;

        switch (verdict)
        {
            case BranchVerdict.Committed when verified.TryGetValue(node.Id, out var passed) && !passed:
                unmergeable.Add(node.Id);
                System.Console.WriteLine($"  ✗ '{node.Id}' derived done, but {proofPlural} NOT pass on the committed branch {branch} — not mergeable. The green run was of code the branch does not carry.");
                break;

            case BranchVerdict.Committed when _integration is not null:
                // Land it (stoat#100): rebase and fast-forward, else a merge commit, else nothing.
                var landing = IntegrationBranch.Integrate(_integrationWorktree!, _integration, exists ? worktree : null, branch,
                    $"Integrate {node.Id} ({input.PlanSlug})");
                if (landing.Landed)
                {
                    unmergeable.Remove(node.Id);
                    succeeded.Add(node.Id);
                    System.Console.WriteLine($"✓ '{node.Id}' is done — {proofIsGreen}{(verified.ContainsKey(node.Id) ? " on the committed branch" : "")} — and landed on '{_integration}': {landing.Detail}.");
                }
                else
                {
                    unmergeable.Add(node.Id);
                    _unmergeableWhy[node.Id] = $"done, but did not land on '{_integration}': {landing.Detail}";
                    System.Console.WriteLine($"  ✗ '{node.Id}' is done, but did not land on '{_integration}': {landing.Detail}. Nothing downstream of it starts until it does — resolve it by hand in {_integrationWorktree}, then run again.");
                }

                break;

            case BranchVerdict.Committed:
                unmergeable.Remove(node.Id);
                succeeded.Add(node.Id);
                System.Console.WriteLine($"✓ '{node.Id}' is done — {proofIsGreen}{(verified.ContainsKey(node.Id) ? " on the committed branch" : "")}. Merge when ready:");
                System.Console.WriteLine($"    git -C {projectDir} merge {branch}");
                break;

            case BranchVerdict.NotThisRun:
                elsewhere.Add(node.Id);
                System.Console.WriteLine($"  ⚠ '{node.Id}' derived done from a run outside this one — no worktree of this run carries the work, so there is nothing to merge. Check where that run came from before trusting it.");
                break;

            case BranchVerdict.Uncommitted:
                unmergeable.Add(node.Id);
                System.Console.WriteLine($"  ⚠ '{node.Id}' derived done, but {worktree} has uncommitted changes — the green run may be of code the branch does not carry. Not mergeable until they are committed or discarded.");
                break;

            case BranchVerdict.Verified:
                // stoat#111: a verification gate that rightly changed nothing, proven on the branch as it stands. stoat#258: a gate
                // with nothing to land is done whether or not its evidence names a commit (a Bobcat run stamps none).
                unmergeable.Remove(node.Id);
                _unmergeableWhy.Remove(node.Id);
                succeeded.Add(node.Id);
                var movedOn = _integration is not null && node.ProvenAt is not null
                    && gitOutput(projectDir, $"rev-parse --verify --quiet {_integration}") is { Length: > 0 } integrationTip
                    && !SliceBranch.ProvenAtTip(integrationTip, node.ProvenAt);
                var where = node.ProvenAt is { } provenAt ? $"at {provenAt[..Math.Min(9, provenAt.Length)]}, the tip of {branch}" : $"on {branch}";
                System.Console.WriteLine($"✓ '{node.Id}' is done — {proofIsGreen} {where}, which carries nothing beyond {GateProofs.Named(@base)}: "
                    + (_integration is not null ? $"verified '{_integration}' as it stood, nothing to land" : "verified, nothing to merge")
                    + (movedOn ? $" ('{_integration}' has moved on since)." : "."));
                break;

            case BranchVerdict.NothingCommitted:
                unmergeable.Add(node.Id);
                System.Console.WriteLine($"  ⚠ '{node.Id}' derived done, but {branch} has no commits beyond '{GateProofs.Named(@base)}' — the green run was of code that never reached the branch. Nothing to merge.");
                break;
        }
    }

    /// <summary>
    /// The one place run-plan says where a launched process's Bobcat runs go (stoat#128): wherever they
    /// already went, plus Stoat's run receiver (<c>STOAT_RUN_RECEIVER_URL</c>, else 5527). 5525 is
    /// <c>bobcat ui</c>'s, and a gate must resolve whether or not anyone started it.
    /// </summary>
    private static void publishesToStoat(ProcessStartInfo start, string worktree)
        => MonitorTargets.Apply(start.Environment, RunReceiver.Resolve(Environment.GetEnvironmentVariable), worktree);

    /// <summary>
    /// Start an operator's command (<c>--agent-setup</c>, <c>--verify-command</c>) in a worktree:
    /// tokenized like <c>--agent-args</c>, placeholders filled per node, an argument that is exactly
    /// <c>{specs}</c> expanded to one argument per spec identity, and the run tagged for the node so
    /// any Bobcat run it makes is this node's evidence.
    /// </summary>
    private static Process? startCommand(string command, string worktree, IReadOnlyDictionary<string, string> environment,
        string plan, string nodeId, IReadOnlyList<string> specs, string logPath)
    {
        var tokens = ShellWords.Split(command, [])
            .SelectMany(x => x == "{specs}" ? specs : [AgentEnvironment.Fill(x, plan, nodeId, worktree)])
            .ToList();
        if (tokens.Count == 0) return null;

        var start = new ProcessStartInfo(tokens[0])
        {
            WorkingDirectory = worktree,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in tokens.Skip(1)) start.ArgumentList.Add(argument);
        foreach (var (key, value) in environment) start.Environment[key] = value;
        start.Environment[RunTag.Variable] = RunTag.For(plan, nodeId);
        publishesToStoat(start, worktree);

        // Never the runner's own session: a run it makes is the node's, not whoever launched run-plan.
        start.Environment.Remove("CLAUDE_CODE_SESSION_ID");

        try
        {
            var process = Process.Start(start);
            if (process is not null) pipe(process, logPath, reportsResult: false);
            return process;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            System.Console.Error.WriteLine($"  could not start '{tokens[0]}': {e.Message}");
            return null;
        }
    }

    private static async Task<int> runCommand(string command, string worktree, IReadOnlyDictionary<string, string> environment,
        string plan, string nodeId, IReadOnlyList<string> specs, string logPath)
    {
        using var process = startCommand(command, worktree, environment, plan, nodeId, specs, logPath);
        if (process is null) return -1;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static string? gitOutput(string directory, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("git")
            {
                WorkingDirectory = directory,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null) return null;
            // The redirected streams are the caller's to dispose (see IntegrationBranch.git).
            using var stdout = process.StandardOutput;
            using var stderr = process.StandardError;
            var output = stdout.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static async Task<JsonElement?> fetchJson(HttpClient http, string path)
    {
        try
        {
            using var response = await http.GetAsync(path);
            if (!response.IsSuccessStatusCode) return null;
            return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static async Task release(HttpClient http, RunPlanInput input, string nodeId)
    {
        try
        {
            using var _ = await http.PostAsync(
                $"api/plans/{input.PlanSlug}/nodes/{nodeId}/release",
                new StringContent(JsonSerializer.Serialize(new { agent = input.AgentFlag }, Json), Encoding.UTF8, "application/json"));
        }
        catch (HttpRequestException)
        {
            // The lease expires on its own; a failed release is not worth failing the run over.
        }
    }

    private static bool git(string directory, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardError = true,
        });
        process!.WaitForExit();
        if (process.ExitCode == 0) return true;

        using var stderr = process.StandardError;
        System.Console.Error.WriteLine($"  git {arguments} failed: {stderr.ReadToEnd().Trim()}");
        return false;
    }

    /// <summary>Agent output goes to a per-agent log, never interleaved on the runner's console.</summary>
    /// <summary>
    /// Write the agent's output to its log as it arrives. With <paramref name="reportsResult"/> (stoat#115) its
    /// standard output is the JSON result instead, kept back and parsed once the stream closes, and the log gets
    /// the final message as text, so it reads as it always did; output that will not parse goes in as printed.
    /// </summary>
    internal static Task<AgentReport?> pipe(Process process, string logPath, bool reportsResult, Action<string>? onLine = null)
    {
        var log = new StreamWriter(logPath, append: true) { AutoFlush = true };
        var gate = new Lock();
        var printed = new StringBuilder();
        var open = 2;
        var done = new TaskCompletionSource<AgentReport?>(TaskCreationOptions.RunContinuationsAsynchronously);

        void closed()
        {
            AgentReport? report = null;
            lock (gate)
            {
                if (--open > 0) return;
                if (reportsResult)
                {
                    report = AgentFinalMessage.Parse(printed.ToString());
                    if (report is null) log.Write(printed.ToString());
                    else
                    {
                        if (report.Result is { } said) log.WriteLine(said);
                        log.WriteLine($"— {(AgentFinalMessage.Summary(report) is { Length: > 0 } summary ? summary : "finished")}, session {report.Session}");
                    }
                }

                log.Dispose();
            }

            done.TrySetResult(report);
        }

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) { closed(); return; }
            onLine?.Invoke(e.Data);
            lock (gate)
            {
                if (reportsResult) printed.AppendLine(e.Data);
                else log.WriteLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) { closed(); return; }
            onLine?.Invoke(e.Data);
            lock (gate) log.WriteLine(e.Data);
        };
        process.EnableRaisingEvents = true;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return done.Task;
    }
}
