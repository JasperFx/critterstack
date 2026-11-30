using Stoat.Coordination;
using Shouldly;

namespace Stoat.Tests;

/// <summary>
/// The file side of the plan registry: parsing a directory into a snapshot, which is how a test
/// fixture and the importer both start. Pushing, removing and rescanning moved to the plan
/// handler (PlanHandlerTests) when plans became event streams.
/// </summary>
public class PlanRegistryTests : IDisposable
{
    private readonly string _plansPath =
        Path.Combine(Path.GetTempPath(), "bobcat-plan-registry-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_plansPath, recursive: true); }
        catch { }
    }

    private void writePlan(string fileName, string slug, string extra = "")
        => File.WriteAllText(Path.Combine(_plansPath, fileName),
            $"""
             schema: 1
             plan: {slug}
             {extra}
             nodes:
               - id: only
                 kind: test-run-gate
             """);

    private PlanRegistry newRegistry()
    {
        Directory.CreateDirectory(_plansPath);
        return new PlanRegistry(_plansPath);
    }

    [Fact]
    public void loads_the_plans_directory_at_construction()
    {
        Directory.CreateDirectory(_plansPath);
        writePlan("a.yaml", "plan-a");
        writePlan("b.yml", "plan-b", "title: Plan B");

        var registry = newRegistry();

        registry.All().Select(x => x.Slug).ShouldBe(["plan-a", "plan-b"]);
        var b = registry.Find("plan-b")!;
        b.Source.ShouldBe(PlanSource.File);
        b.Document!.Title.ShouldBe("Plan B");
        b.SourcePath.ShouldEndWith("b.yml");
    }

    [Fact]
    public void a_broken_file_registers_with_its_errors_instead_of_vanishing()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "broken.yaml"), "schema: 1\nplan: broken\nnodes: []\n");

        var registry = newRegistry();

        var entry = registry.All().Single();
        entry.IsValid.ShouldBeFalse();
        entry.Slug.ShouldBe("broken"); // keyed by filename stem when the document won't parse
        entry.Errors.ShouldContain(x => x.Contains("at least one node"));
    }

    [Fact]
    public void two_files_declaring_the_same_slug_register_the_second_as_an_error()
    {
        Directory.CreateDirectory(_plansPath);
        writePlan("first.yaml", "shared-slug");
        writePlan("second.yaml", "shared-slug");

        var registry = newRegistry();

        var winner = registry.Find("shared-slug")!;
        winner.IsValid.ShouldBeTrue();
        winner.SourcePath.ShouldEndWith("first.yaml"); // ordinal file order, deterministic

        var loser = registry.Find("second")!;
        loser.IsValid.ShouldBeFalse();
        loser.Errors.Single().ShouldContain("already declared by");
        loser.Errors.Single().ShouldContain("first.yaml");
    }

    [Fact]
    public void a_broken_files_stem_key_never_steals_a_real_slug()
    {
        Directory.CreateDirectory(_plansPath);
        // a.yaml validly declares plan "collide"; collide.yaml is broken and would key by stem.
        writePlan("a.yaml", "collide");
        File.WriteAllText(Path.Combine(_plansPath, "collide.yaml"), "not: [valid");

        var registry = newRegistry();

        registry.Find("collide")!.IsValid.ShouldBeTrue();
        var broken = registry.All().Single(x => !x.IsValid);
        broken.Slug.ShouldBe("collide-2");
    }

    [Fact]
    public void views_render_wire_strings_not_enum_names()
    {
        Directory.CreateDirectory(_plansPath);
        File.WriteAllText(Path.Combine(_plansPath, "wire.yaml"),
            """
            schema: 1
            plan: wire-plan
            nodes:
              - id: ship
                kind: publish
                package: X
                bump: minor
              - id: gate
                kind: test-run-gate
                depends_on: [ship]
            """);
        var registry = newRegistry();

        var detail = PlanViews.Detail(registry.Find("wire-plan")!);

        detail.Source.ShouldBe("file");
        detail.Nodes![0].Kind.ShouldBe("publish");
        detail.Nodes[0].Bump.ShouldBe("minor");
        detail.Nodes[1].Kind.ShouldBe("test-run-gate");
        detail.DependencyOrder.ShouldBe(["ship", "gate"]);
    }
}
