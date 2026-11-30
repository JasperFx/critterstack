using Microsoft.Extensions.Configuration;
using Stoat.Console.Repositories;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;
using Wolverine;

namespace Stoat.Coordination.PlanRunners;

/// <summary>A person's Start for one repository of a plan (stoat#245): the command an MCP twin sends too (#244).</summary>
/// <param name="StoatUrl">The URL the runner reports to; null for <see cref="Hosting.StoatHostUrls.Coordination"/>.</param>
public record StartPlanRunner(string Plan, string Repository, RunnerLaunchOverrides Overrides, string By, string? StoatUrl = null);

/// <summary>What a Start would run, and why it would be refused: the dialog's preview, and a refused Start's answer.</summary>
public record RunnerStartPreview(
    string Plan, string Repository, RunnerLaunchSettings Settings, IReadOnlyList<string> Arguments, string Command,
    IReadOnlyList<string> Refusals, IReadOnlyList<string> Launchers, RunnerStartView? Latest);

/// <summary>A Start's answer: the launch when it ran, else the preview with its refusals.</summary>
public record RunnerStartResult(RunnerStartPreview Preview, RunnerStartRecord? Started, string? Error = null)
{
    public bool Succeeded => Started is not null;
}

/// <summary>The last runner the page started for a plan and repository, and how far it got: its log's tail, and whether it has registered or died.</summary>
public record RunnerStartView(
    Guid LaunchId, int Pid, string Log, string Command, string By, DateTimeOffset StartedAt, IReadOnlyList<string> Lines, bool Registered, bool Exited);

/// <summary>
/// Starts a plan runner for one repository on this machine (stoat#245): reads the facts the pure <see cref="RunnerStarts.Decide"/> needs,
/// launches through <see cref="IRunnerProcessLauncher"/>, and keeps the settings that worked as the repository's on this machine. The HTTP
/// endpoints add the browser checks (<see cref="Security.LocalPersonRequest"/>); an MCP twin calls <see cref="StartAsync"/> the same way.
/// </summary>
public sealed class PlanRunnerStarter
{
    private readonly IPlanReader _plans;
    private readonly IRepositoryReader _repositories;
    private readonly PlanRunnerRegistry _runners;
    private readonly RunnerStartLog _starts;
    private readonly IRunnerProcessLauncher _launcher;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly Func<int, bool> _alive;
    private readonly SemaphoreSlim _one = new(1, 1);

    public PlanRunnerStarter(IPlanReader plans, IRepositoryReader repositories, PlanRunnerRegistry runners, RunnerStartLog starts,
        IRunnerProcessLauncher launcher, IConfiguration configuration)
        : this(plans, repositories, runners, starts, launcher, configuration, null, null)
    {
    }

    public PlanRunnerStarter(IPlanReader plans, IRepositoryReader repositories, PlanRunnerRegistry runners, RunnerStartLog starts,
        IRunnerProcessLauncher launcher, IConfiguration configuration, TimeProvider? time, Func<int, bool>? alive)
    {
        _plans = plans;
        _repositories = repositories;
        _runners = runners;
        _starts = starts;
        _launcher = launcher;
        _configuration = configuration;
        _time = time ?? TimeProvider.System;
        _alive = alive ?? (pid => Gates.GateRunLiveness.IsAlive(pid, null));
    }

    /// <summary>This machine's name: where a stored checkout and a runner's registration are read for.</summary>
    public static string Machine => Environment.MachineName;

    /// <summary>What a Start would run for this plan and repository, and every reason it would be refused. Null for a plan that is not active.</summary>
    public async Task<RunnerStartPreview?> PreviewAsync(string plan, string repository, RunnerLaunchOverrides overrides, string? stoatUrl, CancellationToken ct)
    {
        if ((await _plans.LoadAsync(ct)).Find(plan) is null) return null;
        var stored = (await _repositories.LoadAsync(ct)).Find(repository)?.RunnerLaunchOn(Machine);
        var settings = RunnerStarts.Resolve(overrides, stored, _runners.LastRegistration(repository, Machine));

        var launcherErrors = new List<string>();
        var launchers = LauncherProfiles.Load(_configuration["Stoat:LaunchersPath"] ?? LauncherProfiles.DefaultPath, launcherErrors);
        var facts = factsFor(plan, repository, settings, launchers);

        var decision = RunnerStarts.Decide(plan, repository, settings, facts, executable(), stoatUrl ?? Hosting.StoatHostUrls.Coordination);
        return new RunnerStartPreview(plan, repository, settings, decision.Arguments, decision.Command,
            [.. decision.Refusals, .. launcherErrors], launchers.Values.Where(x => !x.Cloud).Select(x => x.Name).Order(StringComparer.Ordinal).ToList(),
            Latest(plan, repository));
    }

