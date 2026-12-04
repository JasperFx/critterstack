using JasperFx.CodeGeneration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Live;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Repositories;
using CritterStack.Persistence;
using Fisher;
using JasperFx.Events.Vectors;
using Wolverine;
using Wolverine.Runtime;

namespace CritterStack.Tests;

/// <summary>
/// A real critterstack coordination store for a test: Wolverine + the Fisher store on a
/// throwaway SQLite FILE (not :memory: — the store holds its own connection, and a file is
/// what the product runs on). Static codegen, as the product runs: a host per test on
/// Dynamic compiled 1,100 assemblies a run, each compile holding 117 MB of native reference metadata
/// until a gen2 that rarely came. An invalid handler chain is now <c>./build.sh Codegen</c>'s to refuse.
///
/// <para>
/// Dropping the file must take the <c>-wal</c> and <c>-shm</c> siblings with it: WAL mode keeps
/// both beside the database and leaving them leaks the bulk of the bytes.
/// </para>
/// </summary>
public sealed class CritterStackHost : IAsyncDisposable
{
    public IHost Host { get; }
    public string DbPath { get; }

    private CritterStackHost(IHost host, string dbPath)
    {
        Host = host;
        DbPath = dbPath;
    }

    /// <summary>Pass an existing <paramref name="dbPath"/> to "restart" onto the same file;
    /// <paramref name="plansPath"/> to import a directory of plan files into the store once
    /// the host is up (the importer is driven synchronously here, not as a hosted service).</summary>
    /// <param name="embeddings">
    ///     Supply one to turn on the semantic leg of memory recall, as a production host does. The
    ///     vector projection it enables is asynchronous, so a test using this has to let the daemon
    ///     catch up before recalling semantically.
    /// </param>
    public static async Task<CritterStackHost> StartAsync(
        string name, Action<WolverineOptions>? configure = null, string? dbPath = null, string? plansPath = null,
        IEmbeddingProvider? embeddings = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "critterstack-tests");
        Directory.CreateDirectory(directory);
        dbPath ??= Path.Combine(directory, $"{name}_{Guid.NewGuid():N}.db");

