using System.Text.RegularExpressions;
using Stoat.Coordination.Gates;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization.EventEmitters;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Stoat.Coordination;

/// <summary>
/// Everything wrong with the document, gathered in one pass — the same philosophy as Bobcat's
/// assertion failures. Document is null unless Errors is empty.
/// </summary>
public record PlanParseResult(PlanDocument? Document, IReadOnlyList<string> Errors)
{
    public bool Succeeded => Document is not null;

    /// <summary>What the document says that is probably not what its author meant, and parses anyway: a
    /// one-line <c>brief:</c> cut short at a <c> #</c> YAML comment. Never a refusal.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// One node as it arrives on any wire — a YAML document, a REST body, an MCP tool call — before
/// validation. Wire vocabulary throughout (kind "issue", bump "minor"), resolved into a typed
/// <see cref="PlanNode"/> by <see cref="PlanParser.BuildNode"/>, which is the one place the
/// per-kind rules live.
/// </summary>
public sealed class NodeSpec
{
    public string? Id { get; set; }
    public string? Kind { get; set; }
    public string? Title { get; set; }
    public string? Repo { get; set; }
    public int? Issue { get; set; }
    public int? Pr { get; set; }
    public string? Merge { get; set; }
    public string? Package { get; set; }
    public string? Feed { get; set; }
    public string? Bump { get; set; }
    public string? Version { get; set; }
    public string? Manifest { get; set; }

    /// <summary>A local publish node's real publish: the node id it rehearses.</summary>
    public string? Rehearses { get; set; }

    /// <summary>A consume node's own branch to read the pin from, over the one its repo declares.</summary>
    public string? Branch { get; set; }

    /// <summary>A consume node whose pin another node of the plan moves, e.g. a release PR.</summary>
    public string? BumpedBy { get; set; }

    public string? Slice { get; set; }
    public string? Pattern { get; set; }
    public string? Domain { get; set; }
    public List<string>? Specs { get; set; }

    /// <summary>A test-run gate's declared steps.</summary>
    public List<GateStepSpec>? Steps { get; set; }

    /// <summary>The author's instructions for the node, markdown, any kind.</summary>
    public string? Brief { get; set; }

    /// <summary>When a done test-run gate is checked again: <c>on-branch-change</c>, or nothing.</summary>
    public string? Reverify { get; set; }

    /// <summary>The plan's declared resources this node holds while it runs, e.g. <c>[postgres]</c>.</summary>
    public List<string>? Uses { get; set; }

    /// <summary>Where the node's agent runs: <c>cloud</c>, or nothing.</summary>
    public string? Agent { get; set; }

    /// <summary>The model this node's worker asks for, over the run's and the plan's.</summary>
    public string? Model { get; set; }

    /// <summary>The skills this node's work uses, over the plan's.</summary>
    public List<string>? Skills { get; set; }

    /// <summary><c>person</c> keeps the node for a person: no agent claims it.</summary>
    public string? Assignee { get; set; }

    /// <summary><c>machine</c> when the node must run alone on the machine.</summary>
    public string? Exclusive { get; set; }

    public List<string>? DependsOn { get; set; }
}

/// <summary>One declared resource on the wire: <c>postgres: { capacity: 1 }</c>, or <c>docker-fleet: { capacity: 1, scope: machine }</c>
/// for one held across every plan and repository on the machine.</summary>
public sealed class ResourceSpec
{
    public int? Capacity { get; set; }

    /// <summary><c>machine</c> for a resource every plan on this machine shares; left out for the plan's own.</summary>
    public string? Scope { get; set; }
}

/// <summary>One gate step on the wire.</summary>
public sealed class GateStepSpec
{
    public string? Id { get; set; }
    public string? Title { get; set; }
    public string? Run { get; set; }

    /// <summary>Where the command runs, relative to the repository root.</summary>
    public string? Cwd { get; set; }

    /// <summary>Environment the command gets. Never <c>BOBCAT_RUN_TAG</c>, which Stoat stamps itself.</summary>
    public Dictionary<string, string?>? Env { get; set; }

    /// <summary>How long the command may run: <c>20m</c>, <c>90s</c>, <c>1h30m</c> or <c>00:20:00</c>.</summary>
    public string? Timeout { get; set; }
}

/// <summary>
/// Parses and validates plan documents (docs/agent-coordination-design.md). Strict on
/// purpose: unknown keys, duplicate keys, unknown kinds, dangling or cyclic dependencies are
/// all errors — these documents are hand- or agent-authored, and a silently ignored typo in
/// `depends_on` is a dependency edge that never existed.
///
/// <para>
/// The validation pieces are public because the same rules govern every way a plan changes:
/// a YAML import and an <c>add_plan_node</c> tool call both go through <see cref="BuildNode"/>,
/// <see cref="ValidateEdges"/> and <see cref="SortByDependencies"/> — see
/// <c>Coordination/Plans/PlanHandler</c>. One vocabulary, one rule set.
/// </para>
/// </summary>
public static partial class PlanParser
{
    public static PlanParseResult Parse(string yaml)
    {
        PlanDto dto;
        try
        {
            dto = deserializer.Deserialize<PlanDto>(yaml);
        }
        catch (YamlException e)
        {
            // Unmatched/duplicate keys and malformed YAML land here. The innermost message
            // names the offending key; the outer one carries the document position.
            var detail = e.InnerException?.Message ?? e.Message;

            // YamlDotNet phrases an unmatched key as "Property 'x' not found on type '<DTO>'"
            // — reshape it so the wire never names an internal type.
            var unknownKey = UnknownKeyRegex().Match(detail);
            if (unknownKey.Success) detail = $"unknown key '{unknownKey.Groups[1].Value}'";

            return new PlanParseResult(null, [$"invalid plan document at {e.Start}{YamlTraps.NodeAt(yaml, (int)e.Start.Line)}: {detail}{YamlTraps.HintAt(yaml, (int)e.Start.Line)}"]);
        }

        if (dto is null) return new PlanParseResult(null, ["the document is empty"]);

        var errors = new List<string>();

        if (dto.Schema is null) errors.Add("'schema' is required (the only version is 1)");
        else if (dto.Schema != 1) errors.Add($"unknown schema version {dto.Schema} (the only version is 1)");

        var (repos, repoBranches) = ReposFrom(dto.Repos, errors);
        ValidateHeader(dto.Plan, dto.Anchor, repos, errors);
        ValidateBranch(dto.Branch, errors);
        var resources = ResourcesFrom(dto.Resources, errors);
        var machineResources = MachineScopedFrom(dto.Resources, errors);
        ValidateModel(dto.Model, "the plan's model", errors);
        var skills = SkillsFrom(dto.Skills, errors);
        if (dto.Color is not null && !PlanColors.IsValid(dto.Color)) errors.Add($"color '{dto.Color}' must look like #rrggbb");

        if (dto.Nodes is not { Count: > 0 })
        {
            errors.Add("a plan needs at least one node");
            return new PlanParseResult(null, errors);
        }

        var nodes = new List<PlanNode>();
        var seenIds = new HashSet<string>();
        foreach (var raw in dto.Nodes)
        {
            var node = BuildNode(raw, repos, errors);
            if (node is null) continue;

            if (!seenIds.Add(node.Id)) errors.Add($"node id '{node.Id}' is declared more than once");
            nodes.Add(node);
        }

        ValidateEdges(nodes, errors);
        foreach (var node in nodes) ValidateUses(node, resources, errors);

        if (errors.Count > 0) return new PlanParseResult(null, errors);

        var ordered = SortByDependencies(nodes, errors);
        if (errors.Count > 0) return new PlanParseResult(null, errors);

        var document = new PlanDocument
        {
            Schema = dto.Schema!.Value,
            Plan = dto.Plan!,
            Title = string.IsNullOrWhiteSpace(dto.Title) ? dto.Plan! : dto.Title!,
            Anchor = dto.Anchor,
            Repos = repos,
            RepoBranches = repoBranches,
            Color = dto.Color ?? PlanColors.Fallback(dto.Plan!),
            DeclaredColor = dto.Color,
            Branch = string.IsNullOrWhiteSpace(dto.Branch) ? null : dto.Branch,
            Resources = resources,
            MachineResources = machineResources,
            Model = blankToNull(dto.Model)?.Trim(),
            Skills = skills,
            Nodes = nodes,
            MergeUnstated = dto.Nodes
                .Where(raw => raw.Merge is null && raw.Id is not null)
                .Select(raw => raw.Id!)
                .Where(id => nodes.Any(n => n.Id == id && n.Merge is not null))
                .ToHashSet(StringComparer.Ordinal),
            InDependencyOrder = ordered
        };

        return new PlanParseResult(document, []) { Warnings = YamlTraps.BriefsCutByComments(yaml) };
    }

