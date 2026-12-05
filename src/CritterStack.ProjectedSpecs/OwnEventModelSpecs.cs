using System.Text.Json;
using Bobcat;
using Bobcat.Ui.EventModel;
using Bobcat.Xunit;
using JasperFx.Events.EventModeling;
using CritterStack.Coordination.EventModel;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// critterstack publishes its own Event Model half at start-up (critterstack#71): the application's half of the "critterstack" model, from
/// the host's own sources, under source <c>default</c>, and nothing when it has not changed. Published here into a throwaway store:
/// the spec host binds no Kestrel server, so it never writes to this machine's.
/// </summary>
[BobcatFeature("Own Event Model"), BobcatScenario]
public class OwnEventModelSpecs(SpecHost spec) : HostedSpec(spec)
{
    [Fact]
    public async Task The_applications_own_half_names_every_slice_and_a_second_start_appends_nothing()
    {
        var json = await OwnEventModel.AssembleAsync(Host.Services, CancellationToken.None);
        json.ShouldNotBeNull();
        var descriptor = JsonSerializer.Deserialize<EventModelDescriptor>(json, EventModelStore.Wire)!;
        descriptor.Name.ShouldBe("critterstack");
        // Bobcat.Ui's own slices are Bobcat's (critterstack#74): no runner handler, no console endpoint.
        descriptor.Slices.Where(x => x.HandlerType?.FullName?.StartsWith("Bobcat.Ui.", StringComparison.Ordinal) == true).Select(x => x.Name).ShouldBeEmpty();
        descriptor.Slices.ShouldNotContain(x => x.Name == "RunnerRegistered");
        // What the spec half alone left blank: every slice the specs bind now has its command, its events or its views from this half.
        IEventModelDefinitionSource specSource = Bobcat.Generated.EventModel.BobcatEventModelSource.Instance;
        var specs = (await specSource.TryCreateAsync(Host.Services, CancellationToken.None))!;
        var own = descriptor.Slices.ToDictionary(x => x.Name, StringComparer.Ordinal);
        specs.Slices.Select(x => x.Name)
            .Where(name => !own.TryGetValue(name, out var slice)
                           || slice is { CommandType: null, EmittedEvents.Count: 0, ReadModelTypes.Count: 0, ProjectionTypes.Count: 0 })
            .ShouldBeEmpty();

        var folder = Path.Combine(Path.GetTempPath(), $"critterstack-own-model-{Guid.NewGuid():N}");
        try
        {
            var store = new EventModelStore(folder);
            var origin = EventModelPushOrigin.From(null, OwnEventModel.Repository, null);

            OwnEventModel.Publish(store, folder, json, origin).ShouldBeTrue();
            var pushed = store.Models().Single(x => x.Name == "critterstack").Sources.Single(x => x.Source == EventModelStore.DefaultSource);

            // A second start with the same model: no new push, so no new push time and no stale flag.
            OwnEventModel.Publish(new EventModelStore(folder), folder, json, origin).ShouldBeFalse();
            new EventModelStore(folder).Models().Single(x => x.Name == "critterstack").Sources.Single(x => x.Source == EventModelStore.DefaultSource)
                .PushedAt.ShouldBe(pushed.PushedAt);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }
}
