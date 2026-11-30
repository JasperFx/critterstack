using System.Text.Json;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#265 (design #248, case 1.6): GitHub attaches a PR to its issue only through a closing keyword, so wolverine#5475, whose body said
/// "Part of #5470", never reached its node and sat green for two hours where merge-on-green could not see it. A worker links the PR it opened
/// through report_node's pr, the runner links what its worker opened, and the sweep observes it like a pr node's.
/// </summary>
public class LinkedPrTests : IAsyncLifetime
{
    private const string Repository = "JasperFx/wolverine";
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("linked-prs");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("net11", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        $"""
         schema: 1
         plan: net11
         nodes:
           - id: wv-tfm
             kind: issue
             repo: {Repository}
             issue: 5470
             merge: merge-on-green
           - id: wv-gate
             kind: test-run-gate
             depends_on: [wv-tfm]
         """;

    private Task observeIssue(string state)
        => _host.Recorder.RecordAsync(new GitHubObservation($"{Repository}#5470", "issue", state, "Move Wolverine to net11", [], [], [], false,
            DateTimeOffset.UtcNow), ct);

    private Task observePr(string state)
        => _host.Recorder.RecordAsync(new GitHubObservation($"{Repository}#5475", "pr", state, "net11: the TFM move (Part of #5470)", [], [], [], false,
            DateTimeOffset.UtcNow, Checks: "success", Mergeable: "mergeable", HeadSha: "5475abc", Base: "main"), ct);

    private async Task<NodeStatusView> node(string id = "wv-tfm")
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["net11"].Nodes.Single(x => x.Id == id);

    private async Task<JsonElement> report(string agent, int? pr)
        => JsonDocument.Parse(await PlanTools.ReportNode(_host.Bus, "net11", "wv-tfm", agent, "opened the TFM move", pr: pr, cancellationToken: ct)).RootElement;

    private static RunnerNode asRunnerSees(NodeStatusView view)
        => new(view.Id, view.Kind, view.Status, view.Ready, null, Repo: Repository, Merge: view.Merge, Checks: view.Checks,
            OpenPrs: view.OpenPrs?.Count ?? 0, OpenPrNumbers: view.OpenPrs, Prs: view.Prs, Unmet: view.Unmet);

    [Fact]
    public async Task a_pr_that_only_says_part_of_its_issue_still_attaches_to_its_node()
    {
        await observeIssue("open");
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("net11", "wv-tfm"), "net11", "wv-tfm", "worker", NodeClaim.DefaultLease), ct))
            .Succeeded.ShouldBeTrue();

        // Only the holder links: report_node's claim check comes first.
        (await report("someone-else", 5475)).TryGetProperty("error", out _).ShouldBeTrue();

        // The worker says the PR it opened, which GitHub never attached: no closing keyword.
        var said = await report("worker", 5475);
        said.GetProperty("prLinked").GetBoolean().ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new LinkNodePr("net11", "wv-tfm", 5475, "stoat run-plan"), ct)).EventsAppended.ShouldBe(0);

        // The sweep observes it like a pr node's.
        GitHubPoller.CollectReferences((await _host.Plans.LoadAsync(ct)).All())[Repository].ShouldContain(5475);
        await observePr("open");

        // And it rides the card, the follow-ups and merge-on-green exactly as a "Fixes #5470" PR would.
        var attached = await node();
        attached.Status.ShouldBe("pr-open");
        attached.OpenPrs.ShouldBe([5475]);
        attached.Prs.ShouldNotBeNull().ShouldHaveSingleItem().Number.ShouldBe(5475);
        attached.Checks.ShouldBe("success");
        MergeOnGreen.Decide(asRunnerSees(attached)).ShouldNotBeNull().ShouldSatisfyAllConditions(
            x => x.Action.ShouldBe(MergeAction.Merge),
            x => x.PullRequest.ShouldBe($"{Repository}#5475"));

        // A PR in another repository, or a node that is no issue, is refused, and says why.
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new LinkNodePr("net11", "wv-tfm", 12, "worker", "JasperFx/marten"), ct))
            .Errors.ShouldHaveSingleItem().ShouldContain("node's repository");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new LinkNodePr("net11", "wv-gate", 5475, "worker"), ct))
            .Errors.ShouldHaveSingleItem().ShouldContain("only an issue node");
    }

    [Fact]
    public async Task a_linked_pr_never_closes_its_node()
    {
        await observeIssue("open");
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new LinkNodePr("net11", "wv-tfm", 5475, "stoat run-plan"), ct)).EventsAppended.ShouldBe(1);
        await observePr("merged");

        // Merged, the PR is on the card, and the node is as open as its issue: a "Part of" PR delivered part of it.
        var merged = await node();
        merged.Status.ShouldBe("open");
        merged.Prs.ShouldNotBeNull().ShouldHaveSingleItem().State.ShouldBe("merged");
        merged.OpenPrs.ShouldBeNull();
        (await node("wv-gate")).Ready.ShouldBeFalse();

        // The issue closing is what makes it done.
        await observeIssue("closed");
        (await node()).Status.ShouldBe("done");
    }

    [Fact]
    public void an_issue_workers_prompt_says_to_link_its_pr()
    {
        var node = new RunnerNode("wv-tfm", "issue", "open", true, null, Repo: Repository, Approved: true, Ref: $"{Repository}#5470");

        RunPlanCommand.issuePrompt("net11", new SpawnAgent("wv-tfm", 1), node, "/w", "b")
            .ShouldContain("pass its number to report_node as pr");
    }

    [Fact]
    public void the_runner_links_the_pr_its_worker_opened_and_never_one_it_only_mentioned()
    {
        const string opened = "https://github.com/JasperFx/wolverine/pull/5475";

        // The journal holds what `gh pr create` printed: the worker's PRs in the node's repository, every one.
        PrLinks.ToLink(Repository, [opened, "https://github.com/JasperFx/marten/pull/12"], "Done. See also https://github.com/JasperFx/wolverine/pull/5481")
            .Select(x => x.Number).ShouldBe([5475]);

        // Without one, a final result naming exactly one PR in the repository is the worker's.
        PrLinks.ToLink(Repository, [], $"Opened {opened} (Part of #5470).").ShouldHaveSingleItem().Number.ShouldBe(5475);

        // Two named is a worker talking about other PRs too: nothing is guessed.
        PrLinks.ToLink(Repository, [], $"Opened {opened}; it conflicts with https://github.com/JasperFx/wolverine/pull/5481.").ShouldBeEmpty();
        PrLinks.ToLink(Repository, [], "Opened https://github.com/JasperFx/marten/pull/12.").ShouldBeEmpty();
    }
}
