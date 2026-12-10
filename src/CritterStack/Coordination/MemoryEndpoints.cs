using System.Text.RegularExpressions;
using CritterStack.Coordination.Memories;
using Wolverine;
using Wolverine.Http;

namespace CritterStack.Coordination;

// REST bodies. `by` is who is speaking — every memory event records it.

public record ReviseMemoryRequest(
    string? By, string? Title = null, string? Body = null, string[]? Tags = null, string? Kind = null,
    double? Confidence = null, string? Reason = null);

public record RefileMemoryRequest(string? By, string Scope, string? ScopeKey = null);

public record LinkMemoryRequest(string? By, string TargetId, string Relationship);

public record ArchiveMemoryRequest(string? By, string? Reason = null);

public record RestoreMemoryRequest(string? By);

/// <summary>A memory in a listing: everything but the body, plus the start of it.</summary>
public partial record MemorySummaryView(
    string Id, string Title, string Kind, IReadOnlyList<string> Tags, string Scope, double Confidence,
    bool Immutable, bool Archived, DateTimeOffset UpdatedAt, string LastChangedBy, string Excerpt)
{
    public static MemorySummaryView From(MemoryRecord m) => new(
        m.MemoryId, m.Title, MemoryWire.Kind(m.Kind), m.Tags, m.ScopePath, m.Confidence,
        m.Immutable, m.Archived, m.UpdatedAt, m.LastChangedBy, ExcerptOf(m.Body));

    /// <summary>
    /// The start of the body as a sentence, not as markdown: headings, fenced code and table rules
    /// are skipped, links keep their text, and emphasis, code ticks and list markers are dropped.
    /// A listing is for recognising a memory, and syntax is noise there.
    /// </summary>
    public static string ExcerptOf(string body)
    {
        var prose = new List<string>();
        var inFence = false;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("```"))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence || line.Length == 0 || line.StartsWith('#') || TableRule().IsMatch(line)) continue;
            prose.Add(line);
        }

        var flat = string.Join(' ', prose);
        flat = MarkdownLink().Replace(flat, "$1");
        flat = Emphasis().Replace(flat, "");
        flat = BlockMarker().Replace(flat, "$1");
        flat = Whitespace().Replace(flat.Replace('|', ' '), " ").Trim();
        return flat.Length <= 200 ? flat : flat[..200].TrimEnd() + "…";
    }

    [GeneratedRegex(@"^\|?[\s:|-]+\|?$")]
    private static partial Regex TableRule();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\*\*|__|`|~~")]
    private static partial Regex Emphasis();

    // A list, quote or numbered marker opening the line — or opening a joined line, mid-string.
    [GeneratedRegex(@"(^|\s)(?:[-*+>]|\d+\.)\s+")]
    private static partial Regex BlockMarker();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

/// <summary>One recall hit: its place in the ranking and which legs found it.</summary>
public record MemoryHitView(MemorySummaryView Memory, int Rank, IReadOnlyList<string> MatchedBy);

/// <summary>An edge, with the other end's title so a screen can name it without a second read.</summary>
public record MemoryLinkView(string Id, string Relationship, string? Title, bool Exists, bool Archived, string By, DateTimeOffset At);

/// <summary>One memory in full: the record, both directions of its links, and its stream.</summary>
public record MemoryDetailView(
    MemorySummaryView Summary, string Body, string Source, DateTimeOffset CreatedAt, int Version,
    IReadOnlyList<MemoryLinkView> Links, IReadOnlyList<MemoryLinkView> LinkedFrom,
    IReadOnlyList<MemoryHistoryEntry> History);

/// <summary>A memory command's 200: whether it changed anything, and the memory as it now stands.</summary>
public record MemoryChangedView(bool Changed, MemorySummaryView Memory);

/// <summary>200 with the memory, 404 for no such memory, 400 with the handler's reasons.</summary>
public union MemoryChangeOutcome(MemoryChangedView, NotFoundErrors, BadRequestErrors);

/// <summary>200 with the page of memories, 400 for a scope or kind that does not parse.</summary>
public union MemoryListOutcome(MemorySummaryView[], BadRequestErrors);

/// <summary>200 with the hits, best first; 400 for no query or a scope that does not parse.</summary>
public union MemorySearchOutcome(MemoryHitView[], BadRequestErrors);

/// <summary>
/// Memories over REST — the twins of <see cref="MemoryTools"/> for the memories screen,
/// over the same seams: <see cref="IMemoryReader"/> for listing, <see cref="IMemorySearch"/> for
/// the hybrid recall agents use, and every write a command to <see cref="MemoryHandler"/>.
/// </summary>
/// <remarks>
/// There is no delete. A memory is an event stream, so the verb is archive, which hides it from
/// recall and listings, keeps its history, and can be undone. A purge, for something that must not
/// be kept at all, needs a mechanism of its own, and is not this.
/// </remarks>
public static class MemoryEndpoints
{
    private const string DefaultBy = "critterstack-ui";

    /// <summary>
    /// Browse: <c>?scope=repository/jasperfx/marten&amp;kind=gotcha&amp;tag=ci&amp;tag=codegen&amp;archived=true&amp;page=1&amp;pageSize=50</c>,
    /// newest change first. Tags are AND-ed. 400 for a scope or kind that does not parse.
    /// </summary>
    [WolverineGet("/api/memories")]
    public static async Task<MemoryListOutcome> List(HttpRequest request, IMemoryReader memories)
    {
        var query = request.Query;
        if (!MemoryScope.TryParsePath(query["scope"].FirstOrDefault(), out var scope, out var scopeError))
            return new BadRequestErrors(scopeError!);
        if (!tryParseKind(query["kind"].FirstOrDefault(), out var kind, out var kindError))
            return new BadRequestErrors(kindError!);

        var found = await memories.ListAsync(new MemoryFilter(
            scope, kind, tags(request), flag(request, "archived"),
            number(request, "page") ?? 1, number(request, "pageSize") ?? 50), request.HttpContext.RequestAborted);

        return found.Select(MemorySummaryView.From).ToArray();
    }

    /// <summary>
    /// Recall, exactly as the <c>recall</c> tool runs it: <c>?q=…&amp;scope=…&amp;tag=…&amp;archived=true&amp;limit=20</c>,
    /// best match first, each hit naming the legs (lexical, vector) that found it.
    /// </summary>
    [WolverineGet("/api/memories/search")]
    public static async Task<MemorySearchOutcome> Search(HttpRequest request, IMemorySearch search)
    {
        var text = request.Query["q"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(text)) return new BadRequestErrors("'q' is required");
        if (!MemoryScope.TryParsePath(request.Query["scope"].FirstOrDefault(), out var scope, out var scopeError))
            return new BadRequestErrors(scopeError!);

        var hits = await search.SearchAsync(
            new MemoryQuery(text, scope, tags(request), Math.Clamp(number(request, "limit") ?? 20, 1, 100), flag(request, "archived")),
            request.HttpContext.RequestAborted);

        return hits.Select(h => new MemoryHitView(MemorySummaryView.From(h.Memory), h.Rank, h.MatchedBy)).ToArray();
    }

    /// <summary>The scopes, kinds and tags in use — the screen's filter choices. <c>?archived=true</c> counts archived ones too.</summary>
    [WolverineGet("/api/memories/facets")]
    public static Task<MemoryFacets> Facets(HttpRequest request, IMemoryReader memories)
        => memories.FacetsAsync(flag(request, "archived"), request.HttpContext.RequestAborted);

    /// <summary>One memory in full, with its links both ways and its whole history. Null (a 404) for a memory that is not here.</summary>
    [WolverineGet("/api/memories/{id}")]
    public static async Task<MemoryDetailView?> Find(
        string id, IMemoryReader memories, IDocumentSessionFactory store, CancellationToken ct)
    {
        var memory = await memories.FindAsync(id, ct);
        if (memory is null) return null;

        var links = new List<MemoryLinkView>();
        foreach (var link in memory.Links)
        {
            var target = await memories.FindAsync(link.TargetId, ct);
            links.Add(new MemoryLinkView(link.TargetId, link.Relationship, target?.Title, target is not null,
                target?.Archived ?? false, link.By, link.At));
        }

        var linkedFrom = (await memories.LinkedToAsync(id, ct))
            .SelectMany(source => source.Links.Where(l => l.TargetId == id).Select(l =>
                new MemoryLinkView(source.MemoryId, l.Relationship, source.Title, true, source.Archived, l.By, l.At)))
            .ToArray();

        return new MemoryDetailView(
            MemorySummaryView.From(memory), memory.Body, memory.Source, memory.CreatedAt, memory.Version,
            links, linkedFrom, await MemoryHistory.LoadAsync(store, id, ct));
    }

    [WolverinePost("/api/memories/{id}/revise")]
    public static async Task<MemoryChangeOutcome> Revise(string id, ReviseMemoryRequest request, IMessageBus bus, CancellationToken ct)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(new ReviseMemory(
            id, request.Title, request.Body, request.Tags, request.Kind, request.Confidence, request.Reason,
            request.By ?? DefaultBy), ct));
    }

    [WolverinePost("/api/memories/{id}/refile")]
    public static async Task<MemoryChangeOutcome> Refile(string id, RefileMemoryRequest request, IMessageBus bus, CancellationToken ct)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new RefileMemory(id, request.Scope, request.ScopeKey, request.By ?? DefaultBy), ct));
    }

    [WolverinePost("/api/memories/{id}/links")]
    public static async Task<MemoryChangeOutcome> Link(string id, LinkMemoryRequest request, IMessageBus bus, CancellationToken ct)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new LinkMemories(id, request.TargetId, request.Relationship, request.By ?? DefaultBy), ct));
    }

    [WolverinePost("/api/memories/{id}/archive")]
    public static async Task<MemoryChangeOutcome> Archive(string id, ArchiveMemoryRequest request, IMessageBus bus, CancellationToken ct)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(
            new ArchiveMemory(id, request.Reason, request.By ?? DefaultBy), ct));
    }

    [WolverinePost("/api/memories/{id}/restore")]
    public static async Task<MemoryChangeOutcome> Restore(string id, RestoreMemoryRequest request, IMessageBus bus, CancellationToken ct)
    {
        return relay(await bus.InvokeAsync<MemoryCommandResult>(new RestoreMemory(id, request.By ?? DefaultBy), ct));
    }

    /// <summary>200 with the memory as it now stands, and whether that was news; 404 for no such
    /// memory; 400 with the handler's own reasons for a refusal (an immutable memory revised, say).</summary>
    private static MemoryChangeOutcome relay(MemoryCommandResult result)
    {
        if (result.NotFound) return new NotFoundErrors(result.Errors);
        if (!result.Succeeded) return new BadRequestErrors(result.Errors);

        return new MemoryChangedView(result.EventsAppended > 0, MemorySummaryView.From(result.Memory!));
    }


    private static bool tryParseKind(string? value, out MemoryKind? kind, out string? error)
    {
        kind = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (Enum.TryParse<MemoryKind>(value.Replace("-", ""), ignoreCase: true, out var parsed))
        {
            kind = parsed;
            return true;
        }

        error = $"kind '{value}' must be one of decision, gotcha, convention, how-to, reference, todo";
        return false;
    }

    private static string[]? tags(HttpRequest request)
        => request.Query["tag"].Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToArray() is { Length: > 0 } t ? t : null;

    private static bool flag(HttpRequest request, string name)
        => bool.TryParse(request.Query[name].FirstOrDefault(), out var value) && value;

    private static int? number(HttpRequest request, string name)
        => int.TryParse(request.Query[name].FirstOrDefault(), out var value) ? value : null;
}
