using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Repositories;

namespace Stoat.Tests;

/// <summary>stoat#240: a plan's repositories, and so its runner rows and bands, read upstream first.</summary>
public class RepositoryOrderTests
{
    private static PlanStatusView status(string yaml, RepositoryRegistry? repositories = null)
    {
        var document = PlanParser.Parse(yaml).Document!;
        var plan = new RegisteredPlan(document.Plan, PlanSource.Store, document, null, DateTimeOffset.UtcNow, []);

        var gitHub = new GitHubStatusCache();
        foreach (var node in document.Nodes.Where(x => x.Issue is not null))
            gitHub.Upsert(new GitHubObservation($"{node.Repo}#{node.Issue}", "issue", "open", "t", [], [], [], false, DateTimeOffset.UtcNow));
        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation([], null, DateTimeOffset.UtcNow));

        return PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = runs,
            Repositories = repositories ?? new RepositoryRegistry([])
        });
    }

    private static string issue(string id, string repo, int number, params string[] dependsOn)
        => $"""
              - id: {id}
                kind: issue
                repo: JasperFx/{repo}
                issue: {number}
            {(dependsOn.Length > 0 ? $"    depends_on: [{string.Join(", ", dependsOn)}]\n" : "")}
            """;

    [Fact]
    public void jasperfx_sits_above_marten_and_marten_above_wolverine()
    {
        // Listed downstream first on purpose. Fisher also takes JasperFx but feeds nothing, so Marten, which Wolverine waits on, comes before it.
        var yaml = "schema: 1\nplan: train\nnodes:\n"
                   + issue("wv", "wolverine", 3, "mt")
                   + issue("mt", "marten", 2, "jfx")
                   + issue("jfx", "jasperfx", 1)
                   + issue("fsh", "fisher", 4, "jfx");

        var plan = status(yaml);

        plan.RepositoryOrder.ShouldBe(["JasperFx/jasperfx", "JasperFx/marten", "JasperFx/fisher", "JasperFx/wolverine"]);
        plan.Runners.Select(x => x.Repository).ShouldBe(plan.RepositoryOrder);
    }

    [Fact]
    public void a_downstream_verification_never_lifts_wolverine_above_jasperfx()
    {
        // critter-stack-net11: one JasperFx card waits on a Wolverine verification while two Wolverine cards wait on JasperFx. The pair nets to JasperFx above.
        var yaml = "schema: 1\nplan: train\nnodes:\n"
                   + issue("jfx", "jasperfx", 1)
                   + issue("wv", "wolverine", 2, "jfx")
                   + issue("wv2", "wolverine", 3, "jfx")
                   + issue("jfx-release", "jasperfx", 4, "wv");

        status(yaml).RepositoryOrder.ShouldBe(["JasperFx/jasperfx", "JasperFx/wolverine"]);
    }

    [Fact]
    public void repository_facts_alone_order_repositories_the_plan_never_links()
    {
        // No edges in the plan: Marten's declared dependency on Weasel and Wolverine consuming the Marten package say the order.
        var yaml = "schema: 1\nplan: train\nnodes:\n"
                   + issue("wv", "wolverine", 3)
                   + issue("mt", "marten", 2)
                   + issue("ws", "weasel", 1);

        var registry = new RepositoryRegistry([
            new RepositoryRecord { Id = RepositoryRecord.KeyFor("JasperFx/marten"), Slug = "JasperFx/marten", Publishes = ["Marten"],
                DependsOn = new Dictionary<string, string?> { ["JasperFx/weasel"] = "schema migrations" } },
            new RepositoryRecord { Id = RepositoryRecord.KeyFor("JasperFx/wolverine"), Slug = "JasperFx/wolverine", Consumes = ["Marten"] },
            new RepositoryRecord { Id = RepositoryRecord.KeyFor("JasperFx/weasel"), Slug = "JasperFx/weasel" }
        ]);

        status(yaml, registry).RepositoryOrder.ShouldBe(["JasperFx/weasel", "JasperFx/marten", "JasperFx/wolverine"]);
    }

    [Fact]
    public void a_cycle_never_throws_or_drops_a_repository()
    {
        // The cards never cycle (the parser refuses that), but the chain c1 → a1 → b1 → c2 loops through the repositories: alpha waits on gamma, beta
        // on alpha, gamma on beta, once each. Netting leaves that cycle whole, so it is broken at gamma, the most upstream by weight (it also feeds delta).
        var yaml = "schema: 1\nplan: train\nnodes:\n"
                   + issue("c1", "gamma", 1)
                   + issue("a1", "alpha", 2, "c1")
                   + issue("b1", "beta", 3, "a1")
                   + issue("c2", "gamma", 4, "b1")
                   + issue("d1", "delta", 5, "c2");

        status(yaml).RepositoryOrder.ShouldBe(["JasperFx/gamma", "JasperFx/alpha", "JasperFx/beta", "JasperFx/delta"]);
    }

    [Fact]
    public void a_tie_between_two_repositories_says_nothing_about_their_order()
    {
        // marten and polecat wait on each other once each (a card one way, a declared dependency the other): neither is above, so the rest decides.
        var yaml = "schema: 1\nplan: train\nnodes:\n"
                   + issue("jfx", "jasperfx", 1)
                   + issue("mt", "marten", 2, "jfx", "pc")
                   + issue("pc", "polecat", 3, "jfx")
                   + issue("wv", "wolverine", 4, "mt", "pc");

        var registry = new RepositoryRegistry([
            new RepositoryRecord { Id = RepositoryRecord.KeyFor("JasperFx/polecat"), Slug = "JasperFx/polecat",
                DependsOn = new Dictionary<string, string?> { ["JasperFx/marten"] = "shares a fixture" } }
        ]);

        status(yaml, registry).RepositoryOrder.ShouldBe(["JasperFx/jasperfx", "JasperFx/marten", "JasperFx/polecat", "JasperFx/wolverine"]);
    }
}
