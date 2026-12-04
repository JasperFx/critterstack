using JasperFx.Descriptors;
using JasperFx.Events.EventModeling;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Plans;
using CritterStack.ModelImport;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#23: a slice a producer only derived from code (a <c>GET</c> route, an inline snapshot, a cross-chapter trigger
/// event) binds no specification and never will, so a node for it reads <c>unrealized</c> forever and holds its gate and the
/// review with it. By default plan-from-model leaves those slices out and says which; <c>--include-derived</c> brings them
/// back. The model here is shaped like CritterCrush's merged model in the 2026-12-02 dry run.
/// </summary>
public class PlanFromModelDerivedSliceTests
{
    private static TypeDescriptor type(string name) => new(name, $"Crush.{name}", "Crush");

    /// <summary>A board slice as the merged model carries it: the declaration (name, chapter, bound specs) folded with the
    /// code's half of the same slice, so the slice reads Derived and has the Declared rung too.</summary>
    private static EventModelSliceDescriptor declared(string name, SlicePattern pattern, string? chapter, string[] specs,
        string[]? emits = null, string[]? reads = null, string[]? readModels = null, string? triggerLabel = null)
    {
        var declaration = new EventModelSliceDescriptor(name, triggerLabel, null, null, null,
            (emits ?? []).Select(type).ToList(), [], (readModels ?? []).Select(type).ToList())
        {
            Pattern = pattern,
            Chapter = chapter,
            ConsumedEvents = (reads ?? []).Select(type).ToList(),
            Specifications = specs.Select(x => new SpecificationDescriptor(x)).ToList()
        }.WithProvenance(EventModelProvenance.Declared);

        var code = new EventModelSliceDescriptor(name, null, null, pattern == SlicePattern.Command ? type(name) : null, type($"{name}Handler"),
            (emits ?? []).Select(type).ToList(), [], [])
        {
            Pattern = pattern,
            Origin = new Uri("event-model://wolverine")
        }.WithProvenance(EventModelProvenance.Derived);

        return declaration.Merge(code);
    }

    /// <summary>A slice only the code says anything about.</summary>
    private static EventModelSliceDescriptor derived(string name, SlicePattern? pattern, string origin, string? chapter = null,
        string[]? reads = null, string[]? readModels = null, string[]? readsFrom = null, string[]? publishes = null, string[]? specs = null)
        => new EventModelSliceDescriptor(name, null, null, null, null, [], [], (readModels ?? []).Select(type).ToList())
        {
            Pattern = pattern,
            Chapter = chapter,
            ConsumedEvents = (reads ?? []).Select(type).ToList(),
            ReadsFrom = (readsFrom ?? []).Select(type).ToList(),
            PublishedMessages = (publishes ?? []).Select(type).ToList(),
            Specifications = (specs ?? []).Select(x => new SpecificationDescriptor(x)).ToList(),
            Origin = new Uri(origin)
        }.WithProvenance(EventModelProvenance.Derived);

    private static readonly string[] board =
        ["BookAppointment", "MyAppointments", "SignUpForShift", "ShiftRoster", "RemindVolunteer"];

    private static readonly string[] derivedOnly =
        ["Appointment", "GET /api/my-appointments/{id}", "Shift", "GET /api/shifts/{id}", "DogPlacedInFoster"];