    /// <summary>Start the runner, or answer why not. One Start at a time on this server, so a double click cannot start two.</summary>
    public async Task<RunnerStartResult?> StartAsync(StartPlanRunner command, IMessageBus bus, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            var preview = await PreviewAsync(command.Plan, command.Repository, command.Overrides, command.StoatUrl, ct);
            if (preview is null) return null;
            if (preview.Refusals.Count > 0) return new RunnerStartResult(preview, null);

            var settings = preview.Settings;
            var at = _time.GetUtcNow();
            var log = RunnerStarts.LogPath(_configuration["Stoat:RunnerLogsPath"] ?? RunnerStarts.DefaultLogFolder, command.Plan, command.Repository, at);
            var process = _launcher.Launch(preview.Arguments, settings.Checkout!, log);
            if (process.Pid is not { } pid) return new RunnerStartResult(preview, null, process.Error ?? "the runner did not start");

            var started = new RunnerStartRecord(Guid.NewGuid(), command.Plan, command.Repository, settings.Checkout!, pid, log, preview.Command, command.By, at);
            _starts.Record(started);

            // What worked is the repository's setting on this machine from now on, so the next Start offers it.
            await rememberAsync(command, settings, bus, ct);

            return new RunnerStartResult(preview with { Latest = Latest(command.Plan, command.Repository) }, started);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>The last runner the page started for this plan and repository, with its log's tail, or null.</summary>
    public RunnerStartView? Latest(string plan, string repository)
    {
        if (_starts.Latest(plan, repository) is not { } start) return null;

        var registered = _starts.Registered(start.LaunchId, _runners.All().Any(x => x.Plan == plan
            && string.Equals(x.Host, Machine, StringComparison.OrdinalIgnoreCase)
            && x.RegisteredAt >= start.StartedAt.AddSeconds(-5)
            && (x.Pid == start.Pid || x.ProjectDir == start.Checkout)));
        return new RunnerStartView(start.LaunchId, start.Pid, start.Log, start.Command, start.By, start.StartedAt,
            RunnerStarts.Tail(start.Log), registered, !registered && !_alive(start.Pid));
    }

    private RunnerStartFacts factsFor(string plan, string repository, RunnerLaunchSettings settings, IReadOnlyDictionary<string, LauncherProfile> launchers)
    {
        var checkout = settings.Checkout is { Length: > 0 } path && Path.IsPathRooted(path) ? Path.GetFullPath(path) : null;
        var exists = checkout is not null && Directory.Exists(checkout);
        var root = exists ? GitRemotes.FindRoot(checkout!) : null;

        var live = checkout is null
            ? null
            : _runners.All().FirstOrDefault(x => x.Connected && x.Plan == plan && string.Equals(x.Host, Machine, StringComparison.OrdinalIgnoreCase)
                                                 && string.Equals(Path.TrimEndingDirectorySeparator(x.ProjectDir), Path.TrimEndingDirectorySeparator(checkout), StringComparison.Ordinal));

        var latest = Latest(plan, repository);
        var starting = latest is { Registered: false, Exited: false } ? _starts.Latest(plan, repository) : null;

        return new RunnerStartFacts(exists, root is null ? null : GitRemotes.SlugForRoot(root), exists && File.Exists(Path.Combine(checkout!, ".stoat-stop")),
            live, starting, launchers, !OperatingSystem.IsWindows(),
            _configuration.GetValue("Stoat:RunnerStarts", true) ? null : "this server starts no runners (Stoat:RunnerStarts is false): start it in a terminal");
    }

    private IReadOnlyList<string> executable()
        => RunnerStarts.Executable(_configuration["Stoat:RunnerExecutable"], Environment.ProcessPath, System.Reflection.Assembly.GetEntryAssembly()?.Location);

    private static async Task rememberAsync(StartPlanRunner command, RunnerLaunchSettings settings, IMessageBus bus, CancellationToken ct)
    {
        var set = new SetRepositoryRunnerLaunch(command.Repository, Machine, settings.Checkout!, settings.Launcher, settings.Parallel, settings.AgentArgs, command.By);
        var result = await bus.InvokeAsync<RepositoryCommandResult>(set, ct);
        if (!result.NotFound) return;

        // A plan may name a repository nobody registered: a person starting its runner is saying it exists.
        var registered = await bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository(command.Repository, null, null, command.By), ct);
        if (registered.Succeeded) await bus.InvokeAsync<RepositoryCommandResult>(set, ct);
    }
}
