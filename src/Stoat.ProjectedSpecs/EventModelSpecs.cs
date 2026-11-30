using System.Text.Json;
using System.Text.Json.Serialization;
using Bobcat;
using Bobcat.Engine;
using Bobcat.Xunit;
using JasperFx.Events.EventModeling;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// Composed-model assertions for Stoat -- the bobcat#172 pattern on its second consumer. Assembles one
/// provenance-stamped <see cref="EventModelDescriptor"/> from the booted host's sources (the Wolverine + HTTP
/// chains, Derived; the Program.cs overlay, Declared) plus this assembly's generated
/// <c>BobcatEventModelSource</c> (the specs, Declared), exactly as <c>EventModelDiscovery</c> would.
/// </summary>
/// <remarks>
/// <para>
/// This was Features/EventModel.feature in Stoat.Specs, which folded this assembly's source in beside its
/// own. With the Gherkin lane gone there is one spec assembly and one generated source, so the projected
/// specs -- <see cref="NodeClaimSpecs"/> included -- are the whole Declared spec half.
/// </para>
/// <para>
/// Nothing here is planted. The disagreements these scenarios once pinned were REAL -- wolverine#4204 made
/// the Derived rung claim the invoke-reply DTO as an emitted event on every claim slice, outranking the
/// specs' truthful declarations -- and the tripwire scenario named the issue. The fix shipped and the spec
/// tripped on the Wolverine 6.34.0 bump (stoat#35), so the assertions now hold the truth: no disagreement,
/// EmittedEvents left to the specs.
/// </para>
/// <para>
/// These tests bind no slice and call no role-stamped vocabulary, so they contribute nothing to the model
/// they assert on.
/// </para>
/// </remarks>
[BobcatFeature("Event Model"), BobcatScenario]
public class EventModelSpecs(SpecHost spec) : HostedSpec(spec)
{
    private IReadOnlyList<EventModelDescriptor> _models = [];

    [Fact]
    public async Task Three_sources_fold_into_one_provenance_stamped_model()
    {
        await WhenTheEventModelIsAssembled();
        ThenThereIsExactlyOneModelNamed("Stoat");
        ThenEveryClaimedRoleOnEverySliceNamesItsSource();
        ThenTheRoleIsClaimedBy("ClaimNode", EventModelRole.HandlerType, EventModelProvenance.Derived);
        ThenTheRoleIsClaimedBy("ClaimNode", EventModelRole.AggregateTypes, EventModelProvenance.Derived);
        ThenTheRoleIsClaimedBy("ClaimNode", EventModelRole.Domain, EventModelProvenance.Declared);
        ThenTheRoleIsClaimedBy("ClaimNode", EventModelRole.TriggerLabel, EventModelProvenance.Declared);
        ThenTheRoleIsClaimedBy("ClaimNode", EventModelRole.Specifications, EventModelProvenance.Declared);
    }

    [Fact]
    public async Task Declared_names_domains_and_spec_bindings_survive_the_merge()
    {
        await WhenTheEventModelIsAssembled();
        ThenTheSliceIsInDomain("ClaimNode", "Claims");
        ThenTheSliceIsTriggeredBy("ClaimNode", "An agent claims ready work");
        ThenTheSliceBindsTheSpecification("ClaimNode", "Node Claims/Claiming an unclaimed node grants the agent a lease");
        ThenTheSliceBindsTheSpecification("ClaimNode",
            "Node Claims/An expired lease does not stand in the way — a dead agent's claim evaporates at read time");
        ThenTheSliceBindsTheSpecification("ReportNode", "Node Claims/Reporting progress renews the lease and records the note");
        ThenTheSliceBindsTheSpecification("ReleaseNode", "Node Claims/Releasing a held claim frees the node");
        ThenTheSliceIsTriggeredBy("CreatePlan", "A coordinator starts a plan");
    }