    /// <summary>
    /// One node as a plan document writes it (YAML, the same keys: <c>depends_on</c>, <c>bumped_by</c>, …), for
    /// <c>critterstack plan add-node</c> and <c>change-node</c>. Null with the reason when it does not read; the node's
    /// own rules are the server's to apply.
    /// </summary>
    public static NodeSpec? ParseNodeSpec(string text, List<string> errors)
    {
        try
        {
            var spec = deserializer.Deserialize<NodeSpec>(text);
            if (spec is null) errors.Add("the node is empty");
            return spec;
        }
        catch (YamlException e)
        {
            var detail = e.InnerException?.Message ?? e.Message;
            var unknownKey = UnknownKeyRegex().Match(detail);
            if (unknownKey.Success) detail = $"unknown key '{unknownKey.Groups[1].Value}'";
            errors.Add($"the node does not read at {e.Start}: {detail}{YamlTraps.HintAt(text, (int)e.Start.Line)}");
            return null;
        }
    }

    /// <summary>
    /// A plan's declared resources and their capacities: each name a lower-case slug, each capacity at least
    /// one, one when not said. What two parallel nodes must not both hold beyond capacity — a database they both reset.
    /// </summary>
    public static IReadOnlyDictionary<string, int> ResourcesFrom(IReadOnlyDictionary<string, ResourceSpec?>? declared, List<string> errors)
    {
        var resources = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, spec) in declared ?? new Dictionary<string, ResourceSpec?>())
        {
            if (!SlugRegex().IsMatch(name)) errors.Add($"resource '{name}' must be lower-case kebab");
            var capacity = spec?.Capacity ?? 1;
            if (capacity < 1) errors.Add($"resource '{name}': capacity must be at least 1");
            resources[name] = capacity;
        }

