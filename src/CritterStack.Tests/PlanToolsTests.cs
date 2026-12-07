using System.Text.Json;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// The plan-authoring MCP tools over the real coordination store: each tool only sends a command
/// to <c>PlanHandler</c> (or reads a snapshot) and relays the answer, so these pin the RELAY — the
/// JSON an agent reads back, and that the refusal the handler makes reaches the agent with its
/// reason. The decisions themselves are pinned in <c>PlanHandlerTests</c> and <c>PlanSpecs</c>.
/// </summary>
public class PlanToolsTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("plan-tools");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    private IDocumentSessionFactory store => _host.Services.GetRequiredService<IDocumentSessionFactory>();

    private const string Document =
        """
        schema: 1
        plan: tooled
        title: Built by tools
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: upstream
            kind: test-run-gate
          - id: downstream
            kind: test-run-gate
            depends_on: [upstream]
          - id: fix
            kind: issue
            repo: bobcat
        """;

    private async Task seed()
        => parse(await PlanTools.ImportPlan(_host.Bus, Document, "seed", cancellationToken: ct)).GetProperty("changed").GetBoolean().ShouldBeTrue();

    // A plan-editing tool answers with the nodes it touched, not the whole plan (critterstack#75).
    private static JsonElement node(JsonElement relayed, string id)
        => relayed.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("id").GetString() == id);

    private static string[] dependsOn(JsonElement node)
        => node.GetProperty("dependsOn").EnumerateArray().Select(x => x.GetString()!).ToArray();

    private static string firstError(JsonElement refused) => refused.GetProperty("errors")[0].GetString()!;

    private async Task<string[]> historyTypes(string slug)
        => parse(await PlanTools.PlanHistoryFor(store, slug, ct)).EnumerateArray()
            .Select(x => x.GetProperty("type").GetString()!).ToArray();

    // ------------------------------------------------------------------------------------------
    // create_plan / list_plans / get_plan
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task a_plan_created_by_the_tool_is_listed_and_readable_by_slug()
    {
        var created = parse(await PlanTools.CreatePlan(_host.Bus, "fresh", "agent-a", title: "Fresh plan",
            repos: new Dictionary<string, string> { ["critterstack"] = "JasperFx/critterstack" }, color: "#123456", cancellationToken: ct));

        created.GetProperty("changed").GetBoolean().ShouldBeTrue();
        created.GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        created.GetProperty("plan").GetProperty("slug").GetString().ShouldBe("fresh");
        created.GetProperty("plan").GetProperty("color").GetString().ShouldBe("#123456");

        var listed = parse(await PlanTools.ListPlans(_host.Plans, ct));
        listed.GetArrayLength().ShouldBe(1);
        listed[0].GetProperty("slug").GetString().ShouldBe("fresh");
        listed[0].GetProperty("title").GetString().ShouldBe("Fresh plan");

        var detail = parse(await PlanTools.GetPlan(_host.Plans, "fresh", ct));
        detail.GetProperty("title").GetString().ShouldBe("Fresh plan");
        detail.GetProperty("repos").GetProperty("critterstack").GetString().ShouldBe("JasperFx/critterstack");
        detail.GetProperty("nodes").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task creating_a_plan_that_already_exists_is_refused_rather_than_resetting_it()
    {
        await seed();

        var refused = parse(await PlanTools.CreatePlan(_host.Bus, "tooled", "agent-a", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("already exists");

        // The plan the agent tried to create over is untouched.
        parse(await PlanTools.GetPlan(_host.Plans, "tooled", ct)).GetProperty("nodes").GetArrayLength().ShouldBe(3);
    }

    [Fact]
    public async Task create_plan_refuses_a_colour_that_is_not_rrggbb()
    {
        var refused = parse(await PlanTools.CreatePlan(_host.Bus, "tinted", "agent-a", color: "blue", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("#rrggbb");
        parse(await PlanTools.ListPlans(_host.Plans, ct)).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task get_plan_on_a_slug_that_is_not_here_names_list_plans()
    {
        parse(await PlanTools.GetPlan(_host.Plans, "nowhere", ct))
            .GetProperty("error").GetString()!.ShouldContain("no plan 'nowhere' — list_plans shows what exists");
    }

    // ------------------------------------------------------------------------------------------
    // change_plan
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task change_plan_changes_only_what_it_names_and_restating_it_records_nothing()
    {
        await seed();

        var changed = parse(await PlanTools.ChangePlan(_host.Bus, "tooled", "agent-a", title: "Renamed", cancellationToken: ct));
        changed.GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        changed.GetProperty("plan").GetProperty("title").GetString().ShouldBe("Renamed");

        // Omitted values keep their current value: the alias survives a title change.
        changed.GetProperty("plan").GetProperty("repos").GetProperty("bobcat").GetString().ShouldBe("JasperFx/bobcat");

        var again = parse(await PlanTools.ChangePlan(_host.Bus, "tooled", "agent-a", title: "Renamed", cancellationToken: ct));
        again.GetProperty("changed").GetBoolean().ShouldBeFalse();
        again.GetProperty("eventsRecorded").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task change_plan_on_a_missing_plan_says_no_such_plan()
    {
        var refused = parse(await PlanTools.ChangePlan(_host.Bus, "nowhere", "agent-a", title: "x", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("no such plan");
        firstError(refused).ShouldContain("no plan 'nowhere'");
    }

    // ------------------------------------------------------------------------------------------
    // archive_plan / plan_history
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task an_archived_plan_leaves_the_active_set_and_keeps_its_history()
    {
        await seed();

        parse(await PlanTools.ArchivePlan(_host.Bus, "tooled", "agent-a", cancellationToken: ct)).GetProperty("changed").GetBoolean().ShouldBeTrue();

        parse(await PlanTools.ListPlans(_host.Plans, ct)).GetArrayLength().ShouldBe(0);
        parse(await PlanTools.GetPlan(_host.Plans, "tooled", ct)).GetProperty("error").GetString()!.ShouldContain("no plan 'tooled'");

        // The stream stays — archiving is not deleting.
        (await historyTypes("tooled")).Last().ShouldBe("plan_archived");

        // An archived plan is not there to archive again.
        parse(await PlanTools.ArchivePlan(_host.Bus, "tooled", "agent-a", cancellationToken: ct)).GetProperty("error").GetString().ShouldBe("no such plan");
    }

    [Fact]
    public async Task plan_history_reads_every_change_oldest_first_with_who_made_it()
    {
        await seed();
        await PlanTools.ChangePlan(_host.Bus, "tooled", "agent-b", title: "Renamed", cancellationToken: ct);

        var history = parse(await PlanTools.PlanHistoryFor(store, "tooled", ct)).EnumerateArray().ToArray();

        history.Select(x => x.GetProperty("type").GetString())
            .ShouldBe(["plan_created", "node_added", "node_added", "node_added", "plan_header_changed"]);
        history.First().GetProperty("by").GetString().ShouldBe("seed");
        history.Last().GetProperty("by").GetString().ShouldBe("agent-b");
    }

    [Fact]
    public async Task plan_history_of_a_plan_that_never_existed_is_an_error_not_an_empty_list()
    {
        parse(await PlanTools.PlanHistoryFor(store, "nowhere", ct))
            .GetProperty("error").GetString()!.ShouldContain("no plan 'nowhere'");
    }

    // ------------------------------------------------------------------------------------------
    // import_plan / export_plan
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task importing_the_same_document_twice_records_nothing_the_second_time()
    {
        var first = parse(await PlanTools.ImportPlan(_host.Bus, Document, "agent-a", cancellationToken: ct));
        first.GetProperty("eventsRecorded").GetInt32().ShouldBe(4);
        first.GetProperty("plan").GetProperty("title").GetString().ShouldBe("Built by tools");

        var second = parse(await PlanTools.ImportPlan(_host.Bus, Document, "agent-a", cancellationToken: ct));
        second.GetProperty("changed").GetBoolean().ShouldBeFalse();
        second.GetProperty("eventsRecorded").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task import_plan_diffs_a_changed_document_into_the_plan_it_names()
    {
        await seed();

        var changed = parse(await PlanTools.ImportPlan(_host.Bus, Document.Replace("title: Built by tools", "title: Retitled"), "agent-a", cancellationToken: ct));

        changed.GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        (await historyTypes("tooled")).Last().ShouldBe("plan_header_changed");
    }

    // ------------------------------------------------------------------- merge-on-green is a person's

    private async Task<string?> mergeOf(string id)
        => parse(await PlanTools.PlanStatusFor(_host.Plans, _host.Reader, "tooled", ct))
            .GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("id").GetString() == id)
            .GetProperty("merge").GetString();

    [Fact]
    public async Task an_agent_that_is_not_the_plans_live_lead_can_never_turn_on_merge_on_green()
    {
        await seed();

        // Not by changing a node...
        var changed = parse(await PlanTools.ChangePlanNode(_host.Bus, "tooled", "fix", "issue", "agent-a",
            repo: "bobcat", merge: "merge-on-green", cancellationToken: ct));
        changed.GetProperty("error").GetString().ShouldBe("refused");
        firstError(changed).ShouldContain("only a person can set merge-on-green ('fix')");

        // ...nor by adding one...
        var added = parse(await PlanTools.AddPlanNode(_host.Bus, "tooled", "fix-2", "issue", "agent-a",
            repo: "bobcat", merge: "merge-on-green", cancellationToken: ct));
        firstError(added).ShouldContain("only a person can set merge-on-green ('fix-2')");

        // ...nor by importing a document that says so, which is refused whole.
        var imported = parse(await PlanTools.ImportPlan(_host.Bus,
            Document.Replace("    repo: bobcat", "    repo: bobcat\n    merge: merge-on-green").Replace("title: Built by tools", "title: Retitled"),
            "agent-a", cancellationToken: ct));
        firstError(imported).ShouldContain("only a person can set merge-on-green");

        // ...nor by the pill's twin, which only the plan's live lead may call, relaying a person; this plan has none.
        var relayed = parse(await CritterStack.Coordination.Leads.LeadRelayTools.SetMergePolicy(_host.Bus, _host.Plans, _host.Reader, "tooled", "fix",
            "merge-on-green", "agent-a", "agent-a-session", "jeremy", ct));
        firstError(relayed).ShouldContain("has no lead");

        (await mergeOf("fix")).ShouldBe("manual-review");
        (await historyTypes("tooled")).ShouldNotContain("node_merge_policy_changed");
    }

    [Fact]
    public async Task an_agent_keeps_a_persons_merge_on_green_when_it_edits_the_node_and_may_turn_it_off()
    {
        await seed();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new SetNodeMergePolicy("tooled", "fix", "merge-on-green", "jeremy"), ct))
            .EventsAppended.ShouldBe(1);

        // Passing the policy back while retitling is no escalation: a person set it.
        var retitled = parse(await PlanTools.ChangePlanNode(_host.Bus, "tooled", "fix", "issue", "agent-a",
            title: "Fix it", repo: "bobcat", merge: "merge-on-green", cancellationToken: ct));
        retitled.GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        (await mergeOf("fix")).ShouldBe("merge-on-green");

        // Back to manual review is the safe direction, and always allowed.
        parse(await PlanTools.ChangePlanNode(_host.Bus, "tooled", "fix", "issue", "agent-a",
            title: "Fix it", repo: "bobcat", merge: "manual-review", cancellationToken: ct)).GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        (await mergeOf("fix")).ShouldBe("manual-review");
    }

    [Fact]
    public async Task a_person_importing_a_document_may_set_merge_on_green()
    {
        await seed();

        // The REST import and the plan page send no FromAgent: it is the agent path that is closed.
        var result = await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("tooled",
            Document.Replace("    repo: bobcat", "    repo: bobcat\n    merge: merge-on-green"), "jeremy"), ct);

        result.Succeeded.ShouldBeTrue();
        (await mergeOf("fix")).ShouldBe("merge-on-green");
    }

    [Fact]
    public async Task a_document_that_does_not_parse_is_refused_with_its_errors_and_creates_nothing()
    {
        var refused = parse(await PlanTools.ImportPlan(_host.Bus, "schema: 1\nplan: broken\nnodes:\n  - id: x\n    kind: nonsense\n", "agent-a", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("the document does not parse");
        refused.GetProperty("errors").GetArrayLength().ShouldBeGreaterThan(0);
        parse(await PlanTools.ListPlans(_host.Plans, ct)).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task an_exported_plan_imports_back_into_itself_recording_nothing()
    {
        await seed();
        await PlanTools.BindPlanNode(_host.Bus, "tooled", "fix", "agent-a", issue: 12, cancellationToken: ct);

        var yaml = await PlanTools.ExportPlan(_host.Plans, "tooled", ct);
        yaml.ShouldStartWith("schema: 1\nplan: tooled\n");
        yaml.ShouldContain("issue: 12");

        parse(await PlanTools.ImportPlan(_host.Bus, yaml, "agent-a", cancellationToken: ct)).GetProperty("eventsRecorded").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task export_plan_on_a_slug_that_is_not_here_is_an_error_not_an_empty_document()
    {
        parse(await PlanTools.ExportPlan(_host.Plans, "nowhere", ct))
            .GetProperty("error").GetString()!.ShouldContain("no plan 'nowhere'");
    }

    // ------------------------------------------------------------------------------------------
    // plan_status
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task plan_status_derives_every_node_and_lists_only_the_ready_ones()
    {
        await seed();

        var status = parse(await PlanTools.PlanStatusFor(_host.Plans, _host.Reader, "tooled", ct));

        var nodes = status.GetProperty("nodes").EnumerateArray().ToDictionary(n => n.GetProperty("id").GetString()!);
        nodes.Keys.ShouldBe(["upstream", "downstream", "fix"], ignoreOrder: true);

        // Unbound issue = unrealized; a gate with no observed run = unknown, which IS ready.
        nodes["fix"].GetProperty("status").GetString().ShouldBe("unrealized");
        nodes["upstream"].GetProperty("ready").GetBoolean().ShouldBeTrue();

        // downstream waits on a gate that is not done.
        nodes["downstream"].GetProperty("ready").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task plan_status_on_a_slug_that_is_not_here_names_list_plans()
    {
        parse(await PlanTools.PlanStatusFor(_host.Plans, _host.Reader, "nowhere", ct))
            .GetProperty("error").GetString()!.ShouldContain("list_plans shows what exists");
    }

    // ------------------------------------------------------------------------------------------
    // change_plan_node / remove_plan_node
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task change_plan_node_replaces_the_node_wholesale_so_an_omitted_edge_is_cleared()
    {
        await seed();

        var changed = parse(await PlanTools.ChangePlanNode(_host.Bus, "tooled", "downstream", "test-run-gate", "agent-a",
            title: "Downstream gate", cancellationToken: ct));

        changed.GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        var downstream = node(changed, "downstream");
        downstream.GetProperty("title").GetString().ShouldBe("Downstream gate");

        // Wholesale: depends_on was not restated, so the edge to upstream is gone.
        dependsOn(downstream).ShouldBeEmpty();
        (await historyTypes("tooled")).Last().ShouldBe("node_changed");
    }

    [Fact]
    public async Task change_plan_node_on_a_node_the_plan_does_not_have_points_at_add_plan_node()
    {
        await seed();

        var refused = parse(await PlanTools.ChangePlanNode(_host.Bus, "tooled", "ghost", "test-run-gate", "agent-a", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("add_plan_node to create it");
    }

    [Fact]
    public async Task change_plan_node_refuses_a_field_that_does_not_apply_to_the_kind()
    {
        await seed();

        var refused = parse(await PlanTools.ChangePlanNode(_host.Bus, "tooled", "fix", "issue", "agent-a",
            repo: "bobcat", pr: 3, cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("'pr' does not apply to issue nodes");
    }

    [Fact]
    public async Task remove_plan_node_is_refused_while_another_node_depends_on_it_and_succeeds_once_unlinked()
    {
        await seed();

        var refused = parse(await PlanTools.RemovePlanNode(_host.Bus, "tooled", "upstream", "agent-a", cancellationToken: ct));
        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("depended on by downstream");

        parse(await PlanTools.UnlinkPlanNodes(_host.Bus, "tooled", "downstream", "upstream", "agent-a", cancellationToken: ct))
            .GetProperty("changed").GetBoolean().ShouldBeTrue();

        var removed = parse(await PlanTools.RemovePlanNode(_host.Bus, "tooled", "upstream", "agent-a", cancellationToken: ct));
        removed.GetProperty("changed").GetBoolean().ShouldBeTrue();
        removed.GetProperty("removed").EnumerateArray().Select(x => x.GetString()).ShouldBe(["upstream"]);
        removed.GetProperty("nodes").GetArrayLength().ShouldBe(0);
        removed.GetProperty("plan").GetProperty("nodes").GetInt32().ShouldBe(2);
    }

    // ------------------------------------------------------------------------------------------
    // link_plan_nodes / unlink_plan_nodes
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task link_then_unlink_round_trips_an_edge_and_linking_it_twice_records_once()
    {
        await seed();

        var linked = parse(await PlanTools.LinkPlanNodes(_host.Bus, "tooled", "fix", "upstream", "agent-a", cancellationToken: ct));
        linked.GetProperty("changed").GetBoolean().ShouldBeTrue();
        dependsOn(node(linked, "fix")).ShouldBe(["upstream"]);

        parse(await PlanTools.LinkPlanNodes(_host.Bus, "tooled", "fix", "upstream", "agent-a", cancellationToken: ct))
            .GetProperty("changed").GetBoolean().ShouldBeFalse();

        var unlinked = parse(await PlanTools.UnlinkPlanNodes(_host.Bus, "tooled", "fix", "upstream", "agent-a", cancellationToken: ct));
        unlinked.GetProperty("changed").GetBoolean().ShouldBeTrue();
        dependsOn(node(unlinked, "fix")).ShouldBeEmpty();

        // Unlinking an edge that is not there is no change, not a refusal.
        parse(await PlanTools.UnlinkPlanNodes(_host.Bus, "tooled", "fix", "upstream", "agent-a", cancellationToken: ct))
            .GetProperty("changed").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task link_plan_nodes_refuses_an_edge_that_would_close_a_cycle()
    {
        await seed();

        var refused = parse(await PlanTools.LinkPlanNodes(_host.Bus, "tooled", "upstream", "downstream", "agent-a", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        refused.GetProperty("errors").EnumerateArray().ShouldContain(e => e.GetString()!.Contains("cycle"));
        dependsOn(parse(await PlanTools.GetPlan(_host.Plans, "tooled", ct)).GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("id").GetString() == "upstream")).ShouldBeEmpty();
    }

    [Fact]
    public async Task link_plan_nodes_refuses_a_cross_plan_reference_to_a_node_no_active_plan_has()
    {
        await seed();

        var refused = parse(await PlanTools.LinkPlanNodes(_host.Bus, "tooled", "fix", "elsewhere/base", "agent-a", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("not a node in an active plan");
    }

    [Fact]
    public async Task link_plan_nodes_takes_a_qualified_reference_into_another_plan()
    {
        await seed();
        await PlanTools.CreatePlan(_host.Bus, "lender", "agent-a", cancellationToken: ct);
        await PlanTools.AddPlanNode(_host.Bus, "lender", "base", "test-run-gate", "agent-a", cancellationToken: ct);

        var linked = parse(await PlanTools.LinkPlanNodes(_host.Bus, "tooled", "fix", "lender/base", "agent-a", cancellationToken: ct));

        linked.GetProperty("changed").GetBoolean().ShouldBeTrue();
        dependsOn(node(linked, "fix")).ShouldBe(["lender/base"]);
    }

    // ------------------------------------------------------------------------------------------
    // bind_plan_node
    // ------------------------------------------------------------------------------------------

    [Fact]
    public async Task bind_plan_node_materializes_an_unrealized_issue_node()
    {
        await seed();

        var bound = parse(await PlanTools.BindPlanNode(_host.Bus, "tooled", "fix", "agent-a", issue: 42, cancellationToken: ct));

        bound.GetProperty("changed").GetBoolean().ShouldBeTrue();
        var fix = node(bound, "fix");
        fix.GetProperty("issue").GetInt32().ShouldBe(42);
        fix.GetProperty("repo").GetString().ShouldBe("JasperFx/bobcat");

        var status = parse(await PlanTools.PlanStatusFor(_host.Plans, _host.Reader, "tooled", ct));
        status.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("id").GetString() == "fix")
            .GetProperty("status").GetString().ShouldNotBe("unrealized");

        // Binding to what it is already bound to records nothing.
        parse(await PlanTools.BindPlanNode(_host.Bus, "tooled", "fix", "agent-a", issue: 42, cancellationToken: ct))
            .GetProperty("changed").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task bind_plan_node_refuses_a_node_that_is_not_an_issue_or_a_pr()
    {
        await seed();

        var refused = parse(await PlanTools.BindPlanNode(_host.Bus, "tooled", "upstream", "agent-a", repo: "bobcat", issue: 1, cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("only issue and pr nodes bind to GitHub");
    }

    // ------------------------------------------------------------------------------------------
    // report_node_step
    // ------------------------------------------------------------------------------------------

    private async Task claimedWithSteps()
    {
        await seed();
        parse(await PlanTools.ClaimNode(_host.Plans, _host.Reader, _host.Bus, "tooled", "upstream", "agent-a", cancellationToken: ct))
            .GetProperty("claimed").GetBoolean().ShouldBeTrue();
        parse(await PlanTools.DeclareNodeSteps(_host.Bus, "tooled", "upstream", "agent-a",
                [new ClaimStepSpec("build", "Build it"), new ClaimStepSpec("specs", "Specs green", RunTag: "tooled/upstream")], ct))
            .GetProperty("recorded").GetBoolean().ShouldBeTrue();
    }

    private static JsonElement step(JsonElement relayed, string id)
        => relayed.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("id").GetString() == id);

    [Fact]
    public async Task the_holder_reports_a_step_and_reporting_the_same_state_again_records_nothing()
    {
        await claimedWithSteps();

        var reported = parse(await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-a", "build", "done",
            note: "compiled", exitCode: 0, cancellationToken: ct));

        reported.GetProperty("recorded").GetBoolean().ShouldBeTrue();
        var build = step(reported, "build");
        build.GetProperty("state").GetString().ShouldBe("done");
        build.GetProperty("note").GetString().ShouldBe("compiled");
        build.GetProperty("exitCode").GetInt32().ShouldBe(0);
        step(reported, "specs").GetProperty("state").GetString().ShouldBe("pending");

        parse(await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-a", "build", "done", cancellationToken: ct))
            .GetProperty("recorded").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task every_step_reported_done_through_the_tool_never_makes_the_node_done()
    {
        await claimedWithSteps();

        await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-a", "build", "done", cancellationToken: ct);
        await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-a", "specs", "done", cancellationToken: ct);

        var status = parse(await PlanTools.PlanStatusFor(_host.Plans, _host.Reader, "tooled", ct));
        status.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("id").GetString() == "upstream")
            .GetProperty("status").GetString().ShouldNotBe("done");
    }

    [Fact]
    public async Task a_step_report_from_an_agent_that_does_not_hold_the_node_is_refused()
    {
        await claimedWithSteps();

        var refused = parse(await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-b", "build", "done", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("held by 'agent-a'");
    }

    [Fact]
    public async Task a_step_report_on_a_node_nobody_holds_is_refused_even_after_a_release()
    {
        await claimedWithSteps();
        parse(await PlanTools.ReleaseNode(_host.Bus, "tooled", "upstream", "agent-a", ct)).GetProperty("released").GetBoolean().ShouldBeTrue();

        var refused = parse(await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-a", "build", "done", cancellationToken: ct));

        refused.GetProperty("error").GetString().ShouldBe("refused");
        firstError(refused).ShouldContain("nobody holds this node — claim_node first");
    }

    [Fact]
    public async Task a_step_report_naming_an_undeclared_step_or_an_unknown_state_is_refused()
    {
        await claimedWithSteps();

        firstError(parse(await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-a", "deploy", "done", cancellationToken: ct)))
            .ShouldContain("no step 'deploy' is declared on this claim");

        firstError(parse(await PlanTools.ReportNodeStep(_host.Bus, "tooled", "upstream", "agent-a", "build", "finished", cancellationToken: ct)))
            .ShouldContain("state 'finished' is not one of");
    }

    // ------------------------------------------------------------------- report_gate_result

    [Fact]
    public async Task report_gate_result_records_an_assertion_that_counts_only_once_a_person_allows_it()
    {
        await seed();

        var unheard = parse(await PlanTools.ReportGateResult(_host.Bus, "tooled", "upstream", "agent-a", true, "ran it by hand", ct));
        unheard.GetProperty("recorded").GetBoolean().ShouldBeTrue();
        unheard.GetProperty("counts").GetBoolean().ShouldBeFalse();
        unheard.GetProperty("note").GetString()!.ShouldContain("does NOT decide the gate");

        // A person's grant, which no MCP tool can give.
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new AllowGateAssertions("tooled", "upstream", "jeremy"), ct)).Succeeded.ShouldBeTrue();

        var counted = parse(await PlanTools.ReportGateResult(_host.Bus, "tooled", "upstream", "agent-a", true, "ran it by hand", ct));
        counted.GetProperty("recorded").GetBoolean().ShouldBeFalse(); // the same word again appends nothing
        counted.GetProperty("counts").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task report_gate_result_refuses_a_node_that_is_not_a_gate_and_one_that_is_not_there()
    {
        await seed();

        firstError(parse(await PlanTools.ReportGateResult(_host.Bus, "tooled", "fix", "agent-a", true, null, ct)))
            .ShouldContain("only a test-run gate takes run evidence");
        parse(await PlanTools.ReportGateResult(_host.Bus, "tooled", "nothing", "agent-a", true, null, ct))
            .GetProperty("error").GetString().ShouldBe("no such gate");
    }

    // ------------------------------------------------------------------- gate steps

    [Fact]
    public async Task add_plan_node_declares_a_gates_steps_and_refuses_them_on_any_other_kind()
    {
        await seed();

        var added = parse(await PlanTools.AddPlanNode(_host.Bus, "tooled", "stepped", "test-run-gate", "agent-a",
            steps: [new GateStepSpec { Id = "core", Run = "dotnet test" }, new GateStepSpec { Id = "docs" }], cancellationToken: ct));
        var steps = node(added, "stepped").GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToArray();
        steps.ShouldBe(["core", "docs"]);

        firstError(parse(await PlanTools.AddPlanNode(_host.Bus, "tooled", "fix-two", "issue", "agent-a", repo: "bobcat",
                steps: [new GateStepSpec { Id = "core" }], cancellationToken: ct)))
            .ShouldContain("'steps' does not apply to this node kind");
    }

    // ------------------------------------------------------------------- integration branch

    [Fact]
    public async Task a_plan_names_its_integration_branch_and_never_a_default_one()
    {
        var created = parse(await PlanTools.CreatePlan(_host.Bus, "branched", "agent-a", branch: "gh-5016-outbox", cancellationToken: ct));
        created.GetProperty("plan").GetProperty("branch").GetString().ShouldBe("gh-5016-outbox");

        firstError(parse(await PlanTools.CreatePlan(_host.Bus, "on-main", "agent-a", branch: "main", cancellationToken: ct)))
            .ShouldContain("is a default branch");
        firstError(parse(await PlanTools.CreatePlan(_host.Bus, "bad-name", "agent-a", branch: "two..dots", cancellationToken: ct)))
            .ShouldContain("is not a name git takes");

        // "" clears it; omitted leaves it.
        parse(await PlanTools.ChangePlan(_host.Bus, "branched", "agent-a", title: "Renamed", cancellationToken: ct))
            .GetProperty("plan").GetProperty("branch").GetString().ShouldBe("gh-5016-outbox");
        var cleared = parse(await PlanTools.ChangePlan(_host.Bus, "branched", "agent-a", branch: "", cancellationToken: ct)).GetProperty("plan");
        (!cleared.TryGetProperty("branch", out var branch) || branch.ValueKind == JsonValueKind.Null).ShouldBeTrue();
    }

    // ------------------------------------------------------------------- a short ack (critterstack#75)

    [Fact]
    public async Task a_plan_edit_answers_with_the_node_it_touched_and_never_the_whole_plan()
    {
        await seed();

        var added = parse(await PlanTools.AddPlanNode(_host.Bus, "tooled", "extra", "test-run-gate", "agent-a",
            dependsOn: ["upstream"], cancellationToken: ct));

        added.GetProperty("changed").GetBoolean().ShouldBeTrue();
        added.GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        added.GetProperty("plan").GetProperty("slug").GetString().ShouldBe("tooled");
        added.GetProperty("plan").GetProperty("version").GetInt32().ShouldBeGreaterThan(0);
        added.GetProperty("plan").GetProperty("nodes").GetInt32().ShouldBe(4);
        added.GetProperty("plan").TryGetProperty("dependencyOrder", out _).ShouldBeFalse();
        added.GetProperty("nodes").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ShouldBe(["extra"]);
        dependsOn(node(added, "extra")).ShouldBe(["upstream"]);
    }

    [Fact]
    public async Task a_plan_edit_that_changes_nothing_still_shows_the_node_it_named()
    {
        await seed();

        var again = parse(await PlanTools.LinkPlanNodes(_host.Bus, "tooled", "downstream", "upstream", "agent-a", cancellationToken: ct));

        again.GetProperty("changed").GetBoolean().ShouldBeFalse();
        dependsOn(node(again, "downstream")).ShouldBe(["upstream"]);
    }

    [Fact]
    public async Task an_import_answers_with_the_nodes_it_changed()
    {
        await seed();

        var changed = parse(await PlanTools.ImportPlan(_host.Bus, Document.Replace("    kind: issue\n    repo: bobcat", "    kind: issue\n    title: Retitled\n    repo: bobcat"),
            "agent-a", cancellationToken: ct));

        changed.GetProperty("eventsRecorded").GetInt32().ShouldBe(1);
        changed.GetProperty("nodes").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ShouldBe(["fix"]);
        node(changed, "fix").GetProperty("title").GetString().ShouldBe("Retitled");
    }

    [Fact]
    public async Task include_plan_hands_back_the_whole_plan()
    {
        await seed();

        var whole = parse(await PlanTools.AddPlanNode(_host.Bus, "tooled", "extra", "test-run-gate", "agent-a",
            includePlan: true, cancellationToken: ct));

        whole.GetProperty("plan").GetProperty("nodes").GetArrayLength().ShouldBe(4);
        whole.GetProperty("plan").GetProperty("dependencyOrder").GetArrayLength().ShouldBe(4);
        whole.GetProperty("nodes").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ShouldBe(["extra"]);
    }

    [Fact]
    public async Task adding_a_node_to_a_seventy_node_plan_answers_in_a_few_kilobytes()
    {
        var yaml = new System.Text.StringBuilder("schema: 1\nplan: big\ntitle: Seventy nodes\nrepos:\n  bobcat: JasperFx/bobcat\nnodes:\n");
        for (var i = 0; i < 70; i++)
        {
            yaml.Append($"  - id: n{i}\n    kind: issue\n    repo: bobcat\n    title: The work item number {i}, with a title as long as a real one\n");
            yaml.Append($"    brief: |\n      {new string('x', 1200)}\n");
            if (i > 0) yaml.Append($"    depends_on: [n{i - 1}]\n");
        }

        parse(await PlanTools.ImportPlan(_host.Bus, yaml.ToString(), "seed", cancellationToken: ct)).GetProperty("changed").GetBoolean().ShouldBeTrue();

        var whole = await PlanTools.AddPlanNode(_host.Bus, "big", "extra", "test-run-gate", "agent-a", dependsOn: ["n69"],
            includePlan: true, cancellationToken: ct);
        var ack = await PlanTools.AddPlanNode(_host.Bus, "big", "extra-2", "test-run-gate", "agent-a", dependsOn: ["extra"],
            cancellationToken: ct);

        whole.Length.ShouldBeGreaterThan(90_000);
        ack.Length.ShouldBeLessThan(3_000);
    }
}
