using Bobcat.Ui.EventModel;
using JasperFx.Descriptors;
using JasperFx.Events.EventModeling;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;
using CritterStack.ModelImport;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#28: <c>model plan</c> gives each gate its test step from the spec run's half of the model. The pure half
/// (<see cref="PlanFromModel.Derive"/> and <see cref="PlanFromModel.Merge"/> over a <see cref="SpecProject"/>) and the
/// finder (<see cref="SpecProjects"/>) against a checkout in a temp folder.
/// </summary>
public class PlanFromModelGateStepTests : IDisposable
{
    private readonly string _checkout = Directory.CreateTempSubdirectory("critterstack-spec-projects-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_checkout, recursive: true); } catch (IOException) { }
    }

    private static TypeDescriptor type(string name) => new(name, $"Crush.{name}", "Crush");

    private static EventModelSliceDescriptor slice(string name, string? chapter, string? domain = null)
        => new(name, null, null, type(name), null, [type(name + "Done")], [], [])
        {
            Pattern = SlicePattern.Command,
            Chapter = chapter,
            Domain = domain,
            Specifications = [new SpecificationDescriptor($"{name}/it works")]
        };

    /// <summary>Two chapters, the way the CritterCrush board has them.</summary>
    private static EventModelDescriptor crush() => new("CritterCrush",
    [
        slice("BookAppointment", "Booking Appointments"),
        slice("CancelAppointment", "Booking Appointments"),
        slice("PlaceDogInFoster", "Fostering a Dog")
    ]);

    /// <summary>The spec project write-specs lays out: one namespace per chapter under the spec project's name.</summary>
    private static SpecProject specs(string? framework = SpecProject.Xunit, string? repository = "JasperFx/crush", params string[] namespaces)
        => new("CritterCrush.Specs", "CritterCrush.Specs", repository,
            namespaces.Length > 0 ? namespaces : ["CritterCrush.Specs", "CritterCrush.Specs.BookingAppointments", "CritterCrush.Specs.FosteringADog"],
            framework);

    private static PlanFromModelOptions with(params SpecProject[] projects) => new(SpecProjects: projects);

    private static PlanNode gate(DerivedPlan plan, string id) => plan.Document.FindNode(id).ShouldNotBeNull($"no gate '{id}'");

    // ------------------------------------------------------------------------------------------
    // Derive
    // ------------------------------------------------------------------------------------------

    [Fact]
    public void a_model_with_a_spec_runs_half_gives_each_chapter_gate_its_filtered_test_step()
    {
        var plan = PlanFromModel.Derive(crush(), with(specs()));

        plan.GroupedBy.ShouldBe("chapter");
        plan.NeedsStep.ShouldBeEmpty();

        var booking = gate(plan, "gate-booking-appointments");
        booking.Steps.ShouldBe([
            new GateStep("specs", "the Booking Appointments specs in CritterCrush.Specs",
                "dotnet test --project CritterCrush.Specs --filter-namespace CritterCrush.Specs.BookingAppointments")
        ]);
        booking.Repo.ShouldBe("JasperFx/crush");
        booking.Brief!.ShouldContain("critterstack gate run critter-crush/gate-booking-appointments");
        booking.Brief.ShouldContain("from a checkout of `JasperFx/crush`");
        booking.Brief.ShouldContain("`dotnet test --project CritterCrush.Specs --filter-namespace CritterCrush.Specs.BookingAppointments`");

        gate(plan, "gate-fostering-a-dog").Steps.ShouldHaveSingleItem().Run
            .ShouldBe("dotnet test --project CritterCrush.Specs --filter-namespace CritterCrush.Specs.FosteringADog");

        // What the export writes is what an import reads back, step and all
        PlanParser.Parse(plan.Yaml).Document!.FindNode("gate-fostering-a-dog")!.Steps.ShouldBe(gate(plan, "gate-fostering-a-dog").Steps);
    }