        return resources;
    }

    /// <summary>
    /// The declared resources the whole machine shares: <c>scope: machine</c>, and <see cref="Claims.MachineResources.Heavy"/>
    /// always. Any other scope is an error rather than a plan resource by default: a typo would quietly give back the overload it exists to stop.
    /// </summary>
    public static IReadOnlySet<string> MachineScopedFrom(IReadOnlyDictionary<string, ResourceSpec?>? declared, List<string> errors)
    {
        var machine = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (name, spec) in declared ?? new Dictionary<string, ResourceSpec?>())
        {
            switch (spec?.Scope)
            {
                case null or "plan":
                    if (name == Claims.MachineResources.Heavy) machine.Add(name);
                    break;
                case Claims.MachineResources.MachineScope:
                    machine.Add(name);
                    break;
                default:
                    errors.Add($"resource '{name}': scope '{spec.Scope}' is not one of: plan, machine");
                    break;
            }
        }

        return machine;
    }

    /// <summary>
    /// The plan's repositories: each alias either the plain <c>org/name</c> string or
    /// <c>{ repo: org/name, branch: net11 }</c>, where <c>branch</c> is the one a consume node's pin is read
    /// from instead of the remote's default branch. Two maps come back because everything else keys on the
    /// alias → repo one: the branches are keyed by the resolved repo, so a node naming the repo literally
    /// reads from the same branch as one naming the alias. Every wrong shape is an error here, never a
    /// silently ignored key.
    /// </summary>
    public static (Dictionary<string, string> Repos, Dictionary<string, string> Branches) ReposFrom(
        IReadOnlyDictionary<string, object>? declared, List<string> errors)
    {
        var repos = new Dictionary<string, string>();
        var branches = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (alias, value) in declared ?? new Dictionary<string, object>())
        {
            switch (value)
            {
                case string repo:
                    repos[alias] = repo;
                    break;

                case System.Collections.IDictionary mapping:
                    string? named = null, branch = null;
                    foreach (System.Collections.DictionaryEntry entry in mapping)
                    {
                        var key = entry.Key?.ToString();
                        var text = entry.Value as string;
                        switch (key)
                        {
                            case "repo" when text is not null: named = text; break;
                            case "branch" when text is not null: branch = text; break;
                            case "repo" or "branch": errors.Add($"repo alias '{alias}': '{key}' must be a string"); break;
                            default: errors.Add($"repo alias '{alias}': unknown key '{key}' (repo, branch)"); break;
                        }
                    }

                    if (named is null)
                    {
                        errors.Add($"repo alias '{alias}' needs a 'repo' (org/name)");
                        break;
                    }

                    repos[alias] = named;
                    if (branch is null) break;

                    if (!IsGitBranchName(branch)) errors.Add($"repo alias '{alias}': branch '{branch}' is not a name git takes");
                    else if (branches.TryGetValue(named, out var other) && other != branch)
                        errors.Add($"repo alias '{alias}': '{named}' is already declared with branch '{other}'");
                    else branches[named] = branch;
                    break;

                default:
                    errors.Add($"repo alias '{alias}' must be 'org/name' or {{ repo: org/name, branch: … }}");
                    break;
            }
        }

        return (repos, branches);
    }

    /// <summary>
    /// Branches named on the wire by alias or by <c>org/name</c> (REST and MCP), resolved to the
    /// repo-keyed map the document carries. An alias the plan does not declare is an error, as it is on a node.
    /// </summary>
    public static Dictionary<string, string> ResolveRepoBranches(
        IReadOnlyDictionary<string, string>? branches, IReadOnlyDictionary<string, string> repos, List<string> errors)
    {
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, branch) in branches ?? new Dictionary<string, string>())
        {
            var repo = key.Contains('/') ? key : repos.GetValueOrDefault(key);
            if (repo is null) { errors.Add($"repo branch '{key}': alias is not declared under 'repos'"); continue; }
            if (!IsGitBranchName(branch)) { errors.Add($"repo '{key}': branch '{branch}' is not a name git takes"); continue; }
            if (resolved.TryGetValue(repo, out var other) && other != branch)
            {
                errors.Add($"repo '{key}': '{repo}' is already declared with branch '{other}'");
                continue;
            }

            resolved[repo] = branch;
        }

        return resolved;
    }

    /// <summary>A node uses only resources the plan declares: a typo is a lease nobody would ever contend for. <see cref="Claims.MachineResources.Heavy"/>
    /// needs no declaration: it is the machine's own, one at a time unless a plan declares another capacity.</summary>
    public static void ValidateUses(PlanNode node, IReadOnlyDictionary<string, int> resources, List<string> errors)
    {
        foreach (var used in node.Uses.Where(x => !resources.ContainsKey(x) && x != Claims.MachineResources.Heavy))
            errors.Add($"node '{node.Id}' uses '{used}', which the plan does not declare under 'resources'");
    }

    /// <summary>The plan-level rules: slug shape, anchor shape, repo alias shapes.</summary>
    /// <summary>
    /// An integration branch has to be a name git takes, and never a default branch: finished
    /// work is gathered on it before a person's PR, and landing it on main is the one thing that must not happen.
    /// </summary>
    public static void ValidateBranch(string? branch, List<string> errors)
    {
        if (string.IsNullOrEmpty(branch)) return;

        if (!IsGitBranchName(branch))
        {
            errors.Add($"branch '{branch}' is not a name git takes");
        }
        else if (branch is "main" or "master" or "HEAD" or "trunk" or "develop")
        {
            errors.Add($"branch '{branch}' is a default branch — a plan's finished work is gathered on its own branch, never on a default one; name a branch the PR is opened from");
        }
    }

    /// <summary>
    /// A name git takes for a branch: what a pin is read from needs only this, not the
    /// integration branch's refusal of a default branch, because reading <c>main</c> by name is harmless.
    /// </summary>
    /// <summary>A model name as an agent tool takes it: one word, no spaces. Not checked against a list: the names
    /// move faster than Stoat does, and the tool is the one that knows (<c>claude-sonnet-5-5</c>, <c>opus</c>,
    /// <c>claude-opus-5-5[1m]</c>, a provider's <c>us.anthropic.…</c> id).</summary>
    public static void ValidateModel(string? model, string where, List<string> errors)
    {
        if (model is null) return;
        if (string.IsNullOrWhiteSpace(model)) { errors.Add($"{where}: 'model' is blank — leave it out for the default"); return; }
        if (!ModelRegex().IsMatch(model.Trim())) errors.Add($"{where}: model '{model}' is not one word");
    }

    /// <summary>A plan's lean-worker skills: names of directories under <c>~/.claude/skills</c>, so no path in them.</summary>
    public static IReadOnlyList<string> SkillsFrom(IEnumerable<string>? skills, List<string> errors)
    {
        var result = new List<string>();
        foreach (var raw in skills ?? [])
        {
            var skill = raw?.Trim() ?? "";
            if (!SkillRegex().IsMatch(skill)) { errors.Add($"skill '{raw}' is not a skill's name (letters, digits, '-', '_', '.')"); continue; }
            if (!result.Contains(skill, StringComparer.Ordinal)) result.Add(skill);
        }

        return result.Order(StringComparer.Ordinal).ToList();
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/@\[\]-]*$")]
    private static partial Regex ModelRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex SkillRegex();

    public static bool IsGitBranchName(string branch)
        => BranchRegex().IsMatch(branch) && !branch.Contains("..", StringComparison.Ordinal)
           && !branch.Contains("//", StringComparison.Ordinal) && !branch.EndsWith(".lock", StringComparison.Ordinal);

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._/-]*(?<![./])$")]
    private static partial Regex BranchRegex();

    public static void ValidateHeader(
        string? slug, string? anchor, IReadOnlyDictionary<string, string> repos, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(slug)) errors.Add("'plan' (the plan's slug) is required");
        else if (!SlugRegex().IsMatch(slug)) errors.Add($"plan slug '{slug}' must be lower-case kebab (a-z, 0-9, '-')");

        if (anchor is not null && !IssueRefRegex().IsMatch(anchor))
            errors.Add($"anchor '{anchor}' must look like org/repo#123");

        foreach (var (alias, repo) in repos)
        {
            if (!RepoRegex().IsMatch(repo))
                errors.Add($"repo alias '{alias}': '{repo}' must look like org/name");
        }
    }

    /// <summary>
    /// Validate and resolve one node: the per-kind rules (what each kind requires and, just as
    /// deliberately, what it refuses), alias resolution, defaults. Null when the node is too
    /// broken to build; every problem is appended to <paramref name="errors"/>.
    /// </summary>
    public static PlanNode? BuildNode(NodeSpec raw, IReadOnlyDictionary<string, string> repos, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(raw.Id))
        {
            errors.Add("every node needs an 'id'");
            return null;
        }

        var where = $"node '{raw.Id}'";

        if (!SlugRegex().IsMatch(raw.Id))
            errors.Add($"{where}: id must be lower-case kebab (a-z, 0-9, '-')");

        if (string.IsNullOrWhiteSpace(raw.Kind))
        {
            errors.Add($"{where}: 'kind' is required ({PlanWire.KindNames})");
            return null;
        }

        if (!PlanWire.TryKind(raw.Kind, out var kind))
        {
            errors.Add($"{where}: unknown kind '{raw.Kind}' ({PlanWire.KindNames})");
            return null;
        }

        var repo = resolveRepo(raw.Repo, repos, where, errors);
        var merge = parseMerge(raw.Merge, where, errors);
        var bump = parseBump(raw.Bump, where, errors);
        var pattern = parsePattern(raw.Pattern, where, errors);

        // What each kind requires — and just as deliberately, what it refuses. A publish node
        // carrying a repo, or a test gate carrying a package, is a misunderstanding of the
        // model that should surface at parse time, not render as a half-sensible node.
        // Steps belong to a test-run gate alone: no other kind's done is a run of anything.
        if (kind != PlanNodeKind.TestRunGate && raw.Steps is { Count: > 0 })
            errors.Add($"{where}: 'steps' does not apply to this node kind");

        // A branch to read the pin from is a consume node's alone: no other kind reads a file.
        if (raw.Branch is not null)
        {
            if (kind != PlanNodeKind.Consume) errors.Add($"{where}: 'branch' is for consume nodes");
            else if (!IsGitBranchName(raw.Branch)) errors.Add($"{where}: branch '{raw.Branch}' is not a name git takes");
        }

        switch (kind)
        {
            case PlanNodeKind.Issue:
            case PlanNodeKind.PullRequest:
                if (raw.Repo is null) errors.Add($"{where}: {raw.Kind} nodes need a 'repo'");
                if (kind == PlanNodeKind.Issue && raw.Pr is not null) errors.Add($"{where}: 'pr' does not apply to issue nodes");
                if (kind == PlanNodeKind.PullRequest && raw.Issue is not null) errors.Add($"{where}: 'issue' does not apply to pr nodes");
                refuse(where, errors, ("package", raw.Package), ("feed", raw.Feed), ("bump", raw.Bump), ("version", raw.Version), ("manifest", raw.Manifest));
                refuseSliceFields(where, errors, raw);
                merge ??= MergePolicy.ManualReview;
                break;

            case PlanNodeKind.Publish:
                if (string.IsNullOrWhiteSpace(raw.Package)) errors.Add($"{where}: publish nodes need a 'package'");
                // EITHER an exact version or a bump kind — classifyPublish already branches on
                // Version first and never reads Bump when it is set. Demanding a bump anyway made
                // an already-shipped hop inexpressible: a bump is measured against a baseline
                // captured at first observation, so it can only ever mean "the next one after
                // today", never "the one that already landed". A plan spanning finished and
                // unfinished work needs both, which is exactly what the first real plan document
                // (the critterwatch-1-0 plan, once a file in this repository) turned up.
                // A rehearsal takes its version from the publish it rehearses.
                if (raw.Bump is null && raw.Version is null && raw.Rehearses is null)
                    errors.Add($"{where}: publish nodes need a 'bump' ({PlanWire.BumpNames}), an exact 'version' or the publish it 'rehearses'");
                if (raw.Version is not null && NuGet.PackageVersion.TryParse(raw.Version) is null)
                    errors.Add($"{where}: '{raw.Version}' is not a parseable package version");
                // A publish may name its repository: the checkout that packs it, over the one registered repository
                // whose publishes lists the package.
                refuse(where, errors, ("issue", raw.Issue?.ToString()), ("pr", raw.Pr?.ToString()), ("merge", raw.Merge), ("manifest", raw.Manifest));
                refuseSliceFields(where, errors, raw);
                break;

            case PlanNodeKind.Consume:
                if (raw.Repo is null) errors.Add($"{where}: consume nodes need a 'repo'");
                if (string.IsNullOrWhiteSpace(raw.Package)) errors.Add($"{where}: consume nodes need a 'package'");
                if (raw.Manifest is not null && manifestProblem(raw.Manifest) is { } problem)
                    errors.Add($"{where}: manifest '{raw.Manifest}' {problem}");
                // A consume may say how its pin-bump PR lands: manual review unless a person said merge-on-green.
                refuse(where, errors, ("feed", raw.Feed), ("bump", raw.Bump), ("issue", raw.Issue?.ToString()), ("pr", raw.Pr?.ToString()), ("version", raw.Version));
                refuseSliceFields(where, errors, raw);
                break;

            case PlanNodeKind.TestRunGate:
                // A gate may name its repository: in a plan spanning several, it is which checkout
                // the steps run in. It needs nothing else an issue carries.
                refuse(where, errors,
                    ("issue", raw.Issue?.ToString()), ("pr", raw.Pr?.ToString()),
                    ("merge", raw.Merge), ("package", raw.Package), ("feed", raw.Feed), ("bump", raw.Bump),
                    ("version", raw.Version), ("manifest", raw.Manifest));
                refuseSliceFields(where, errors, raw);
                validateSteps(where, errors, raw.Steps);
                break;

            case PlanNodeKind.Person:
                // Work only a person does: a title and a brief, and a person marks it done.
                refuse(where, errors,
                    ("repo", raw.Repo), ("issue", raw.Issue?.ToString()), ("pr", raw.Pr?.ToString()),
                    ("merge", raw.Merge), ("package", raw.Package), ("feed", raw.Feed), ("bump", raw.Bump),
                    ("version", raw.Version), ("manifest", raw.Manifest), ("assignee", raw.Assignee));
                refuseSliceFields(where, errors, raw);
                if (raw.Steps is { Count: > 0 }) errors.Add($"{where}: 'steps' is for test-run-gate nodes");
                break;

            case PlanNodeKind.Review:
                // A review of the integration branch: its brief says what to look at, and nothing else
                // applies. What proves it is a person deciding every finding, not anything the node names.
                refuse(where, errors,
                    ("repo", raw.Repo), ("issue", raw.Issue?.ToString()), ("pr", raw.Pr?.ToString()),
                    ("merge", raw.Merge), ("package", raw.Package), ("feed", raw.Feed), ("bump", raw.Bump),
                    ("version", raw.Version), ("manifest", raw.Manifest));
                refuseSliceFields(where, errors, raw);
                if (raw.Steps is { Count: > 0 }) errors.Add($"{where}: 'steps' is for test-run-gate nodes");
                break;

            case PlanNodeKind.Slice:
                // An Event Modeling slice as a work item. The pattern is required — the model
                // always knows it, and it is what tells an agent which build path the slice
                // takes. The slice name defaults to the node id (they are usually the same
                // string: the command's short name). Specs may be empty at authoring time —
                // the node derives as unrealized until identities are bound, because an
                // unprovable slice must never quietly count as done.
                if (raw.Pattern is null)
                    errors.Add($"{where}: slice nodes need a 'pattern' ({PlanWire.PatternNames})");
                refuse(where, errors,
                    ("repo", raw.Repo), ("issue", raw.Issue?.ToString()), ("pr", raw.Pr?.ToString()),
                    ("merge", raw.Merge), ("package", raw.Package), ("feed", raw.Feed), ("bump", raw.Bump),
                    ("version", raw.Version), ("manifest", raw.Manifest));
                break;
        }

        if (raw.Rehearses is not null && kind != PlanNodeKind.Publish) errors.Add($"{where}: 'rehearses' is for publish nodes");
        if (blankToNull(raw.BumpedBy) is not null && kind != PlanNodeKind.Consume) errors.Add($"{where}: 'bumped_by' is for consume nodes");

        if (raw.Reverify is { } reverify)
        {
            if (kind != PlanNodeKind.TestRunGate) errors.Add($"{where}: 'reverify' is for test-run-gate nodes");
            else if (reverify != ReverifyPolicy.OnBranchChange) errors.Add($"{where}: reverify '{reverify}' is not one of: {ReverifyPolicy.OnBranchChange}");
        }

        if (raw.Model is not null)
        {
            if (!Plans.NodeLaunches.Takes(kind)) errors.Add($"{where}: 'model' is for the nodes an agent works (issue, slice, test-run-gate, review)");
            else ValidateModel(raw.Model, where, errors);
        }

        if (raw.Assignee is { } assignee && kind != PlanNodeKind.Person)
        {
            if (assignee != Plans.PersonNode.Assignee) errors.Add($"{where}: assignee '{assignee}' is not one of: {Plans.PersonNode.Assignee}");
            else if (!Plans.NodeLaunches.Takes(kind)) errors.Add($"{where}: 'assignee' is for the nodes an agent works (issue, slice, test-run-gate, review)");
        }

        if (raw.Exclusive is { } exclusive)
        {
            if (!Plans.NodeLaunches.Takes(kind)) errors.Add($"{where}: 'exclusive' is for the nodes an agent works (issue, slice, test-run-gate, review)");
            else if (exclusive != ExclusiveScope.Machine) errors.Add($"{where}: exclusive '{exclusive}' is not one of: {ExclusiveScope.Machine}");
        }

        if (raw.Skills is { Count: > 0 } && !Plans.NodeLaunches.Takes(kind))
            errors.Add($"{where}: 'skills' is for the nodes an agent works (issue, slice, test-run-gate, review)");

        if (raw.Agent is { } agent)
        {
            if (!Plans.NodeLaunches.Takes(kind)) errors.Add($"{where}: 'agent' is for the nodes an agent works (issue, slice, test-run-gate, review)");
            else if (agent != AgentPlacement.Cloud) errors.Add($"{where}: agent '{agent}' is not one of: {AgentPlacement.Cloud}");
        }

        return new PlanNode
        {
            Id = raw.Id,
            Kind = kind,
            Title = string.IsNullOrWhiteSpace(raw.Title) ? raw.Id : raw.Title!,
            Repo = repo,
            Issue = raw.Issue,
            PullRequest = raw.Pr,
            Merge = merge,
            Package = raw.Package,
            Feed = kind == PlanNodeKind.Publish ? raw.Feed ?? "nuget.org" : null,
            Bump = bump,
            Version = raw.Version,
            Rehearses = kind == PlanNodeKind.Publish ? blankToNull(raw.Rehearses)?.Trim() : null,
            Manifest = kind == PlanNodeKind.Consume ? raw.Manifest : null,
            Branch = kind == PlanNodeKind.Consume ? blankToNull(raw.Branch) : null,
            BumpedBy = kind == PlanNodeKind.Consume ? blankToNull(raw.BumpedBy)?.Trim() : null,
            Slice = kind == PlanNodeKind.Slice ? raw.Slice ?? raw.Id : null,
            Pattern = kind == PlanNodeKind.Slice ? pattern : null,
            Domain = kind == PlanNodeKind.Slice ? raw.Domain : null,
            Specs = kind == PlanNodeKind.Slice ? raw.Specs ?? [] : [],
            Steps = kind == PlanNodeKind.TestRunGate
                ? (raw.Steps ?? []).Select(x => new GateStep(x.Id!, blankToNull(x.Title), blankToNull(x.Run),
                    blankToNull(x.Cwd)?.Trim(), envOf(x.Env), Durations.Parse(x.Timeout))).ToList()
                : [],
            Brief = NormalizeBrief(raw.Brief),
            Reverify = kind == PlanNodeKind.TestRunGate && raw.Reverify == ReverifyPolicy.OnBranchChange ? ReverifyPolicy.OnBranchChange : null,
            Uses = (raw.Uses ?? []).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList(),
            Agent = Plans.NodeLaunches.Takes(kind) && raw.Agent == AgentPlacement.Cloud ? AgentPlacement.Cloud : null,
            Model = Plans.NodeLaunches.Takes(kind) ? blankToNull(raw.Model)?.Trim() : null,
            Skills = Plans.NodeLaunches.Takes(kind) ? SkillsFrom(raw.Skills, errors) : [],
            Assignee = Plans.NodeLaunches.Takes(kind) ? blankToNull(raw.Assignee)?.Trim() : null,
            Exclusive = Plans.NodeLaunches.Takes(kind) && raw.Exclusive == ExclusiveScope.Machine ? ExclusiveScope.Machine : null,
            DependsOn = raw.DependsOn ?? []
        };
    }

    /// <summary>
    /// A brief as stored: line endings made <c>\n</c> and trailing whitespace dropped, blank as
    /// none. Idempotent, which is what keeps the export round trip exact: a YAML <c>|</c> block adds a final
    /// newline the store never keeps, so the same brief always compares equal however it was written.
    /// </summary>
    public static string? NormalizeBrief(string? brief)
    {
        if (string.IsNullOrWhiteSpace(brief)) return null;
        return string.Join('\n', brief.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(x => x.TrimEnd())).TrimEnd();
    }

    private static string? resolveRepo(string? value, IReadOnlyDictionary<string, string> repos, string where, List<string> errors)
    {
        if (value is null) return null;

        // "org/name" is used literally; anything else must be a declared alias.
        if (value.Contains('/'))
        {
            if (!RepoRegex().IsMatch(value)) errors.Add($"{where}: repo '{value}' must look like org/name");
            return value;
        }

        if (repos.TryGetValue(value, out var resolved)) return resolved;

        errors.Add($"{where}: repo alias '{value}' is not declared under 'repos'");
        return null;
    }

    private static MergePolicy? parseMerge(string? value, string where, List<string> errors)
    {
        if (value is null) return null;
        if (PlanWire.TryMerge(value, out var merge)) return merge;

        errors.Add($"{where}: unknown merge policy '{value}' ({PlanWire.MergeNames})");
        return null;
    }

    private static BumpKind? parseBump(string? value, string where, List<string> errors)
    {
        if (value is null) return null;
        if (PlanWire.TryBump(value, out var bump)) return bump;

        errors.Add($"{where}: unknown bump '{value}' ({PlanWire.BumpNames})");
        return null;
    }

    private static SlicePatternKind? parsePattern(string? value, string where, List<string> errors)
    {
        if (value is null) return null;
        if (PlanWire.TryPattern(value, out var pattern)) return pattern;

        errors.Add($"{where}: unknown pattern '{value}' ({PlanWire.PatternNames})");
        return null;
    }

    /// <summary>
    /// Why a manifest path cannot be read, or null. It is a path INSIDE the consuming repository,
    /// read through GitHub's HEAD tree — so it is relative, uses forward slashes and never climbs
    /// out, and it names a file.
    /// </summary>
    private static string? manifestProblem(string manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest)) return "is empty";
        if (manifest.StartsWith('/') || manifest.Contains('\\') || manifest.Contains(':'))
            return "must be a repo-relative path with forward slashes";
        if (manifest.Split('/').Any(segment => segment is "" or "." or ".."))
            return "must not contain empty, '.' or '..' segments";
        if (manifest.Contains('"')) return "must not contain a quote";
        return null;
    }

    /// <summary>A gate's steps: each needs an id a command line can carry (<c>--step id</c>), and no
    /// two may share one, or one step's evidence would stand in for another's. Its <c>cwd</c>, <c>env</c>
    /// and <c>timeout</c> are checked here too, all at once like everything else.</summary>
    private static void validateSteps(string where, List<string> errors, List<GateStepSpec>? steps)
    {
        if (steps is null) return;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (string.IsNullOrWhiteSpace(step.Id) || !StepIdRegex().IsMatch(step.Id))
                errors.Add($"{where}: step id '{step.Id}' must be letters, digits, '-', '_' or '.'");
            else if (!seen.Add(step.Id))
                errors.Add($"{where}: step '{step.Id}' is declared twice");

            var at = $"{where}: step '{step.Id}'";

            if (step.Cwd is { } cwd && !string.IsNullOrWhiteSpace(cwd) && cwdProblem(cwd.Trim()) is { } problem)
                errors.Add($"{at} cwd '{cwd}' {problem}");

            foreach (var (name, value) in step.Env ?? [])
            {
                if (string.Equals(name, Bobcat.RunTag.Variable, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"{at} env sets {Bobcat.RunTag.Variable}, which critterstack stamps itself as {{plan}}/{{node}}/{{step}}");
                else if (!EnvNameRegex().IsMatch(name))
                    errors.Add($"{at} env '{name}' is not an environment variable name (letters, digits and '_', not starting with a digit)");
                if (value is null) errors.Add($"{at} env '{name}' has no value — write \"\" for an empty one");
            }

            if (step.Timeout is { } timeout && !string.IsNullOrWhiteSpace(timeout))
            {
                if (Durations.Parse(timeout) is not { } limit) errors.Add($"{at} timeout '{timeout}' is not a duration ({Durations.Shape})");
                else if (limit <= TimeSpan.Zero) errors.Add($"{at} timeout '{timeout}' must be more than zero");
            }
        }
    }

    /// <summary>Why a step's <c>cwd</c> cannot be used, or null: it is a directory INSIDE the repository the
    /// gate runs in, so it is relative, forward-slashed and never climbs out. A trailing slash is fine.</summary>
    private static string? cwdProblem(string cwd)
    {
        if (cwd.StartsWith('/') || cwd.Contains('\\') || cwd.Contains(':'))
            return "must be a path relative to the repository root, with forward slashes";
        if (cwd.TrimEnd('/').Split('/').Any(segment => segment is "" or "." or ".."))
            return "must not contain empty, '.' or '..' segments";
        return null;
    }

    /// <summary>A step's environment as stored: sorted by name so an export is stable, null when it is empty.
    /// A value the validator already refused as missing is written empty, so one problem is reported once.</summary>
    private static IReadOnlyDictionary<string, string>? envOf(Dictionary<string, string?>? env)
    {
        if (env is not { Count: > 0 }) return null;
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in env) sorted[name] = value ?? "";
        return sorted;
    }

    private static string? blankToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [GeneratedRegex("^[A-Za-z0-9_.-]+$")]
    private static partial Regex StepIdRegex();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex EnvNameRegex();

    private static void refuseSliceFields(string where, List<string> errors, NodeSpec raw)
        => refuse(where, errors, ("slice", raw.Slice), ("pattern", raw.Pattern), ("domain", raw.Domain),
            ("specs", raw.Specs is { Count: > 0 } ? string.Join(",", raw.Specs) : null));

    private static void refuse(string where, List<string> errors, params (string Name, string? Value)[] fields)
    {
        foreach (var (name, value) in fields)
        {
            if (value is not null) errors.Add($"{where}: '{name}' does not apply to this node kind");
        }
    }

    /// <summary>
    /// Every bare dependency names another node in the set, once, and never itself. A qualified
    /// <c>plan/node</c> reference only has to be well-formed here — whether the other plan and
    /// node exist, and whether the edge closes a cycle across plans, is the plan handler's check
    /// against the live plans (a document cannot know).
    /// </summary>
    public static void ValidateEdges(IReadOnlyList<PlanNode> nodes, List<string> errors)
    {
        var ids = nodes.Select(x => x.Id).ToHashSet();
        foreach (var node in nodes)
        {
            var seen = new HashSet<string>();
            foreach (var dependency in node.DependsOn)
            {
                if (PlanRefs.IsQualified(dependency))
                {
                    if (!PlanRefs.IsWellFormed(dependency))
                        errors.Add($"node '{node.Id}': dependency '{dependency}' must look like plan/node (lower-case kebab)");
                }
                else if (dependency == node.Id) errors.Add($"node '{node.Id}' depends on itself");
                else if (!ids.Contains(dependency)) errors.Add($"node '{node.Id}' depends on unknown node '{dependency}'");

                if (!seen.Add(dependency)) errors.Add($"node '{node.Id}' lists dependency '{dependency}' more than once");
            }
        }

        validateRehearsals(nodes, errors);
        validateBumpedBy(nodes, errors);
    }

    /// <summary>A consume's <c>bumped_by</c> names another node of the same plan: the one that moves its pin.</summary>
    private static void validateBumpedBy(IReadOnlyList<PlanNode> nodes, List<string> errors)
    {
        var ids = nodes.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var node in nodes.Where(x => x.BumpedBy is not null))
        {
            if (node.BumpedBy == node.Id) errors.Add($"node '{node.Id}' is bumped_by itself");
            else if (!ids.Contains(node.BumpedBy!)) errors.Add($"node '{node.Id}' is bumped_by unknown node '{node.BumpedBy}'");
        }
    }

    /// <summary>
    /// A rehearsal names a real publish of the same package on another feed, in the same plan: the replay moves
    /// pins from what the rehearsal packed to what that node shipped, so anything else would move them to the wrong package or
    /// to another local pack.
    /// </summary>
    private static void validateRehearsals(IReadOnlyList<PlanNode> nodes, List<string> errors)
    {
        // First of an id: a duplicate is its own error, and must never stop the rest being reported.
        var byId = nodes.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First());
        foreach (var node in nodes.Where(x => x.Rehearses is not null))
        {
            if (!byId.TryGetValue(node.Rehearses!, out var real))
                errors.Add($"node '{node.Id}' rehearses unknown node '{node.Rehearses}'");
            else if (real.Kind != PlanNodeKind.Publish)
                errors.Add($"node '{node.Id}' rehearses '{real.Id}', which is a {PlanWire.ToWire(real.Kind)} node, not a publish");
            else if (!string.Equals(real.Package, node.Package, StringComparison.OrdinalIgnoreCase))
                errors.Add($"node '{node.Id}' packs {node.Package} but rehearses '{real.Id}', which publishes {real.Package}");
            else if (string.Equals(real.Feed, node.Feed, StringComparison.OrdinalIgnoreCase))
                errors.Add($"node '{node.Id}' rehearses '{real.Id}' on the same feed ({node.Feed}): a rehearsal is a local pack of a real publish");
            else if (real.Rehearses is not null)
                errors.Add($"node '{node.Id}' rehearses '{real.Id}', which is itself a rehearsal");
            else if (real.Version is null && real.Bump is null)
                errors.Add($"node '{node.Id}' rehearses '{real.Id}', which declares no version or bump to rehearse");
        }
    }

    /// <summary>
    /// Depth-first topological sort. A cycle is reported with its full path, because "there is
    /// a cycle somewhere in your 40-node plan" is not an error message.
    /// </summary>
    public static List<PlanNode> SortByDependencies(IReadOnlyList<PlanNode> nodes, List<string> errors)
    {
        var byId = nodes.ToDictionary(x => x.Id);
        var ordered = new List<PlanNode>();
        var done = new HashSet<string>();
        var inProgress = new List<string>();

        foreach (var node in nodes)
        {
            if (!visit(node) && errors.Count > 0) return ordered;
        }

        return ordered;

        bool visit(PlanNode node)
        {
            if (done.Contains(node.Id)) return true;

            var cycleStart = inProgress.IndexOf(node.Id);
            if (cycleStart >= 0)
            {
                var path = string.Join(" -> ", inProgress.Skip(cycleStart).Append(node.Id));
                errors.Add($"dependency cycle: {path}");
                return false;
            }

            inProgress.Add(node.Id);
            foreach (var dependency in node.DependsOn)
            {
                // A cross-plan reference is ordered globally by PlanStatus.ForAll, not here.
                if (!byId.TryGetValue(dependency, out var upstream)) continue;
                if (!visit(upstream)) return false;
            }

            inProgress.RemoveAt(inProgress.Count - 1);
            done.Add(node.Id);
            ordered.Add(node);
            return true;
        }
    }

    // Unmatched keys throw by default (kept that way on purpose) and duplicate keys are opted
    // into being errors. snake_case is the wire convention everywhere in the monitor.
    private static readonly IDeserializer deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    // The same convention out as in, and nothing written that the parser would only default back
    // in: a null or an empty list is simply absent. Lists of strings in flow style and nodes
    // indented under their key, because that is how every plan in this repository is written.
    private static readonly ISerializer serializer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections)
        .WithIndentedSequences()
        .WithEventEmitter(next => new FlowStringLists(next))
        .Build();

    private sealed class FlowStringLists(IEventEmitter next) : ChainedEventEmitter(next)
    {
        public override void Emit(SequenceStartEventInfo eventInfo, IEmitter emitter)
        {
            if (typeof(IEnumerable<string>).IsAssignableFrom(eventInfo.Source.Type)) eventInfo.Style = SequenceStyle.Flow;
            base.Emit(eventInfo, emitter);
        }

        // A multi-line value (a node's brief) as a literal block, so the export reads as the
        // markdown it is rather than one quoted line of \n escapes.
        public override void Emit(ScalarEventInfo eventInfo, IEmitter emitter)
        {
            if (eventInfo.Source.Value is string { } value && value.Contains('\n')) eventInfo.Style = ScalarStyle.Literal;
            base.Emit(eventInfo, emitter);
        }
    }

    /// <summary>
    /// A stored plan back to a schema-1 document — the only way a plan authored over the
    /// UI, REST or MCP can be read or shared as a document again. Importing the export into the
    /// plan it came from appends NOTHING: that is the contract, and <c>PlanExportTests</c> holds it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The colour is always written, declared or not. Undeclared, re-import would leave it alone
    /// anyway, but a fresh store would assign its own; written, the plan looks the same wherever
    /// it lands, and a declared colour equal to the stored one diffs as unchanged.
    /// </para>
    /// <para>
    /// A node's repository is written as its alias when the header declares one, and a field the
    /// parser would only default back in (a title that is the id, manual-review, nuget.org) is
    /// left out — that is how a person writes a plan, and the parser resolves both straight back.
    /// Nothing time-dependent is written, so the same plan always exports the same bytes.
    /// </para>
    /// </remarks>
    public static string Export(PlanDocument plan)
    {
        var aliases = plan.Repos
            .GroupBy(x => x.Value, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().Key, StringComparer.Ordinal);

        var dto = new PlanDto
        {
            Schema = plan.Schema,
            Plan = plan.Plan,
            Title = plan.Title,
            Anchor = plan.Anchor,
            Color = plan.Color,
            Branch = plan.Branch,
            Model = plan.Model,
            Skills = plan.Skills.Count > 0 ? plan.Skills.ToList() : null,
            Resources = plan.Resources.Count > 0
                ? plan.Resources.ToDictionary(x => x.Key, x => (ResourceSpec?)new ResourceSpec
                {
                    Capacity = x.Value,
                    // heavy is the machine's whatever a plan says, so it is written without a scope it cannot lose.
                    Scope = plan.MachineResources.Contains(x.Key) && x.Key != Claims.MachineResources.Heavy ? Claims.MachineResources.MachineScope : null
                })
                : null,
            // An alias whose repo reads its pins from a branch is written in the mapping form, the rest as the
            // plain string: the two shapes the parser takes, each used where a person would.
            Repos = plan.Repos.Count > 0
                ? plan.Repos.ToDictionary(x => x.Key, x => plan.RepoBranches.TryGetValue(x.Value, out var branch)
                    ? new Dictionary<string, string> { ["repo"] = x.Value, ["branch"] = branch }
                    : (object)x.Value)
                : null,
            Nodes = plan.Nodes.Select(node =>
            {
                var spec = ToSpec(node);
                if (spec.Repo is { } repo && aliases.TryGetValue(repo, out var alias)) spec.Repo = alias;

                // What BuildNode would fill in anyway, left for it to fill in.
                if (spec.Title == spec.Id) spec.Title = null;
                if (spec.Slice == spec.Id) spec.Slice = null;
                if (node.Merge == MergePolicy.ManualReview) spec.Merge = null;
                if (spec.Feed == "nuget.org") spec.Feed = null;
                return spec;
            }).ToList()
        };

        return serializer.Serialize(dto);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex SlugRegex();

    [GeneratedRegex("Property '([^']+)' not found on type")]
    private static partial Regex UnknownKeyRegex();

    [GeneratedRegex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepoRegex();

    [GeneratedRegex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+#[0-9]+$")]
    private static partial Regex IssueRefRegex();

    /// <summary>Structural equality for nodes — the record's own is reference equality on
    /// DependsOn, which is useless for "did this node change".</summary>
    public static bool SameNode(PlanNode a, PlanNode b)
        => a.Id == b.Id && a.Kind == b.Kind && a.Title == b.Title && a.Repo == b.Repo
           && a.Issue == b.Issue && a.PullRequest == b.PullRequest && a.Merge == b.Merge
           && a.Package == b.Package && a.Feed == b.Feed && a.Bump == b.Bump && a.Version == b.Version
           && a.Rehearses == b.Rehearses
           && a.Manifest == b.Manifest
           && a.Branch == b.Branch
           && a.BumpedBy == b.BumpedBy
           && a.Slice == b.Slice && a.Pattern == b.Pattern && a.Domain == b.Domain
           && a.Specs.SequenceEqual(b.Specs)
           && a.Steps.SequenceEqual(b.Steps)
           && a.Brief == b.Brief
           && a.Reverify == b.Reverify
           && a.Uses.SequenceEqual(b.Uses)
           && a.Agent == b.Agent
           && a.Model == b.Model
           && a.Skills.SequenceEqual(b.Skills)
           && a.Assignee == b.Assignee
           && a.Exclusive == b.Exclusive
           && a.DependsOn.SequenceEqual(b.DependsOn);

    /// <summary>A typed node back to its wire shape — how a node leaves over REST/MCP and how
    /// a "change this node" call starts from the current one.</summary>
    public static NodeSpec ToSpec(PlanNode node) => new()
    {
        Id = node.Id,
        Kind = PlanWire.ToWire(node.Kind),
        Title = node.Title,
        Repo = node.Repo,
        Issue = node.Issue,
        Pr = node.PullRequest,
        Merge = node.Merge is { } merge ? PlanWire.ToWire(merge) : null,
        Package = node.Package,
        Feed = node.Feed,
        Bump = node.Bump is { } bump ? PlanWire.ToWire(bump) : null,
        Version = node.Version,
        Rehearses = node.Rehearses,
        Manifest = node.Manifest,
        Branch = node.Branch,
        BumpedBy = node.BumpedBy,
        Slice = node.Slice,
        Pattern = node.Pattern is { } pattern ? PlanWire.ToWire(pattern) : null,
        Domain = node.Domain,
        Specs = node.Specs.Count > 0 ? node.Specs.ToList() : null,
        Steps = node.Steps.Count > 0
            ? node.Steps.Select(x => new GateStepSpec
            {
                Id = x.Id, Title = x.Title, Run = x.Run, Cwd = x.Cwd,
                Env = x.Env is { Count: > 0 } ? x.Env.ToDictionary(e => e.Key, e => (string?)e.Value, StringComparer.Ordinal) : null,
                Timeout = x.Timeout is { } timeout ? Durations.Format(timeout) : null
            }).ToList()
            : null,
        Brief = node.Brief,
        Reverify = node.Reverify,
        Uses = node.Uses.Count > 0 ? node.Uses.ToList() : null,
        Agent = node.Agent,
        Model = node.Model,
        Skills = node.Skills.Count > 0 ? node.Skills.ToList() : null,
        Assignee = node.Assignee,
        Exclusive = node.Exclusive,
        DependsOn = node.DependsOn.ToList()
    };

    internal sealed class PlanDto
    {
        public int? Schema { get; set; }
        public string? Plan { get; set; }
        public string? Title { get; set; }
        public string? Anchor { get; set; }
        public string? Color { get; set; }
        public string? Branch { get; set; }
        public Dictionary<string, ResourceSpec?>? Resources { get; set; }

        /// <summary>The model the plan's workers ask for.</summary>
        public string? Model { get; set; }

        /// <summary>The skills the plan's work uses, for a node that names none.</summary>
        public List<string>? Skills { get; set; }

        /// <summary>Each alias a string (<c>org/name</c>) or a mapping (<c>{ repo, branch }</c>), told apart
        /// by <see cref="ReposFrom"/>, which is where a wrong shape becomes an error.</summary>
        public Dictionary<string, object>? Repos { get; set; }

        public List<NodeSpec>? Nodes { get; set; }
    }
}
