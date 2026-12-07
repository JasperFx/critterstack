using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using CritterStack.Coordination.Repositories;
using Wolverine;

namespace CritterStack.Coordination;

/// <summary>
/// The repository knowledge base over MCP — the first formal agent-memory surface: facts a
/// repository accretes across plans (packages published/consumed, CI workflows, repo-level
/// dependencies, markdown notes), asserted once with provenance and shared by every plan.
/// Reads come from the snapshot; every assertion is a command through Wolverine to
/// <see cref="RepositoryHandler"/>, exactly as the plan tools work.
/// </summary>
[McpServerToolType]
public class RepositoryTools
{
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    // ------------------------------------------------------------------------------------------
    // Reads
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "list_repositories")]
    [Description(
        "Every repository critterstack knows: slug (owner/name), what it publishes and consumes, its " +
        "CI workflows, repo-level dependencies, and how many notes it carries. The cross-plan " +
        "knowledge base — check here before asking GitHub what a repo is.")]
    public static async Task<string> ListRepositories(
        IRepositoryReader repositories, CancellationToken cancellationToken = default)
    {
        return toJson((await repositories.LoadAsync(cancellationToken)).All().Select(summarize).ToArray());
    }

    [McpServerTool(Name = "get_repository")]
    [Description(
        "One repository in full: description, default branch, packages published/consumed, CI " +
        "workflows, dependencies with their reasons, and every markdown note with who wrote " +
        "it and when — the accumulated memory about this repository.")]
    public static async Task<string> GetRepository(
        IRepositoryReader repositories,
        [Description("Repository slug, owner/name.")] string slug,
        CancellationToken cancellationToken = default)
    {
        var repo = (await repositories.LoadAsync(cancellationToken)).Find(slug);
        return repo is null
            ? error($"no repository '{slug}' — register it with register_repository first; list_repositories shows what exists")
            : toJson(detail(repo));
    }

    // ------------------------------------------------------------------------------------------
    // Assertions — commands through the handler, like every mutating surface
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "register_repository")]
    [Description(
        "Register a repository in the knowledge base. Slug is owner/name — the same shape " +
        "issue refs use. Then declare_repository_package / declare_repository_ci / " +
        "declare_repository_dependency / add_repository_note as you learn things about it.")]
    public static async Task<string> RegisterRepository(
        IMessageBus bus,
        [Description("Repository slug, owner/name.")] string slug,
        [Description("Your agent identity — recorded on every assertion you make.")] string agent,
        [Description("What this repository is, one line.")] string? description = null,
        [Description("Where it lives; defaults to github.com.")] string? host = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new Repositories.RegisterRepository(slug, host, description, agent), cancellationToken));
    }

    [McpServerTool(Name = "describe_repository")]
    [Description("Change a repository's description or default branch. Omitted values keep their current value.")]
    public static async Task<string> DescribeRepository(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("Your agent identity.")] string agent,
        string? description = null,
        string? defaultBranch = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new Repositories.DescribeRepository(slug, description, defaultBranch, agent), cancellationToken));
    }

    [McpServerTool(Name = "declare_repository_package")]
    [Description(
        "Assert that a repository publishes or consumes a NuGet package — the cross-repo " +
        "edge planning runs on. Re-declaring a known fact is a no-op.")]
    public static async Task<string> DeclareRepositoryPackage(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("NuGet package id.")] string packageId,
        [Description("'publishes' or 'consumes'.")] string role,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new DeclareRepositoryPackage(slug, packageId, role, agent), cancellationToken));
    }

    [McpServerTool(Name = "retract_repository_package")]
    [Description("Retract a package declaration — removes it from publishes and consumes both.")]
    public static async Task<string> RetractRepositoryPackage(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("NuGet package id.")] string packageId,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new RetractRepositoryPackage(slug, packageId, agent), cancellationToken));
    }

    [McpServerTool(Name = "declare_repository_ci")]
    [Description(
        "Assert a CI workflow (check name) that gates this repository — the expected-check " +
        "list PR status will be read against.")]
    public static async Task<string> DeclareRepositoryCi(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("Workflow / check name as GitHub reports it.")] string workflow,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new DeclareRepositoryCi(slug, workflow, agent), cancellationToken));
    }

    [McpServerTool(Name = "declare_repository_merge_method")]
    [Description(
        "How critterstack merges this repository's pull requests when an agent asks it to merge one once green (request_merge): " +
        "'merge' (a merge commit, the default, keeping the PR's commits and authors), 'squash' or 'rebase', as `gh pr merge` takes them. " +
        "Declare what the repository allows.")]
    public static async Task<string> DeclareRepositoryMergeMethod(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("merge | squash | rebase")] string method,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new DeclareRepositoryMergeMethod(slug, method, agent), cancellationToken));
    }

    [McpServerTool(Name = "declare_repository_gate")]
    [Description(
        "Assert a repository-specific GATE — a build target an agent runs before committing or " +
        "pushing, like CritterWatch's './build.sh CommitGate', with what it is made of. Not a test " +
        "run and not a CI workflow: it is local, repo-specific, and critterstack never runs it. An agent " +
        "working a node reports running one through report_node_step's gate field, which is how " +
        "the agent view shows what is and is not complete. With a role, it is run on a node's work: a " +
        "commit gate through `critterstack gate run`, proved on the commit it ran on. Only a person lets a gate " +
        "stand in for CI, and changing its command takes that back. Re-declaring a gate by name replaces it.")]
    public static async Task<string> DeclareRepositoryGate(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("Gate name, e.g. CommitGate.")] string name,
        [Description("The exact command an agent runs, e.g. './build.sh CommitGate'.")] string command,
        [Description("Your agent identity.")] string agent,
        [Description("What the gate is made of.")] string[]? composes = null,
        string? description = null,
        [Description("What it is for: 'commit' (a worker runs it on its final commit) or 'push' (it runs before work reaches the default branch). Leave out for a gate that is only on the record.")] string? role = null,
        [Description("Where it may run: 'worktree' (the default) or 'primary', for a gate that can't run from a worktree, such as one that resets docker.")] string? checkout = null,
        [Description("How long it may run, such as 90m. Past it the gate is killed and fails.")] string? timeout = null,
        [Description("How to run only the part of this gate a change needs, markdown: which suite or project covers which area, e.g. \"src/Http → dotnet test src/Http/Wolverine.Http.Tests\". Workers are shown it with the gate when the repository's CI is off, so a one-file fix never runs a suite that takes hours.")] string? scope = null,
        CancellationToken cancellationToken = default)
    {
        var limit = Gates.Durations.Parse(timeout);
        if (timeout is { Length: > 0 } && limit is null) return error($"timeout '{timeout}' is not a duration: 90m, 1h30m or 01:30:00");

        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new DeclareRepositoryGate(slug, name, command, composes, description, agent, role, checkout, limit, scope), cancellationToken));
    }

    [McpServerTool(Name = "declare_repository_pack")]
    [Description(
        "Record how this repository packs its NuGet packages to a local folder feed, so the next pack of a " +
        "publish node is one command. The command must carry {version} and {feed}, filled with the " +
        "-local.N version and the feed folder, e.g. './build.sh Pack --version {version} --feed {feed}' or " +
        "'dotnet pack -c Release -p:Version={version} -o {feed}'. Prefer the repository's own script over a bare dotnet pack. " +
        "Re-declaring replaces it; no person's OK is needed.")]
    public static async Task<string> DeclareRepositoryPack(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("The pack command with {version} and {feed} in it.")] string command,
        [Description("Your agent identity.")] string agent,
        [Description("Where it runs, relative to the checkout's root; leave out for the root.")] string? cwd = null,
        [Description("The packages it produces, when it is not everything the repository publishes.")] string[]? packages = null,
        [Description("How long a pack may run, such as 30m.")] string? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var limit = Gates.Durations.Parse(timeout);
        if (timeout is { Length: > 0 } && limit is null) return error($"timeout '{timeout}' is not a duration: 30m, 1h30m or 01:30:00");

        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new DeclareRepositoryPack(slug, command, cwd, packages, agent, limit), cancellationToken));
    }

    [McpServerTool(Name = "retract_repository_gate")]
    [Description("Retract a repository gate that no longer exists.")]
    public static async Task<string> RetractRepositoryGate(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("Gate name.")] string name,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new RetractRepositoryGate(slug, name, agent), cancellationToken));
    }

    [McpServerTool(Name = "retract_repository_ci")]
    [Description("Retract a CI workflow declaration.")]
    public static async Task<string> RetractRepositoryCi(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("Workflow / check name.")] string workflow,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new RetractRepositoryCi(slug, workflow, agent), cancellationToken));
    }

    [McpServerTool(Name = "declare_repository_dependency")]
    [Description(
        "Assert that one repository depends on another (both owner/name) — coarse planning " +
        "context, independent of any one package edge. Say why in reason.")]
    public static async Task<string> DeclareRepositoryDependency(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("The repository it depends on, owner/name.")] string dependsOn,
        [Description("Your agent identity.")] string agent,
        [Description("Why — 'consumes its store abstractions', say.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new DeclareRepositoryDependency(slug, dependsOn, reason, agent), cancellationToken));
    }

    [McpServerTool(Name = "retract_repository_dependency")]
    [Description("Retract a repository dependency.")]
    public static async Task<string> RetractRepositoryDependency(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("The dependency to retract, owner/name.")] string dependsOn,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new RetractRepositoryDependency(slug, dependsOn, agent), cancellationToken));
    }

    [McpServerTool(Name = "add_repository_note")]
    [Description(
        "Attach a markdown note to a repository — a memory: a gotcha, a convention, a decision " +
        "that future sessions should know. Append-only, recorded with who and when.")]
    public static async Task<string> AddRepositoryNote(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("The note, as markdown.")] string markdown,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new AddRepositoryNote(slug, markdown, agent), cancellationToken));
    }

    [McpServerTool(Name = "archive_repository")]
    [Description("Remove a repository from the active set. The stream — and every note — stays.")]
    public static async Task<string> ArchiveRepository(
        IMessageBus bus,
        [Description("Repository slug.")] string slug,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<RepositoryCommandResult>(
            new ArchiveRepository(slug, agent), cancellationToken));
    }

    // ------------------------------------------------------------------------------------------

    private static object summarize(RepositoryRecord r) => new
    {
        r.Slug,
        r.Host,
        r.Description,
        r.Publishes,
        r.Consumes,
        ciWorkflows = r.CiWorkflows,
        dependsOn = r.DependsOn.Keys.OrderBy(x => x).ToArray(),
        notes = r.Notes.Count,
        r.UpdatedAt
    };

    private static object detail(RepositoryRecord r) => new
    {
        r.Slug,
        r.Host,
        r.Description,
        r.DefaultBranch,
        r.Publishes,
        r.Consumes,
        ciWorkflows = r.CiWorkflows,
        dependsOn = r.DependsOn.OrderBy(x => x.Key).Select(x => new { Repository = x.Key, x.Value }).ToArray(),
        // The gates an agent names in declare_node_steps. Missing here, no MCP read showed
        // them, not even declare_repository_gate's own answer; only the REST view did.
        r.Gates,
        r.Notes,
        r.CreatedAt,
        r.UpdatedAt,
        r.LastChangedBy
    };

    /// <summary>A repository command's answer: the record as it now is, or the refusal.</summary>
    private static string relay(RepositoryCommandResult result)
        => result.Succeeded
            ? toJson(new { changed = result.EventsAppended > 0, eventsRecorded = result.EventsAppended, repository = detail(result.Repository!) })
            : toJson(new { error = result.NotFound ? "no such repository" : "refused", errors = result.Errors });

    private static string error(string message) => toJson(new { error = message });
}
