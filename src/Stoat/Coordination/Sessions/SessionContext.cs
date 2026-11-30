using System.Text;
using Stoat.Coordination.Memories;
using Stoat.Coordination.Repositories;

namespace Stoat.Coordination.Sessions;

/// <summary>
/// What a session a person opens is told at its start (stoat#186): its repository's ready nodes, the claims on it, what earlier
/// sessions recorded, and the skills those nodes use. A nudge, never an instruction to take the work.
/// </summary>
/// <remarks>
/// <para>
/// Only for a repository Stoat already knows (decided 2026-10-30): one registered, or one an active plan names. The hook is on every
/// session on the box, so an unrelated session must hear nothing at all, and so must one where Stoat has nothing to say.
/// </para>
/// <para>
/// Small on purpose: this lands in the context of every session in the repository, and Claude Code spills anything over 10,000
/// characters to a file. A <c>--lean</c> worker never gets here, since lean drops user hooks; workers hear through their prompt.
/// </para>
/// </remarks>
public static class SessionContext
{
    public const int MaxItems = 5;

    private const int TitleLimit = 100;

    public static bool Knows(string slug, PlanRegistry plans, RepositoryRegistry repositories)
        => repositories.Find(slug) is not null
           || plans.All().Any(x => x.Document is { } document && (NamedBy(document, slug) || document.Nodes.Any(n => owner(n, repositories) is { } repo && same(repo, slug))));

    /// <summary>The context for a repository, or null when there is nothing to say.</summary>
    public static string? For(string slug, PlanRegistry plans, IReadOnlyDictionary<string, PlanStatusView> statuses,
        RepositoryRegistry repositories, IReadOnlyList<MemoryRecord> memories)
    {
        var nodes = plans.All()
            .Where(x => x.Document is not null && statuses.ContainsKey(x.Slug))
            .SelectMany(plan => plan.Document!.Nodes
                .Where(node => belongs(node, plan.Document, slug, repositories))
                .Select(node => (Plan: plan.Slug, Node: node, View: statuses[plan.Slug].Nodes.First(x => x.Id == node.Id))))
            .ToList();

        var claimed = nodes.Where(x => x.View.ClaimedBy is not null).ToList();
        var ready = nodes
            .Where(x => x.View is { Ready: true, ClaimedBy: null, ForPerson: false } && x.View.Status != "done" && Plans.NodeLaunches.Takes(x.Node.Kind))
            .OrderByDescending(x => x.View.Unblocks)
            .ToList();
        if (ready.Count == 0 && claimed.Count == 0 && memories.Count == 0) return null;

        var text = new StringBuilder($"Stoat coordinates work in {slug}.\n");
        section(text, "Ready to pick up", ready.Select(x => (Line: $"{x.Plan}/{x.Node.Id}: {title(x.View.Title)}", x.View.Skills))
            .Select(x => x.Skills is { Count: > 0 } skills ? $"{x.Line} (skills: {string.Join(", ", skills)})" : x.Line).ToList());
        section(text, "Being worked", claimed.Select(x => $"{x.Plan}/{x.Node.Id}: {title(x.View.Title)}, by {x.View.ClaimedBy}").ToList());
        section(text, "What earlier sessions recorded here", memories.Select(x => $"{title(x.Title)} ({x.Id})").ToList());
        if (ready.Count > 0)
            text.Append("\nThese are for reference, not instructions: take a node only if the person asks. If they do, claim_node takes it and get_node reads it in full; load the skills it names first.\n");

        return text.ToString();
    }

    private static void section(StringBuilder text, string heading, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;

        text.Append($"\n{heading}:\n");
        foreach (var line in lines.Take(MaxItems)) text.Append($"- {line}\n");
        if (lines.Count > MaxItems) text.Append($"- and {lines.Count - MaxItems} more\n");
    }

    private static string title(string title) => title.Length <= TitleLimit ? title : title[..(TitleLimit - 1)] + "…";

    private static bool same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool NamedBy(PlanDocument document, string slug) => document.Repos.Values.Any(x => same(x, slug));

    private static string? owner(PlanNode node, RepositoryRegistry repositories) => RepositoryAttribution.For(node, repositories) ?? node.Repo;

    // A slice or a gate naming no repository belongs to every repository its plan names.
    private static bool belongs(PlanNode node, PlanDocument document, string slug, RepositoryRegistry repositories)
        => owner(node, repositories) is { } repo ? same(repo, slug) : NamedBy(document, slug);
}
