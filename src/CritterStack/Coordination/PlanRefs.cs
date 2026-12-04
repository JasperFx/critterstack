using System.Text.RegularExpressions;

namespace CritterStack.Coordination;

/// <summary>
/// Dependencies cross plans (decided 2026-08-21): a <c>depends_on</c> entry is either a bare node
/// id in the same plan or a slug-qualified <c>plan/node</c> reference to a node another plan
/// owns. A node's home plan OWNS it; other plans borrow it — a JasperFx publish is a junction
/// several plans wait on, and it lives in exactly one of them. The status derivation runs
/// across all plans in one global dependency order, and a junction's transitive dependents
/// across plans are its LEVERAGE — what the ready board sorts by.
/// </summary>
public static partial class PlanRefs
{
    public static bool IsQualified(string dependency) => dependency.Contains('/');

    public static bool IsWellFormed(string dependency)
        => IsQualified(dependency) ? QualifiedRegex().IsMatch(dependency) : SlugRegex().IsMatch(dependency);

    public static (string Plan, string Node) Split(string qualified)
    {
        var slash = qualified.IndexOf('/');
        return (qualified[..slash], qualified[(slash + 1)..]);
    }

    public static string Qualify(string plan, string node) => $"{plan}/{node}";

    /// <summary>A dependency as a global id: bare ids get the owning plan's slug.</summary>
    public static string Resolve(string plan, string dependency)
        => IsQualified(dependency) ? dependency : Qualify(plan, dependency);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex SlugRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*/[a-z0-9][a-z0-9-]*$")]
    private static partial Regex QualifiedRegex();
}

/// <summary>
/// Per-plan colour, assigned by the server and stored on the plan (decided 2026-08-21): the
/// ready board and the DAG colour every node by its home plan, so the hue is a plan property
/// agents can see in <c>get_plan</c>, not a client-side accident of ordering. A palette of
/// distinguishable hues, first unused one wins; past twelve active plans it cycles.
/// </summary>
public static partial class PlanColors
{
    public static readonly IReadOnlyList<string> Palette =
    [
        "#2563eb", "#16a34a", "#d97706", "#dc2626", "#7c3aed", "#0891b2",
        "#db2777", "#65a30d", "#ea580c", "#0d9488", "#4f46e5", "#9333ea"
    ];

    public static bool IsValid(string color) => HexRegex().IsMatch(color);

    /// <summary>First palette colour no active plan uses; a deterministic pick from the slug
    /// when every colour is taken.</summary>
    public static string Assign(string slug, IEnumerable<string?> inUse)
    {
        var taken = inUse.Where(x => x is not null).Select(x => x!.ToLowerInvariant()).ToHashSet();
        return Palette.FirstOrDefault(x => !taken.Contains(x)) ?? Fallback(slug);
    }

    /// <summary>The colour for a plan that predates colours being stored — stable per slug.</summary>
    public static string Fallback(string slug)
    {
        var hash = 0;
        foreach (var c in slug) hash = unchecked(hash * 31 + c);
        return Palette[Math.Abs(hash) % Palette.Count];
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexRegex();
}
