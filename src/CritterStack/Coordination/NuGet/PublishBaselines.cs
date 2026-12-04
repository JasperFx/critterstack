namespace CritterStack.Coordination.NuGet;

/// <summary>
/// A publish node's "done" needs a reference point: the plan declares a bump KIND, so the
/// watcher must know what the package's latest version was when watching began, or a monitor
/// restart could not tell "already published" from "not yet". Baselines are keyed per
/// plan+node (two plans publishing the same package at different times need different
/// baselines), captured once on first observation. Empty string means "the package did not
/// exist at capture" — a first-ever publish, where any version satisfies the bump.
///
/// <para>
/// This is the read-time snapshot of the <c>PublishBaseline</c> documents — a baseline really is
/// "the observation stream started here", and the <c>baseline/{plan}/{nodeId}</c> stream holds
/// exactly that. The JSON file this used to be is gone; the store survives restarts for it.
/// </para>
/// </summary>
public sealed class PublishBaselines
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _baselines = new();

    private static string keyFor(string plan, string nodeId) => $"{plan}/{nodeId}";

    /// <summary>Null = never captured. Empty = captured, package absent at capture.</summary>
    public string? TryGet(string plan, string nodeId)
    {
        lock (_gate) return _baselines.GetValueOrDefault(keyFor(plan, nodeId));
    }

    /// <summary>First capture wins — a baseline is a fact about when watching began, and
    /// re-capturing it against a later feed state would erase the very change being watched for.</summary>
    public void Capture(string plan, string nodeId, string baselineVersion)
    {
        lock (_gate) _baselines.TryAdd(keyFor(plan, nodeId), baselineVersion);
    }
}
