using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using JasperFx.CommandLine;
using Stoat.Console.Hosting;
using Stoat.Console.Repositories;
using Stoat.Coordination.Bobcat;

namespace Stoat.Coordination.Runners;

public class RunnerInput
{
    [Description("The spec project to run resident — a .csproj, or the folder holding exactly one")]
    public string ProjectDir { get; set; } = string.Empty;

    [Description("Stoat's run receiver, where the runner registers and its status reports go; defaults to STOAT_RUN_RECEIVER_URL, else http://localhost:5527")]
    [FlagAlias("url", 'u')]
    public string? UrlFlag { get; set; }

    [Description("The runner's id; defaults to one derived from the checkout's path, the same on every start")]
    public string? RunnerIdFlag { get; set; }

    [Description("Run in an agent's worktree anyway — it will contend with the agent's builds for obj/, bin/ and CPU")]
    [FlagAlias("agent-worktree", 'a')]
    public bool AgentWorktreeFlag { get; set; }

    [Description("Milliseconds of quiet after a file change before rebuilding (default 500)")]
    public int DebounceFlag { get; set; } = 500;

    [Description("The bobcat tool that runs a projected suite resident (default: bobcat on the PATH; it needs Bobcat 0.30 or later, 0.31 for warm)")]
    public string BobcatFlag { get; set; } = "bobcat";
}

/// <summary>
/// <c>stoat runner &lt;projectDir&gt;</c> (stoat#85): start a Bobcat suite in resident mode
/// (JasperFx/bobcat#390) and keep it current — rebuilt and relaunched on every source change,
/// relaunched at once when a person asks for a new runner, and reported to Stoat as "rebuilding" or
/// "build failed" while the runner itself cannot speak.
/// </summary>
/// <remarks>
/// <para>
/// <b>A person starts it; the Stoat server never does.</b> The runner endpoints are unauthenticated
/// localhost endpoints, and a server that launched processes from anything arriving over HTTP would
/// let any local page run code from a folder of its choosing.
/// </para>
/// <para>
/// Every decision is <see cref="RunnerSupervisor"/>'s and <see cref="RunnerCheckout"/>'s, and tested;
/// what is here is processes, a file watcher and one best-effort HTTP post. Bobcat's resident mode
/// works without any of it — this is Stoat's convenience around an MIT mode that stands on its own.
/// </para>
/// </remarks>
[Description("Run a Bobcat suite resident for Stoat's run buttons, rebuilt and relaunched on every change", Name = "runner")]
public class RunnerCommand : JasperFxAsyncCommand<RunnerInput>
{
    private abstract record Signal
    {
        public sealed record Changed : Signal;
        public sealed record Built(bool Succeeded, string? Detail) : Signal;
        public sealed record Exited(Process Process, int Code) : Signal;
        public sealed record Registered(Process Process, string RunnerId) : Signal;
        public sealed record Stop : Signal;
    }

