namespace CritterStack.Coordination.Repositories;

// A first-class Repository (decided 2026-09-04, dogfood): the slowly-accreting, cross-plan
// knowledge about a repository — what it publishes and consumes, which CI workflows gate it,
// which repositories it depends on, and free-form markdown notes. One stream per repository,
// fine-grained ASSERTED events (an agent's name over MCP, a user string over REST) with By/At
// on every one — this is the first formal agent-memory shape: facts asserted once, shared by
// every plan, with provenance. Plans keep their per-plan repo ALIASES; this is the thing the
// aliases point at.

/// <summary>Slug is the repository's natural key, `owner/name`. Host is where it lives —
/// "github.com" today, a GitLab host later; recorded from day one so the key never migrates.</summary>
public record RepositoryRegistered(string Slug, string Host, string? Description, string By, DateTimeOffset At);

/// <summary>Null members keep their current value — a describe is a merge, not a replace.</summary>
public record RepositoryDetailsChanged(string? Description, string? DefaultBranch, string By, DateTimeOffset At);

/// <summary>This repository publishes the package — the upstream half of a cross-repo edge.</summary>
public record PackagePublicationDeclared(string PackageId, string By, DateTimeOffset At);

/// <summary>This repository consumes the package — the downstream half.</summary>
public record PackageConsumptionDeclared(string PackageId, string By, DateTimeOffset At);

/// <summary>Removes the package from BOTH lists — a retraction says "we were wrong about
/// this package", not which direction was wrong.</summary>
public record PackageDeclarationRetracted(string PackageId, string By, DateTimeOffset At);

/// <summary>A CI workflow whose check gates this repository — the per-repo expected-check
/// list the PR/CI status derivation will read.</summary>
public record CiWorkflowDeclared(string Workflow, string By, DateTimeOffset At);

public record CiWorkflowRetracted(string Workflow, string By, DateTimeOffset At);

/// <summary>How a pull request of this repository is merged when critterstack merges it at an agent's request (critterstack#39):
/// <c>merge</c> (a merge commit, the default), <c>squash</c> or <c>rebase</c>, as <c>gh pr merge</c> takes them.</summary>
public record RepositoryMergeMethodDeclared(string Method, string By, DateTimeOffset At);

/// <summary>A coarse repo-level dependency for planning context ("wolverine builds on
/// marten's store"), independent of any one package edge.</summary>
/// <summary>
/// A repository-specific gate: a BUILD target an agent runs before it commits or pushes —
/// CritterWatch's <c>./build.sh CommitGate</c>, say — rather than a test run. Repo-specific by
/// nature: another repository's gate is a different command made of different parts. Re-declaring a
/// gate by name replaces it.
/// </summary>
/// <param name="Composes">What the gate is made of, in the declaring agent's words ("frontend
/// type-check", "12 of 13 gate suites", "codegen drift").</param>
/// <param name="Role">What it is for: <c>commit</c>, <c>push</c>, or null for a gate that is only on the record.</param>
/// <param name="Checkout">Where it may run: <c>worktree</c> (null means the same) or <c>primary</c>.</param>
/// <param name="Scope">How to run only the part of the gate a change needs, markdown: a full gate can take hours, and one
/// change needs the suites around it. What a worker is shown with the gate when its repository's CI is off.</param>
public record RepositoryGateDeclared(
    string Name, string Command, IReadOnlyList<string> Composes, string? Description, string By, DateTimeOffset At,
    string? Role = null, string? Checkout = null, TimeSpan? Timeout = null, string? Scope = null);

public record RepositoryGateRetracted(string Name, string By, DateTimeOffset At);

