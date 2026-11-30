using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Stoat.Coordination.Memories;
using Wolverine;

namespace Stoat.Coordination;

/// <summary>
/// Memories over MCP (stoat#37): what an agent learned, recorded once with provenance and
/// recalled by any later session. Reads come from <see cref="IMemoryReader"/> and
/// <see cref="IMemorySearch"/>; every write is a command through Wolverine to
/// <see cref="MemoryHandler"/>, exactly as the plan and repository tools work. The tool
/// descriptions carry the one piece of guidance an agent needs and cannot infer: a note on a
/// claim (<c>report_node</c>) is about THIS node right now; a memory is for the NEXT session.
/// </summary>
[McpServerToolType]
public partial class MemoryTools
{
    // Enums as their names: an agent reads "kind": "gotcha", never "kind": 1.
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static string toJson(object value) => JsonSerializer.Serialize(value, jsonOptions);

    private const string ScopeDescription =
        "Where the memory applies: 'global', 'repository', 'plan' or 'session'. Default global.";

    private const string ScopeKeyDescription =
        "The scope's key — the repository slug (owner/name), plan slug or session id. Required " +
        "for every scope but global.";

    private const string KindDescription =
        "What it is: 'decision', 'gotcha', 'convention', 'how-to', 'reference' (default) or 'todo'.";

