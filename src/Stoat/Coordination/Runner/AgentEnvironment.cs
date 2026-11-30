namespace Stoat.Coordination.Runner;

/// <summary>
/// Per-agent environment for <c>run-plan</c> (stoat#90): <c>--agent-env KEY=VALUE</c> templates,
/// filled per node, so each parallel agent gets its OWN database or schema.
/// </summary>
/// <remarks>
/// <para>
/// A worktree isolates files and nothing else. Once a spec suite stopped giving each working copy
/// its own schema — on purpose, so a person can inspect what a failed spec left behind — two agents
/// running DB-backed specs at once reset each other's arranged history mid-scenario, and the failure
/// presents as another slice's specs going red for no visible reason. The target repository owns its
/// own isolation; what Stoat can do is hand each agent a distinct name and say which one it got.
/// </para>
/// <para>
/// Placeholders: <c>{plan}</c>, <c>{node}</c>, <c>{worktree}</c>, and <c>{ident}</c> — the plan and
/// node folded into a lower-case SQL identifier (letters, digits, <c>_</c>, at most 63 characters, the
/// PostgreSQL limit), for a database or schema name.
/// </para>
/// </remarks>
public static class AgentEnvironment
{
    private const int MaxIdentifier = 63;

    /// <summary>Check the templates once, before any agent starts.</summary>
    public static IReadOnlyList<string> Validate(IEnumerable<string> templates)
    {
        var errors = new List<string>();
        foreach (var template in templates)
        {
            var equals = template.IndexOf('=');
            if (equals <= 0)
                errors.Add($"--agent-env '{template}' is not KEY=VALUE");
            else if (template[..equals].Any(char.IsWhiteSpace))
                errors.Add($"--agent-env '{template}' has whitespace in its name");
        }

        return errors;
    }

    /// <summary>The templates filled in for one node, in the order given (a later key wins).</summary>
    public static IReadOnlyDictionary<string, string> For(IEnumerable<string> templates, string plan, string nodeId, string worktree)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var template in templates)
        {
            var equals = template.IndexOf('=');
            if (equals <= 0) continue;
            result[template[..equals]] = Fill(template[(equals + 1)..], plan, nodeId, worktree);
        }

        return result;
    }

    public static string Fill(string text, string plan, string nodeId, string worktree)
        => text
            .Replace("{plan}", plan)
            .Replace("{node}", nodeId)
            .Replace("{worktree}", worktree)
            .Replace("{ident}", Identifier(plan, nodeId));

    /// <summary>
    /// <c>{plan}_{node}</c> as a SQL identifier. Too long is shortened with a hash of the whole rather
    /// than truncated: run-plan's node ids share long prefixes (<c>propose-*-appointment</c>), and two
    /// agents truncated onto one schema is the collision this exists to prevent.
    /// </summary>
    public static string Identifier(string plan, string nodeId)
    {
        var raw = $"{plan}_{nodeId}".ToLowerInvariant();
        var folded = new string(raw.Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '_').ToArray());
        if (folded.Length == 0 || char.IsDigit(folded[0])) folded = "s_" + folded;
        if (folded.Length <= MaxIdentifier) return folded;

        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)))[..8];
        return $"{folded[..(MaxIdentifier - 9)]}_{hash}";
    }
}