    [Fact]
    public void a_model_with_no_spec_runs_half_keeps_its_gates_without_steps_and_reports_each_one()
    {
        var plan = PlanFromModel.Derive(crush());

        gate(plan, "gate-booking-appointments").Steps.ShouldBeEmpty();
        gate(plan, "gate-booking-appointments").Brief!.ShouldContain("critterstack gate exec critter-crush/gate-booking-appointments -- <the test command>");
        gate(plan, "gate-fostering-a-dog").Steps.ShouldBeEmpty();

        plan.NeedsStep.Select(x => x.Id).ShouldBe(["gate-booking-appointments", "gate-fostering-a-dog"]);
        plan.NeedsStep[0].Why.ShouldContain("no spec run's half of the model names a spec project");
    }

    [Fact]
    public void a_chapter_whose_namespace_the_spec_project_never_declares_gets_no_step_and_says_which_namespace()
    {
        var plan = PlanFromModel.Derive(crush(), with(specs(namespaces: ["CritterCrush.Specs", "CritterCrush.Specs.BookingAppointments"])));

        gate(plan, "gate-booking-appointments").Steps.ShouldHaveSingleItem();
        gate(plan, "gate-fostering-a-dog").Steps.ShouldBeEmpty();
        plan.NeedsStep.ShouldHaveSingleItem().Id.ShouldBe("gate-fostering-a-dog");
        plan.NeedsStep[0].Why.ShouldContain("CritterCrush.Specs declares no namespace for chapter Fostering a Dog (CritterCrush.Specs.FosteringADog)");
    }

    [Fact]
    public void a_chapter_laid_out_in_folders_below_its_namespace_still_counts()
    {
        var plan = PlanFromModel.Derive(crush(), with(specs(namespaces:
            ["CritterCrush.Specs.BookingAppointments.Cancelling", "CritterCrush.Specs.FosteringADog"])));

        gate(plan, "gate-booking-appointments").Steps.ShouldHaveSingleItem().Run
            .ShouldBe("dotnet test --project CritterCrush.Specs --filter-namespace CritterCrush.Specs.BookingAppointments");
    }

    [Fact]
    public void a_spec_root_namespace_other_than_the_assemblys_is_found_by_the_chapters_segment()
    {
        var plan = PlanFromModel.Derive(crush(), with(specs(namespaces: ["Crush.Specs.BookingAppointments", "Crush.Specs.FosteringADog"])));

        gate(plan, "gate-booking-appointments").Steps.ShouldHaveSingleItem().Run
            .ShouldBe("dotnet test --project CritterCrush.Specs --filter-namespace Crush.Specs.BookingAppointments");
    }

    [Fact]
    public void a_chapter_gate_over_a_project_that_is_not_xunit_gets_no_step()
    {
        var plan = PlanFromModel.Derive(crush(), with(specs(framework: "tunit")));

        gate(plan, "gate-booking-appointments").Steps.ShouldBeEmpty();
        plan.NeedsStep.Count.ShouldBe(2);
        plan.NeedsStep[0].Why.ShouldContain("a tunit project, not an xUnit project");
    }

    [Fact]
    public void module_gates_get_no_step_because_specs_are_laid_out_by_chapter()
    {
        var model = new EventModelDescriptor("CritterCrush",
            [slice("BookAppointment", "Booking Appointments", domain: "Booking"), slice("PlaceDogInFoster", "Fostering a Dog", domain: "Fostering")]);

        var plan = PlanFromModel.Derive(model, with(specs()));

        plan.GroupedBy.ShouldBe("module");
        plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.TestRunGate).ShouldAllBe(x => x.Steps.Count == 0);
        plan.NeedsStep.Count.ShouldBe(2);
        plan.NeedsStep[0].Why.ShouldContain("--gates chapter");

