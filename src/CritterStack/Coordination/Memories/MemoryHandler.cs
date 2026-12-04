using JasperFx.Events;
using Wolverine.Persistence.EventSourcing;

namespace CritterStack.Coordination.Memories;

// Commands — one per memory decision. MemoryRecordId is the stream key, named so [WriteModel]
// finds the identity by convention. `By` is who is asserting: an agent's name over MCP, a user
// string over REST. Kind and scope arrive as strings because they cross MCP and REST as
// strings; the handler parses and refuses by name.

public record RecordMemory(
    string Id,
    string Title,
    string Body,
    string? Kind,
    string[]? Tags,
    string? ScopeKind,
    string? ScopeKey,
    double? Confidence,
    string? Source,
    bool Immutable,
    string By)
{
    public string MemoryRecordId => MemoryRecord.KeyFor(Id);
}

/// <summary>Null members keep their current value.</summary>
public record ReviseMemory(
    string Id,
    string? Title,
    string? Body,
    string[]? Tags,
    string? Kind,
    double? Confidence,
    string? Reason,
    string By)
{
    public string MemoryRecordId => MemoryRecord.KeyFor(Id);
}

public record RefileMemory(string Id, string ScopeKind, string? ScopeKey, string By)
{
    public string MemoryRecordId => MemoryRecord.KeyFor(Id);
}

public record LinkMemories(string Id, string TargetId, string Relationship, string By)
{
    public string MemoryRecordId => MemoryRecord.KeyFor(Id);
}

public record ArchiveMemory(string Id, string? Reason, string By)
{
    public string MemoryRecordId => MemoryRecord.KeyFor(Id);
}

public record RestoreMemory(string Id, string By)
{
    public string MemoryRecordId => MemoryRecord.KeyFor(Id);
}

public record MemoryCommandResult(
    MemoryRecord? Memory, IReadOnlyList<string> Errors, int EventsAppended, bool NotFound = false)
{
    public bool Succeeded => Errors.Count == 0;

    public static MemoryCommandResult Refused(params string[] errors) => new(null, errors, 0);

    public static MemoryCommandResult NoSuchMemory(string id)
        => new(null, [$"no memory '{id}' — recall or list_memories shows what exists"], 0, NotFound: true);
}

/// <summary>
/// The memory decisions, in the repository handler's mould: <c>[WriteModel]</c> hands over the
/// stream, the handler validates, appends only what is news. A record that changes nothing
/// appends nothing, so an agent can assert idempotently without reading first.
/// </summary>
public static class MemoryHandler
{
    public const int MaxTitleLength = 200;

    public static MemoryCommandResult Handle(
        RecordMemory command, [WriteModel(Required = false)] IEventStream<MemoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is { Archived: false } existing)
        {
            return MemoryCommandResult.Refused(
                $"memory '{existing.MemoryId}' already exists — revise_memory to change it");
        }

        var errors = new List<string>();
        validateId(command.Id, errors);
        requireBy(command.By, errors);
        if (string.IsNullOrWhiteSpace(command.Title)) errors.Add("a memory needs a title");
        else if (command.Title.Trim().Length > MaxTitleLength) errors.Add($"title must be {MaxTitleLength} characters or fewer");
        if (string.IsNullOrWhiteSpace(command.Body)) errors.Add("a memory needs a body");

        var kind = parseKind(command.Kind, errors) ?? MemoryKind.Reference;
        var scope = parseScope(command.ScopeKind, command.ScopeKey, errors) ?? MemoryScope.Global;
        var confidence = validateConfidence(command.Confidence, errors) ?? 1.0;
        if (errors.Count > 0) return MemoryCommandResult.Refused([.. errors]);

        var source = string.IsNullOrWhiteSpace(command.Source) ? "agent" : command.Source.Trim();

