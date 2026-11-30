using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#65: a stored plan exports as a schema-1 document, and the export is a faithful one —
/// importing it back appends nothing, and moving it to another store reproduces it. A plan touched
/// over the API as well as by a file is the case worth testing, because that is the plan that has
/// no document anywhere until this exists.
/// </summary>
public class PlanExportTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("export");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private static Task<PlanCommandResult> send(StoatHost host, object command, CancellationToken ct)
        => host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    private static async Task<string> export(StoatHost host, string slug, CancellationToken ct)
        => PlanParser.Export((await host.Plans.LoadAsync(ct)).Find(slug)!.Document!);

    // Every node kind, an alias map, a declared colour, a non-default feed and a manifest.
    private const string Document =
        """
        schema: 1
        plan: everything
        title: Every kind of node
        anchor: JasperFx/stoat#65
        color: "#0ea5e9"
        branch: stoat-65-everything
        model: claude-sonnet-5-5
        skills: [wolverine-handlers-fundamentals, critterstack-sdd-code-from-specs]
        resources:
          postgres:
            capacity: 1
          sqlserver:
            capacity: 2
        repos:
          stoat:
            repo: JasperFx/stoat
            branch: stoat-65-pins
          bobcat: JasperFx/bobcat
        nodes:
          - id: design
            kind: issue
            repo: stoat
            issue: 65
            title: Export plans
          - id: review
            kind: pr
            repo: stoat
            pr: 77
            merge: merge-on-green
            depends_on: [design]
          - id: ship
            kind: publish
            package: "@jasperfx/event-model-vue"
            feed: npmjs.org
            version: 1.2.0
            depends_on: [review]
          - id: take
            kind: consume
            repo: bobcat
            package: "@jasperfx/event-model-vue"
            manifest: src/Bobcat.EventModel.FrontEnd/package.json
            bumped_by: review
            depends_on: [ship]
          - id: export-slice
            kind: slice
            uses: [postgres]
            pattern: view
            domain: Plans
            specs: [Plan/Exporting a plan, Plan/Importing it back]
          - id: green
            kind: test-run-gate
            title: Everything green
            model: claude-opus-5-5
            reverify: on-branch-change
            brief: |
              Fix the review findings first: see the retro.

              - one broker round trip per envelope
              - `InboxStaleTime` stays at 5 minutes
            repo: stoat
            steps:
              - id: build
                run: dotnet build stoat.slnx
              - id: core
                title: CoreTests
                run: dotnet test --project Stoat.Tests/
                cwd: src
                env:
                  CI_JOB_NAME: core
                  STOAT_URL: http://localhost:5526
                timeout: 20m
              - id: docs
            depends_on: [take, export-slice]
        """;

    private async Task<PlanCommandResult> seed(StoatHost host)
    {
        (await send(host, new ImportPlan("everything", Document, "file:everything.yaml"), ct)).Succeeded.ShouldBeTrue();

        // ...then edited the way no file ever saw: a node added over the API naming the repository
        // in full, and the header retitled.
        (await send(host, new AddPlanNode("everything",
            new NodeSpec { Id = "follow-up", Kind = "issue", Repo = "JasperFx/bobcat", DependsOn = ["green"], Brief = "Ask first.  \r\nThen fix it.\r\n" }, "agent"), ct))
            .Succeeded.ShouldBeTrue();
        return await send(host, new ChangePlanHeader("everything", "Every kind of node, edited", null, null, "agent"), ct);
    }

    [Fact]
    public async Task importing_the_export_back_appends_nothing()
    {
        (await seed(_host)).Succeeded.ShouldBeTrue();
        var yaml = await export(_host, "everything", ct);

        var reimported = await send(_host, new ImportPlan("everything", yaml, "round-trip"), ct);

        reimported.Errors.ShouldBeEmpty();
        reimported.EventsAppended.ShouldBe(0, $"the export was not faithful:\n{yaml}");
    }

    [Fact]
    public async Task an_exported_plan_moves_to_another_store_intact()
    {
        (await seed(_host)).Succeeded.ShouldBeTrue();
        var yaml = await export(_host, "everything", ct);

        await using var elsewhere = await StoatHost.StartAsync("export-elsewhere");
        (await send(elsewhere, new ImportPlan("everything", yaml, "moved"), ct)).Succeeded.ShouldBeTrue();

        // Byte for byte: same header, same colour, same nodes in the same order.
        (await export(elsewhere, "everything", ct)).ShouldBe(yaml);
    }

    [Fact]
    public async Task the_export_reads_like_a_plan_a_person_wrote()
    {
        (await seed(_host)).Succeeded.ShouldBeTrue();
        var yaml = await export(_host, "everything", ct);

        // Aliases where the header declares them — the API-authored node included — and nothing
        // the parser would only have defaulted back in.
        yaml.ShouldContain("""
              - id: follow-up
                kind: issue
                repo: bobcat
                brief: |-
                  Ask first.
                  Then fix it.
                depends_on: [green]
            """);
        yaml.ShouldContain("""
              - id: review
                kind: pr
                repo: stoat
                pr: 77
                merge: merge-on-green
            """);
        yaml.ShouldNotContain("JasperFx/bobcat\n    ");
        // A repo with a pin branch keeps the mapping form; one without stays the plain string (stoat#156).
        yaml.ShouldContain("repos:\n  stoat:\n    repo: JasperFx/stoat\n    branch: stoat-65-pins\n  bobcat: JasperFx/bobcat\n");
        yaml.ShouldNotContain("manual-review");
        yaml.ShouldNotContain("nuget.org");
        yaml.ShouldNotContain("null");
        yaml.ShouldContain("specs: [Plan/Exporting a plan, Plan/Importing it back]");

        // A gate's repository by its alias, and a step's cwd, env and timeout as an author writes them (stoat#154).
        yaml.ShouldContain("""
              - id: green
                kind: test-run-gate
                title: Everything green
                repo: stoat
            """);
        yaml.ShouldContain("""
                  - id: core
                    title: CoreTests
                    run: dotnet test --project Stoat.Tests/
                    cwd: src
                    env:
                      CI_JOB_NAME: core
                      STOAT_URL: http://localhost:5526
                    timeout: 20m
            """);
        yaml.ShouldContain("title: Every kind of node, edited");
    }

    // ------------------------------------------------------------------- stoat#123: a node's brief

    [Fact]
    public async Task a_brief_exports_as_the_markdown_it_is()
    {
        (await seed(_host)).Succeeded.ShouldBeTrue();
        var yaml = await export(_host, "everything", ct);

        yaml.ShouldContain("""
                brief: |-
                  Fix the review findings first: see the retro.

                  - one broker round trip per envelope
                  - `InboxStaleTime` stays at 5 minutes
            """);
    }

    // ------------------------------------------------------------------- stoat#185: a node's skills

    [Fact]
    public async Task a_nodes_skills_export_and_go_back_in_unchanged()
    {
        const string document = """
            schema: 1
            plan: skilled
            skills: [plan-skill]
            nodes:
              - id: import-board
                kind: test-run-gate
                skills: [critterstack-sdd-event-model-import]
            """;
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("skilled", document, "seed"), ct)).Succeeded.ShouldBeTrue();

        var yaml = await export(_host, "skilled", ct);

        yaml.ShouldContain("critterstack-sdd-event-model-import");
        var again = await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("skilled", yaml, "seed"), ct);
        again.Succeeded.ShouldBeTrue();
        again.EventsAppended.ShouldBe(0);

        var status = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["skilled"];
        status.Nodes.Single().Skills.ShouldBe(["critterstack-sdd-event-model-import"]);
    }
}