        // Asked for chapters, the same model gets its steps
        PlanFromModel.Derive(model, new PlanFromModelOptions(Gates: GateGrouping.Chapter, SpecProjects: [specs()])).NeedsStep.ShouldBeEmpty();
    }

    [Fact]
    public void the_one_gate_of_a_model_with_no_chapters_runs_the_whole_spec_project()
    {
        var model = new EventModelDescriptor("CritterCrush", [slice("BookAppointment", null), slice("PlaceDogInFoster", null)]);

        var plan = PlanFromModel.Derive(model, with(specs()));

        plan.GroupedBy.ShouldBe("model");
        gate(plan, "gate-critter-crush").Steps.ShouldBe([new GateStep("specs", "every spec in CritterCrush.Specs", "dotnet test --project CritterCrush.Specs")]);
    }

    [Fact]
    public void slices_naming_no_chapter_beside_chaptered_ones_get_no_step_for_their_gate()
    {
        var model = crush() with { Slices = [.. crush().Slices, slice("Audit", null)] };

        var plan = PlanFromModel.Derive(model, with(specs()));

        gate(plan, "gate-critter-crush").Steps.ShouldBeEmpty();
        plan.NeedsStep.ShouldHaveSingleItem().Why.ShouldContain("name no chapter");
    }

    [Fact]
    public void two_spec_projects_holding_a_chapter_give_its_gate_a_step_each()
    {
        var other = new SpecProject("CritterCrush.Api.Specs", "tests/CritterCrush.Api.Specs", "JasperFx/crush",
            ["CritterCrush.Api.Specs.BookingAppointments"], SpecProject.Xunit);

        var plan = PlanFromModel.Derive(crush(), with(specs(), other));

        gate(plan, "gate-booking-appointments").Steps.Select(x => (x.Id, x.Run)).ShouldBe([
            ("critter-crush-specs", "dotnet test --project CritterCrush.Specs --filter-namespace CritterCrush.Specs.BookingAppointments"),
            ("critter-crush-api-specs", "dotnet test --project tests/CritterCrush.Api.Specs --filter-namespace CritterCrush.Api.Specs.BookingAppointments")
        ]);
        gate(plan, "gate-fostering-a-dog").Steps.ShouldHaveSingleItem().Id.ShouldBe("specs");
    }

    [Fact]
    public void a_repository_given_for_the_plan_leaves_out_a_spec_project_pushed_from_another()
    {
        var plan = PlanFromModel.Derive(crush(), new PlanFromModelOptions(Repository: "JasperFx/other", SpecProjects: [specs()]));

        gate(plan, "gate-booking-appointments").Repo.ShouldBe("JasperFx/other");
        gate(plan, "gate-booking-appointments").Steps.ShouldBeEmpty();
        plan.NeedsStep.Count.ShouldBe(2);
    }

    [Fact]
    public void a_project_path_the_shell_would_split_is_quoted_and_reads_back_as_written()
    {
        var plan = PlanFromModel.Derive(crush(), with(specs() with { Project = "spec projects/CritterCrush.Specs" }));

        var run = gate(plan, "gate-fostering-a-dog").Steps.Single().Run!;
        run.ShouldBe("dotnet test --project 'spec projects/CritterCrush.Specs' --filter-namespace CritterCrush.Specs.FosteringADog");
        StepChecks.DotnetTest(run)!.Value.Project.ShouldBe("spec projects/CritterCrush.Specs");
    }

    // ------------------------------------------------------------------------------------------
    // Merge: what a re-run does to a stored gate's steps
    // ------------------------------------------------------------------------------------------

    private static PlanDocument stored(DerivedPlan plan, Func<PlanNode, PlanNode>? edit = null)
    {
        var parsed = PlanParser.Parse(plan.Yaml).Document!;
        var nodes = parsed.Nodes.Select(edit ?? (x => x)).ToList();
        return parsed with { Color = "#0ea5e9", Nodes = nodes, InDependencyOrder = nodes };
    }

    private static readonly Func<string, string?> nobodyWorked = _ => null;

    [Fact]
    public void a_re_run_never_overwrites_a_step_a_person_edited()
    {
        var plan = PlanFromModel.Derive(crush(), with(specs()));
        var edited = new GateStep("specs", null, "dotnet test --project CritterCrush.Specs -f net10.0 --filter-namespace CritterCrush.Specs.BookingAppointments");
        var document = stored(plan, x => x.Id == "gate-booking-appointments" ? x with { Steps = [edited] } : x);

        var merge = PlanFromModel.Merge(plan, document, nobodyWorked);

        merge.Changed.ShouldBeEmpty();
        PlanParser.Parse(merge.Yaml!).Document!.FindNode("gate-booking-appointments")!.Steps.ShouldBe([edited]);
        merge.NeedsStep.ShouldBeEmpty();
    }

    [Fact]
    public void a_gate_made_before_the_spec_run_pushed_its_half_takes_the_step_on_the_next_run()
    {
        var before = PlanFromModel.Derive(crush());
        var after = PlanFromModel.Derive(crush(), with(specs()));

        var merge = PlanFromModel.Merge(after, stored(before), nobodyWorked);

        merge.Changed.ShouldBe(["gate-booking-appointments", "gate-fostering-a-dog"]);
        PlanParser.Parse(merge.Yaml!).Document!.FindNode("gate-fostering-a-dog")!.Steps.ShouldHaveSingleItem().Run
            .ShouldBe("dotnet test --project CritterCrush.Specs --filter-namespace CritterCrush.Specs.FosteringADog");
        merge.NeedsStep.ShouldBeEmpty();
    }

    [Fact]
    public void a_gate_still_without_a_step_after_the_merge_is_reported_and_one_a_person_gave_a_step_is_not()
    {
        var plan = PlanFromModel.Derive(crush());
        var document = stored(plan, x => x.Id == "gate-fostering-a-dog" ? x with { Steps = [new GateStep("all", null, "./build.sh Specs")] } : x);

        var merge = PlanFromModel.Merge(plan, document, nobodyWorked);

        merge.NeedsStep.ShouldHaveSingleItem().Id.ShouldBe("gate-booking-appointments");
        PlanFromModel.Merge(plan, null, nobodyWorked).NeedsStep.Count.ShouldBe(2);
    }

    [Fact]
    public void the_report_lists_each_gate_that_needs_a_step()
    {
        var text = ModelPlan.Describe(new PlanFromModelResult("critter-crush", "CritterCrush", true, true, "chapter", "plan: critter-crush\n",
            ["gate-fostering-a-dog"], [], [], [], [], 0, [])
        {
            NeedsStep = [new GateWithoutStep("gate-fostering-a-dog", "no spec run's half of the model names a spec project")]
        });

        text.ShouldContain("1 gate(s) need a step, the test command that proves them, declared by hand:");
        text.ShouldContain("    · gate-fostering-a-dog: no spec run's half of the model names a spec project");
    }

    // ------------------------------------------------------------------------------------------
    // SpecProjects: the project behind a spec run's half, on this machine
    // ------------------------------------------------------------------------------------------

    private void write(string relative, string content)
    {
        var path = Path.Combine(_checkout, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private const string XunitProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <PackageReference Include="xunit.v3" Version="4.0.2" />
            <PackageReference Include="Bobcat.Xunit" Version="1.2.7" />
          </ItemGroup>
        </Project>
        """;

    /// <summary>A checkout as import-event-model and write-specs leave it.</summary>
    private void crushCheckout()
    {
        write("CritterCrush/CritterCrush.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        write("CritterCrush/Program.cs", "namespace CritterCrush;");
        write("CritterCrush.Specs/CritterCrush.Specs.csproj", XunitProject);
        write("CritterCrush.Specs/GlobalUsings.cs", "global using Xunit;");
        write("CritterCrush.Specs/BookingAppointments/BookAppointment.cs", "namespace CritterCrush.Specs.BookingAppointments;\n\npublic class BookAppointment;");
        write("CritterCrush.Specs/FosteringADog/PlaceDogInFoster.cs", "namespace CritterCrush.Specs.FosteringADog\n{\n    public class PlaceDogInFoster;\n}");
        write("CritterCrush.Specs/bin/Debug/Stale.cs", "namespace CritterCrush.Specs.Stale;");
    }

    private EventModelSummary pushed(params EventModelSourceSummary[] sources)
        => new("CritterCrush", DateTimeOffset.UtcNow, 3, sources);

    private EventModelSourceSummary half(string source, string? root, string? repository = null)
        => new(source, DateTimeOffset.UtcNow, false, root, repository, "main");

    [Fact]
    public void the_spec_project_is_the_one_whose_assembly_the_half_was_pushed_under()
    {
        crushCheckout();

        var found = SpecProjects.Find([pushed(half("CritterCrush-Specs", _checkout, "JasperFx/crush"))], "CritterCrush", _ => null);

        var project = found.ShouldHaveSingleItem();
        project.Assembly.ShouldBe("CritterCrush.Specs");
        project.Project.ShouldBe("CritterCrush.Specs");
        project.Repository.ShouldBe("JasperFx/crush");
        project.Framework.ShouldBe(SpecProject.Xunit);
        project.Namespaces.ShouldBe(["CritterCrush.Specs.BookingAppointments", "CritterCrush.Specs.FosteringADog"]);
        EventModelStore.SpecSourceFor(project.Assembly).ShouldBe("CritterCrush-Specs");
    }

    [Fact]
    public void the_applications_own_half_a_root_not_on_this_machine_and_a_source_no_project_gives_are_no_spec_project()
    {
        crushCheckout();

        SpecProjects.Find([
            pushed(
                half(EventModelStore.DefaultSource, _checkout),
                half("import", _checkout),
                half("CritterCrush-Specs", Path.Combine(_checkout, "not-here")),
                half("CritterCrush-Specs", null))
        ], "CritterCrush", _ => null).ShouldBeEmpty();

        // Another model's halves are not this model's
        SpecProjects.Find([pushed(half("CritterCrush-Specs", _checkout))], "K9Crush", _ => null).ShouldBeEmpty();
    }

    [Fact]
    public void the_repository_comes_from_the_root_when_the_push_did_not_say_and_each_project_is_found_once()
    {
        crushCheckout();

        var found = SpecProjects.Find(
            [pushed(half("CritterCrush-Specs", _checkout), half("CritterCrush-Specs", _checkout + "/"))],
            "CritterCrush", root => root == _checkout ? "JasperFx/crush" : null);

        found.ShouldHaveSingleItem().Repository.ShouldBe("JasperFx/crush");
    }

    [Fact]
    public void a_project_naming_its_assembly_is_matched_by_that_name_and_one_at_the_root_is_named_by_its_file()
    {
        write("Crush.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><AssemblyName>CritterCrush.Specs</AssemblyName></PropertyGroup>
              <ItemGroup><PackageReference Include="NUnit" Version="4.4.0" /></ItemGroup>
            </Project>
            """);
        write("Specs.cs", "namespace CritterCrush.Specs.BookingAppointments;");

        var project = SpecProjects.FindIn(_checkout, "CritterCrush-Specs").ShouldNotBeNull();

        project.Assembly.ShouldBe("CritterCrush.Specs");
        project.Project.ShouldBe("Crush.Tests.csproj");
        project.Framework.ShouldBe("nunit");
    }

    [Fact]
    public void a_folder_holding_two_projects_is_named_by_the_project_file()
    {
        write("tests/Specs/CritterCrush.Specs.csproj", XunitProject);
        write("tests/Specs/Other.csproj", XunitProject);

        SpecProjects.FindIn(_checkout, "CritterCrush-Specs").ShouldNotBeNull().Project.ShouldBe("tests/Specs/CritterCrush.Specs.csproj");
    }

    [Fact]
    public void two_projects_giving_the_same_source_name_are_no_answer()
    {
        write("a/CritterCrush.Specs.csproj", XunitProject);
        write("b/CritterCrush-Specs.csproj", XunitProject);

        SpecProjects.FindIn(_checkout, "CritterCrush-Specs").ShouldBeNull();
    }
}