    // stoat#17: the specs written in C# bind too. [BobcatFeature] keeps the feature names the old code-first
    // classes derived ("Observation", "Plan"), and a method name IS the scenario title, so the identities
    // carried over unchanged -- except where a title had punctuation a method name cannot spell.
    [Fact]
    public async Task Projected_specifications_bind_to_their_slices()
    {
        await WhenTheEventModelIsAssembled();
        ThenTheSliceBindsTheSpecification("RecordGitHubObservation",
            "Observation/An issue observed in the same state twice is recorded once");
        ThenTheSliceBindsTheSpecification("RecordAgentSessionObservation",
            "Observation/A working agents ticking transcript is not news but going idle is");
        ThenTheSliceIsInDomain("RecordAgentSessionObservation", "Observations");
        ThenTheSliceBindsTheSpecification("LinkPlanNodes", "Plan/A cycle across two plans is refused with the path through both");
        ThenTheSliceBindsTheSpecification("ImportPlan", "Plan/Importing the same document twice appends nothing the second time");
    }

    // wolverine#4204 shipped (closed 2026-08-31; Stoat picked it up with Wolverine 6.34.0 in stoat#35): the Derived
    // rung no longer misfiles the invoke-reply DTO as an emitted event. Wolverine 6.51.0 then read the source
    // generator's emitted-events manifest keyed by method NAME (jasperfx#1021), crediting every Handle overload of
    // ClaimHandler with the events of all of them; this spec was a tripwire for that until JasperFx 2.91.0 fixed it.
    // Now the chains and the specs agree again: ClaimNode derives NodeClaimed, ClaimRenewed and ClaimStepsDeclared
    // (a gate claim seeds its steps, stoat#99) and PlanAgentSlotTaken (a machine resource, stoat#191), and NodeClaimSpecs has a spec for each.
    [Fact]
    public async Task The_claim_slices_agree_on_their_emitted_events_now_that_jasperfx_1021_has_shipped()
    {
        await WhenTheEventModelIsAssembled();
        ThenTheSliceReportsNoSourceDisagreement("ClaimNode");
        ThenTheSliceReportsNoSourceDisagreement("ReportNode");
        ThenTheSliceReportsNoSourceDisagreement("ReleaseNode");
    }

    // ------------------------------------------------------------------- the vocabulary

