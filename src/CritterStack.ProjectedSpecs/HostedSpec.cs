using Alba;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// A spec that runs against the shared booted host, starting every test from an empty store —
/// the reset a Bobcat runner did between scenarios, done here before each xUnit test.
/// </summary>
public abstract class HostedSpec(SpecHost spec) : IAsyncLifetime
{
    protected IAlbaHost Host => spec.Host;

    /// <summary>
    /// Where a spec runs <c>critterstack gate exec</c>: an empty folder outside any checkout, so the run records no commit. Run from the spec's
    /// own directory it recorded this repository's tree, and a pass on a working copy with uncommitted changes reads stale,
    /// so the spec passed or failed on whether the person running it had committed yet.
    /// </summary>
    protected static string OutsideAnyCheckout { get; } = Directory.CreateTempSubdirectory("critterstack-gate-spec").FullName;

    public virtual async ValueTask InitializeAsync() => await spec.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
