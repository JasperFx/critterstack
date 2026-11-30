using System.Text.RegularExpressions;

namespace Stoat.Coordination.Memories;

/// <summary>A recall: free text plus the same narrowing a listing takes.</summary>
public record MemoryQuery(
    string Text,
    MemoryScope? Scope = null,
    string[]? Tags = null,
    int Limit = 10,
    bool IncludeArchived = false);

/// <summary>
/// What each tier hands its prefix search (stoat#82): the query's words and nothing else.
/// </summary>
/// <remarks>
/// ⚠️ Neither store's prefix search is safe for raw text, though both plain searches are. Marten's
/// builds a <c>to_tsquery</c> from it, so an agent's <c>&amp;</c>, <c>(</c> or <c>:</c> is a
/// Postgres syntax error; Fisher's does not throw, and finds nothing. The prefix search ran only as a
/// fallback before stoat#82, so it was rarely reached; it now runs on every recall.
/// <c>query_syntax_in_raw_text_is_read_as_text_by_the_prefix_search</c> (both tiers) is named for it.
/// </remarks>
public static partial class MemorySearchText
{
    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex words();

    /// <summary>The query's runs of letters and digits, space-separated; empty when there are none.</summary>
    public static string PrefixTerms(string text) => string.Join(' ', words().Matches(text).Select(m => m.Value));
}

/// <summary>One recalled memory, best first. <paramref name="Rank"/> is its 1-based position in
/// the ranking that found it; <paramref name="MatchedBy"/> names the legs that found it
/// ("lexical" today, "vector" once the embedding leg lands), so an agent can weigh a
/// keyword-only hit differently from a semantic one.</summary>
public record MemoryHit(MemoryRecord Memory, int Rank, string[] MatchedBy);

/// <summary>
/// Text recall over memories. The one read in the memory context that still needs a store feature
/// rather than the document contract — a full-text index and a relevance ordering — so its
/// implementation lives under <c>Persistence/</c>, where the store discipline allows a store to
/// be named, and everything else (tools, endpoints, handlers) sees only this interface. The
/// second store's search is a sibling class in that folder, not a change here.
///
/// <para>
/// "Still" narrowed in stoat#45: vector and hybrid search moved onto the document contract
/// (<c>IDocumentReadOperations.Search</c>), so each tier's semantic half no longer names its
/// store. The lexical half does, and the two tiers do not collapse into one for a reason that
/// is not about the search API at all — the Fisher tier indexes two documents and joins them,
/// the Marten tier indexes one and lets the store fuse it.
/// </para>
/// </summary>
public interface IMemorySearch
{
    Task<IReadOnlyList<MemoryHit>> SearchAsync(MemoryQuery query, CancellationToken ct);
}
