using System.Text.RegularExpressions;

namespace CritterStack.Coordination;

/// <summary>
/// The two YAML traps a hand-written plan falls into (critterstack#33), read off the document's text because
/// the deserializer keeps neither the node a parse error is in nor the comments it drops:
/// a one-line value with <c>: </c> in it fails the whole document at a line and column, and a one-line
/// prose value (<see cref="ProseKeys"/>: a title, a brief, a note) with <c> #</c> in it parses, cut short where YAML reads a comment.
/// </summary>
public static partial class YamlTraps
{
    /// <summary><c> (node 'x')</c> for the nearest <c>id:</c> at or above a 1-based line, or nothing.</summary>
    public static string NodeAt(string yaml, int line)
        => nodeIdAt(lines(yaml), line - 1) is { } id ? $" (node '{id}')" : "";

    /// <summary>What to do about a parse error on a line holding a one-line value with <c>: </c> in it.</summary>
    public static string HintAt(string yaml, int line)
    {
        var all = lines(yaml);
        if (line < 1 || line > all.Length) return "";

        var entry = KeyValueRegex().Match(all[line - 1]);
        if (!entry.Success || !isPlain(entry.Groups["value"].Value) || !entry.Groups["value"].Value.Contains(": ")) return "";

        return $" — the value of '{entry.Groups["key"].Value}' has ': ' in it: quote it, or write it as a | block";
    }

    /// <summary>
    /// The keys whose values are a person's words, where a <c> #</c> is text and never a comment the author meant: a title cut at
    /// <c>(#6132,</c> was stored as the node's title (critterstack#33). A comment after any other value (<c>issue: 74  # the bug</c>)
    /// is the author's and is left alone.
    /// </summary>
    public static readonly string[] ProseKeys = ["title", "brief", "note"];

    /// <summary>A warning for every one-line (plain) prose value (<see cref="ProseKeys"/>) that a <c> #</c> cuts short.</summary>
    public static IReadOnlyList<string> ValuesCutByComments(string yaml)
    {
        var all = lines(yaml);
        var warnings = new List<string>();
        for (var i = 0; i < all.Length; i++)
        {
            var brief = ProseRegex().Match(all[i]);
            if (!brief.Success || !isPlain(brief.Groups["value"].Value)) continue;

            // A plain scalar runs on over the lines indented deeper than its key.
            var keyIndent = brief.Groups["indent"].Length;
            var text = new List<string> { brief.Groups["value"].Value };
            for (var j = i + 1; j < all.Length && indentOf(all[j]) > keyIndent && all[j].Trim().Length > 0; j++)
            {
                text.Add(all[j].Trim());
            }

            if (!text.Any(x => CommentRegex().IsMatch(x))) continue;

            var node = nodeIdAt(all, i) is { } id ? $"node '{id}'" : $"line {i + 1}";
            var key = brief.Groups["key"].Value;
            var fix = key == "brief" ? "write it as a | block, or quote it" : "quote it";
            warnings.Add($"{node}: its {key} is cut at ' #', where YAML starts a comment — {fix}");
        }

        return warnings;
    }

    private static string? nodeIdAt(string[] all, int index)
    {
        for (var i = Math.Min(index, all.Length - 1); i >= 0; i--)
        {
            var id = IdRegex().Match(all[i]);
            if (id.Success) return id.Groups["id"].Value;
            if (i < index && NodesRegex().IsMatch(all[i])) return null;
        }

        return null;
    }

    private static bool isPlain(string value)
    {
        var trimmed = value.TrimStart();
        return trimmed.Length > 0 && trimmed[0] is not ('|' or '>' or '"' or '\'' or '#' or '[' or '{');
    }

    private static int indentOf(string line) => line.Length - line.TrimStart().Length;

    private static string[] lines(string yaml) => yaml.Replace("\r\n", "\n").Split('\n');

    [GeneratedRegex(@"^\s*(-\s+)?id:\s*[""']?(?<id>[^""'\s#]+)")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"^nodes:\s*$")]
    private static partial Regex NodesRegex();

    [GeneratedRegex(@"^(?<indent>\s*(-\s+)?)(?<key>title|brief|note):[ \t]+(?<value>.*)$")]
    private static partial Regex ProseRegex();

    [GeneratedRegex(@"^\s*(-\s+)?(?<key>[A-Za-z_]+):[ \t]+(?<value>.*)$")]
    private static partial Regex KeyValueRegex();

    // A comment starts at a '#' with white space (or nothing) before it.
    [GeneratedRegex(@"(^|\s)#")]
    private static partial Regex CommentRegex();
}
