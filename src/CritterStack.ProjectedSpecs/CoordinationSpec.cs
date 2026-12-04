using Bobcat;
using Bobcat.CritterStack;
using Wolverine.Tracking;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// Bobcat's store vocabulary -- <see cref="CritterStackSpec"/>, the whole Given/When/Then set of
/// <see cref="CritterStackScenario"/> -- over the shared critterstack host, plus the one act Bobcat's core
/// cannot have: a command sent through the real Wolverine bus.
/// </summary>
/// <remarks>
/// <para>
/// This is what Features/NodeClaims.feature's fixture used to be. Deriving from
/// <c>WolverineCritterStackFixture</c> was the whole fixture then; Bobcat 0.50.0 deletes the Gherkin lane,
/// and the released WolverineFx.Bobcat still builds on that fixture, so critterstack takes the store-only base from
/// Bobcat core and adds the bus act itself. Everything else -- the arrange steps, the emitted-event and
/// read-model assertions, the refusals -- is Bobcat's, renders as Bobcat renders it, and records the types
/// it touched for the run's evidence.
/// </para>
/// <para>
/// The act is measured the way <see cref="CritterStackScenario"/> measures any act: the store's high-water
/// mark before and after, so an event appended by any path the command takes counts.
/// <see cref="StoreSpec"/>, the older helper, diffs one named stream instead. Both are right for the
/// one-stream commands they are used with.
/// </para>
/// </remarks>
public abstract class CoordinationSpec(SpecHost spec) : CritterStackSpec(spec.Host), IAsyncLifetime
{
    /// <summary>
    /// <paramref name="command"/> is sent through Wolverine and the spec waits for everything it set off.
    /// What it appended is the act's; an exception it threw is captured for a refusal step, never rethrown.
    /// </summary>
    /// <remarks>
    /// A wrapper has to restate the role itself -- the generator reads the attributes on the method a test
    /// calls, never what that method calls -- so this is what puts the command on the slice.
    /// </remarks>
    [EventModelRole(SliceRole.Command, nameof(command))]
    public Task WhenReceived(object command)
        => Scenario.WhenActing($"{command.GetType().Name} is received", _ => Host.InvokeMessageAndWaitAsync(command));

    /// <summary>Every test starts from an empty store -- the reset a Bobcat runner did between scenarios.</summary>
    public virtual async ValueTask InitializeAsync() => await spec.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