    /// <summary>
    /// Two chapters of board slices with specs; per chapter an inline snapshot aggregate the store derived WITH the chapter;
    /// two GET routes and a cross-chapter trigger event with no chapter and no pattern; and a slice the code derived that a
    /// spec manifest bound a specification to.
    /// </summary>
    private static EventModelDescriptor crush(bool chapterlessDeclared = false)
    {
        List<EventModelSliceDescriptor> slices =
        [
            declared("BookAppointment", SlicePattern.Command, "BookingAppointments", ["Booking/booking an appointment"], emits: ["AppointmentBooked"]),
            declared("MyAppointments", SlicePattern.View, "BookingAppointments", ["Booking/my appointments list the booking"],
                reads: ["AppointmentBooked"], readModels: ["MyAppointments"]),
            derived("Appointment", SlicePattern.View, "marten://main", chapter: "BookingAppointments",
                reads: ["AppointmentBooked"], readModels: ["Appointment"]),
            derived("GET /api/my-appointments/{id}", SlicePattern.Query, "event-model://wolverine-http", readsFrom: ["MyAppointments"]),

            declared("SignUpForShift", SlicePattern.Command, "VolunteerShiftRoster", ["Roster/signing up for a shift"], emits: ["VolunteerSignedUpForShift"]),
            declared("ShiftRoster", SlicePattern.View, "VolunteerShiftRoster", ["Roster/the roster shows the volunteer"],
                reads: ["VolunteerSignedUpForShift"], readModels: ["ShiftRoster"]),
            derived("Shift", SlicePattern.View, "marten://main", chapter: "VolunteerShiftRoster",
                reads: ["VolunteerSignedUpForShift"], readModels: ["Shift"]),
            derived("GET /api/shifts/{id}", SlicePattern.Query, "event-model://wolverine-http", readsFrom: ["Shift"]),
            derived("DogPlacedInFoster", null, "event-model://wolverine", publishes: ["ProposeFosterHandover"]),

            // Derived, but a specification is bound to it: it has something to prove, so it keeps its node
            derived("RemindVolunteer", SlicePattern.Automation, "event-model://wolverine", chapter: "VolunteerShiftRoster",
                reads: ["VolunteerSignedUpForShift"], specs: ["Roster/a volunteer is reminded"])
        ];

        if (chapterlessDeclared)
            slices.Add(declared("ManageListings", SlicePattern.Command, null, ["Listings/a shelter lists a dog"], emits: ["DogListed"]));

        return new EventModelDescriptor("CritterCrush", slices);
    }

