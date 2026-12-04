namespace CritterStack.Coordination.Memories;

// Memories (decided 2026-09-11): the ASSERTED half of agent memory, general rather
// than session-only — the shape issue #4 describes the session slice of. One stream per memory,
// string identity like everything else in critterstack, fine-grained asserted events with By/At on
// every one. Scope is a FIELD, not part of the key, so re-filing is an event. Version history,
// diff and revert fall out of the stream; no versions table, no migration framework.
//
// This is the general shape the repository knowledge base was the first instance of: a
// RepositoryNoteAdded is now ALSO recorded as a memory with Repository scope, so one recall
// finds both, and the two never diverge into separate note systems.

/// <summary>What kind of thing a memory is — the vocabulary an agent files under.</summary>
public enum MemoryKind
{
    /// <summary>Something that was decided, and why.</summary>
    Decision,

    /// <summary>A trap: something that failed in a non-obvious way.</summary>
    Gotcha,

    /// <summary>How things are done here.</summary>
    Convention,

    /// <summary>Steps to do a thing.</summary>
    HowTo,

    /// <summary>Reference material; the default.</summary>
    Reference,

    /// <summary>Something still to do.</summary>
    Todo
}

/// <summary>Where a memory applies. Mirrors the coordination model rather than a generic
/// workspace/project pair: a repository, a plan, a session, or everywhere.</summary>
public enum MemoryScopeKind
{
    Global,
    Repository,
    Plan,
    Session
}

/// <summary>A scope and the key that names it — a repository slug, a plan slug, a session id;
/// null for <see cref="MemoryScopeKind.Global"/>.</summary>
public record MemoryScope(MemoryScopeKind Kind, string? Key)
{
    public static readonly MemoryScope Global = new(MemoryScopeKind.Global, null);

    public static MemoryScope Repository(string slug) => new(MemoryScopeKind.Repository, slug);
    public static MemoryScope Plan(string slug) => new(MemoryScopeKind.Plan, slug);
    public static MemoryScope Session(string id) => new(MemoryScopeKind.Session, id);

    /// <summary>"global", "repository/jasperfx/marten", "plan/search-parity", "session/abc" —
    /// one string a filter can compare.</summary>
    public string Path => Kind == MemoryScopeKind.Global
        ? "global"
        : $"{Kind.ToString().ToLowerInvariant()}/{Key}";

    /// <summary>The inverse of <see cref="Path"/> — how a REST filter names a scope in one string.</summary>
    public static bool TryParsePath(string? path, out MemoryScope? scope, out string? error)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            scope = null;
            error = null;
            return true;
        }

        var slash = path.IndexOf('/');
        return slash < 0
            ? TryParse(path, null, out scope, out error)
            : TryParse(path[..slash], path[(slash + 1)..], out scope, out error);
    }

    /// <summary>
    /// Parse the two strings a scope crosses MCP and REST as. A blank kind is "not given" and
    /// yields no scope and no error; the caller decides the default. A kind that is not one of
    /// the four, a global with a key, or a keyed kind without one is an error, worded for the
    /// caller. The one place the vocabulary is spelled, for the handler and the tools alike.
    /// </summary>
    public static bool TryParse(string? kind, string? key, out MemoryScope? scope, out string? error)
    {
        scope = null;
        error = null;
        if (string.IsNullOrWhiteSpace(kind)) return true;

        if (!Enum.TryParse<MemoryScopeKind>(kind.Trim(), ignoreCase: true, out var parsed))
        {
            error = $"scope '{kind}' must be one of global, repository, plan, session";
            return false;
        }

        var trimmedKey = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
        if (parsed == MemoryScopeKind.Global)
        {
            if (trimmedKey is not null)
            {
                error = "a global memory takes no scope key";
                return false;
            }

            scope = Global;
            return true;
        }

        if (trimmedKey is null)
        {
            error = $"a {parsed.ToString().ToLowerInvariant()} scope needs a key — the repository slug, plan slug or session id";
            return false;
        }

        scope = new MemoryScope(parsed, trimmedKey);
        return true;
    }
}

/// <summary>A memory came into being. <paramref name="Immutable"/> is memorizer's "record"
/// archetype — a memory that may be archived but never revised, for facts that were true at a
/// moment (a decision, an incident) rather than living documents.</summary>
public record MemoryRecorded(
    string MemoryId,
    string Title,
    string Body,
    MemoryKind Kind,
    string[] Tags,
    MemoryScope Scope,
    double Confidence,
    string Source,
    bool Immutable,
    string By,
    DateTimeOffset At);

/// <summary>Null members keep their current value — a revision is a merge. The stream keeps
/// every prior version; the snapshot holds the latest.</summary>
public record MemoryRevised(
    string? Title,
    string? Body,
    string[]? Tags,
    MemoryKind? Kind,
    double? Confidence,
    string Reason,
    string By,
    DateTimeOffset At);

/// <summary>Moved to another scope.</summary>
public record MemoryRefiled(MemoryScope Scope, string By, DateTimeOffset At);