        var host = await Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            // No file watchers on appsettings.json: each one sits in a static inotify registry that outlives the host and roots
            // it, so every disposed host (its services, its store, its SQLite connections) stayed in memory for the rest of the
            // run, about 60 MB each, and their watchers ran a box out of inotify instances. A test never reloads configuration.
            .ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["hostBuilder:reloadConfigOnChange"] = "false" }))
            .ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning))
            .UseWolverine(opts =>
            {
                opts.AddCritterStackStore($"Data Source={dbPath}", liveUpdates: true, embeddings);
                opts.CodeGeneration.TypeLoadMode = TypeLoadMode.Static;

                // The handlers and their generated code live in the critterstack assembly; left alone, the
                // application assembly here is the test exe, so say so explicitly — an undiscovered
                // handler is a message handled by nothing, with no error.
                opts.ApplicationAssembly = typeof(NodeClaim).Assembly;

                // When each subject was last read, as Program.cs registers it: the recorder notes every read for the judge.
                opts.Services.AddSingleton<CritterStack.Coordination.Supervisor.ObservationReads>();
                opts.Services.AddSingleton<IObservationRecorder, WolverineObservationRecorder>();

                // The plans' leads heard from lately, as Program.cs registers it: the observation reader hands it to every read.
                opts.Services.AddSingleton<CritterStack.Coordination.Leads.LeadPresence>();

                // The live layer, as Program.cs wires it — except the accumulator is NOT hosted
                // here, so a test drains it deterministically with DrainOnce().
                opts.Services.AddSingleton<CoordinationChangeSignal>();
                opts.Services.AddSingleton<MemoryChangeSignal>();
                opts.Services.AddSingleton<SignalRBatchAccumulator>();
                opts.Services.AddSingleton<PlanStatusDerivations>();
                opts.Services.AddHostedService(sp => sp.GetRequiredService<PlanStatusDerivations>());
                opts.Services.AddSingleton<PlanStatusBroadcaster>();
                opts.Services.AddHostedService(sp => sp.GetRequiredService<PlanStatusBroadcaster>());

                // The supervisor event stream (critterstack#8), as Program.cs wires it but NOT hosted: a test drives the feed's
                // passes and the judge itself.
                opts.Services.AddSingleton(CritterStack.Coordination.Supervisor.SupervisorRetention.Default);
                opts.Services.AddSingleton(CritterStack.Coordination.Supervisor.SupervisorWait.Default);
                opts.Services.AddSingleton<CritterStack.Coordination.Supervisor.SupervisorLog>();
                opts.Services.AddSingleton<CritterStack.Coordination.Supervisor.SupervisorFeed>();
                opts.Services.AddSingleton(CritterStack.Coordination.Supervisor.AssertionGrace.Default);
                opts.Services.AddSingleton<CritterStack.Coordination.Supervisor.AssertedObservationJudge>();

                configure?.Invoke(opts);
            })
            .StartAsync();

        var critterstack = new CritterStackHost(host, dbPath);
        if (plansPath is not null) await critterstack.ImportPlansAsync(plansPath);
        return critterstack;
    }

    /// <summary>Import every plan file in a directory of test fixtures into the store, one <see cref="ImportPlan"/> each, as
    /// <c>critterstack plan import</c> would. The server reads no plans folder (critterstack#43); this is a test's shortcut.</summary>
    public async Task<int> ImportPlansAsync(string plansPath)
    {
        var imported = 0;
        foreach (var file in Directory.EnumerateFiles(plansPath).Where(x => x.EndsWith(".yaml") || x.EndsWith(".yml")).Order())
        {
            var yaml = await File.ReadAllTextAsync(file);
            var parsed = PlanParser.Parse(yaml);
            if (!parsed.Succeeded) throw new InvalidOperationException($"{Path.GetFileName(file)}: {string.Join("\n", parsed.Errors)}");

            var result = await Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(parsed.Document!.Plan, yaml, $"file:{Path.GetFileName(file)}"));
            if (!result.Succeeded) throw new InvalidOperationException($"{Path.GetFileName(file)}: {string.Join("\n", result.Errors)}");
            imported++;
        }

        return imported;
    }

    public IServiceProvider Services => Host.Services;

    public IWolverineRuntime Runtime => Host.Services.GetRequiredService<IWolverineRuntime>();

    /// <summary>A fresh bus per call — the bus is scoped, the test is not.</summary>
    public IMessageBus Bus => new MessageBus(Runtime);

    public IObservationReader Reader => Host.Services.GetRequiredService<IObservationReader>();

    public IObservationRecorder Recorder => Host.Services.GetRequiredService<IObservationRecorder>();

    public IDocumentStore Store => Host.Services.GetRequiredService<IDocumentStore>();

    /// <summary>
    /// Wait until the async daemon (the <c>critterstack-live</c> subscription, and the vector projection when there is one) has
    /// processed every event. Fisher 2 refuses to compact a stream an async shard has not processed yet (its migration
    /// guide, "Stream compaction waits for async projections and subscriptions"), so a test that compacts the events it
    /// has only just recorded waits here first, as the server's retention pass, compacting events long since processed,
    /// never has to.
    /// </summary>
    public Task WaitForProjectionsAsync()
        => Host.Services.GetRequiredService<Fisher.IDocumentStore>().Database.WaitForNonStaleProjectionDataAsync(TimeSpan.FromSeconds(30));

    public PlanStatusDerivations Derivations => Host.Services.GetRequiredService<PlanStatusDerivations>();

    public CoordinationChangeSignal Signal => Host.Services.GetRequiredService<CoordinationChangeSignal>();

    public CritterStack.Coordination.Supervisor.SupervisorLog Events => Host.Services.GetRequiredService<CritterStack.Coordination.Supervisor.SupervisorLog>();

    public CritterStack.Coordination.Supervisor.SupervisorFeed Feed => Host.Services.GetRequiredService<CritterStack.Coordination.Supervisor.SupervisorFeed>();

    public CritterStack.Coordination.Supervisor.AssertedObservationJudge Judge
        => Host.Services.GetRequiredService<CritterStack.Coordination.Supervisor.AssertedObservationJudge>();

    public CritterStack.Coordination.Supervisor.ObservationReads Reads => Host.Services.GetRequiredService<CritterStack.Coordination.Supervisor.ObservationReads>();

    public SignalRBatchAccumulator Accumulator => Host.Services.GetRequiredService<SignalRBatchAccumulator>();

    public IPlanReader Plans => Host.Services.GetRequiredService<IPlanReader>();

    public IRepositoryReader Repositories => Host.Services.GetRequiredService<IRepositoryReader>();

    public IMemoryReader Memories => Host.Services.GetRequiredService<IMemoryReader>();

    public IMemorySearch MemorySearch => Host.Services.GetRequiredService<IMemorySearch>();

    public MemoryChangeSignal MemorySignal => Host.Services.GetRequiredService<MemoryChangeSignal>();

    private bool _stopped;

    /// <summary>Stop without deleting the file — for a restart.</summary>
    public async Task StopAsync()
    {
        // A restart test stops the host itself and disposes it later: once is enough.
        if (_stopped) return;
        _stopped = true;

        await Host.StopAsync();
        Host.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();

        foreach (var path in new[] { DbPath, $"{DbPath}-wal", $"{DbPath}-shm" })
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
