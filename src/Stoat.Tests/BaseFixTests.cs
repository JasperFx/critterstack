using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#260 (design #248, case 3.3-3.6, decisions 8-11), from bobcat#819 on nov-11: main went red on <c>bobcat-core-tfm</c>'s merge, the
/// runner said so in a terminal and resumed nobody, and the lead opened the workflow PR by hand. Now the runner in that repository adds
/// the fix as a node a person approves, ahead of the PRs the red holds. Each test refuses one wrong answer.
/// </summary>
public class BaseFixTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);
    private const string Plan = "bobcat-net11";
    private const string Repo = "JasperFx/bobcat";
    private const string SquashSha = "7c438f1aa0b1c2d3e4f5";
    private const string Proposer = "ada";

    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("base-fix");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    // #800 closed by #819 (squash merged as 7c438f1, where main turned red on build); #821 open and red on the same check, so red only because
    // main is; #830 open with no PR yet: not started.
    private static string sweep(string mainSha = SquashSha, string mainState = "FAILURE", string prState = "FAILURE") =>
        $$"""
        {
          "data": {
            "repository": {
              "defaultBranch": { "name": "main", "target": { "oid": "{{mainSha}}", "messageHeadline": "Target net11.0 (#819)",
                "statusCheckRollup": { "state": "{{mainState}}", "contexts": { "nodes": [
                  { "__typename": "CheckRun", "id": "CR_build", "name": "build", "conclusion": "{{(mainState == "FAILURE" ? "FAILURE" : "SUCCESS")}}", "status": "COMPLETED" }
                ] } } } },
              "i800": {
                "__typename": "Issue", "state": "CLOSED", "title": "Target net11.0",
                "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                "closedByPullRequestsReferences": { "nodes": [
                  { "number": 819, "state": "MERGED", "merged": true, "isDraft": false, "mergeable": "UNKNOWN", "baseRefName": "main",
                    "headRefOid": "aaaa819", "mergedAt": "2026-11-11T08:58:00Z", "mergeCommit": { "oid": "{{SquashSha}}" },
                    "commits": { "nodes": [] } }
                ] }
              },
              "i821": {
                "__typename": "PullRequest", "state": "OPEN", "title": "Aspire testing", "isDraft": false, "merged": false,
                "mergeable": "MERGEABLE", "mergeStateStatus": "UNSTABLE", "baseRefName": "main", "headRefOid": "bbbb821",
                "labels": { "nodes": [] },
                "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "{{prState}}", "contexts": {
                  "totalCount": 1, "checkRunCountsByState": [], "statusContextCountsByState": [],
                  "nodes": [
                    { "__typename": "CheckRun", "id": "CR_pr_build", "name": "build", "conclusion": "{{(prState == "FAILURE" ? "FAILURE" : "SUCCESS")}}", "status": "COMPLETED" }
                  ] } } } }] }
              },
              "i830": {
                "__typename": "Issue", "state": "OPEN", "title": "Docs for net11",
                "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                "closedByPullRequestsReferences": { "nodes": [] }
              }
            }
          }
        }
        """;

    private const string Document =
        """
        schema: 1
        plan: bobcat-net11
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: bobcat-core-tfm
            kind: issue
            repo: bobcat
            issue: 800
          - id: bobcat-aspire-testing
            kind: pr
            repo: bobcat
            pr: 821
            merge: merge-on-green
          - id: bobcat-docs
            kind: issue
            repo: bobcat
            issue: 830
        """;

    private static readonly string Green = sweep(mainSha: "0000aaa", mainState: "SUCCESS", prState: "SUCCESS");

    /// <summary>What the sweep saw: main green, then red at the squash merge. <paramref name="after"/> is a later read.</summary>
    private static ObservationStores observed(string? after = null)
    {
        var github = new GitHubStatusCache();
        foreach (var observation in GitHubGraph.ParseResponse("JasperFx", "bobcat", sweep(), Now)) github.Upsert(observation);

        var counts = new CheckCountsCache();
        counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", Green)!, Now.AddMinutes(-1));
        counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", sweep())!, Now);
        foreach (var (key, live) in GitHubGraph.ParseLive("JasperFx", "bobcat", sweep())) counts.Record(key, live);
        if (after is not null)
        {
            counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", after)!, Now.AddMinutes(10));
            foreach (var (key, live) in GitHubGraph.ParseLive("JasperFx", "bobcat", after)) counts.Record(key, live);
        }

        return ObservationStores.Empty() with { GitHub = github, CheckCounts = counts };
    }

    private sealed class Observed(ObservationStores stores) : IObservationReader
    {
        public Task<ObservationStores> LoadAsync(CancellationToken ct) => Task.FromResult(stores);
    }

    private async Task<PlanStatusView> status(ObservationStores? stores = null)
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), stores ?? observed())[Plan];

    private Task seed() => send(new ImportPlan(Plan, Document, "seed"));

    /// <summary>The endpoint's own path, over the status as the sweep saw it.</summary>
    private Task<(BaseFixAnswer? Answer, IReadOnlyList<string> Errors, bool NotFound)> propose(string by = Proposer, bool fromAgent = false,
        ObservationStores? stores = null)
        => BaseFixEndpoints.ProposeAsync(_host.Bus, _host.Plans, new Observed(stores ?? observed()), Plan, "bobcat-core-tfm", by, fromAgent, null, ct);

    // ------------------------------------------------------------------- the node

    [Fact]
    public async Task the_proposal_is_an_unbound_manual_review_issue_whose_brief_names_the_red_and_carries_its_marker()
    {
        await seed();

        var (answer, errors, _) = await propose();
        errors.ShouldBeEmpty();
        answer!.ShouldBe(answer with { Node = $"{Plan}/bobcat-core-tfm-fix-main", Added = true });

        var fix = (await status()).Nodes.Single(x => x.Id == "bobcat-core-tfm-fix-main");
        fix.Kind.ShouldBe("issue");
        fix.Ref.ShouldBeNull();
        fix.Merge.ShouldBe("manual-review");
        fix.Title.ShouldBe("Fix main: red since 7c438f1 after #819");
        fix.BaseFix.ShouldBe(new BaseFixView(Repo, "main", SquashSha, "bobcat-core-tfm", Proposer, fix.BaseFix!.ProposedAt, false, null, false));

        var brief = (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.Nodes.Single(x => x.Id == fix.Id).Brief!;
        brief.ShouldContain("[#819](https://github.com/JasperFx/bobcat/pull/819)");
        brief.ShouldContain("Failing checks: `build`.");
        brief.ShouldContain("Fix it on `main` in a new PR; do not revert #819 unless a person says so.");
        brief.ShouldContain("`workflow` scope");
        brief.ShouldEndWith(BaseBreaks.Marker(Repo, SquashSha));

        // The marker takes the person's need away (stoat#259), and the attribution stays on the card.
        var broke = (await status()).Nodes.Single(x => x.Id == "bobcat-core-tfm");
        broke.BrokeBase!.FixNode.ShouldBe($"{Plan}/bobcat-core-tfm-fix-main");
        broke.Needs.ShouldNotContain(NodeNeeds.FixBase);
    }

    [Fact]
    public async Task a_second_fix_is_never_proposed_for_the_same_red_commit()
    {
        await seed();
        (await propose()).Answer!.Added.ShouldBeTrue();

        // Asked again: the existing fix is the answer, and nothing is appended.
        var again = (await propose(by: "Jeremy D. Miller")).Answer!;
        again.ShouldBe(new BaseFixAnswer($"{Plan}/bobcat-core-tfm-fix-main", false, []));

        // Even a command built from a stale status, before the first was read, appends nothing: the store decides on the marker.
        var raced = new ProposeBaseFix(Plan, new NodeSpec { Id = "another-fix", Kind = "issue", Repo = Repo, Brief = $"again {BaseBreaks.Marker(Repo, SquashSha)}" },
            Repo, "main", SquashSha, "bobcat-core-tfm", [], Proposer, FromAgent: true);
        (await send(raced)).EventsAppended.ShouldBe(0);

        (await status()).Nodes.Count(x => x.BaseFix is not null).ShouldBe(1);
    }

    [Fact]
    public async Task a_proposed_base_fix_waits_for_a_person_to_bind_its_issue_and_give_the_go_ahead()
    {
        await seed();
        await propose();

        var fix = (await status()).Nodes.Single(x => x.BaseFix is not null);
        fix.Ready.ShouldBeTrue();
        fix.ApprovedForAgents.ShouldBeNull();
        // Unbound, it takes no go-ahead yet: a person files its issue and binds it first.
        fix.Approvable.ShouldBeFalse();
        fix.Needs.ShouldContain(NodeNeeds.Bind);

        // An agent cannot add the node on merge-on-green either.
        var refused = await send(new ProposeBaseFix(Plan,
            new NodeSpec { Id = "sneaky-fix", Kind = "issue", Repo = Repo, Merge = "merge-on-green", Brief = BaseBreaks.Marker(Repo, "0therred") },
            Repo, "main", "0therred", "bobcat-core-tfm", [], "an-agent", FromAgent: true));
        refused.Succeeded.ShouldBeFalse();
    }

    // ------------------------------------------------------------------- what waits on it

    [Fact]
    public async Task a_proposed_base_fix_never_holds_work_that_has_not_started()
    {
        await seed();
        var answer = (await propose()).Answer!;

        // #821 is red only because main is; bobcat-docs has no PR yet, so it does its work on a red main and its PR is held later.
        answer.Held.ShouldBe(["bobcat-aspire-testing"]);
        var nodes = (await status()).Nodes;
        nodes.Single(x => x.Id == "bobcat-docs").DependsOn.ShouldBeEmpty();
        nodes.Single(x => x.Id == "bobcat-core-tfm").DependsOn.ShouldBeEmpty();

        // A PR red on its own account is not held either: only one whose every failing check fails on main.
        var ownRed = new PullRequestView(9, PullRequestView.UrlFor(Repo, 9), "open", "failure", null, ["lint"], null, null, null, null, null, "main",
            BaseRed: new BaseRedView("main", ["build"], [], SquashSha, null, Now, true));
        BaseFixes.Held([new NodeStatusView("own-red", "pr", "x", "open", false, null, null, null, null, null, null, []) { Repository = Repo, Prs = [ownRed] }], Repo)
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task a_pr_held_red_by_the_base_waits_on_the_base_fix_node()
    {
        await seed();
        await propose();

        var held = (await status()).Nodes.Single(x => x.Id == "bobcat-aspire-testing");
        held.DependsOn.ShouldContain("bobcat-core-tfm-fix-main");
        held.Unmet.ShouldBe(["bobcat-core-tfm-fix-main"]);
        held.Stance.ShouldBe(Stances.Waiting);
        held.BlockedBy!.ShouldContain(x => x.Id == "bobcat-core-tfm-fix-main");
    }

    // ------------------------------------------------------------------- who touched it

    [Fact]
    public async Task a_persons_go_ahead_or_change_marks_the_proposal_touched_and_the_proposers_own_links_never_do()
    {
        await seed();
        await propose();
        (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.BaseFixes["bobcat-core-tfm-fix-main"].Touched.ShouldBeFalse();

        await send(new ApproveNodeForAgents(Plan, "bobcat-core-tfm-fix-main", "Jeremy D. Miller"));

        var kept = (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.BaseFixes["bobcat-core-tfm-fix-main"];
        kept.Touched.ShouldBeTrue();
        kept.TouchedBy.ShouldBe("Jeremy D. Miller");
    }

    [Fact]
    public async Task a_red_main_the_status_cannot_attribute_is_never_proposed_for()
    {
        await seed();

        // A Stoat that has not seen main turn red at #819's merge (a restart) attributes the red to nobody, so nothing is proposed.
        var (answer, errors, _) = await propose(stores: ObservationStores.Empty());
        answer.ShouldBeNull();
        errors.Single().ShouldContain("did not turn its repository's default branch red");
        (await status()).Nodes.ShouldNotContain(x => x.BaseFix != null);
    }

    [Fact]
    public void a_fix_id_is_the_node_and_the_branch_and_never_one_already_taken()
    {
        BaseFixes.IdFor("bobcat-core-tfm", "main", []).ShouldBe("bobcat-core-tfm-fix-main");
        BaseFixes.IdFor("core", "release/1.0", []).ShouldBe("core-fix-release-1-0");
        BaseFixes.IdFor("core", "main", ["core-fix-main", "core-fix-main-2"]).ShouldBe("core-fix-main-3");
    }
}
