using Alba;
using Stoat.Console.Runs;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Stoat.Console.Specs;

/// <summary>
/// The viewer under test: Stoat.Console's real <c>Program</c>, booted in-process over Alba's
/// TestServer, with its archive directory pointed at a throwaway folder so a spec run never
/// touches <c>~/.bobcat/monitor/runs</c>. One host for the whole suite, as an xUnit assembly
/// fixture; the registry is emptied before every test, because the board is persistent state and a
/// test that asserts about the WHOLE board (the bulk ejects, issue #197) would otherwise be reading
/// every run every earlier test left behind.
/// </summary>
/// <remarks>
/// This was a Bobcat resource while the suite was Gherkin on Bobcat.Mtp, and it could
/// <see cref="Restart"/> the viewer mid-scenario only because Bobcat 0.27.0 named that verb
/// (the hydration rule in docs/monitor-design.md is "a monitor restart forgets nothing"). Bobcat
/// 0.50.0 deletes the resource model with the Gherkin lane; an xUnit fixture can restart whatever
/// it owns, so the verb is simply a method now.
/// </remarks>
public sealed class MonitorHost : IAsyncLifetime
{
    private IAlbaHost? _host;

    public MonitorHost()
    {
        DataPath = Path.Combine(Path.GetTempPath(), "bobcat-monitor-specs", Guid.NewGuid().ToString("N"));
    }

    /// <summary>Where this viewer instance archives runs — a fresh temp folder per suite run.</summary>
    public string DataPath { get; }

    public string EjectedPath => Path.Combine(DataPath, MonitorRunRegistry.EjectedFolder);

    public string ArchiveFileFor(Guid runId) => Path.Combine(DataPath, $"{runId}.ndjson");

    public string EjectedFileFor(Guid runId) => Path.Combine(EjectedPath, $"{runId}.ndjson");

    public IAlbaHost AlbaHost => _host
        ?? throw new InvalidOperationException("The viewer has not been started.");

    public IHost Host => AlbaHost;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(DataPath);
        _host = await boot();
    }

    /// <summary>
    /// Throw the running viewer away and boot a fresh one over the SAME archive directory — the
    /// monitor-restart case. Whatever the new instance knows, it learned by replaying archives.
    /// </summary>
    public async Task Restart()
    {
        // Nothing in this suite resolves services across a restart: every step goes over HTTP.
        if (_host != null) await _host.DisposeAsync();
        _host = await boot();
    }

    private async Task<IAlbaHost> boot()
    {
        // Program.cs ends in RunJasperFxCommands; under WebApplicationFactory the command runner
        // has to start the already-built host rather than parse a command line. Same flag Alba's
        // own tests set for a JasperFx-hosted app.
        JasperFxEnvironment.AutoStartHost = true;

        // Alba 9 hands back an awaitable AlbaHostBuilder, not a Task: awaiting it boots the host.
        return await global::Alba.AlbaHost.For<StoatConsoleHost>(builder =>
        {
            // WebApplicationFactory's fallback is "solution directory + assembly name", which is
            // wrong for anything under src/ — it looked for <repo>/Stoat.Console/. The viewer has
            // no content to serve in a dev build (no appsettings, the SPA is only embedded when
            // EmbedFrontend=true), so any existing directory will do.
            builder.UseContentRoot(AppContext.BaseDirectory);
            // The test platform owns stdout; ASP.NET's per-request info logging would drown the
            // run summary in request traces. Warnings and up still reach the console.
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
            builder.UseSetting("Monitor:DataPath", DataPath);
            // Retention is its own concern (ArchiveRetentionTests, RunRetentionTests) — both
            // policies are inert here so no scenario can depend on the clock, or find its own
            // runs quietly evicted once a suite name has been used more than ten times.
            builder.UseSetting("Monitor:RetentionDays", "0");
            builder.UseSetting("Monitor:RetentionRuns", "0");
        });
    }

    /// <summary>
    /// Empty the board. Unconditional, unlike a bulk eject: this is the suite clearing its own
    /// state between tests, not a user asking, so a run left unfinished by an earlier test goes
    /// too. The archives move to <c>ejected/</c> as ever and the folder is thrown
    /// away with the resource.
    /// </summary>
    public Task ResetAsync()
    {
        if (_host == null) return Task.CompletedTask;

        var registry = _host.Services.GetRequiredService<MonitorRunRegistry>();
        foreach (var run in registry.All().ToList()) registry.Remove(run.RunId);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Forget every published Event Model half: delete the store's files and boot a fresh viewer over the
    /// same folder, since the store reads them only at startup. The Gherkin feature leaned on its scenarios
    /// running in file order ("nothing published yet" went first); xUnit promises no order, so the Event
    /// Model specs start from this instead.
    /// </summary>
    public async Task ForgetEventModelAsync()
    {
        foreach (var file in Directory.EnumerateFiles(DataPath, "event-model*.json")) File.Delete(file);
        await Restart();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host != null) await _host.DisposeAsync();
        _host = null;

        try
        {
            Directory.Delete(DataPath, recursive: true);
        }
        catch
        {
            // A temp folder that would not delete is not worth failing the run over.
        }
    }
}
