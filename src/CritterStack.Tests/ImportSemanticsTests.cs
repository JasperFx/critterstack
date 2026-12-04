using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// The import rules dogfooding forced, against the real store: a declared colour is the author's
/// word and is never silently remapped, and the store is the master copy — a seed
/// import creates a plan the store has never had and otherwise touches nothing, so a stale
/// document can neither undo API-authored work nor bring back a plan a person archived.
/// </summary>
public class ImportSemanticsTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("imports");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private async Task<RegisteredPlan?> load(string slug) => (await _host.Plans.LoadAsync(ct)).Find(slug);

    private const string DocWithColor =
        """
        schema: 1
        plan: tinted
        title: Tinted
        color: "#0ea5e9"
        nodes:
          - id: a
            kind: test-run-gate
        """;

    [Fact]
    public async Task an_imported_documents_declared_color_is_honored_not_remapped()
    {
        // The old create path assigned from the palette unconditionally — the author
        // wrote #0ea5e9 and the board rendered #0891b2 with no warning.
        (await send(new ImportPlan("tinted", DocWithColor, "file:tinted.yaml"))).Succeeded.ShouldBeTrue();
        (await load("tinted"))!.Document!.Color.ShouldBe("#0ea5e9");
    }

    [Fact]
    public async Task an_undeclared_color_is_still_server_assigned()
    {
        const string doc =
            """
            schema: 1
            plan: plain
            nodes:
              - id: a
                kind: test-run-gate
            """;

        (await send(new ImportPlan("plain", doc, "file:plain.yaml"))).Succeeded.ShouldBeTrue();
        // The server's pick, not the parser's per-slug fallback: the first unused palette colour.
        (await load("plain"))!.Document!.Color.ShouldBe(PlanColors.Palette[0]);
    }

    [Fact]
    public async Task a_repos_pin_branch_diffs_like_an_alias_over_import_and_api_alike()
    {
        // The branch a repo's consume pins are read from is the header's, replaced wholesale like the aliases.
        const string doc =
            """
            schema: 1
            plan: train
            repos:
              wolverine: JasperFx/wolverine
            nodes:
              - id: take
                kind: consume
                repo: wolverine
                package: JasperFx
            """;
        (await send(new ImportPlan("train", doc, "file:train.yaml"))).Succeeded.ShouldBeTrue();

        var moved = await send(new ImportPlan("train",
            doc.Replace("wolverine: JasperFx/wolverine", "wolverine:\n    repo: JasperFx/wolverine\n    branch: net11"), "file:train.yaml"));
        moved.EventsAppended.ShouldBe(1);
        (await load("train"))!.Document!.RepoBranches.ShouldBe(new Dictionary<string, string> { ["JasperFx/wolverine"] = "net11" });

        // Over the API, keyed by alias: the same branch is no change, an empty map clears it.
        (await send(new ChangePlanHeader("train", null, null, null, "agent", RepoBranches: new Dictionary<string, string> { ["wolverine"] = "net11" })))
            .EventsAppended.ShouldBe(0);
        (await send(new ChangePlanHeader("train", null, null, null, "agent", RepoBranches: new Dictionary<string, string>()))).EventsAppended.ShouldBe(1);
        (await load("train"))!.Document!.RepoBranches.ShouldBeEmpty();

        // An alias the plan does not declare is refused, as it is on a node.
        var refused = await send(new ChangePlanHeader("train", null, null, null, "agent", RepoBranches: new Dictionary<string, string> { ["marten"] = "net11" }));
        refused.Succeeded.ShouldBeFalse();
        refused.Errors.ShouldContain("repo branch 'marten': alias is not declared under 'repos'");
    }

    [Fact]
    public async Task reimporting_with_a_new_declared_color_diffs_like_a_title_change()
    {
        (await send(new ImportPlan("tinted", DocWithColor, "file:tinted.yaml"))).Succeeded.ShouldBeTrue();

        // Same document, unchanged: no events — the undeclared-vs-stored colour is not a diff.
        (await send(new ImportPlan("tinted", DocWithColor, "file:tinted.yaml"))).EventsAppended.ShouldBe(0);

        var recolored = DocWithColor.Replace("#0ea5e9", "#16a34a");
        var result = await send(new ImportPlan("tinted", recolored, "agent-a"));
        result.EventsAppended.ShouldBe(1);
        (await load("tinted"))!.Document!.Color.ShouldBe("#16a34a");
    }

    [Fact]
    public async Task an_explicit_import_still_reopens_an_archived_plan()
    {
        (await send(new ImportPlan("tinted", DocWithColor, "file:tinted.yaml"))).Succeeded.ShouldBeTrue();
        (await send(new ArchivePlan("tinted", "critterstack-ui"))).Succeeded.ShouldBeTrue();

        // import_plan / PUT: importing the document IS the decision to bring it back.
        (await send(new ImportPlan("tinted", DocWithColor, "agent-a"))).EventsAppended.ShouldBeGreaterThan(0);
        (await load("tinted")).ShouldNotBeNull();
    }

    [Fact]
    public async Task an_explicit_import_still_removes_what_the_document_dropped()
    {
        (await send(new ImportPlan("tinted", DocWithColor, "file:tinted.yaml"))).Succeeded.ShouldBeTrue();
        (await send(new AddPlanNode("tinted",
                new NodeSpec { Id = "extra", Kind = "test-run-gate", DependsOn = ["a"] }, "api")))
            .Succeeded.ShouldBeTrue();

        // Importing the document deliberately (import_plan / PUT) IS the removal decision.
        var explicitImport = await send(new ImportPlan("tinted", DocWithColor, "agent-a"));
        explicitImport.Succeeded.ShouldBeTrue();
        (await load("tinted"))!.Document!.Nodes.Select(x => x.Id).ShouldBe(["a"]);
    }

    // ------------------------------------------------------------------- critterstack#35

    private const string DocWithPr =
        """
        schema: 1
        plan: landing
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: fix
            kind: pr
            repo: bobcat
            pr: 12
        """;

    [Fact]
    public async Task a_reimport_that_leaves_merge_out_never_undoes_a_persons_merge_on_green()
    {
        (await send(new ImportPlan("landing", DocWithPr, "jeremy"))).Succeeded.ShouldBeTrue();
        (await send(new SetNodeMergePolicy("landing", "fix", "merge-on-green", "jeremy"))).Succeeded.ShouldBeTrue();

        // The same source document, with an unrelated node added: the person's decision stands.
        var grown = DocWithPr + "\n  - id: more\n    kind: test-run-gate\n";
        var result = await send(new ImportPlan("landing", grown, "jeremy"));

        result.Succeeded.ShouldBeTrue();
        result.EventsAppended.ShouldBe(1);
        result.Warnings.ShouldHaveSingleItem().ShouldContain("node 'fix': kept merge: merge-on-green");
        (await load("landing"))!.Document!.Nodes.Single(x => x.Id == "fix").Merge.ShouldBe(MergePolicy.MergeOnGreen);

        // From an agent too: passing back what a person set is no move to merge-on-green.
        (await send(new ImportPlan("landing", grown, "agent-a", FromAgent: true))).EventsAppended.ShouldBe(0);
    }

    [Fact]
    public async Task a_merge_policy_the_document_states_still_changes_the_node()
    {
        (await send(new ImportPlan("landing", DocWithPr, "jeremy"))).Succeeded.ShouldBeTrue();
        (await send(new SetNodeMergePolicy("landing", "fix", "merge-on-green", "jeremy"))).Succeeded.ShouldBeTrue();

        var stated = DocWithPr.Replace("    pr: 12", "    pr: 12\n    merge: manual-review");
        var result = await send(new ImportPlan("landing", stated, "jeremy"));

        result.EventsAppended.ShouldBe(1);
        result.Warnings.ShouldBeEmpty();
        (await load("landing"))!.Document!.Nodes.Single(x => x.Id == "fix").Merge.ShouldBe(MergePolicy.ManualReview);
    }

    [Fact]
    public async Task an_agents_document_stating_merge_on_green_is_still_refused()
    {
        (await send(new ImportPlan("landing", DocWithPr, "jeremy"))).Succeeded.ShouldBeTrue();

        var stated = DocWithPr.Replace("    pr: 12", "    pr: 12\n    merge: merge-on-green");
        var result = await send(new ImportPlan("landing", stated, "agent-a", FromAgent: true));

        result.Succeeded.ShouldBeFalse();
        result.Errors.ShouldHaveSingleItem().ShouldContain("only a person can set merge-on-green");
    }

    [Fact]
    public async Task an_export_with_a_persons_merge_on_green_imports_as_nothing()
    {
        (await send(new ImportPlan("landing", DocWithPr, "jeremy"))).Succeeded.ShouldBeTrue();
        (await send(new SetNodeMergePolicy("landing", "fix", "merge-on-green", "jeremy"))).Succeeded.ShouldBeTrue();

        var exported = PlanParser.Export((await load("landing"))!.Document!);
        var result = await send(new ImportPlan("landing", exported, "jeremy"));

        result.EventsAppended.ShouldBe(0);
        result.Warnings.ShouldBeEmpty();
    }
}
