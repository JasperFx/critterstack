using Alba;
using Bobcat.CritterStack;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Hosting;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// The booted Stoat host every projected spec runs against: the real <c>Program</c> over Alba,
/// on a throwaway coordination store, as an xUnit assembly fixture.
/// </summary>
/// <remarks>
/// This used to wrap Bobcat.Alba's <c>AlbaResource&lt;Program&gt;</c>. Bobcat 0.50.0 deletes Bobcat.Alba with
/// the rest of the Gherkin lane's resources, so the boot is Alba's own now, with the two things that
/// resource did for us stated here: the JasperFx auto-start flag, and a content root that exists.
/// </remarks>
public sealed class SpecHost : IAsyncLifetime
{
    private IAlbaHost? _host;

    public IAlbaHost Host => _host ?? throw new InvalidOperationException("The spec host has not been started.");

    public async ValueTask InitializeAsync()
    {
        // A throwaway coordination store per run. The specs must NEVER touch
        // ~/.stoat/coordination/stoat.db — that file is this box's real coordination record.
        var dataPath = Path.Combine(Path.GetTempPath(), "stoat-projected-specs", Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("Stoat__DataPath", dataPath);

        // ...and never the box's real plans directory either. Unset, it falls back to
        // ~/.stoat/plans, and the startup import seeds every real plan into the throwaway store —
        // RACING the first reset, so whichever test runs first sees a ready board of real work.
        var plansPath = Path.Combine(dataPath, "plans");
        Directory.CreateDirectory(plansPath);
        Environment.SetEnvironmentVariable("Stoat__PlansPath", plansPath);

        // ...and never the box's real run archive. Unset, the host's run registry writes every run a
        // spec ingests into ~/.bobcat/monitor/runs, where the box's own Stoat replays it on its next
        // start — found 2026-10-02 as a "Calculator.Specs" run from /code/somewhere on the real board.
        Environment.SetEnvironmentVariable("BOBCAT_MONITOR_DATA", Path.Combine(dataPath, "runs"));

        // ...and never the box's real purged folder (stoat#96). Unset, a spec that purges a plan
        // writes its YAML into ~/.stoat/purged, beside the exports of plans a person actually purged.
        Environment.SetEnvironmentVariable("Stoat__PurgedPath", Path.Combine(dataPath, "purged"));

        // ...and never the box's real repository icons: the manifest would list them on every spec that reads it.
        Environment.SetEnvironmentVariable("Stoat__IconsPath", Path.Combine(dataPath, "icons"));

        // ...and never a real `stoat run-plan` (stoat#245): a spec that got past every refusal of the plan page's Start would launch a
        // runner on this box. With this off, the Start is refused with the reason, and its log folder is the throwaway one anyway.
        Environment.SetEnvironmentVariable("Stoat__RunnerStarts", "false");
        Environment.SetEnvironmentVariable("Stoat__RunnerLogsPath", Path.Combine(dataPath, "runners"));

        // No observation sweeps: a deterministic suite cannot have background pollers writing
        // events between resets — the first Stoat.Specs run without this recorded the very Claude
        // session driving the specs (dogfood log, 2026-08-31).
        Environment.SetEnvironmentVariable("Stoat__Pollers", "false");

        // ...and no reading this box's GitHub through `gh auth token` (stoat#168) for the node detail's prose.
        Environment.SetEnvironmentVariable("Stoat__GitHubTokenFromGh", "false");

        // No daemon and no store->Wolverine relay: every projection the specs read is Inline, and
        // a reset deletes the progression table from under a running daemon, which then never
        // records progress again (dogfood log, 2026-08-31).
        Environment.SetEnvironmentVariable("Stoat__LiveUpdates", "false");

        // The MTP platform owns stdout; the host's info logging would bury the run summary.
        Environment.SetEnvironmentVariable("Logging__LogLevel__Default", "Warning");

        // Program.cs ends in RunJasperFxCommands; under WebApplicationFactory the command runner has to
        // start the already-built host rather than parse a command line.
        JasperFxEnvironment.AutoStartHost = true;

        // WebApplicationFactory guesses "<solution>/<assembly name>" for the content root, which is wrong
        // for anything under src/. The host serves no content in a dev build, so any real directory will do.
        _host = await AlbaHost.For<Program>(builder => builder.UseContentRoot(AppContext.BaseDirectory));
    }

    /// <summary>
    /// Wipe documents AND event streams — claims are streams, and their snapshots are documents;
    /// deleting one half leaves the other.
    /// </summary>
    public Task ResetAsync() => Host.ResetEventStoresAsync();

    public async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
        _host = null;
    }
}