/// <summary>A typed edge to another memory ("example-of", "supersedes", "explains").
/// Recorded on the source memory's stream only; readable from both ends through the reader.</summary>
public record MemoryLinked(string TargetId, string Relationship, string By, DateTimeOffset At);

/// <summary>Hidden from recall by default; the stream stays.</summary>
public record MemoryArchived(string Reason, string By, DateTimeOffset At);

public record MemoryRestored(string By, DateTimeOffset At);

public record MemoryLink(string TargetId, string Relationship, string By, DateTimeOffset At);

/// <summary>
/// One memory, as both the write model the handler decides against and the inline snapshot the
/// read side loads and the full-text index covers — the dual role <c>RepositoryRecord</c> plays.
/// </summary>
public class MemoryRecord
{
    public static string KeyFor(string memoryId) => $"memory/{memoryId}";

    /// <summary>"memory/{memoryId}" — the stream key.</summary>
    public string Id { get; set; } = null!;

    /// <summary>The caller-facing id, the part after "memory/".</summary>
    public string MemoryId { get; set; } = null!;

    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public MemoryKind Kind { get; set; } = MemoryKind.Reference;
    public List<string> Tags { get; set; } = new();

    /// <summary>The tags as one space-separated string, so the full-text index can cover them:
    /// an index over a member is an index over one JSON value, and a list is not one.</summary>
    public string TagsText { get; set; } = "";

    /// <summary>The scope, flattened so a query can filter on either half without a nested
    /// member expression.</summary>
    public MemoryScopeKind ScopeKind { get; set; } = MemoryScopeKind.Global;

    public string? ScopeKey { get; set; }

    /// <summary>See <see cref="MemoryScope.Path"/>.</summary>
    public string ScopePath { get; set; } = "global";

    public double Confidence { get; set; } = 1.0;

    /// <summary>Who or what produced it: "agent", "human", "repository-note".</summary>
    public string Source { get; set; } = "agent";

    public bool Immutable { get; set; }
    public bool Archived { get; set; }
    public List<MemoryLink> Links { get; set; } = new();

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string LastChangedBy { get; set; } = null!;

    /// <summary>How many events the stream holds; also the revision number a caller sees.</summary>
    public int Version { get; set; }

    public MemoryScope Scope => new(ScopeKind, ScopeKey);

    public void Apply(MemoryRecorded e)
    {
        SetIdentity(e.MemoryId);
        Title = e.Title;
        Body = e.Body;
        Kind = e.Kind;
        setTags(e.Tags);
        setScope(e.Scope);
        Confidence = e.Confidence;
        Source = e.Source;
        Immutable = e.Immutable;
        Archived = false;
        CreatedAt = e.At;
        touch(e.By, e.At);
    }

    public void Apply(MemoryRevised e)
    {
        if (e.Title is not null) Title = e.Title;
        if (e.Body is not null) Body = e.Body;
        if (e.Tags is not null) setTags(e.Tags);
        if (e.Kind is not null) Kind = e.Kind.Value;
        if (e.Confidence is not null) Confidence = e.Confidence.Value;
        touch(e.By, e.At);
    }

    public void Apply(MemoryRefiled e)
    {
        setScope(e.Scope);
        touch(e.By, e.At);
    }

    public void Apply(MemoryLinked e)
    {
        if (!Links.Any(x => x.TargetId == e.TargetId && x.Relationship == e.Relationship))
        {
            Links.Add(new MemoryLink(e.TargetId, e.Relationship, e.By, e.At));
        }

        touch(e.By, e.At);
    }

    public void Apply(MemoryArchived e)
    {
        Archived = true;
        touch(e.By, e.At);
    }

    public void Apply(MemoryRestored e)
    {
        Archived = false;
        touch(e.By, e.At);
    }

    /// <summary>The recorded event carries the id so the snapshot can set its own identity
    /// from the events alone, the way <c>RepositoryRegistered</c> carries the slug.</summary>
    public void SetIdentity(string memoryId)
    {
        MemoryId = memoryId;
        Id = KeyFor(memoryId);
    }

    private void setTags(IEnumerable<string> tags)
    {
        Tags = tags
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct()
            .ToList();
        TagsText = string.Join(' ', Tags);
    }

    private void setScope(MemoryScope scope)
    {
        ScopeKind = scope.Kind;
        ScopeKey = scope.Key;
        ScopePath = scope.Path;
    }

    private void touch(string by, DateTimeOffset at)
    {
        LastChangedBy = by;
        UpdatedAt = at;
        Version++;
    }

    /// <summary>A working copy the handler applies candidate events to before deciding.</summary>
    public MemoryRecord Clone() => new()
    {
        Id = Id,
        MemoryId = MemoryId,
        Title = Title,
        Body = Body,
        Kind = Kind,
        Tags = new List<string>(Tags),
        TagsText = TagsText,
        ScopeKind = ScopeKind,
        ScopeKey = ScopeKey,
        ScopePath = ScopePath,
        Confidence = Confidence,
        Source = Source,
        Immutable = Immutable,
        Archived = Archived,
        Links = new List<MemoryLink>(Links),
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        LastChangedBy = LastChangedBy,
        Version = Version
    };
}
