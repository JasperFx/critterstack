using Bobcat;
using Bobcat.Xunit;
using CritterStack.Hosting;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// <c>critterstack plan</c> against the booted host (critterstack#43): a plan is edited only through MCP or this command, and a
/// plan file is imported with it. In process: no port is bound.
/// </summary>
[BobcatFeature("Plan Command Http"), BobcatScenario]
public class PlanCommandHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private async Task<(int Exit, string Output, string Log)> plan(params string[] args)
    {
        var errors = new List<string>();
        var options = PlanCommand.Parse(["plan", .. args], _ => null, "jeremy", errors);
        errors.ShouldBeEmpty();

        var output = new StringWriter();
        var log = new StringWriter();
        var exit = await PlanCommand.RunAsync(options!, Host.Server.CreateClient(), output, log, null, ct);
        return (exit, output.ToString(), log.ToString());
    }

    private const string Document =
        """
        schema: 1
        plan: from-cli
        title: From the command line
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: fix
            kind: issue
            repo: bobcat
          - id: gate
            kind: test-run-gate
            depends_on: [fix]
        """;

    [Fact]
    public async Task A_person_imports_a_plan_file_and_an_unchanged_one_records_nothing()
    {
        var file = Path.Combine(OutsideAnyCheckout, $"from-cli-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(file, Document, ct);

        // When the file is imported
        var first = await plan("import", file);

        // Then the plan is created and the answer says what was recorded
        first.Exit.ShouldBe(0);
        first.Output.ShouldContain("plan from-cli imported");

        // And importing it again records nothing
        var again = await plan("import", file);
        again.Exit.ShouldBe(0);
        again.Output.ShouldContain("plan from-cli unchanged, nothing recorded");

        // And it is listed, and exports as the document it was
        (await plan("list")).Output.ShouldContain("from-cli");
        (await plan("export", "from-cli")).Output.ShouldContain("title: From the command line");
    }

    [Fact]
    public async Task A_person_edits_a_plan_node_by_node_from_the_command_line()
    {
        (await plan("create", "edited", "--title", "Edited", "--repo", "bobcat=JasperFx/bobcat")).Exit.ShouldBe(0);

        var added = await plan("add-node", "edited", "id: fix\nkind: issue\nrepo: bobcat\nbrief: |\n  Keep the signature.\n");
        added.Exit.ShouldBe(0);
        added.Output.ShouldContain("node fix added to edited");

        (await plan("add-node", "edited", "{id: gate, kind: test-run-gate}")).Exit.ShouldBe(0);
        (await plan("link", "edited", "gate", "fix")).Output.ShouldContain("gate of edited depends on fix");
        (await plan("bind", "edited", "fix", "--issue", "898")).Output.ShouldContain("bound to issue #898");
        (await plan("unlink", "edited", "gate", "fix")).Exit.ShouldBe(0);
        (await plan("change-node", "edited", "gate", "kind: test-run-gate\ntitle: Green\n")).Output.ShouldContain("node gate of edited replaced");
        (await plan("remove-node", "edited", "gate")).Exit.ShouldBe(0);

        var exported = (await plan("export", "edited")).Output;
        exported.ShouldContain("issue: 898");
        exported.ShouldNotContain("id: gate");

        (await plan("archive", "edited")).Output.ShouldContain("plan edited archived");
        (await plan("list")).Output.ShouldNotContain("edited");
    }

    [Fact]
    public async Task A_refusal_is_said_and_the_command_exits_non_zero()
    {
        (await plan("create", "refusing")).Exit.ShouldBe(0);

        var refused = await plan("link", "refusing", "nothing", "here");

        refused.Exit.ShouldBe(1);
        refused.Log.ShouldContain("critterstack plan link:");

        var missing = await plan("export", "no-such-plan");
        missing.Exit.ShouldBe(1);
        missing.Log.ShouldContain("no plan 'no-such-plan'");
    }
}