        return commit(stream, [
            new MemoryRecorded(command.Id, command.Title.Trim(), command.Body.Trim(), kind,
                command.Tags ?? [], scope, confidence, source, command.Immutable, command.By, now)
        ]);
    }

    public static MemoryCommandResult Handle(
        ReviseMemory command, [WriteModel(Required = false)] IEventStream<MemoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } memory)
            return MemoryCommandResult.NoSuchMemory(command.Id);

        if (memory.Immutable)
        {
            return MemoryCommandResult.Refused(
                $"memory '{memory.MemoryId}' is a record, not a document — it can be archived, " +
                "or a new memory can supersede it, but it is never revised");
        }

        var errors = new List<string>();
        requireBy(command.By, errors);
        var title = emptyToNull(command.Title);
        if (title is not null && title.Length > MaxTitleLength) errors.Add($"title must be {MaxTitleLength} characters or fewer");
        var body = emptyToNull(command.Body);
        var kind = parseKind(command.Kind, errors);
        var confidence = validateConfidence(command.Confidence, errors);
        if (errors.Count > 0) return MemoryCommandResult.Refused([.. errors]);

        var tags = command.Tags;
        var same = (title is null || title == memory.Title)
                   && (body is null || body == memory.Body)
                   && (tags is null || tags.Select(normalizeTag).Where(t => t.Length > 0).Distinct().SequenceEqual(memory.Tags))
                   && (kind is null || kind == memory.Kind)
                   && (confidence is null || Math.Abs(confidence.Value - memory.Confidence) < 1e-9);
        if (same) return new MemoryCommandResult(memory, [], 0);

        var reason = emptyToNull(command.Reason) ?? "revised";
        return commit(stream, [new MemoryRevised(title, body, tags, kind, confidence, reason, command.By, now)], memory);
    }

    public static MemoryCommandResult Handle(
        RefileMemory command, [WriteModel(Required = false)] IEventStream<MemoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } memory)
            return MemoryCommandResult.NoSuchMemory(command.Id);

        var errors = new List<string>();
        requireBy(command.By, errors);
        var scope = parseScope(command.ScopeKind, command.ScopeKey, errors);
        if (errors.Count > 0 || scope is null) return MemoryCommandResult.Refused([.. errors]);

        if (scope == memory.Scope) return new MemoryCommandResult(memory, [], 0);

        return commit(stream, [new MemoryRefiled(scope, command.By, now)], memory);
    }

    public static async Task<MemoryCommandResult> Handle(
        LinkMemories command, [WriteModel(Required = false)] IEventStream<MemoryRecord> stream,
        IMemoryReader memories, DateTimeOffset now, CancellationToken ct)
    {
        if (stream.Aggregate is not { Archived: false } memory)
            return MemoryCommandResult.NoSuchMemory(command.Id);

        var errors = new List<string>();
        requireBy(command.By, errors);
        if (string.IsNullOrWhiteSpace(command.Relationship)) errors.Add("a link needs a relationship, like 'example-of' or 'supersedes'");
        if (string.IsNullOrWhiteSpace(command.TargetId)) errors.Add("a link needs a target memory id");
        else if (command.TargetId == command.Id) errors.Add("a memory cannot link to itself");
        if (errors.Count > 0) return MemoryCommandResult.Refused([.. errors]);

        var relationship = command.Relationship.Trim().ToLowerInvariant();
        if (memory.Links.Any(x => x.TargetId == command.TargetId && x.Relationship == relationship))
            return new MemoryCommandResult(memory, [], 0);

        // The target has to exist — a link to nothing would be an edge recall could never follow,
        // and refusing by name is cheaper than a dangling reference nobody notices.
        if (await memories.FindAsync(command.TargetId, ct) is null)
            return MemoryCommandResult.Refused($"no memory '{command.TargetId}' to link to");

        return commit(stream, [new MemoryLinked(command.TargetId, relationship, command.By, now)], memory);
    }

    public static MemoryCommandResult Handle(
        ArchiveMemory command, [WriteModel(Required = false)] IEventStream<MemoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: false } memory)
            return MemoryCommandResult.NoSuchMemory(command.Id);

        var errors = new List<string>();
        requireBy(command.By, errors);
        if (errors.Count > 0) return MemoryCommandResult.Refused([.. errors]);

        return commit(stream, [new MemoryArchived(emptyToNull(command.Reason) ?? "archived", command.By, now)], memory);
    }

    public static MemoryCommandResult Handle(
        RestoreMemory command, [WriteModel(Required = false)] IEventStream<MemoryRecord> stream,
        DateTimeOffset now)
    {
        if (stream.Aggregate is not { Archived: true } memory)
        {
            return stream.Aggregate is null
                ? MemoryCommandResult.NoSuchMemory(command.Id)
                : new MemoryCommandResult(stream.Aggregate, [], 0);
        }

        var errors = new List<string>();
        requireBy(command.By, errors);
        if (errors.Count > 0) return MemoryCommandResult.Refused([.. errors]);

        return commit(stream, [new MemoryRestored(command.By, now)], memory);
    }

    /// <summary>Builds the event a repository note folds forward into, so the repository handler
    /// and anything else that records a memory on someone's behalf agree on the shape.</summary>
    public static MemoryRecorded RecordedFromRepositoryNote(
        string memoryId, string slug, string markdown, string by, DateTimeOffset at)
    {
        var body = markdown.Trim();
        return new MemoryRecorded(memoryId, TitleFromMarkdown(body), body, MemoryKind.Convention,
            ["repository-note"], MemoryScope.Repository(slug), 1.0, "repository-note", false, by, at);
    }

    /// <summary>The first non-empty line, heading markers stripped, cut to the title budget.</summary>
    public static string TitleFromMarkdown(string markdown)
    {
        var line = markdown.Split('\n')
            .Select(l => l.Trim().TrimStart('#').Trim())
            .FirstOrDefault(l => l.Length > 0) ?? "note";
        return line.Length <= MaxTitleLength ? line : line[..MaxTitleLength];
    }

    /// <summary>Ids are minted by callers and must survive a URL and a stream key: lower-case
    /// letters, digits, '-', '_' and '.', no slash (the key is "memory/{id}"), no whitespace.</summary>
    private static void validateId(string id, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            errors.Add("a memory needs an id");
            return;
        }

        if (id.Length > 120 || id.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_' or '.')))
        {
            errors.Add($"id '{id}' must be lower-case letters, digits, '-', '_' or '.', up to 120 characters");
        }
    }

    private static MemoryKind? parseKind(string? kind, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(kind)) return null;
        if (Enum.TryParse<MemoryKind>(kind.Replace("-", ""), ignoreCase: true, out var parsed)) return parsed;

        errors.Add($"kind '{kind}' must be one of {string.Join(", ", Enum.GetNames<MemoryKind>().Select(n => n.ToLowerInvariant()))}");
        return null;
    }

    private static MemoryScope? parseScope(string? scopeKind, string? scopeKey, List<string> errors)
    {
        if (MemoryScope.TryParse(scopeKind, scopeKey, out var scope, out var error)) return scope;

        errors.Add(error!);
        return null;
    }

    private static double? validateConfidence(double? confidence, List<string> errors)
    {
        if (confidence is null) return null;
        if (confidence is < 0 or > 1) errors.Add("confidence must be between 0 and 1");
        return confidence;
    }

    private static void requireBy(string by, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(by)) errors.Add("'by' (who is asserting) is required");
    }

    private static string normalizeTag(string tag) => tag.Trim().ToLowerInvariant();

    private static string? emptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static MemoryCommandResult commit(
        IEventStream<MemoryRecord> stream, List<object> events, MemoryRecord? from = null)
    {
        var candidate = from?.Clone() ?? new MemoryRecord();
        foreach (var e in events) apply(candidate, e);

        stream.AppendMany(events);
        return new MemoryCommandResult(candidate, [], events.Count);
    }

    private static void apply(MemoryRecord record, object e)
    {
        switch (e)
        {
            case MemoryRecorded x: record.Apply(x); break;
            case MemoryRevised x: record.Apply(x); break;
            case MemoryRefiled x: record.Apply(x); break;
            case MemoryLinked x: record.Apply(x); break;
            case MemoryArchived x: record.Apply(x); break;
            case MemoryRestored x: record.Apply(x); break;
            default: throw new ArgumentOutOfRangeException(nameof(e), e.GetType().Name);
        }
    }
}