    private readonly Channel<Signal> _signals = Channel.CreateUnbounded<Signal>();
    private readonly RunnerSupervisor _supervisor = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };

    private Process? _runner;
    private string _project = "";
    private string _root = "";
    private string _runnerId = "";
    private string _url = "";
    private string _bobcat = "bobcat";
    private ResidentHost _host;

    // The id the current launch registered under, once Stoat lists it. Bobcat 0.29.0 mints its own
    // and ignores BOBCAT_RUNNER_ID (JasperFx/bobcat#397), so status goes to whichever it really is.
    private string? _registeredId;
    private DateTimeOffset _launchedAt;

    public RunnerCommand()
    {
        Usage("Run a spec project resident").Arguments(x => x.ProjectDir);
    }

    public override async Task<bool> Execute(RunnerInput input)
    {
        var path = Path.GetFullPath(input.ProjectDir);
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            System.Console.Error.WriteLine($"Nothing at {path}");
            return false;
        }

        var (project, error) = RunnerCheckout.ResolveProject(path,
            dir => Directory.GetFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly).Order().ToList());
        if (project is null)
        {
            System.Console.Error.WriteLine(error);
            return false;
        }

        var root = GitRemotes.FindRoot(Path.GetDirectoryName(project)!) ?? Path.GetDirectoryName(project)!;
        if (RunnerCheckout.IsAgentCheckout(root, currentBranch(root)) && !input.AgentWorktreeFlag)
        {
            System.Console.Error.WriteLine(
                $"{root} is an agent's worktree. A watching runner there contends with the agent's builds " +
                "for obj/, bin/ and CPU. Pass --agent-worktree to run it anyway.");
            return false;
        }

        _project = project;
        _root = root;
        _bobcat = input.BobcatFlag;
        _host = RunnerCheckout.HostFor(await File.ReadAllTextAsync(project));
        _runnerId = input.RunnerIdFlag ?? RunnerCheckout.RunnerIdFor(root, project);
        _url = string.IsNullOrWhiteSpace(input.UrlFlag)
            ? RunReceiver.Resolve(Environment.GetEnvironmentVariable)
            : input.UrlFlag.Trim().TrimEnd('/');

        say($"runner {_runnerId}");
        say($"  project  {_project}");
        say($"  watching {root}");
        say($"  stoat    {_url}");
        say(_host == ResidentHost.InProcess
            ? "  host     the suite itself, --resident (Gherkin: cold and warm)"
            : $"  host     {_bobcat} resident, beside the test framework's host (projected: cold and warm on 0.31+)");

        using var watcher = watch(root, TimeSpan.FromMilliseconds(Math.Max(50, input.DebounceFlag)));

        // Ctrl+C, a kill, and a closed terminal all stop the runner too. Without SIGTERM and SIGHUP
        // the runner outlives this process as an orphan still holding the checkout's build output —
        // found by stopping it with `kill`, which Ctrl+C handling alone never heard.
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, stop);
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, stop);
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, stop);

        await apply(_supervisor.Start());

        await foreach (var signal in _signals.Reader.ReadAllAsync())
        {
            switch (signal)
            {
                case Signal.Changed:
                    await apply(_supervisor.FilesChanged());
                    break;

                case Signal.Built built:
                    await apply(_supervisor.BuildFinished(built.Succeeded, built.Detail));
                    break;

                // Only the CURRENT runner's own exit is news: one this killed, or an older process
                // reporting late, must not relaunch anything.
                case Signal.Exited exited when ReferenceEquals(exited.Process, _runner):
                {
                    _runner = null;
                    var registered = _registeredId is not null || await registeredSinceLaunch();
                    var effects = _supervisor.RunnerExited(exited.Code, registered);
                    say(effects.Any(e => e is SupervisorEffect.Launch)
                        ? "runner asked for a restart — relaunching"
                        : $"runner exited with code {exited.Code}{(registered ? "" : " without registering")} — waiting for a file change");
                    await apply(effects);
                    break;
                }

                case Signal.Registered registered when ReferenceEquals(registered.Process, _runner):
                    if (_registeredId != registered.RunnerId) say($"registered with Stoat as {registered.RunnerId}");
                    _registeredId = registered.RunnerId;
                    break;

                case Signal.Stop:
                    say("stopping");
                    await kill();
                    return true;
            }
        }

        return true;
    }

    private void stop(PosixSignalContext context)
    {
        context.Cancel = true;
        _signals.Writer.TryWrite(new Signal.Stop());
    }

    private async Task apply(IReadOnlyList<SupervisorEffect> effects)
    {
        foreach (var effect in effects)
        {
            switch (effect)
            {
                case SupervisorEffect.Report report:
                    if (report.State == RunnerWire.BuildFailed) say($"build failed:\n{report.Detail}");
                    await this.report(report.State, report.Detail);
                    break;

                case SupervisorEffect.Kill:
                    await kill();
                    break;

                case SupervisorEffect.Build:
                    say("building…");
                    _ = Task.Run(build);
                    break;

                case SupervisorEffect.Launch:
                    launch();
                    break;
            }
        }
    }

    private async Task build()
    {
        var output = new List<string>();
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet", ["build", _project, "-nologo"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            })!;

            process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Add(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Add(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync();

            List<string> lines;
            lock (output) lines = [.. output];
            _signals.Writer.TryWrite(new Signal.Built(process.ExitCode == 0,
                process.ExitCode == 0 ? null : RunnerCheckout.BuildFailureDetail(lines)));
        }
        catch (Exception e)
        {
            _signals.Writer.TryWrite(new Signal.Built(false, e.Message));
        }
    }

    private void launch()
    {
        // In process: `--resident` and BOBCAT_RESIDENT both, as Bobcat reads either. The argument also
        // makes a host with no resident mode fail fast on an unknown option instead of running its
        // whole suite. Out of process (a projected suite, bobcat#399): the bobcat tool holds the
        // suite's manifest and launches its test host per command. Either way the working directory
        // is the checkout, because that is where Bobcat reads the repository it registers — from
        // wherever `stoat runner` was typed, it would name the wrong one.
        //
        // The runs it makes go to Stoat AND to wherever this terminal's runs already went (stoat#128):
        // `bobcat ui` on 5525 by default. Stoat comes FIRST, because a resident runner takes its
        // commands from the first URL only and publishes to all of them.
        var monitors = MonitorTargets.For(Environment.GetEnvironmentVariable(RunnerWire.MonitorUrlVariable), _url, _root, receiverFirst: true);
        var info = _host == ResidentHost.InProcess
            ? new ProcessStartInfo("dotnet", ["run", "--project", _project, "--no-build", "--", RunnerWire.ResidentOption])
            : new ProcessStartInfo(_bobcat, ["resident", testHost(), "--url", monitors, "--id", _runnerId]);
        info.UseShellExecute = false;
        info.WorkingDirectory = _root;
        if (_host == ResidentHost.InProcess) info.Environment[RunnerWire.ResidentVariable] = "1";
        info.Environment[RunnerWire.RunnerIdVariable] = _runnerId;
        info.Environment[RunnerWire.MonitorUrlVariable] = monitors;

        // A person presses the run buttons, not the session that typed `stoat runner`. Inherited, the
        // variable stamped that session on every commanded run (bobcat#389's "session"), and the
        // agent page then said "started by this session" of runs it never asked for — found live
        // on 2026-10-02, every commanded run attributed to the terminal the runner was started from.
        info.Environment.Remove(RunnerWire.SessionVariable);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.Exited += (_, _) => _signals.Writer.TryWrite(new Signal.Exited(process, process.ExitCode));
        _registeredId = null;
        _launchedAt = DateTimeOffset.UtcNow;
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            // No bobcat tool on the PATH: say what to install rather than looking like a crash.
            say($"could not start {info.FileName}: {e.Message} — install the tool with `dotnet tool install -g Bobcat.Console` (0.30 or later), or pass --bobcat");
            _signals.Writer.TryWrite(new Signal.Exited(process, 127));
            _runner = process;
            return;
        }
        _runner = process;
        say($"runner started (pid {process.Id})");
        _ = Task.Run(() => watchForRegistration(process));
    }

    private string? _testHost;

    /// <summary>The projected suite's own test host executable — MSBuild's <c>RunCommand</c>, the
    /// apphost the build just wrote. Asked once: the path does not move between builds.</summary>
    private string testHost()
    {
        if (_testHost is not null) return _testHost;

        using var msbuild = Process.Start(new ProcessStartInfo("dotnet", ["msbuild", _project, "-getProperty:RunCommand", "-nologo"])
        {
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        // The redirected stream is the caller's to dispose (see IntegrationBranch.git).
        using var stdout = msbuild.StandardOutput;
        var output = stdout.ReadToEnd().Trim();
        msbuild.WaitForExit();

        _testHost = output.Length > 0 ? output : Path.ChangeExtension(_project, null);
        return _testHost;
    }

    /// <summary>
    /// Learn the id this launch registered under, so status reports land on it and an exit of 0 can
    /// be read as a restart. Asks for a minute, then stops: a runner that has not registered by then
    /// is not going to, and the exit rule treats it so.
    /// </summary>
    private async Task watchForRegistration(Process process)
    {
        for (var i = 0; i < 60 && !process.HasExited; i++)
        {
            if (await findRegistration() is { } id)
            {
                _signals.Writer.TryWrite(new Signal.Registered(process, id));
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }

    private async Task<bool> registeredSinceLaunch() => await findRegistration() is not null;

    private async Task<string?> findRegistration()
    {
        try
        {
            using var response = await _http.GetAsync($"{_url}/api/runners");
            if (!response.IsSuccessStatusCode) return null;

            var runners = await JsonSerializer.DeserializeAsync<List<RunnerView>>(
                await response.Content.ReadAsStreamAsync(), RunnerWire.Json);

            return runners?
                .Where(r => RunnerCheckout.IsThisLaunch(r.RunnerId, r.Repository, r.RegisteredAt, _runnerId, _root, _launchedAt))
                .OrderByDescending(r => r.RegisteredAt)
                .Select(r => r.RunnerId)
                .FirstOrDefault();
        }
        catch
        {
            // Stoat absent or slow: unknown, which the exit rule reads as not registered.
            return null;
        }
    }

    private async Task kill()
    {
        var runner = _runner;
        _runner = null;
        if (runner is null || runner.HasExited) return;

        // The whole tree: `dotnet run` is a parent, and the runner is its child.
        runner.Kill(entireProcessTree: true);
        await runner.WaitForExitAsync();
    }

    /// <summary>Best effort, always: Stoat being absent or slow must never stop a runner.</summary>
    private async Task report(string state, string? detail)
    {
        var cloudEvent = JsonSerializer.Serialize(new
        {
            specversion = "1.0",
            id = Guid.NewGuid().ToString(),
            source = $"stoat/runner/{_registeredId ?? _runnerId}",
            type = "stoat.runner.status",
            datacontenttype = "application/json",
            data = new RunnerStatusReported(_registeredId ?? _runnerId, state, detail)
        }, RunnerWire.Json);

        try
        {
            using var content = new StringContent(cloudEvent, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue(RunnerWire.ContentType);
            using var _ = await _http.PostAsync($"{_url}/api/runners/events", content);
        }
        catch
        {
            // Nothing to do: the runner registers again when it starts.
        }
    }

    private FileSystemWatcher watch(string root, TimeSpan quiet)
    {
        var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, EnableRaisingEvents = false };
        Timer? debounce = null;

        void changed(string fullPath)
        {
            if (!RunnerCheckout.Counts(Path.GetRelativePath(root, fullPath))) return;

            // Quiet first: one save is often several events, and a branch switch is hundreds.
            debounce?.Dispose();
            debounce = new Timer(_ => _signals.Writer.TryWrite(new Signal.Changed()), null, quiet, Timeout.InfiniteTimeSpan);
        }

        watcher.Changed += (_, e) => changed(e.FullPath);
        watcher.Created += (_, e) => changed(e.FullPath);
        watcher.Deleted += (_, e) => changed(e.FullPath);
        watcher.Renamed += (_, e) => changed(e.FullPath);
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    /// <summary>The checked-out branch, read from the git files: a worktree's <c>.git</c> is a file
    /// naming its gitdir, which holds the HEAD.</summary>
    private static string? currentBranch(string root)
    {
        try
        {
            var git = Path.Combine(root, ".git");
            var gitDir = Directory.Exists(git)
                ? git
                : File.Exists(git) && File.ReadAllText(git).Trim() is var pointer && pointer.StartsWith("gitdir:", StringComparison.Ordinal)
                    ? Path.GetFullPath(pointer["gitdir:".Length..].Trim(), root)
                    : null;
            if (gitDir is null) return null;

            var head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
            return head.StartsWith("ref: refs/heads/", StringComparison.Ordinal) ? head["ref: refs/heads/".Length..] : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void say(string line) => System.Console.WriteLine($"[stoat runner] {line}");
}