/// <summary>A person lets a gate stand in for CI, or takes that back. A person's: merge-on-green trusts it, so an agent able to set it could merge on a gate
/// that proves nothing. Cleared when the gate's command changes, because a person trusted that command.</summary>
public record RepositoryGateStandIn(string Name, bool StandsIn, string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>
/// A person says a CI check of this repository may end cancelled or timed out without blocking a merge (critterstack#44), or takes
/// that back: a job cancelled at its workflow's time cap on a suite the change does not touch. Only cancelled and timed out:
/// a check that FAILED still fails. A person's, like a stand-in: an agent able to set it could have its own PR read green on a
/// suite that never finished. <paramref name="Check"/> is the check's name as GitHub reports it, and may hold <c>*</c> as a wildcard.
/// </summary>
public record CheckMayCancelSet(string Check, bool MayCancel, string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>
/// A person says a check may FAIL without blocking a merge, or takes that back (critterstack#88): a <c>continue-on-error</c> job expected to end
/// red, such as Marten's <c>ready-to-run (runtime-async watch)</c>. Wider than <see cref="CheckMayCancelSet"/>: any ending, a failure too. Such a
/// check never makes a PR or the default branch red and never holds up merge-on-green, and it is still shown wherever failed checks are. A
/// person's, like a stand-in: an agent able to set it could have its own PR read green on any failure. <paramref name="Check"/> is the check's
/// name as GitHub reports it, and may hold <c>*</c> as a wildcard.
/// </summary>
public record CheckMayFailSet(string Check, bool MayFail, string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>
/// A person turned the repository's CI off on purpose, or back on: with it off, nothing waits for checks that will never run.
/// Whoever works a node there proves the change with the repository's commit gate instead. A person's: an agent able to set it
/// could have its own PR merged with nothing run.
/// </summary>
public record RepositoryCiModeSet(bool Off, string? Reason, string By, DateTimeOffset At, string? RelayedBy = null) : Plans.IRelayedDecision;

/// <summary>A repository's CI turned off on purpose: who, when and why.</summary>
public record RepositoryCiOff(string? Reason, string By, DateTimeOffset At, string? RelayedBy = null);

/// <summary>
/// A repository's CI off, as a node carries it: the person's word, and the commit gate a worker proves its change
/// with instead, with the declared hint for running only the part of it a change needs.
/// </summary>
public record CiOffView(string? Reason, string By, DateTimeOffset At, string? Gate = null, string? GateCommand = null, string? Scope = null, string? RelayedBy = null)
{
    public static CiOffView? Of(RepositoryRecord? repository)
    {
        if (repository?.CiOff is not { } off) return null;
        var gate = repository.Gates.FirstOrDefault(x => x.Role == Gates.RepositoryGateRoles.Commit);
        return new CiOffView(off.Reason, off.By, off.At, gate?.Name, gate?.Command, gate?.Scope, off.RelayedBy);
    }

    /// <summary>What the card's PR line says.</summary>
    public string Sentence => $"CI is off on purpose, set by {By}{(Reason is { Length: > 0 } why ? $": {why}" : "")}";
}

/// <summary>
/// How this repository packs its packages to a local folder feed: the command for a publish node on a
/// folder feed, so a pack is a build and never an agent's judgement. <paramref name="Command"/> carries <c>{version}</c> and
/// <c>{feed}</c>, filled with the <c>-local.N</c> version and the feed folder. Agents record it (a worker that worked out how,
/// once); no person's OK is needed (decided 2026-11-05), since an agent can already run anything in its worktree. Re-declaring
/// replaces it.
/// </summary>
/// <param name="Cwd">Where it runs, relative to the checkout's root; null for the root.</param>
/// <param name="Packages">What it packs, in the declaring agent's words; null for "whatever this repository publishes".</param>
public record RepositoryPackDeclared(string Command, string? Cwd, IReadOnlyList<string>? Packages, string By, DateTimeOffset At, TimeSpan? Timeout = null);

/// <summary>A repository's way of packing, on the record.</summary>
public record RepositoryPack(string Command, string? Cwd, IReadOnlyList<string> Packages, string By, DateTimeOffset At, TimeSpan? Timeout = null)
{
    public const string VersionToken = "{version}";
    public const string FeedToken = "{feed}";

    /// <summary>The command with the version and the feed folder filled in.</summary>
    public string Render(string version, string feed) => Command.Replace(VersionToken, version).Replace(FeedToken, feed);
}

/// <summary>
/// A per-machine setting earlier versions recorded on a repository. Nothing appends it now and it changes nothing: it stays so a
/// stream that carries one still loads.
/// </summary>
public record RepositoryRunnerLaunchSet(string Host, string Checkout, string Launcher, int Parallel, string? AgentArgs, string By, DateTimeOffset At);

/// <summary>A gate on the record. critterstack never RUNS one — see <see cref="RepositoryGateDeclared"/>.</summary>
public record RepositoryGate(string Name, string Command, IReadOnlyList<string> Composes, string? Description,
    string? Role = null, string? Checkout = null, TimeSpan? Timeout = null, string? StandsInBy = null, DateTimeOffset? StandsInAt = null,
    string? Scope = null)
{
    public bool StandsIn => StandsInBy is not null;

    public bool Primary => Checkout == Gates.RepositoryGateCheckouts.Primary;
}

public record RepositoryDependencyDeclared(string DependsOn, string? Reason, string By, DateTimeOffset At);

public record RepositoryDependencyRetracted(string DependsOn, string By, DateTimeOffset At);

/// <summary>A markdown memory attached to the repository. Append-only — memories accrete,
/// they are never edited in place.</summary>
public record RepositoryNoteAdded(string Markdown, string By, DateTimeOffset At);

/// <summary>Out of the active set; the stream — and every memory on it — stays.</summary>
public record RepositoryArchived(string By, DateTimeOffset At);

public record RepositoryNote(string Markdown, string By, DateTimeOffset At);

/// <summary>
/// One repository, as both the write model the handler decides against and the inline
/// snapshot the read side loads — the same dual role <c>PlanRecord</c> plays for plans.
/// </summary>
public class RepositoryRecord
{
    public const string DefaultHost = "github.com";

    public static string KeyFor(string slug) => $"repo/{slug}";

    /// <summary>"repo/{owner}/{name}" — the stream key.</summary>
    public string Id { get; set; } = null!;

    /// <summary>`owner/name` — the same shape issue refs already use.</summary>
    public string Slug { get; set; } = null!;

    public string Host { get; set; } = DefaultHost;
    public string? Description { get; set; }
    public string? DefaultBranch { get; set; }

    /// <summary>NuGet package ids this repository publishes.</summary>
    public List<string> Publishes { get; set; } = new();

    /// <summary>NuGet package ids this repository consumes from its upstreams.</summary>
    public List<string> Consumes { get; set; } = new();

    /// <summary>CI workflow / check names expected to gate this repository.</summary>
    public List<string> CiWorkflows { get; set; } = new();

    /// <summary>The checks a person said may end cancelled or timed out without blocking a merge (critterstack#44); <c>*</c> is a wildcard.</summary>
    public List<string> MayCancelChecks { get; set; } = new();

    /// <summary>The checks a person said may fail, with any ending, without blocking a merge or turning a branch red (critterstack#88); <c>*</c> is a wildcard.</summary>
    public List<string> MayFailChecks { get; set; } = new();

    /// <summary>How merge-when-green merges its pull requests (critterstack#39); null for a merge commit.</summary>
    public string? MergeMethod { get; set; }

    /// <summary>Repository-specific gates an agent runs locally, by name.</summary>
    public List<RepositoryGate> Gates { get; set; } = new();

    /// <summary>How it packs to a local folder feed, or null when nobody has said yet.</summary>
    public RepositoryPack? Pack { get; set; }

    /// <summary>Set while a person has the repository's CI off on purpose; null means CI is on and watched.</summary>
    public RepositoryCiOff? CiOff { get; set; }

    /// <summary>Slugs of repositories this one depends on, with the asserted reason.</summary>
    public Dictionary<string, string?> DependsOn { get; set; } = new();

    public List<RepositoryNote> Notes { get; set; } = new();

    public bool Archived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string LastChangedBy { get; set; } = null!;

    /// <summary>How many events the stream holds — a cheap "has it changed".</summary>
    public int Version { get; set; }

    public void Apply(RepositoryRegistered e)
    {
        Id = KeyFor(e.Slug);
        Slug = e.Slug;
        Host = e.Host;
        Description = e.Description;
        Archived = false;
        CreatedAt = e.At;
        touch(e.By, e.At);
    }

    public void Apply(RepositoryDetailsChanged e)
    {
        if (e.Description is not null) Description = e.Description;
        if (e.DefaultBranch is not null) DefaultBranch = e.DefaultBranch;
        touch(e.By, e.At);
    }

    public void Apply(PackagePublicationDeclared e)
    {
        if (!Publishes.Contains(e.PackageId)) Publishes.Add(e.PackageId);
        touch(e.By, e.At);
    }

    public void Apply(PackageConsumptionDeclared e)
    {
        if (!Consumes.Contains(e.PackageId)) Consumes.Add(e.PackageId);
        touch(e.By, e.At);
    }

    public void Apply(PackageDeclarationRetracted e)
    {
        Publishes.Remove(e.PackageId);
        Consumes.Remove(e.PackageId);
        touch(e.By, e.At);
    }

    public void Apply(CiWorkflowDeclared e)
    {
        if (!CiWorkflows.Contains(e.Workflow)) CiWorkflows.Add(e.Workflow);
        touch(e.By, e.At);
    }

    public void Apply(CiWorkflowRetracted e)
    {
        CiWorkflows.Remove(e.Workflow);
        touch(e.By, e.At);
    }

    public void Apply(RepositoryGateDeclared e)
    {
        var kept = Gates.FirstOrDefault(x => x.Name == e.Name && x.Command == e.Command && x.Checkout == e.Checkout);
        Gates.RemoveAll(x => x.Name == e.Name);
        Gates.Add(new RepositoryGate(e.Name, e.Command, e.Composes, e.Description, e.Role, e.Checkout, e.Timeout, kept?.StandsInBy, kept?.StandsInAt, e.Scope));
        Gates.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        touch(e.By, e.At);
    }

    public void Apply(RepositoryGateStandIn e)
    {
        var at = Gates.FindIndex(x => x.Name == e.Name);
        if (at >= 0) Gates[at] = Gates[at] with { StandsInBy = e.StandsIn ? e.By : null, StandsInAt = e.StandsIn ? e.At : null };
        touch(e.By, e.At);
    }

    public void Apply(RepositoryMergeMethodDeclared e)
    {
        MergeMethod = e.Method;
        touch(e.By, e.At);
    }

    public void Apply(CheckMayCancelSet e)
    {
        MayCancelChecks.RemoveAll(x => string.Equals(x, e.Check, StringComparison.Ordinal));
        if (e.MayCancel) MayCancelChecks.Add(e.Check);
        touch(e.By, e.At);
    }

    public void Apply(CheckMayFailSet e)
    {
        MayFailChecks.RemoveAll(x => string.Equals(x, e.Check, StringComparison.Ordinal));
        if (e.MayFail) MayFailChecks.Add(e.Check);
        touch(e.By, e.At);
    }

    public void Apply(RepositoryCiModeSet e)
    {
        CiOff = e.Off ? new RepositoryCiOff(e.Reason, e.By, e.At, e.RelayedBy) : null;
        touch(e.By, e.At);
    }

    public void Apply(RepositoryRunnerLaunchSet e)
    {
    }

    public void Apply(RepositoryPackDeclared e)
    {
        Pack = new RepositoryPack(e.Command, e.Cwd, e.Packages ?? [], e.By, e.At, e.Timeout);
        touch(e.By, e.At);
    }

    public void Apply(RepositoryGateRetracted e)
    {
        Gates.RemoveAll(x => x.Name == e.Name);
        touch(e.By, e.At);
    }

    public void Apply(RepositoryDependencyDeclared e)
    {
        DependsOn[e.DependsOn] = e.Reason;
        touch(e.By, e.At);
    }

    public void Apply(RepositoryDependencyRetracted e)
    {
        DependsOn.Remove(e.DependsOn);
        touch(e.By, e.At);
    }

    public void Apply(RepositoryNoteAdded e)
    {
        Notes.Add(new RepositoryNote(e.Markdown, e.By, e.At));
        touch(e.By, e.At);
    }

    public void Apply(RepositoryArchived e)
    {
        Archived = true;
        touch(e.By, e.At);
    }

    private void touch(string by, DateTimeOffset at)
    {
        LastChangedBy = by;
        UpdatedAt = at;
        Version++;
    }

    /// <summary>A working copy the handler applies candidate events to before deciding.</summary>
    /// <summary>A copy the handler folds a command's events onto. Every property, or the command's answer drops it
    /// (<c>CiOff</c> was dropped until 2026-11-12); <c>RepositoryCloneTests</c> fails for one left out.</summary>
    public RepositoryRecord Clone() => new()
    {
        Id = Id,
        Slug = Slug,
        Host = Host,
        Description = Description,
        DefaultBranch = DefaultBranch,
        Publishes = new List<string>(Publishes),
        Consumes = new List<string>(Consumes),
        CiWorkflows = new List<string>(CiWorkflows),
        MayCancelChecks = new List<string>(MayCancelChecks),
        MayFailChecks = new List<string>(MayFailChecks),
        MergeMethod = MergeMethod,
        Gates = new List<RepositoryGate>(Gates),
        Pack = Pack,
        CiOff = CiOff,
        DependsOn = new Dictionary<string, string?>(DependsOn),
        Notes = new List<RepositoryNote>(Notes),
        Archived = Archived,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        LastChangedBy = LastChangedBy,
        Version = Version
    };
}
