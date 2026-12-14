using JasperFx.Events;
using CritterStack.Coordination.Memories;
using Wolverine.Persistence;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Repositories;

// Commands — every repository fact, one each. RepositoryRecordId is the stream key, named so
// [WriteModel] finds the identity by convention. `By` is who is asserting: an agent's name
// over MCP, a user string over REST.

public record RegisterRepository(string Slug, string? Host, string? Description, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>Null members keep their current value.</summary>
public record DescribeRepository(string Slug, string? Description, string? DefaultBranch, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>Role is "publishes" or "consumes".</summary>
public record DeclareRepositoryPackage(string Slug, string PackageId, string Role, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record RetractRepositoryPackage(string Slug, string PackageId, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record DeclareRepositoryCi(string Slug, string Workflow, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>How merge-when-green merges this repository's pull requests: merge, squash or rebase (critterstack#39).</summary>
public record DeclareRepositoryMergeMethod(string Slug, string Method, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record RetractRepositoryCi(string Slug, string Workflow, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>Assert a repository gate; a same-named gate is replaced.</summary>
public record DeclareRepositoryGate(
    string Slug, string Name, string Command, IReadOnlyList<string>? Composes, string? Description, string By,
    string? Role = null, string? Checkout = null, TimeSpan? Timeout = null, string? Scope = null)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>How the repository packs to a local folder feed. Agents send it.</summary>
public record DeclareRepositoryPack(string Slug, string Command, string? Cwd, IReadOnlyList<string>? Packages, string By, TimeSpan? Timeout = null)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>A person turns the repository's CI off on purpose, or back on. A person's; over MCP only a plan's live lead relays it.</summary>
public record SetRepositoryCiMode(string Slug, bool Off, string? Reason, string By, string? RelayedBy = null)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>A person says a check may end cancelled or timed out without blocking a merge, or takes that back (critterstack#44). A person's;
/// over MCP only a plan's live lead relays it.</summary>
public record SetCheckMayCancel(string Slug, string Check, bool MayCancel, string By, string? RelayedBy = null)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>A person says a check may fail, with any ending, without blocking a merge, or takes that back (critterstack#88). A person's;
/// over MCP only a plan's live lead relays it.</summary>
public record SetCheckMayFail(string Slug, string Check, bool MayFail, string By, string? RelayedBy = null)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

/// <summary>A person lets a gate stand in for CI, or takes that back. A person's; over MCP only a plan's live lead relays it.</summary>
public record SetRepositoryGateStandIn(string Slug, string Name, bool StandsIn, string By, string? RelayedBy = null)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record RetractRepositoryGate(string Slug, string Name, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record DeclareRepositoryDependency(string Slug, string DependsOn, string? Reason, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record RetractRepositoryDependency(string Slug, string DependsOn, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record AddRepositoryNote(string Slug, string Markdown, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record ArchiveRepository(string Slug, string By)
{
    public string RepositoryRecordId => RepositoryRecord.KeyFor(Slug);
}

public record RepositoryCommandResult(
    RepositoryRecord? Repository, IReadOnlyList<string> Errors, int EventsAppended, bool NotFound = false)
{
    public bool Succeeded => Errors.Count == 0;

    public static RepositoryCommandResult Refused(params string[] errors) => new(null, errors, 0);

    public static RepositoryCommandResult NoSuchRepository(string slug)
        => new(null, [$"no repository '{slug}' — register it with register_repository first; list_repositories shows what exists"], 0, NotFound: true);
}

/// <summary>
/// The repository decisions, in the plan handler's mould: <c>[WriteModel]</c> hands over the
/// stream, the handler validates, appends only what is news — re-declaring a fact that is
/// already on the record appends nothing, so an agent can assert idempotently without reading
/// first. Repo-level dependencies are deliberately NOT cycle-checked: they are planning
/// context, not a derivation input, and refusing an assertion about the world because the
/// graph looks odd would be critterstack deciding something it was told.
/// </summary>
public static class RepositoryHandler
{
    public static async Task<RepositoryCommandResult> Handle(
        RegisterRepository command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        IRepositoryReader repositories, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is { Archived: false } existing)
        {
            return RepositoryCommandResult.Refused(
                $"repository '{existing.Slug}' already exists — describe_repository to change it");
        }

        // Case never splits a repository: one spelling per owner/name, the first one registered.
        if ((await repositories.LoadAsync(ct)).Find(command.Slug) is { } spelled && spelled.Slug != command.Slug)
        {
            return RepositoryCommandResult.Refused(
                $"repository '{spelled.Slug}' is already registered — a repository is one repository whatever its case; use '{spelled.Slug}'");
        }

        var errors = new List<string>();
        validateSlug(command.Slug, errors);
        requireBy(command.By, errors);
        if (errors.Count > 0) return RepositoryCommandResult.Refused([.. errors]);

        var host = string.IsNullOrWhiteSpace(command.Host) ? RepositoryRecord.DefaultHost : command.Host.Trim();
        return commit(stream,
            [new RepositoryRegistered(command.Slug, host, emptyToNull(command.Description), command.By, now)]);
    }

    public static RepositoryCommandResult Handle(
        DescribeRepository command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var description = emptyToNull(command.Description);
        var branch = emptyToNull(command.DefaultBranch);
        if ((description is null || description == repo.Description) &&
            (branch is null || branch == repo.DefaultBranch))
        {
            return new RepositoryCommandResult(repo, [], 0);
        }

        return commit(stream, [new RepositoryDetailsChanged(description, branch, command.By, now)], repo);
    }

    public static RepositoryCommandResult Handle(
        DeclareRepositoryPackage command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        if (string.IsNullOrWhiteSpace(command.PackageId))
            return RepositoryCommandResult.Refused("packageId is required");

        return command.Role switch
        {
            "publishes" => repo.Publishes.Contains(command.PackageId)
                ? new RepositoryCommandResult(repo, [], 0)
                : commit(stream, [new PackagePublicationDeclared(command.PackageId, command.By, now)], repo),
            "consumes" => repo.Consumes.Contains(command.PackageId)
                ? new RepositoryCommandResult(repo, [], 0)
                : commit(stream, [new PackageConsumptionDeclared(command.PackageId, command.By, now)], repo),
            _ => RepositoryCommandResult.Refused($"role '{command.Role}' must be 'publishes' or 'consumes'")
        };
    }

    public static RepositoryCommandResult Handle(
        RetractRepositoryPackage command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        if (!repo.Publishes.Contains(command.PackageId) && !repo.Consumes.Contains(command.PackageId))
            return new RepositoryCommandResult(repo, [], 0);

        return commit(stream, [new PackageDeclarationRetracted(command.PackageId, command.By, now)], repo);
    }

    public static RepositoryCommandResult Handle(
        DeclareRepositoryCi command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        if (string.IsNullOrWhiteSpace(command.Workflow))
            return RepositoryCommandResult.Refused("workflow is required");

        return repo.CiWorkflows.Contains(command.Workflow)
            ? new RepositoryCommandResult(repo, [], 0)
            : commit(stream, [new CiWorkflowDeclared(command.Workflow, command.By, now)], repo);
    }

    public static RepositoryCommandResult Handle(
        DeclareRepositoryGate command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(command.Name)) errors.Add("name is required");
        if (string.IsNullOrWhiteSpace(command.Command)) errors.Add("command (what an agent runs) is required");
        if (!Gates.RepositoryGateRoles.Known(command.Role)) errors.Add($"role '{command.Role}' is not one of: {Gates.RepositoryGateRoles.Commit}, {Gates.RepositoryGateRoles.Push}");
        if (!Gates.RepositoryGateCheckouts.Known(command.Checkout)) errors.Add($"checkout '{command.Checkout}' is not one of: {Gates.RepositoryGateCheckouts.Worktree}, {Gates.RepositoryGateCheckouts.Primary}");
        if (command.Timeout is { } limit && limit <= TimeSpan.Zero) errors.Add("timeout must be above zero");
        if (errors.Count > 0) return RepositoryCommandResult.Refused([.. errors]);

        var composes = (command.Composes ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        var description = emptyToNull(command.Description);
        var scope = emptyToNull(command.Scope);

        // Re-asserting the gate exactly as recorded is not news, like every other fact here.
        var current = repo.Gates.FirstOrDefault(x => x.Name == command.Name);
        if (current is not null && current.Command == command.Command && current.Description == description
            && current.Composes.SequenceEqual(composes) && current.Role == command.Role && current.Checkout == command.Checkout
            && current.Timeout == command.Timeout && current.Scope == scope)
        {
            return new RepositoryCommandResult(repo, [], 0);
        }

        return commit(stream,
            [new RepositoryGateDeclared(command.Name, command.Command, composes, description, command.By, now, command.Role, command.Checkout, command.Timeout, scope)], repo);
    }

    public static RepositoryCommandResult Handle(
        DeclareRepositoryPack command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream, DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(command.Command)) errors.Add("command (what packs this repository) is required");
        else if (!command.Command.Contains(RepositoryPack.VersionToken) || !command.Command.Contains(RepositoryPack.FeedToken))
            errors.Add($"command must carry {RepositoryPack.VersionToken} and {RepositoryPack.FeedToken}, which are filled with the -local.N version and the feed folder");
        if (command.Cwd is { } cwd && (Path.IsPathRooted(cwd) || cwd.Split('/', '\\').Contains("..")))
            errors.Add($"cwd '{cwd}' must be a path inside the checkout");
        if (command.Timeout is { } limit && limit <= TimeSpan.Zero) errors.Add("timeout must be above zero");
        if (errors.Count > 0) return RepositoryCommandResult.Refused([.. errors]);

        var cwdOrRoot = emptyToNull(command.Cwd?.Trim());
        var packages = (command.Packages ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
        if (repo.Pack is { } current && current.Command == command.Command && current.Cwd == cwdOrRoot
            && current.Packages.SequenceEqual(packages) && current.Timeout == command.Timeout)
        {
            return new RepositoryCommandResult(repo, [], 0);
        }

        return commit(stream, [new RepositoryPackDeclared(command.Command, cwdOrRoot, packages, command.By, now, command.Timeout)], repo);
    }

    public static RepositoryCommandResult Handle(
        SetRepositoryCiMode command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var reason = emptyToNull(command.Reason);
        var unchanged = command.Off ? repo.CiOff is { } off && off.Reason == reason : repo.CiOff is null;
        return unchanged ? new RepositoryCommandResult(repo, [], 0) : commit(stream, [new RepositoryCiModeSet(command.Off, command.Off ? reason : null, command.By, now, command.RelayedBy)], repo);
    }

    public static RepositoryCommandResult Handle(
        DeclareRepositoryMergeMethod command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var method = command.Method?.Trim().ToLowerInvariant() ?? "";
        if (!Merging.MergeWhenGreen.Methods.Contains(method))
            return RepositoryCommandResult.Refused($"merge method '{command.Method}' is not one of {string.Join(", ", Merging.MergeWhenGreen.Methods)}");

        return (repo.MergeMethod ?? Merging.MergeWhenGreen.DefaultMethod) == method && repo.MergeMethod is not null
            ? new RepositoryCommandResult(repo, [], 0)
            : commit(stream, [new RepositoryMergeMethodDeclared(method, command.By, now)], repo);
    }

    public static RepositoryCommandResult Handle(
        SetCheckMayCancel command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var check = command.Check?.Trim() ?? "";
        if (check.Length == 0) return RepositoryCommandResult.Refused("name the check, as GitHub reports it");
        if (check.Trim('*').Length == 0) return RepositoryCommandResult.Refused($"'{check}' would let every check be cancelled: name the check");

        return repo.MayCancelChecks.Contains(check, StringComparer.Ordinal) == command.MayCancel
            ? new RepositoryCommandResult(repo, [], 0)
            : commit(stream, [new CheckMayCancelSet(check, command.MayCancel, command.By, now, command.RelayedBy)], repo);
    }

    public static RepositoryCommandResult Handle(
        SetCheckMayFail command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var check = command.Check?.Trim() ?? "";
        if (check.Length == 0) return RepositoryCommandResult.Refused("name the check, as GitHub reports it");
        if (check.Trim('*').Length == 0) return RepositoryCommandResult.Refused($"'{check}' would let every check fail: name the check");

        return repo.MayFailChecks.Contains(check, StringComparer.Ordinal) == command.MayFail
            ? new RepositoryCommandResult(repo, [], 0)
            : commit(stream, [new CheckMayFailSet(check, command.MayFail, command.By, now, command.RelayedBy)], repo);
    }

    public static RepositoryCommandResult Handle(
        SetRepositoryGateStandIn command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        if (repo.Gates.FirstOrDefault(x => x.Name == command.Name) is not { } gate)
            return RepositoryCommandResult.Refused($"{command.Slug} declares no gate '{command.Name}'");

        // A gate with no role is on the record only: nothing would ever run it on a node's work, so it could never pass.
        if (command.StandsIn && gate.Role is null)
            return RepositoryCommandResult.Refused($"gate '{command.Name}' has no role, so nothing runs it on a node's work: declare it as a commit or push gate first");

        return gate.StandsIn == command.StandsIn
            ? new RepositoryCommandResult(repo, [], 0)
            : commit(stream, [new RepositoryGateStandIn(command.Name, command.StandsIn, command.By, now, command.RelayedBy)], repo);
    }

    public static RepositoryCommandResult Handle(
        RetractRepositoryGate command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        return repo.Gates.Any(x => x.Name == command.Name)
            ? commit(stream, [new RepositoryGateRetracted(command.Name, command.By, now)], repo)
            : new RepositoryCommandResult(repo, [], 0);
    }

    public static RepositoryCommandResult Handle(
        RetractRepositoryCi command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        return repo.CiWorkflows.Contains(command.Workflow)
            ? commit(stream, [new CiWorkflowRetracted(command.Workflow, command.By, now)], repo)
            : new RepositoryCommandResult(repo, [], 0);
    }

    public static RepositoryCommandResult Handle(
        DeclareRepositoryDependency command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        var errors = new List<string>();
        validateSlug(command.DependsOn, errors);
        if (command.DependsOn == command.Slug) errors.Add("a repository cannot depend on itself");
        if (errors.Count > 0) return RepositoryCommandResult.Refused([.. errors]);

        var reason = emptyToNull(command.Reason);
        if (repo.DependsOn.TryGetValue(command.DependsOn, out var current) && current == reason)
            return new RepositoryCommandResult(repo, [], 0);

        return commit(stream, [new RepositoryDependencyDeclared(command.DependsOn, reason, command.By, now)], repo);
    }

    public static RepositoryCommandResult Handle(
        RetractRepositoryDependency command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        return repo.DependsOn.ContainsKey(command.DependsOn)
            ? commit(stream, [new RepositoryDependencyRetracted(command.DependsOn, command.By, now)], repo)
            : new RepositoryCommandResult(repo, [], 0);
    }

    /// <summary>
    /// A repository note is ALSO a memory: the note still lands on the repository's
    /// own stream, so <c>RepositoryRecord.Notes</c> and every reader of it are unchanged, and the
    /// same transaction starts a memory stream with Repository scope, so recall finds it
    /// alongside everything else an agent has learned. One note system, not two.
    /// </summary>
    public static (RepositoryCommandResult, StartStream?) Handle(
        AddRepositoryNote command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return (RepositoryCommandResult.NoSuchRepository(command.Slug), null);

        if (string.IsNullOrWhiteSpace(command.Markdown))
            return (RepositoryCommandResult.Refused("a note needs a body"), null);

        var errors = new List<string>();
        requireBy(command.By, errors);
        if (errors.Count > 0) return (RepositoryCommandResult.Refused([.. errors]), null);

        var result = commit(stream, [new RepositoryNoteAdded(command.Markdown, command.By, now)], repo);

        var memoryId = MemoryIdForNote(command.Slug, repo.Notes.Count + 1);
        var memory = MemoryHandler.RecordedFromRepositoryNote(memoryId, command.Slug, command.Markdown, command.By, now);
        return (result, Storage.StartStream(MemoryRecord.KeyFor(memoryId), memory));
    }

    /// <summary>
    /// "note-jasperfx--marten-3": deterministic per repository and note ordinal, so a replayed command mints the
    /// same id and the memory stream is not duplicated.
    /// </summary>
    /// <remarks>
    /// ⚠️ <c>--</c> between owner and name. A single <c>-</c> mapped <c>jasper-fx/marten</c> and
    /// <c>jasper/fx-marten</c> to one id, and the second repository's first note threw instead of being recorded.
    /// An owner never contains <c>--</c> (GitHub forbids consecutive hyphens in account names, and registration
    /// refuses it), so the split is unambiguous; lower case is safe because registration refuses a slug that differs
    /// from a registered one only in case. Notes minted before keep their old <c>note-owner-name-n</c> ids.
    /// </remarks>
    public static string MemoryIdForNote(string slug, int ordinal)
    {
        var slash = slug.IndexOf('/');
        return $"note-{slug[..slash].ToLowerInvariant()}--{slug[(slash + 1)..].ToLowerInvariant()}-{ordinal}";
    }

    public static RepositoryCommandResult Handle(
        ArchiveRepository command, [WriteModel(Required = false)] IEventStream<RepositoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } repo)
            return RepositoryCommandResult.NoSuchRepository(command.Slug);

        return commit(stream, [new RepositoryArchived(command.By, now)], repo);
    }

    /// <summary>`owner/name`: exactly one slash, both halves present, nothing an issue ref
    /// would not allow — the slug IS the repo half of `owner/name#123`.</summary>
    private static void validateSlug(string slug, List<string> errors)
    {
        var halves = (slug ?? "").Split('/');
        if (halves.Length != 2
            || halves.Any(string.IsNullOrWhiteSpace)
            || slug!.Any(char.IsWhiteSpace) || slug.Contains('#'))
        {
            errors.Add($"'{slug}' must look like owner/name");
        }
        else if (halves[0].Contains("--", StringComparison.Ordinal))
        {
            // GitHub refuses it for an account name, and a note's memory id relies on it (MemoryIdForNote).
            errors.Add($"'{slug}': an owner never contains '--'");
        }
    }

    private static void requireBy(string by, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(by)) errors.Add("'by' (who is asserting) is required");
    }

    private static string? emptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static RepositoryCommandResult commit(
        IEventStream<RepositoryRecord> stream, List<object> events, RepositoryRecord? from = null)
    {
        var candidate = from?.Clone() ?? new RepositoryRecord();
        foreach (var e in events) apply(candidate, e);

        stream.AppendMany(events);
        return new RepositoryCommandResult(candidate, [], events.Count);
    }

    private static void apply(RepositoryRecord record, object e)
    {
        switch (e)
        {
            case RepositoryRegistered x: record.Apply(x); break;
            case RepositoryDetailsChanged x: record.Apply(x); break;
            case PackagePublicationDeclared x: record.Apply(x); break;
            case PackageConsumptionDeclared x: record.Apply(x); break;
            case PackageDeclarationRetracted x: record.Apply(x); break;
            case CiWorkflowDeclared x: record.Apply(x); break;
            case RepositoryMergeMethodDeclared x: record.Apply(x); break;
            case CiWorkflowRetracted x: record.Apply(x); break;
            case RepositoryGateDeclared x: record.Apply(x); break;
            case RepositoryGateRetracted x: record.Apply(x); break;
            case RepositoryGateStandIn x: record.Apply(x); break;
            case CheckMayCancelSet x: record.Apply(x); break;
            case CheckMayFailSet x: record.Apply(x); break;
            case RepositoryCiModeSet x: record.Apply(x); break;
            case RepositoryRunnerLaunchSet x: record.Apply(x); break;
            case RepositoryPackDeclared x: record.Apply(x); break;
            case RepositoryDependencyDeclared x: record.Apply(x); break;
            case RepositoryDependencyRetracted x: record.Apply(x); break;
            case RepositoryNoteAdded x: record.Apply(x); break;
            case RepositoryArchived x: record.Apply(x); break;
            default: throw new ArgumentOutOfRangeException(nameof(e), e.GetType().Name);
        }
    }
}