    private static IEnumerable<PlanNode> slices(DerivedPlan plan) => plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.Slice);

    private static IEnumerable<PlanNode> gates(DerivedPlan plan) => plan.Document.Nodes.Where(x => x.Kind == PlanNodeKind.TestRunGate);

    [Fact]
    public void the_fixture_reads_like_the_merged_model()
    {
        var model = crush();
        foreach (var name in board.Except(["RemindVolunteer"]))
        {
            var slice = model.Slices.Single(x => x.Name == name);
            slice.Provenance.ShouldBe(EventModelProvenance.Derived, name);
            slice.HasRung(EventModelProvenance.Declared).ShouldBeTrue(name);
        }

        foreach (var name in derivedOnly) model.Slices.Single(x => x.Name == name).HasRung(EventModelProvenance.Declared).ShouldBeFalse(name);
    }

    [Fact]
    public void a_derived_slice_no_spec_binds_gets_no_node_by_default()
    {
        var plan = PlanFromModel.Derive(crush());

        slices(plan).Select(x => x.Slice).ShouldBe(board, ignoreOrder: true);
        plan.LeftOut.ShouldBe(derivedOnly);
        // Nothing is noted as unrealized: every node left has a spec to prove it
        plan.Notes.ShouldNotContain(x => x.Contains("has no bound specification"));
        plan.Notes.ShouldNotContain(x => x.Contains("DogPlacedInFoster"));
    }

    [Fact]
    public void declared_slices_and_derived_ones_with_a_bound_spec_keep_their_nodes()
    {
        var model = crush();
        var plan = PlanFromModel.Derive(model);

        PlanFromModel.IsDerivedOnly(model.Slices.Single(x => x.Name == "RemindVolunteer")).ShouldBeFalse();
        slices(plan).Single(x => x.Slice == "RemindVolunteer").Specs.ShouldBe(["Roster/a volunteer is reminded"]);

        // Declared with no spec yet (a board slice write-specs has not reached) is still the plan's work
        var bare = new EventModelDescriptor("Crush", [declared("Adopt", SlicePattern.Command, "Adopting", [])]);
        PlanFromModel.Derive(bare).Document.FindNode("adopt").ShouldNotBeNull();

        // An unattributed slice reads as declared, as it does everywhere else
        var unattributed = new EventModelDescriptor("Crush", [new EventModelSliceDescriptor("Adopt", null, null, null, null, [], [], [])]);
        PlanFromModel.Derive(unattributed).LeftOut.ShouldBeEmpty();
    }

    [Fact]
    public void a_derived_slice_no_spec_binds_never_holds_a_gate()
    {
        var plan = PlanFromModel.Derive(crush());
        var kept = slices(plan).Select(x => x.Id).ToHashSet();

        gates(plan).Select(x => x.Id).ShouldBe(["gate-booking-appointments", "gate-volunteer-shift-roster"]);
        foreach (var gate in gates(plan))
        {
            gate.DependsOn.ShouldNotBeEmpty();
            gate.DependsOn.ShouldAllBe(x => kept.Contains(x));
        }

        plan.Document.FindNode("gate-booking-appointments")!.DependsOn.ShouldBe(["book-appointment", "my-appointments"]);
        plan.Document.FindNode("gate-volunteer-shift-roster")!.DependsOn.ShouldBe(["sign-up-for-shift", "shift-roster", "remind-volunteer"]);
        plan.Document.FindNode(PlanFromModel.ReviewId)!.DependsOn.ShouldBe(["gate-booking-appointments", "gate-volunteer-shift-roster"]);

        // No slice edge leads to a node that is not there
        slices(plan).SelectMany(x => x.DependsOn).ShouldAllBe(x => kept.Contains(x));
    }

    [Fact]
    public void with_every_bound_spec_green_the_gates_are_ready_and_nothing_reads_unrealized()
    {
        var plan = PlanFromModel.Derive(crush());

        var status = statusOf(plan, everySpecGreen(crush()));

        status.Nodes.Where(x => x.Kind == "slice").ShouldAllBe(x => x.Status == "done");
        status.Nodes.ShouldNotContain(x => x.Status == "unrealized");
        status.Nodes.Where(x => x.Kind == "test-run-gate").ShouldAllBe(x => x.Ready);

        // The same model with --include-derived: every gate that took a derived slice waits on it for good
        var everything = statusOf(PlanFromModel.Derive(crush(), new PlanFromModelOptions(IncludeDerived: true)), everySpecGreen(crush()));
        everything.Nodes.Where(x => x.Status == "unrealized").Select(x => x.Id)
            .ShouldBe(["appointment", "get-api-my-appointments-id", "shift", "get-api-shifts-id", "dog-placed-in-foster"], ignoreOrder: true);
        everything.Nodes.Where(x => x.Kind == "test-run-gate").ShouldAllBe(x => !x.Ready);
    }

    [Fact]
    public void the_catch_all_gate_goes_when_nothing_chapterless_is_left_in_it()
    {
        PlanFromModel.Derive(crush()).Document.FindNode("gate-critter-crush").ShouldBeNull();

        // A declared slice with no chapter still has its gate, and only it is in there
        var plan = PlanFromModel.Derive(crush(chapterlessDeclared: true));
        plan.Document.FindNode("gate-critter-crush")!.DependsOn.ShouldBe(["manage-listings"]);

        // With the derived slices back, the GET routes and the trigger event fill it again
        PlanFromModel.Derive(crush(), new PlanFromModelOptions(IncludeDerived: true))
            .Document.FindNode("gate-critter-crush")!.DependsOn
            .ShouldBe(["get-api-my-appointments-id", "get-api-shifts-id", "dog-placed-in-foster"]);
    }

    [Fact]
    public void include_derived_restores_a_node_for_every_slice()
    {
        var plan = PlanFromModel.Derive(crush(), new PlanFromModelOptions(IncludeDerived: true));

        slices(plan).Select(x => x.Slice).ShouldBe(crush().Slices.Select(x => x.Name));
        plan.LeftOut.ShouldBeEmpty();
        plan.Document.FindNode("gate-booking-appointments")!.DependsOn.ShouldContain("appointment");
        plan.Document.FindNode("gate-volunteer-shift-roster")!.DependsOn.ShouldContain("shift");
        plan.Notes.ShouldContain(x => x.Contains("'Shift' has no bound specification"));
        plan.Notes.ShouldContain(x => x.Contains("'DogPlacedInFoster' has no pattern in the model"));
    }

    [Fact]
    public void leaving_derived_slices_out_never_renames_a_kept_node()
    {
        // A board slice whose id a derived one took first in model order keeps the id it had with the derived ones in
        var model = new EventModelDescriptor("Crush",
        [
            derived("Shift", SlicePattern.View, "marten://main", readModels: ["Shift"]),
            declared("shift", SlicePattern.Command, "Roster", ["Roster/a shift is created"], emits: ["ShiftCreated"])
        ]);

        var withDerived = PlanFromModel.Derive(model, new PlanFromModelOptions(IncludeDerived: true));
        var byDefault = PlanFromModel.Derive(model);

        slices(withDerived).Single(x => x.Slice == "shift").Id.ShouldBe("shift-2");
        slices(byDefault).ShouldHaveSingleItem().Id.ShouldBe("shift-2");
    }

    // ------------------------------------------------------------------------------------------
    // A re-run over a plan made before the fix
    // ------------------------------------------------------------------------------------------

    private static PlanDocument stored(DerivedPlan plan)
    {
        var parsed = PlanParser.Parse(plan.Yaml).Document!;
        return parsed with { Color = "#0ea5e9" };
    }

    [Fact]
    public void a_re_run_over_a_plan_made_the_old_way_removes_the_untouched_derived_nodes_and_keeps_the_worked_ones()
    {
        var before = stored(PlanFromModel.Derive(crush(), new PlanFromModelOptions(IncludeDerived: true)));

        var merge = PlanFromModel.Merge(PlanFromModel.Derive(crush()), before,
            id => id == "shift" ? "claimed by worker-1" : null);

        merge.Refusal.ShouldBeNull();
        merge.Removed.ShouldBe(["appointment", "dog-placed-in-foster", "gate-critter-crush", "get-api-my-appointments-id", "get-api-shifts-id"]);
        merge.Kept.ShouldHaveSingleItem().Id.ShouldBe("shift");
        merge.Changed.ShouldBe(["gate-booking-appointments", "gate-volunteer-shift-roster", "review"], ignoreOrder: true);

        var after = PlanParser.Parse(merge.Yaml!).Document!;
        after.FindNode("shift").ShouldNotBeNull();
        // The worked node stays, but no gate waits on it any more
        after.FindNode("gate-volunteer-shift-roster")!.DependsOn.ShouldBe(["sign-up-for-shift", "shift-roster", "remind-volunteer"]);
        after.FindNode(PlanFromModel.ReviewId)!.DependsOn.ShouldBe(["gate-booking-appointments", "gate-volunteer-shift-roster"]);
        after.Nodes.SelectMany(x => x.DependsOn).ShouldNotContain("appointment");
    }

    [Fact]
    public void a_re_run_with_include_derived_over_its_own_plan_changes_nothing()
    {
        var options = new PlanFromModelOptions(IncludeDerived: true);
        var before = stored(PlanFromModel.Derive(crush(), options));

        var merge = PlanFromModel.Merge(PlanFromModel.Derive(crush(), options), before, _ => null, options);

        merge.Added.ShouldBeEmpty();
        merge.Changed.ShouldBeEmpty();
        merge.Removed.ShouldBeEmpty();
    }

    // ------------------------------------------------------------------------------------------
    // What a run says it left out
    // ------------------------------------------------------------------------------------------

    [Fact]
    public void the_dry_run_report_counts_and_names_what_was_left_out()
    {
        var plan = PlanFromModel.Derive(crush());
        var merge = PlanFromModel.Merge(plan, null, _ => null);
        var result = new PlanFromModelResult(merge.Slug, "CritterCrush", true, true, plan.GroupedBy, merge.Yaml,
            merge.Added, [], [], [], merge.Notes, 0, []) { LeftOut = plan.LeftOut };

        var text = ModelPlan.Describe(result);

        text.ShouldContain("left out 5 slice(s) only derived from code that bind no specification (--include-derived makes nodes for them):");
        foreach (var name in derivedOnly) text.ShouldContain($"    · {name}\n");
    }

    [Fact]
    public void nothing_left_out_says_nothing_about_it()
        => ModelPlan.Describe(PlanFromModelResult.Failed("crush", "CritterCrush", "no") with { Errors = [] })
            .ShouldNotContain("left out");

    // ------------------------------------------------------------------------------------------
    // Status, as the plan page would read it
    // ------------------------------------------------------------------------------------------

    private static SpecEvidenceCache everySpecGreen(EventModelDescriptor model)
    {
        var specs = new SpecEvidenceCache();
        specs.Upsert(new SpecEvidenceObservation(
            model.Slices.SelectMany(x => x.Specifications)
                .Select(x => new SpecVerdict(x.Identity, "CleanPass", Guid.NewGuid(), DateTimeOffset.UtcNow))
                .ToList(),
            null, DateTimeOffset.UtcNow));
        return specs;
    }

    private static PlanStatusView statusOf(DerivedPlan plan, SpecEvidenceCache specs)
    {
        var registered = new RegisteredPlan(plan.Document.Plan, PlanSource.Store, stored(plan), null, DateTimeOffset.UtcNow, []);
        return PlanStatus.For(registered, ObservationStores.Empty() with { Specs = specs });
    }
}