    [When("the event model is assembled from the chains, the overlay and the specs")]
    internal async Task WhenTheEventModelIsAssembled()
    {
        var services = Host.Services;
        var discovered = (await EventModelDiscovery.DiscoverAsync(services, CancellationToken.None)).ToList();

        // Provenance is a default interface member, so it is only reachable through the interface.
        IEventModelDefinitionSource source = Bobcat.Generated.EventModel.BobcatEventModelSource.Instance;
        var specs = await source.TryCreateAsync(services, CancellationToken.None);
        if (specs is not null) discovered.Add(specs.WithProvenance(source.Provenance));

        _models = EventModelDiscovery.Assemble(discovered);

        // With BOBCAT_EVENT_MODEL_EXPORT set, write the composed model as the console's wire JSON -- this
        // process is the only one that can see all three sources, so this file is how the merged picture
        // reaches a viewer today.
        if (Environment.GetEnvironmentVariable("BOBCAT_EVENT_MODEL_EXPORT") is { Length: > 0 } path && _models.Count == 1)
        {
            var wire = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true,
            };
            wire.Converters.Add(new JsonStringEnumConverter());
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(_models[0], wire));
        }
    }

    [Then("there is exactly one model, named \"{name}\"")]
    internal void ThenThereIsExactlyOneModelNamed(string name)
    {
        if (_models.Count != 1 || _models[0].Name != name)
            throw new SpecAssertionException(
                $"Expected one model named '{name}', but got: [{string.Join(", ", _models.Select(m => m.Name))}]");
    }

    [Then("every claimed role on every slice names its source")]
    internal void ThenEveryClaimedRoleOnEverySliceNamesItsSource()
    {
        var unattributed = new List<string>();
        foreach (var slice in model.Slices)
        foreach (var role in Enum.GetValues<EventModelRole>())
        {
            if (slice.Claims(role) && slice.ProvenanceFor(role) is null)
                unattributed.Add($"{slice.Name}.{role}");
        }

        if (unattributed.Count > 0)
            throw new SpecAssertionException($"Roles with no source: {string.Join(", ", unattributed)}");
    }

    [Then("the \"{slice}\" slice's {role} role is claimed by {provenance}")]
    internal void ThenTheRoleIsClaimedBy(string slice, EventModelRole role, EventModelProvenance provenance)
    {
        var actual = sliceNamed(slice).ProvenanceFor(role);
        if (actual != provenance)
            throw new SpecAssertionException(
                $"{slice}.{role} is claimed by {actual?.ToString() ?? "nobody"}, expected {provenance}.");
    }

    [Then("the \"{slice}\" slice is in domain \"{domain}\"")]
    internal void ThenTheSliceIsInDomain(string slice, string domain)
    {
        var actual = sliceNamed(slice).Domain;
        if (actual != domain)
            throw new SpecAssertionException($"{slice}.Domain is '{actual}', expected '{domain}'.");
    }

    [Then("the \"{slice}\" slice is triggered by \"{label}\"")]
    internal void ThenTheSliceIsTriggeredBy(string slice, string label)
    {
        var actual = sliceNamed(slice).TriggerLabel;
        if (actual != label)
            throw new SpecAssertionException($"{slice}.TriggerLabel is '{actual}', expected '{label}'.");
    }

    [Then("the \"{slice}\" slice binds the specification \"{identity}\"")]
    internal void ThenTheSliceBindsTheSpecification(string slice, string identity)
    {
        var specs = sliceNamed(slice).Specifications;
        if (specs.All(s => s.Identity != identity))
            throw new SpecAssertionException(
                $"{slice} binds [{string.Join(", ", specs.Select(s => s.Identity))}], expected '{identity}'.");
    }

    [Then("the \"{slice}\" slice reports no source disagreement")]
    internal void ThenTheSliceReportsNoSourceDisagreement(string slice)
    {
        var found = sliceNamed(slice).Hotspots.Where(h => h.Origin == HotspotOrigin.SourceDisagreement).ToList();
        if (found.Count > 0)
            throw new SpecAssertionException(
                $"Unexpected disagreement(s) on {slice}: {string.Join(" | ", found.Select(h => h.Text))}");
    }

    [Then("the \"{slice}\" slice reports an EmittedEvents disagreement naming {eventName}")]
    internal void ThenTheSliceReportsAnEmittedEventsDisagreementNaming(string slice, string eventName)
    {
        var found = sliceNamed(slice).Hotspots
            .Where(h => h.Origin == HotspotOrigin.SourceDisagreement && h.Text.StartsWith("EmittedEvents", StringComparison.Ordinal))
            .ToList();
        if (!found.Any(h => h.Text.Contains(eventName, StringComparison.Ordinal)))
            throw new SpecAssertionException(
                $"{slice} no longer reports an EmittedEvents disagreement naming {eventName} " +
                $"({(found.Count == 0 ? "no disagreement" : string.Join(" | ", found.Select(h => h.Text)))}). " +
                "If jasperfx#1021 has shipped, flip this tripwire back to 'reports no source disagreement'.");
    }

    private EventModelDescriptor model
        => _models.Count == 1
            ? _models[0]
            : throw new SpecCriticalException(
                $"Expected exactly one assembled model, but got [{string.Join(", ", _models.Select(m => m.Name))}] -- assemble first, and check every source names the same model.");

    private EventModelSliceDescriptor sliceNamed(string name)
        => model.Slices.FirstOrDefault(s => s.Name == name)
           ?? throw new SpecAssertionException(
               $"No slice named '{name}'. Slices: {string.Join(", ", model.Slices.Select(s => s.Name))}");
}
