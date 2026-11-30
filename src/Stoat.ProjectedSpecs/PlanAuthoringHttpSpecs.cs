using Alba;
using Bobcat;
using Bobcat.Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// Plan authoring over REST, route by route: change and remove a node, link and unlink an edge
/// (in this plan and across plans), bind a node to GitHub, rescan the plans directory, and the
/// go-ahead on an issue node. The decisions themselves are <see cref="PlanHandler"/>'s and are
/// pinned in <c>PlanSpecs</c> / <c>PlanHandlerTests</c>; these pin the wire in front of them —
/// the status codes, the body shapes, and the refusals each route is there to make.
/// </summary>
[BobcatFeature("Plan Authoring Http"), BobcatScenario]
public class PlanAuthoringHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    // Deserialization targets, deliberately local: these pin the WIRE, not the server types.
    private record NodeBody(string Id, string Kind, string Title, string? Repo, int? Issue, int? Pr, List<string> DependsOn);
    private record PlanBody(string Slug, string Title, List<NodeBody> Nodes);
    private record ErrorsWire(List<string> Errors);
    private record HistoryWire(long Version, string Type, string By);
    private record ImportEntryWire(string File, string? Plan, string Outcome, int EventsAppended, List<string> Errors);
    private record ImportReportWire(int Imported, int Unchanged, int Failed, List<ImportEntryWire> Entries);
    private record ApprovalChangeWire(bool Changed);
    private record ApprovalWire(string By);
    private record StatusNodeWire(string Id, ApprovalWire? ApprovedForAgents, string? Merge = null, ApprovalWire? Expedited = null, bool Approvable = false);
    private record SkippedWire(string Node, string Reason);
    private record BatchApprovalWire(List<string> Approved, List<SkippedWire> Skipped);
    private record ReadyWire(List<StatusNodeWire> Ready);
    private record ApprovalEventWire(string NodeId, string By, DateTimeOffset At);
    private record HistoryDataWire(string Type, ApprovalEventWire Data);
    private record StatusWire(List<StatusNodeWire> Nodes);

    /// <summary>
    /// A plan with an aliased repo and three nodes, built over REST: <c>upstream</c> and
    /// <c>downstream</c> are gates with an edge between them, <c>fix</c> is an unbound issue node.
    /// </summary>
    private async Task authoredPlan(string slug)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest(slug, "Authoring", null, new Dictionary<string, string> { ["bobcat"] = "JasperFx/bobcat" }, "spec"))
                .ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });

        await addNode(slug, new NodeSpec { Id = "upstream", Kind = "test-run-gate", DependsOn = [] });
        await addNode(slug, new NodeSpec { Id = "downstream", Kind = "test-run-gate", DependsOn = ["upstream"] });
        await addNode(slug, new NodeSpec { Id = "fix", Kind = "issue", Repo = "bobcat", Title = "Fix the thing", DependsOn = [] });
    }

    private async Task addNode(string slug, NodeSpec node)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(node, "spec")).ToUrl($"/api/plans/{slug}/nodes");
            x.StatusCodeShouldBe(201);
        });
    }

    private async Task<T> send<T>(Action<Scenario> request, int status)
    {
        var result = await Host.Scenario(x =>
        {
            request(x);
            x.StatusCodeShouldBe(status);
        });
        return (await result.ReadAsJsonAsync<T>())!;
    }

    private async Task<List<HistoryWire>> history(string slug)
        => (await Host.GetAsJson<List<HistoryWire>>($"/api/plans/{slug}/history"))!;

    private async Task<PlanBody> plan(string slug)
        => (await Host.GetAsJson<PlanBody>($"/api/plans/{slug}"))!;

    // ------------------------------------------------------------------------------------------
    // PUT /api/plans/{slug}/nodes/{id}
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_node_changed_over_REST_is_replaced_wholesale()
    {
        // Given a plan whose issue node has a title and a repo
        await authoredPlan("change");

        // When the node is PUT with a new title and a dependency, no repo alias restated but the full repo
        var changed = await send<PlanBody>(x => x.Put
            .Json(new PlanNodeRequest(new NodeSpec { Id = "fix", Kind = "issue", Repo = "JasperFx/bobcat", Title = "Fix it properly", DependsOn = ["upstream"] }, "agent-a"))
            .ToUrl("/api/plans/change/nodes/fix"), 200);

        // Then the answer is the plan with the node as it was sent
        var fix = changed.Nodes.Single(n => n.Id == "fix");
        fix.Title.ShouldBe("Fix it properly");
        fix.DependsOn.ShouldBe(["upstream"]);
        fix.Repo.ShouldBe("JasperFx/bobcat");

        // And the plan's history records one change, by who asked
        var last = (await history("change")).Last();
        last.Type.ShouldBe("node_changed");
        last.By.ShouldBe("agent-a");
    }

    [Fact]
    public async Task A_node_body_with_no_id_takes_the_route_id()
    {
        // Given a plan with an issue node
        await authoredPlan("noid");

        // When the node is PUT with no id in the body
        var changed = await send<PlanBody>(x => x.Put
            .Json(new PlanNodeRequest(new NodeSpec { Kind = "issue", Repo = "bobcat", Title = "Renamed", DependsOn = [] }, "spec"))
            .ToUrl("/api/plans/noid/nodes/fix"), 200);

        // Then the route's id is the node that changed
        changed.Nodes.Single(n => n.Id == "fix").Title.ShouldBe("Renamed");
    }

    [Fact]
    public async Task A_node_body_naming_a_different_id_than_the_route_is_a_400_and_changes_nothing()
    {
        // Given a plan with nodes fix and upstream
        await authoredPlan("mismatch");
        var before = (await history("mismatch")).Count;

        // When a PUT to /nodes/fix carries a body naming upstream
        var refused = await send<ErrorsWire>(x => x.Put
            .Json(new PlanNodeRequest(new NodeSpec { Id = "upstream", Kind = "test-run-gate", DependsOn = [] }, "spec"))
            .ToUrl("/api/plans/mismatch/nodes/fix"), 400);

        // Then the refusal names both ids
        refused.Errors.Single().ShouldContain("'upstream'");
        refused.Errors.Single().ShouldContain("'fix'");

        // And nothing was recorded — neither node was touched
        (await history("mismatch")).Count.ShouldBe(before);
    }

    [Fact]
    public async Task Changing_a_node_the_plan_does_not_have_is_a_400_and_on_a_missing_plan_a_404()
    {
        // Given a plan without a node named ghost
        await authoredPlan("ghosts");

        // When ghost is PUT
        var refused = await send<ErrorsWire>(x => x.Put
            .Json(new PlanNodeRequest(new NodeSpec { Id = "ghost", Kind = "test-run-gate", DependsOn = [] }, "spec"))
            .ToUrl("/api/plans/ghosts/nodes/ghost"), 400);

        // Then it is refused, pointing at add instead
        refused.Errors.Single().ShouldContain("has no node 'ghost'");

        // When the same PUT goes to a plan that does not exist
        // Then that is a 404
        await send<ErrorsWire>(x => x.Put
            .Json(new PlanNodeRequest(new NodeSpec { Id = "ghost", Kind = "test-run-gate", DependsOn = [] }, "spec"))
            .ToUrl("/api/plans/nowhere/nodes/ghost"), 404);
    }

    [Fact]
    public async Task A_node_change_that_would_close_a_cycle_is_refused_with_the_parsers_reason()
    {
        // Given upstream <- downstream
        await authoredPlan("cyclic-change");

        // When upstream is changed to depend on downstream
        var refused = await send<ErrorsWire>(x => x.Put
            .Json(new PlanNodeRequest(new NodeSpec { Id = "upstream", Kind = "test-run-gate", DependsOn = ["downstream"] }, "spec"))
            .ToUrl("/api/plans/cyclic-change/nodes/upstream"), 400);

        // Then the refusal says cycle
        refused.Errors.ShouldContain(e => e.Contains("cycle"));

        // And upstream still depends on nothing
        (await plan("cyclic-change")).Nodes.Single(n => n.Id == "upstream").DependsOn.ShouldBeEmpty();
    }

    // ------------------------------------------------------------------------------------------
    // DELETE /api/plans/{slug}/nodes/{id}
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_node_nothing_depends_on_is_removed_over_REST()
    {
        // Given a plan with an issue node nothing depends on
        await authoredPlan("remove");

        // When it is deleted, naming who
        var removed = await send<PlanBody>(x => x.Delete.Url("/api/plans/remove/nodes/fix?by=agent-a"), 200);

        // Then the plan answered no longer has it
        removed.Nodes.Select(n => n.Id).ShouldBe(["upstream", "downstream"], ignoreOrder: true);

        // And the history says who removed it
        var last = (await history("remove")).Last();
        last.Type.ShouldBe("node_removed");
        last.By.ShouldBe("agent-a");
    }

    [Fact]
    public async Task A_node_another_node_depends_on_is_never_removed_from_under_its_dependent()
    {
        // Given downstream depends on upstream
        await authoredPlan("depended");

        // When upstream is deleted
        var refused = await send<ErrorsWire>(x => x.Delete.Url("/api/plans/depended/nodes/upstream"), 400);

        // Then the refusal names the dependent and says to unlink first
        refused.Errors.Single().ShouldContain("depended on by downstream");
        refused.Errors.Single().ShouldContain("unlink_plan_nodes first");

        // And the edge — and the node — are still there
        (await plan("depended")).Nodes.Single(n => n.Id == "downstream").DependsOn.ShouldBe(["upstream"]);
    }

    [Fact]
    public async Task Removing_a_node_the_plan_does_not_have_is_a_400()
    {
        // Given a plan without a node named ghost
        await authoredPlan("remove-ghost");

        // When ghost is deleted
        var refused = await send<ErrorsWire>(x => x.Delete.Url("/api/plans/remove-ghost/nodes/ghost"), 400);

        // Then it is refused by name
        refused.Errors.Single().ShouldContain("has no node 'ghost'");
    }

    // ------------------------------------------------------------------------------------------
    // POST / DELETE /api/plans/{slug}/nodes/{id}/depends-on
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_dependency_is_linked_in_the_body_and_unlinked_in_the_query()
    {
        // Given a plan whose issue node depends on nothing
        await authoredPlan("edges");

        // When fix is linked to upstream
        var linked = await send<PlanBody>(x => x.Post
            .Json(new LinkNodesRequest("upstream", "agent-a"))
            .ToUrl("/api/plans/edges/nodes/fix/depends-on"), 200);

        // Then fix depends on upstream
        linked.Nodes.Single(n => n.Id == "fix").DependsOn.ShouldBe(["upstream"]);

        // When the same edge is linked again
        await send<PlanBody>(x => x.Post
            .Json(new LinkNodesRequest("upstream", "agent-a"))
            .ToUrl("/api/plans/edges/nodes/fix/depends-on"), 200);

        // Then nothing more was recorded — one dependency_added
        (await history("edges")).Count(h => h.Type == "dependency_added").ShouldBe(1);

        // When the edge is unlinked through the query string
        var unlinked = await send<PlanBody>(x => x.Delete.Url("/api/plans/edges/nodes/fix/depends-on?dependsOn=upstream&by=agent-b"), 200);

        // Then fix depends on nothing again
        unlinked.Nodes.Single(n => n.Id == "fix").DependsOn.ShouldBeEmpty();

        // And the history says who removed the edge
        var last = (await history("edges")).Last();
        last.Type.ShouldBe("dependency_removed");
        last.By.ShouldBe("agent-b");
    }

    [Fact]
    public async Task Unlinking_without_a_dependsOn_query_is_a_400_and_drops_no_edge()
    {
        // Given downstream depends on upstream
        await authoredPlan("unlink-bare");

        // When the edge DELETE carries no dependsOn
        var refused = await send<ErrorsWire>(x => x.Delete.Url("/api/plans/unlink-bare/nodes/downstream/depends-on"), 400);

        // Then the refusal names the missing parameter
        refused.Errors.Single().ShouldContain("'dependsOn' query parameter is required");

        // And the edge is still there
        (await plan("unlink-bare")).Nodes.Single(n => n.Id == "downstream").DependsOn.ShouldBe(["upstream"]);
    }

    [Fact]
    public async Task Linking_to_a_node_the_plan_does_not_have_is_refused_with_the_qualified_hint()
    {
        // Given a plan without a node named ghost
        await authoredPlan("link-ghost");

        // When fix is linked to ghost
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new LinkNodesRequest("ghost", "spec"))
            .ToUrl("/api/plans/link-ghost/nodes/fix/depends-on"), 400);

        // Then it is refused, saying how to name a node in another plan
        refused.Errors.Single().ShouldContain("no node 'ghost'");
        refused.Errors.Single().ShouldContain("plan/node");
    }

    [Fact]
    public async Task Linking_an_edge_that_closes_a_cycle_is_refused()
    {
        // Given upstream <- downstream
        await authoredPlan("link-cycle");

        // When upstream is linked to downstream
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new LinkNodesRequest("downstream", "spec"))
            .ToUrl("/api/plans/link-cycle/nodes/upstream/depends-on"), 400);

        // Then the refusal says cycle
        refused.Errors.ShouldContain(e => e.Contains("cycle"));
    }

    [Fact]
    public async Task A_cross_plan_dependency_is_linked_as_plan_slash_node_and_the_borrowed_node_cannot_then_be_removed()
    {
        // Given two plans, the other one with a node named base
        await authoredPlan("borrower");
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("lender", "Lender", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await addNode("lender", new NodeSpec { Id = "base", Kind = "test-run-gate", DependsOn = [] });

        // When fix is linked to lender/base — the slash rides in the body, not the path
        var linked = await send<PlanBody>(x => x.Post
            .Json(new LinkNodesRequest("lender/base", "spec"))
            .ToUrl("/api/plans/borrower/nodes/fix/depends-on"), 200);

        // Then fix depends on the qualified reference
        linked.Nodes.Single(n => n.Id == "fix").DependsOn.ShouldBe(["lender/base"]);

        // When the lender tries to remove base
        var refused = await send<ErrorsWire>(x => x.Delete.Url("/api/plans/lender/nodes/base"), 400);

        // Then it is refused, naming the borrower's node
        refused.Errors.Single().ShouldContain("borrower/fix");

        // When the edge is unlinked with the qualified reference in the query
        var unlinked = await send<PlanBody>(x => x.Delete.Url("/api/plans/borrower/nodes/fix/depends-on?dependsOn=lender/base"), 200);

        // Then the edge is gone
        unlinked.Nodes.Single(n => n.Id == "fix").DependsOn.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_cross_plan_dependency_on_a_node_no_active_plan_has_is_refused()
    {
        // Given one plan, and no plan named elsewhere
        await authoredPlan("dangling");

        // When fix is linked to elsewhere/base
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new LinkNodesRequest("elsewhere/base", "spec"))
            .ToUrl("/api/plans/dangling/nodes/fix/depends-on"), 400);

        // Then it is refused as not a node in an active plan
        refused.Errors.Single().ShouldContain("not a node in an active plan");
    }

    // ------------------------------------------------------------------------------------------
    // POST /api/plans/{slug}/nodes/{id}/bind
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_unrealized_issue_node_binds_to_its_issue_number_and_keeps_its_repo()
    {
        // Given an issue node with a repo alias and no issue number
        await authoredPlan("bind");

        // When it is bound to issue 42, naming no repo
        var bound = await send<PlanBody>(x => x.Post
            .Json(new BindNodeRequest(null, 42, null, "agent-a"))
            .ToUrl("/api/plans/bind/nodes/fix/bind"), 200);

        // Then the node carries the number and its resolved repo
        var fix = bound.Nodes.Single(n => n.Id == "fix");
        fix.Issue.ShouldBe(42);
        fix.Repo.ShouldBe("JasperFx/bobcat");

        // And the history records the binding by who asked
        var last = (await history("bind")).Last();
        last.Type.ShouldBe("node_bound");
        last.By.ShouldBe("agent-a");
    }

    [Fact]
    public async Task Only_issue_and_pr_nodes_bind_to_GitHub()
    {
        // Given a plan with a gate node
        await authoredPlan("bind-gate");

        // When the gate is bound to an issue
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new BindNodeRequest("JasperFx/bobcat", 1, null, "spec"))
            .ToUrl("/api/plans/bind-gate/nodes/upstream/bind"), 400);

        // Then it is refused for its kind
        refused.Errors.Single().ShouldContain("only issue and pr nodes bind to GitHub");
    }

    [Fact]
    public async Task A_pr_number_on_an_issue_node_is_refused_with_the_yaml_paths_message()
    {
        // Given an unbound issue node
        await authoredPlan("bind-wrong");

        // When it is bound with a pr number
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new BindNodeRequest(null, null, 7, "spec"))
            .ToUrl("/api/plans/bind-wrong/nodes/fix/bind"), 400);

        // Then it is refused exactly as a YAML document saying so would be
        refused.Errors.ShouldContain(e => e.Contains("'pr' does not apply to issue nodes"));

        // And the node is still unbound
        (await plan("bind-wrong")).Nodes.Single(n => n.Id == "fix").Pr.ShouldBeNull();
    }

    [Fact]
    public async Task Binding_with_no_number_at_all_is_refused()
    {
        // Given an unbound issue node
        await authoredPlan("bind-none");

        // When it is bound with neither an issue nor a pr number
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new BindNodeRequest(null, null, null, "spec"))
            .ToUrl("/api/plans/bind-none/nodes/fix/bind"), 400);

        // Then it is refused for needing a number
        refused.Errors.Single().ShouldContain("needs an issue or pr number");
    }

    // ------------------------------------------------------------------------------------------
    // POST /api/plans/rescan
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_rescan_imports_a_new_plan_file_and_a_second_rescan_reports_it_stored()
    {
        // Given a plan file in the plans directory the store has never seen
        var plansPath = PlanImporter.ResolvePlansPath(Host.Services.GetRequiredService<IConfiguration>());
        var file = Path.Combine(plansPath, "rescanned.yaml");
        await File.WriteAllTextAsync(file,
            """
            schema: 1
            plan: rescanned
            title: From a file
            nodes:
              - id: gate
                kind: test-run-gate
            """, TestContext.Current.CancellationToken);

        try
        {
            // When the directory is rescanned
            var first = await send<ImportReportWire>(x => x.Post.Url("/api/plans/rescan"), 200);

            // Then the file is itemized as imported, with what it appended
            var entry = first.Entries.Single(e => e.File == "rescanned.yaml");
            entry.Plan.ShouldBe("rescanned");
            entry.Outcome.ShouldBe("imported");
            entry.EventsAppended.ShouldBe(2);
            first.Imported.ShouldBe(1);
            first.Failed.ShouldBe(0);

            // And the plan is live
            (await plan("rescanned")).Title.ShouldBe("From a file");

            // When the directory is rescanned again
            var second = await send<ImportReportWire>(x => x.Post.Url("/api/plans/rescan"), 200);

            // Then the file is reported stored — the store is the master copy, and nothing was appended
            var again = second.Entries.Single(e => e.File == "rescanned.yaml");
            again.Outcome.ShouldBe("stored");
            again.EventsAppended.ShouldBe(0);
            second.Imported.ShouldBe(0);
            (await history("rescanned")).Count.ShouldBe(2);
        }
        finally
        {
            // The plans directory is shared by every spec in the assembly; a reset does not empty it.
            File.Delete(file);
        }
    }

    [Fact]
    public async Task A_rescan_never_changes_a_plan_the_store_already_has_even_when_the_file_differs()
    {
        // Given a plan authored over REST
        await authoredPlan("master-copy");

        // And a file for the same plan that would remove every node
        var plansPath = PlanImporter.ResolvePlansPath(Host.Services.GetRequiredService<IConfiguration>());
        var file = Path.Combine(plansPath, "master-copy.yaml");
        await File.WriteAllTextAsync(file,
            """
            schema: 1
            plan: master-copy
            title: A stale file
            nodes:
              - id: other
                kind: test-run-gate
            """, TestContext.Current.CancellationToken);

        try
        {
            // When the directory is rescanned
            var report = await send<ImportReportWire>(x => x.Post.Url("/api/plans/rescan"), 200);

            // Then the file is reported stored
            report.Entries.Single(e => e.File == "master-copy.yaml").Outcome.ShouldBe("stored");

            // And the stored plan is exactly as it was authored
            var stored = await plan("master-copy");
            stored.Title.ShouldBe("Authoring");
            stored.Nodes.Select(n => n.Id).ShouldBe(["upstream", "downstream", "fix"], ignoreOrder: true);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task A_rescan_itemizes_a_file_that_does_not_parse_as_failed_by_name()
    {
        // Given a plans directory with a file that is not a plan document
        var plansPath = PlanImporter.ResolvePlansPath(Host.Services.GetRequiredService<IConfiguration>());
        var file = Path.Combine(plansPath, "broken.yaml");
        await File.WriteAllTextAsync(file, "schema: 1\nplan: broken\nnodes:\n  - id: x\n    kind: nonsense\n",
            TestContext.Current.CancellationToken);

        try
        {
            // When the directory is rescanned
            var report = await send<ImportReportWire>(x => x.Post.Url("/api/plans/rescan"), 200);

            // Then the file is itemized as failed, with its errors
            var entry = report.Entries.Single(e => e.File == "broken.yaml");
            entry.Outcome.ShouldBe("failed");
            entry.Errors.ShouldNotBeEmpty();
            report.Failed.ShouldBe(1);

            // And no plan was created from it
            await Host.Scenario(x =>
            {
                x.Get.Url("/api/plans/broken");
                x.StatusCodeShouldBe(404);
            });
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ------------------------------------------------------------------------------------------
    // POST / DELETE /api/plans/{slug}/nodes/{id}/approve
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_person_approves_an_issue_node_over_REST_and_withdraws_the_go_ahead()
    {
        // Given a plan with an issue node
        await authoredPlan("go-ahead");

        // When a person approves it
        var approved = await send<ApprovalChangeWire>(x => x.Post
            .Json(new NodeApprovalRequest("jeremy"))
            .ToUrl("/api/plans/go-ahead/nodes/fix/approve"), 200);

        // Then it changed, and the status says who approved it
        approved.Changed.ShouldBeTrue();
        var status = await Host.GetAsJson<StatusWire>("/api/plans/go-ahead/status");
        status!.Nodes.Single(n => n.Id == "fix").ApprovedForAgents.ShouldNotBeNull().By.ShouldBe("jeremy");

        // When it is approved again
        var again = await send<ApprovalChangeWire>(x => x.Post
            .Json(new NodeApprovalRequest("jeremy"))
            .ToUrl("/api/plans/go-ahead/nodes/fix/approve"), 200);

        // Then nothing changed
        again.Changed.ShouldBeFalse();

        // When the go-ahead is withdrawn
        var withdrawn = await send<ApprovalChangeWire>(x => x.Delete.Url("/api/plans/go-ahead/nodes/fix/approve?by=jeremy"), 200);

        // Then it changed, and the status shows no approval
        withdrawn.Changed.ShouldBeTrue();
        status = await Host.GetAsJson<StatusWire>("/api/plans/go-ahead/status");
        status!.Nodes.Single(n => n.Id == "fix").ApprovedForAgents.ShouldBeNull();

        // When it is withdrawn again
        // Then there was nothing to withdraw
        (await send<ApprovalChangeWire>(x => x.Delete.Url("/api/plans/go-ahead/nodes/fix/approve"), 200)).Changed.ShouldBeFalse();
    }

    // ------------------------------------------------------------------------------------------
    // POST / DELETE /api/plans/{slug}/approve (stoat#127, a column's "approve all")
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_person_approves_a_column_and_the_cards_that_cannot_take_a_go_ahead_are_named_not_approved()
    {
        // Given a plan with two bound issue nodes, one already approved by someone else, and an unbound one
        await authoredPlan("column");
        await addNode("column", new NodeSpec { Id = "json", Kind = "issue", Repo = "bobcat", Issue = 571, DependsOn = [] });
        await addNode("column", new NodeSpec { Id = "cells", Kind = "issue", Repo = "bobcat", Issue = 572, DependsOn = [] });
        await addNode("column", new NodeSpec { Id = "html", Kind = "issue", Repo = "bobcat", Issue = 573, DependsOn = [] });
        await send<ApprovalChangeWire>(x => x.Post.Json(new NodeApprovalRequest("pat")).ToUrl("/api/plans/column/nodes/html/approve"), 200);

        // When a person approves the column
        var result = await send<BatchApprovalWire>(x => x.Post
            .Json(new NodesApprovalRequest(["json", "cells", "html", "fix"], "jeremy"))
            .ToUrl("/api/plans/column/approve"), 200);

        // Then the two that could take one are approved, and the others are named with why
        result.Approved.ShouldBe(["json", "cells"]);
        result.Skipped.ShouldBe([new SkippedWire("html", "already approved"), new SkippedWire("fix", "not bound to an issue")]);

        var status = (await Host.GetAsJson<StatusWire>("/api/plans/column/status"))!.Nodes.ToDictionary(n => n.Id);
        status["json"].ApprovedForAgents!.By.ShouldBe("jeremy");
        status["cells"].ApprovedForAgents!.By.ShouldBe("jeremy");
        status["html"].ApprovedForAgents!.By.ShouldBe("pat");
        status["fix"].ApprovedForAgents.ShouldBeNull();

        // And it is one go-ahead per node, with the same by and at
        var approvals = (await Host.GetAsJson<List<HistoryDataWire>>("/api/plans/column/history"))!
            .Where(x => x.Type == "node_approved_for_agents" && x.Data.By == "jeremy").ToList();
        approvals.Select(x => x.Data.NodeId).ShouldBe(["json", "cells"]);
        approvals.Select(x => x.Data.At).Distinct().ShouldHaveSingleItem();

        // When the column is withdrawn
        (await send<ApprovalChangeWire>(x => x.Delete.Url("/api/plans/column/approve?node=json&node=cells&node=fix&by=jeremy"), 200))
            .Changed.ShouldBeTrue();

        // Then only those go-aheads went, and pat's stays
        status = (await Host.GetAsJson<StatusWire>("/api/plans/column/status"))!.Nodes.ToDictionary(n => n.Id);
        status["json"].ApprovedForAgents.ShouldBeNull();
        status["cells"].ApprovedForAgents.ShouldBeNull();
        status["html"].ApprovedForAgents!.By.ShouldBe("pat");
    }

    [Fact]
    public async Task A_column_approval_naming_a_gate_or_nothing_is_refused_whole()
    {
        await authoredPlan("column-refused");

        (await send<ErrorsWire>(x => x.Post.Json(new NodesApprovalRequest(["fix", "upstream"], "jeremy"))
            .ToUrl("/api/plans/column-refused/approve"), 400)).Errors.Single().ShouldContain("only issue nodes take a go-ahead");
        (await send<ErrorsWire>(x => x.Post.Json(new NodesApprovalRequest([], "jeremy"))
            .ToUrl("/api/plans/column-refused/approve"), 400)).Errors.Single().ShouldContain("names no node");
        await Host.Scenario(x =>
        {
            x.Post.Json(new NodesApprovalRequest(["fix"], "jeremy")).ToUrl("/api/plans/no-such-plan/approve");
            x.StatusCodeShouldBe(404);
        });
    }

    [Fact]
    public async Task The_ready_list_and_the_plan_status_agree_on_every_go_ahead_and_expedite()
    {
        // 2026-10-16: next_ready_nodes was seen saying null for nodes plan_status called approved.
        await authoredPlan("agree");
        await addNode("agree", new NodeSpec { Id = "json", Kind = "issue", Repo = "bobcat", Issue = 571, DependsOn = [] });
        await send<BatchApprovalWire>(x => x.Post.Json(new NodesApprovalRequest(["json"], "jeremy")).ToUrl("/api/plans/agree/approve"), 200);
        await send<ApprovalChangeWire>(x => x.Post.Json(new NodeExpediteRequest("jeremy")).ToUrl("/api/plans/agree/nodes/upstream/expedite"), 200);

        var status = (await Host.GetAsJson<StatusWire>("/api/plans/agree/status"))!.Nodes.ToDictionary(n => n.Id);
        var ready = (await Host.GetAsJson<ReadyWire>("/api/plans/ready?plan=agree"))!.Ready;

        ready.Select(x => x.Id).ShouldContain("json");
        foreach (var node in ready) node.ShouldBe(status[node.Id]);
    }

    // ------------------------------------------------------------------------------------------
    // POST / DELETE /api/plans/{slug}/nodes/{id}/expedite (stoat#131)
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_person_expedites_a_node_over_REST_and_takes_it_back()
    {
        // Given a plan with a gate
        await authoredPlan("expedite");

        // When a person expedites it
        (await send<ApprovalChangeWire>(x => x.Post.Json(new NodeExpediteRequest("jeremy"))
            .ToUrl("/api/plans/expedite/nodes/downstream/expedite"), 200)).Changed.ShouldBeTrue();

        // Then the status says who, and the second press changes nothing
        (await Host.GetAsJson<StatusWire>("/api/plans/expedite/status"))!.Nodes.Single(n => n.Id == "downstream")
            .Expedited.ShouldNotBeNull().By.ShouldBe("jeremy");
        (await send<ApprovalChangeWire>(x => x.Post.Json(new NodeExpediteRequest("jeremy"))
            .ToUrl("/api/plans/expedite/nodes/downstream/expedite"), 200)).Changed.ShouldBeFalse();

        // When it is taken back
        (await send<ApprovalChangeWire>(x => x.Delete.Url("/api/plans/expedite/nodes/downstream/expedite?by=jeremy"), 200)).Changed.ShouldBeTrue();

        // Then the status shows none
        (await Host.GetAsJson<StatusWire>("/api/plans/expedite/status"))!.Nodes.Single(n => n.Id == "downstream").Expedited.ShouldBeNull();

        // And an unknown node is refused
        (await send<ErrorsWire>(x => x.Post.Json(new NodeExpediteRequest("jeremy"))
            .ToUrl("/api/plans/expedite/nodes/nope/expedite"), 400)).Errors.Single().ShouldContain("no node 'nope'");
    }

    // ------------------------------------------------------------------------------------------
    // POST /api/plans/{slug}/nodes/{id}/merge
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_person_switches_an_issue_node_to_merge_on_green_and_back_without_losing_its_go_ahead()
    {
        // Given an issue node a person approved, with no merge policy set
        await authoredPlan("landing");
        await send<ApprovalChangeWire>(x => x.Post.Json(new NodeApprovalRequest("jeremy")).ToUrl("/api/plans/landing/nodes/fix/approve"), 200);
        var status = await Host.GetAsJson<StatusWire>("/api/plans/landing/status");
        status!.Nodes.Single(n => n.Id == "fix").Merge.ShouldBe("manual-review");

        // When a person switches it to merge-on-green
        var changed = await send<ApprovalChangeWire>(x => x.Post
            .Json(new NodeMergePolicyRequest("merge-on-green", "jeremy"))
            .ToUrl("/api/plans/landing/nodes/fix/merge"), 200);

        // Then the status says so, and the go-ahead is still there
        changed.Changed.ShouldBeTrue();
        status = await Host.GetAsJson<StatusWire>("/api/plans/landing/status");
        var fix = status!.Nodes.Single(n => n.Id == "fix");
        fix.Merge.ShouldBe("merge-on-green");
        fix.ApprovedForAgents.ShouldNotBeNull();

        // When it is set again, nothing changes; and back to manual review is a change
        (await send<ApprovalChangeWire>(x => x.Post.Json(new NodeMergePolicyRequest("merge-on-green", "jeremy"))
            .ToUrl("/api/plans/landing/nodes/fix/merge"), 200)).Changed.ShouldBeFalse();
        (await send<ApprovalChangeWire>(x => x.Post.Json(new NodeMergePolicyRequest("manual-review", "jeremy"))
            .ToUrl("/api/plans/landing/nodes/fix/merge"), 200)).Changed.ShouldBeTrue();
    }

    [Fact]
    public async Task A_gate_has_no_merge_policy_and_an_unknown_policy_is_refused()
    {
        await authoredPlan("no-landing");

        (await send<ErrorsWire>(x => x.Post.Json(new NodeMergePolicyRequest("merge-on-green", "jeremy"))
            .ToUrl("/api/plans/no-landing/nodes/upstream/merge"), 400))
            .Errors.Single().ShouldContain("only issue, pr and consume nodes have a merge policy");

        (await send<ErrorsWire>(x => x.Post.Json(new NodeMergePolicyRequest("yolo", "jeremy"))
            .ToUrl("/api/plans/no-landing/nodes/fix/merge"), 400))
            .Errors.Single().ShouldContain("is not one of");
    }

    [Fact]
    public async Task A_gate_node_takes_no_go_ahead()
    {
        // Given a plan with a gate node
        await authoredPlan("no-go-ahead");

        // When the gate is approved
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new NodeApprovalRequest("jeremy"))
            .ToUrl("/api/plans/no-go-ahead/nodes/upstream/approve"), 400);

        // Then it is refused: only issue nodes take one
        refused.Errors.Single().ShouldContain("only issue nodes take a go-ahead");
    }

    [Fact]
    public async Task Approving_a_missing_node_is_a_400_and_on_a_missing_plan_a_404()
    {
        // Given a plan without a node named ghost
        await authoredPlan("approve-ghost");

        // When ghost is approved
        var refused = await send<ErrorsWire>(x => x.Post
            .Json(new NodeApprovalRequest("jeremy"))
            .ToUrl("/api/plans/approve-ghost/nodes/ghost/approve"), 400);

        // Then it is refused by name
        refused.Errors.Single().ShouldContain("has no node 'ghost'");

        // When a node on a plan that does not exist is approved
        // Then that is a 404
        await send<ErrorsWire>(x => x.Post
            .Json(new NodeApprovalRequest("jeremy"))
            .ToUrl("/api/plans/nowhere/nodes/fix/approve"), 404);
    }

    // ------------------------------------------------------------------------------------------
    // GET /api/plans/{slug}/timeline
    // ------------------------------------------------------------------------------------------

    private record TimelineWire(string Source, string Provenance, string? Node, string Summary, string? By, string? Session, string? Tone);

    [Fact]
    public async Task The_plans_activity_names_the_node_the_agent_and_how_a_gate_step_went()
    {
        // Given a plan authored over REST, a node claimed by an agent, and a gate step that failed
        await authoredPlan("timeline");
        await send<object>(x => x.Post.Json(new ClaimNodeRequest("codex", Session: "sess-7")).ToUrl("/api/plans/timeline/nodes/upstream/claim"), 200);
        var run = Guid.NewGuid();
        await send<object>(x => x.Post
            .Json(new Stoat.Coordination.Gates.GateRunStartRequest(run, null, "dotnet test", "48d5763ac1db", false, "box"))
            .ToUrl("/api/plans/timeline/nodes/upstream/gate-runs"), 200);
        await send<object>(x => x.Post
            .Json(new Stoat.Coordination.Gates.GateRunFinishRequest(1))
            .ToUrl($"/api/plans/timeline/nodes/upstream/gate-runs/{run}/finish"), 200);

        // When the plan's timeline is read
        var lines = (await Host.GetAsJson<List<TimelineWire>>("/api/plans/timeline/timeline"))!;

        // Then the newest line is the failed run, observed, on its node
        lines[0].Node.ShouldBe("upstream");
        lines[0].Source.ShouldBe("gate");
        lines[0].Provenance.ShouldBe("observed");
        lines[0].Tone.ShouldBe("failed");
        lines[0].Summary.ShouldStartWith("run failed (exit 1)");

        // And the claim says which agent and session, asserted
        var claimed = lines.Single(x => x.Summary == "claimed by codex");
        claimed.Node.ShouldBe("upstream");
        claimed.Session.ShouldBe("sess-7");
        claimed.Provenance.ShouldBe("asserted");

        // And authoring says which node and who
        lines.ShouldContain(x => x.Source == "plan" && x.Node == "downstream" && x.Summary == "added (test-run-gate)");
        lines.ShouldContain(x => x.Source == "plan" && x.Node == "fix" && x.Summary == "added (issue)" && x.By == "spec");
    }

    [Fact]
    public async Task A_plan_that_never_existed_has_no_timeline()
    {
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/plans/never-was/timeline");
            x.StatusCodeShouldBe(404);
        });
    }
}