    // ------------------------------------------------------------------------------------------
    // Reads
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "recall")]
    [Description(
        "Search memories by free text, best match first — what earlier sessions learned about " +
        "this repository, plan or topic. Call it BEFORE starting on a node and before asking a " +
        "question a previous agent may already have answered. Each hit says which legs matched " +
        "it ('lexical' today; 'vector' when semantic recall is configured). Narrow by scope and " +
        "tags; archived memories are left out unless asked for.")]
    public static async Task<string> Recall(
        IMemorySearch search,
        [Description("What you are looking for, in plain words. Every word must match.")] string query,
        [Description(ScopeDescription + " Omit to search every scope.")] string? scope = null,
        [Description(ScopeKeyDescription)] string? scopeKey = null,
        [Description("Only memories carrying every one of these tags.")] string[]? tags = null,
        [Description("Most hits to return (default 10, max 100).")] int limit = 10,
        [Description("Include archived memories.")] bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        if (!MemoryScope.TryParse(scope, scopeKey, out var parsed, out var scopeError)) return error(scopeError!);

        var hits = await search.SearchAsync(new MemoryQuery(query, parsed, tags, limit, includeArchived), cancellationToken);
        return toJson(new
        {
            query,
            scope = parsed?.Path,
            hits = hits.Select(h => new { h.Rank, h.MatchedBy, memory = summarize(h.Memory) }).ToArray()
        });
    }

    [McpServerTool(Name = "get_memory")]
    [Description(
        "One memory in full: title, body, kind, tags, scope, confidence, its links and the " +
        "memories that link to it — and, when asked, every version from its stream, oldest " +
        "first, with who changed it and why.")]
    public static async Task<string> GetMemory(
        IMemoryReader memories,
        IDocumentSessionFactory store,
        [Description("The memory id.")] string id,
        [Description("Also return the memory's history — every recorded, revised, refiled, linked, archived and restored event.")]
        bool includeHistory = false,
        CancellationToken cancellationToken = default)
    {
        var memory = await memories.FindAsync(id, cancellationToken);
        if (memory is null) return error($"no memory '{id}' — recall or list_memories shows what exists");

        var linkedFrom = await memories.LinkedToAsync(id, cancellationToken);
        var history = includeHistory ? await MemoryHistory.LoadAsync(store, id, cancellationToken) : null;

        return toJson(new
        {
            memory = detail(memory),
            linkedFrom = linkedFrom.Select(m => new
            {
                m.MemoryId,
                m.Title,
                relationships = m.Links.Where(l => l.TargetId == id).Select(l => l.Relationship).ToArray()
            }).ToArray(),
            history
        });
    }

    [McpServerTool(Name = "list_memories")]
    [Description(
        "Browse memories without a search term: filter by scope, kind and tags, newest change " +
        "first, paged. Use recall when you know what you are looking for and this when you want " +
        "to see what a repository, plan or session has accumulated.")]
    public static async Task<string> ListMemories(
        IMemoryReader memories,
        [Description(ScopeDescription + " Omit for every scope.")] string? scope = null,
        [Description(ScopeKeyDescription)] string? scopeKey = null,
        [Description(KindDescription + " Omit for every kind.")] string? kind = null,
        [Description("Only memories carrying every one of these tags.")] string[]? tags = null,
        [Description("1-based page (default 1).")] int page = 1,
        [Description("Memories per page (default 20, max 100).")] int pageSize = 20,
        [Description("Include archived memories.")] bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        if (!MemoryScope.TryParse(scope, scopeKey, out var parsed, out var scopeError)) return error(scopeError!);

        MemoryKind? parsedKind = null;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            if (!Enum.TryParse<MemoryKind>(kind.Replace("-", ""), ignoreCase: true, out var k))
                return error($"kind '{kind}' must be one of decision, gotcha, convention, how-to, reference, todo");
            parsedKind = k;
        }

        var found = await memories.ListAsync(new MemoryFilter(parsed, parsedKind, tags, includeArchived, page, pageSize), cancellationToken);
        return toJson(new { page, pageSize, memories = found.Select(summarize).ToArray() });
    }

    // ------------------------------------------------------------------------------------------
    // Writes — every one relays a command to MemoryHandler
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "record_memory")]
    [Description(
        "Record something the NEXT session should know: a decision and why, a gotcha, a " +
        "convention, a how-to. Not a progress note — that is report_node, and it is about the " +
        "node you hold right now. Give it a title a search would find, a body with the real " +
        "detail (markdown, code, commands), tags, and the scope it applies to. Recorded with who " +
        "and when; revisable later unless marked immutable.")]
    public static async Task<string> RecordMemory(
        IMessageBus bus,
        [Description("A short, searchable title — the thing this memory is about.")] string title,
        [Description("The memory itself, as markdown. Include enough that a stranger could act on it.")] string body,
        [Description("Your agent identity.")] string agent,
        [Description("An id to record it under (lower-case, digits, '-', '_', '.'). Omit to mint one from the title.")]
        string? id = null,
        [Description(KindDescription)] string? kind = null,
        [Description("Tags for later narrowing, e.g. ['codegen', 'ci'].")] string[]? tags = null,
        [Description(ScopeDescription)] string? scope = null,
        [Description(ScopeKeyDescription)] string? scopeKey = null,
        [Description("How sure you are, 0 to 1 (default 1).")] double? confidence = null,
        [Description("True for a record of something that happened (an incident, a decision as taken) — archivable, never revised.")]
        bool immutable = false,
        CancellationToken cancellationToken = default)
    {
        var memoryId = string.IsNullOrWhiteSpace(id) ? MintId(title) : id.Trim();
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new RecordMemory(memoryId, title, body, kind, tags, scope, scopeKey, confidence, "agent", immutable, agent),
            cancellationToken));
    }

    [McpServerTool(Name = "revise_memory")]
    [Description(
        "Change a memory's title, body, tags, kind or confidence. Only what you pass changes; the " +
        "rest keeps its value, and every earlier version stays on the memory's history. Refused " +
        "for an immutable memory — archive it and record a new one instead.")]
    public static async Task<string> ReviseMemory(
        IMessageBus bus,
        [Description("The memory id.")] string id,
        [Description("Your agent identity.")] string agent,
        [Description("New title, or omit to keep it.")] string? title = null,
        [Description("New body, or omit to keep it.")] string? body = null,
        [Description("New tag set (replaces the old one), or omit to keep it.")] string[]? tags = null,
        [Description(KindDescription + " Omit to keep it.")] string? kind = null,
        [Description("New confidence, 0 to 1, or omit to keep it.")] double? confidence = null,
        [Description("Why — one line, recorded on the revision.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new ReviseMemory(id, title, body, tags, kind, confidence, reason, agent), cancellationToken));
    }

    [McpServerTool(Name = "refile_memory")]
    [Description("Move a memory to another scope — from a session to its repository, say, once it turns out to be about the repository.")]
    public static async Task<string> RefileMemory(
        IMessageBus bus,
        [Description("The memory id.")] string id,
        [Description("Where it now applies: 'global', 'repository', 'plan' or 'session'.")] string scope,
        [Description("Your agent identity.")] string agent,
        [Description(ScopeKeyDescription)] string? scopeKey = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new RefileMemory(id, scope, scopeKey, agent), cancellationToken));
    }

    [McpServerTool(Name = "link_memories")]
    [Description(
        "Connect two memories with a typed edge — 'example-of', 'supersedes', 'explains', " +
        "'contradicts'. Recorded on the first memory; readable from both. The target must exist.")]
    public static async Task<string> LinkMemories(
        IMessageBus bus,
        [Description("The memory the edge starts from.")] string id,
        [Description("The memory it points to.")] string targetId,
        [Description("The relationship, e.g. 'example-of'.")] string relationship,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new LinkMemories(id, targetId, relationship, agent), cancellationToken));
    }

    [McpServerTool(Name = "archive_memory")]
    [Description("Hide a memory from recall and listings. Its history stays, and restore_memory brings it back.")]
    public static async Task<string> ArchiveMemory(
        IMessageBus bus,
        [Description("The memory id.")] string id,
        [Description("Your agent identity.")] string agent,
        [Description("Why — 'stale', 'superseded by <id>', 'wrong'.")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new ArchiveMemory(id, reason, agent), cancellationToken));
    }

    [McpServerTool(Name = "restore_memory")]
    [Description("Bring an archived memory back into recall and listings.")]
    public static async Task<string> RestoreMemory(
        IMessageBus bus,
        [Description("The memory id.")] string id,
        [Description("Your agent identity.")] string agent,
        CancellationToken cancellationToken = default)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(new RestoreMemory(id, agent), cancellationToken));
    }

    // ------------------------------------------------------------------------------------------
    // Reactive: park until a memory lands in a scope (stoat#39)
    // ------------------------------------------------------------------------------------------

    [McpServerTool(Name = "await_memories")]
    [Description(
        "Block until a memory is recorded or changed in a scope — how an agent working a " +
        "repository hears what another session just learned about it, without calling recall in " +
        "a loop. Pass the repository slug of the node you hold (or a plan slug, session id, or " +
        "global). Returns 'memories' with what arrived after `since`, or 'timeout'. Wakes on " +
        "the store's own event relay, with a 5-second backstop tick.")]
    public static async Task<string> AwaitMemories(
        IMemoryReader memories,
        MemoryChangeSignal signal,
        [Description("Where to listen: 'global', 'repository', 'plan' or 'session'.")] string scope,
        [Description(ScopeKeyDescription)] string? scopeKey = null,
        [Description("ISO-8601 instant; only memories changed after it count. Default: now.")] string? since = null,
        [Description("Seconds to wait before giving up (default 240, under a client's usual tool-call timeout; max 3600). Call again on a timeout.")] int timeoutSeconds = 240,
        CancellationToken cancellationToken = default)
    {
        if (!MemoryScope.TryParse(scope, scopeKey, out var parsed, out var scopeError)) return error(scopeError!);
        if (parsed is null) return error("scope is required — 'global', 'repository', 'plan' or 'session'");

        DateTimeOffset after;
        if (string.IsNullOrWhiteSpace(since)) after = DateTimeOffset.UtcNow;
        else if (!DateTimeOffset.TryParse(since, null, System.Globalization.DateTimeStyles.AssumeUniversal, out after))
            return error($"since '{since}' is not an ISO-8601 instant");

        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 1, 3600));

        while (true)
        {
            // Taken BEFORE the read, so a change landing between the read and the wait still wakes us.
            var changed = signal.Changed;

            var arrived = (await memories.ListAsync(new MemoryFilter(parsed, IncludeArchived: true, PageSize: 100), cancellationToken))
                .Where(m => m.UpdatedAt > after)
                .OrderBy(m => m.UpdatedAt)
                .ToArray();

            if (arrived.Length > 0)
            {
                return toJson(new { outcome = "memories", scope = parsed.Path, since = after, memories = arrived.Select(summarize).ToArray() });
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                return toJson(new { outcome = "timeout", scope = parsed.Path, since = after, waitedSeconds = timeoutSeconds });
            }

            // Wake on the next memory event, or on the backstop tick — never past the deadline.
            // A pulse about another scope is not ours; loop and wait again without a read.
            var remaining = deadline - DateTimeOffset.UtcNow;
            var tick = remaining < TimeSpan.FromSeconds(5) ? remaining : TimeSpan.FromSeconds(5);
            var pulsed = await MemoryChangeSignal.WaitAsync(
                changed, tick < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : tick, cancellationToken);
            if (pulsed is not null && pulsed != parsed.Path && DateTimeOffset.UtcNow < deadline)
            {
                continue;
            }
        }
    }

    // ------------------------------------------------------------------------------------------

    /// <summary>
    /// "codegen-is-static-in-ci-3f9a": the title slugged, cut to 60 characters, with four hex
    /// characters so two agents recording the same title in the same second do not collide on
    /// one stream and have the second refused as "already exists".
    /// </summary>
    public static string MintId(string title)
    {
        var slug = SlugPattern().Replace((title ?? "").Trim().ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > 60) slug = slug[..60].TrimEnd('-');
        if (slug.Length == 0) slug = "memory";
        return $"{slug}-{Guid.NewGuid():N}"[..(slug.Length + 5)];
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugPattern();

    private static object summarize(MemoryRecord m) => new
    {
        id = m.MemoryId,
        m.Title,
        m.Kind,
        m.Tags,
        scope = m.ScopePath,
        m.Confidence,
        m.Immutable,
        m.Archived,
        m.UpdatedAt,
        m.LastChangedBy
    };

    private static object detail(MemoryRecord m) => new
    {
        id = m.MemoryId,
        m.Title,
        m.Body,
        m.Kind,
        m.Tags,
        scope = m.ScopePath,
        m.Confidence,
        m.Source,
        m.Immutable,
        m.Archived,
        m.Links,
        m.CreatedAt,
        m.UpdatedAt,
        m.LastChangedBy,
        m.Version
    };

    /// <summary>A memory command's answer: the record as it now is, or the refusal.</summary>
    private static string relay(MemoryCommandResult result)
        => result.Succeeded
            ? toJson(new { changed = result.EventsAppended > 0, eventsRecorded = result.EventsAppended, memory = detail(result.Memory!) })
            : toJson(new { error = result.NotFound ? "no such memory" : "refused", errors = result.Errors });

    private static string error(string message) => toJson(new { error = message });
}
