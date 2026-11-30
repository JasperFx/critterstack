using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;
using Stoat.Security;

namespace Stoat.Tests;

/// <summary>
/// stoat#245: a person's Start on a repository's band launches its plan runner on this machine. The decision is pure (the settings,
/// the refusals, the command line); the browser checks keep any other web page from starting one; and no test here starts a process.
/// </summary>
public class RunnerStartTests
{
    private const string Plan = "net11";
    private const string Repository = "JasperFx/wolverine";
    private const string Checkout = "/code/wolverine";

    private static readonly IReadOnlyList<string> Stoat = ["/tools/stoat"];
    private static readonly IReadOnlyDictionary<string, LauncherProfile> Launchers = LauncherProfiles.BuiltIn;

    private static RunnerLaunchSettings settings(string? checkout = Checkout, string launcher = "claude", int parallel = 3,
        string? agentArgs = "--dangerously-skip-permissions")
        => new(checkout, launcher, parallel, agentArgs, "repository");

    private static RunnerStartFacts facts(bool exists = true, string? remote = Repository, bool stop = false, PlanRunnerView? live = null,
        RunnerStartRecord? starting = null)
        => new(exists, remote, stop, live, starting, Launchers);

    private static RunnerStartDecision decide(RunnerLaunchSettings? launch = null, RunnerStartFacts? on = null)
        => RunnerStarts.Decide(Plan, Repository, launch ?? settings(), on ?? facts(), Stoat, "http://localhost:5526");

    [Fact]
    public void the_command_line_is_built_from_the_settings()
    {
        var decision = decide();

        decision.Refused.ShouldBeFalse();
        decision.Arguments.ShouldBe([
            "/tools/stoat", "run-plan", Plan, Checkout, "--watch", "--url", "http://localhost:5526", "--parallel", "3", "--launcher", "claude",
            "--agent-args", "--dangerously-skip-permissions"
        ]);
        decision.Command.ShouldBe("/tools/stoat run-plan net11 /code/wolverine --watch --url http://localhost:5526 --parallel 3 --launcher claude --agent-args --dangerously-skip-permissions");
    }

    [Fact]
    public void the_shown_command_quotes_what_a_shell_would_split()
    {
        var decision = decide(settings(agentArgs: "--allowedTools \"Bash(git:*) Edit\""));

        decision.Arguments[^1].ShouldBe("--allowedTools \"Bash(git:*) Edit\"");
        decision.Command.ShouldEndWith("--agent-args '--allowedTools \"Bash(git:*) Edit\"'");
    }

    [Fact]
    public void a_missing_checkout_never_starts_a_runner()
    {
        decide(on: facts(exists: false)).Refusals.ShouldContain("the checkout /code/wolverine does not exist on this machine");
        decide(settings(checkout: null)).Refusals.ShouldContain(x => x.StartsWith("no checkout"));
        decide(settings(checkout: "code/wolverine")).Refusals.ShouldContain("the checkout 'code/wolverine' must be an absolute path");
    }

    [Fact]
    public void a_checkout_of_another_repository_never_starts_this_repositorys_runner()
    {
        decide(on: facts(remote: "JasperFx/marten")).Refusals.ShouldContain("/code/wolverine is a checkout of JasperFx/marten, not JasperFx/wolverine");
        decide(on: facts(remote: null)).Refusals.ShouldContain(x => x.Contains("is not a git checkout"));
        decide(on: facts(remote: "jasperfx/Wolverine")).Refused.ShouldBeFalse();
    }

    [Fact]
    public void a_checkout_holding_a_stoat_stop_file_never_starts_a_runner_and_says_so()
    {
        decide(on: facts(stop: true)).Refusals.ShouldContain(x => x.StartsWith(".stoat-stop is present in /code/wolverine"));
    }

    [Fact]
    public void a_second_runner_on_a_checkout_a_live_runner_works_is_never_started()
    {
        var live = new PlanRunnerView("net11-ab12", Plan, Checkout, Repository, "box", 4242, "running", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            [], [], null, []);

        decide(on: facts(live: live)).Refusals.ShouldContain(x => x.StartsWith("runner 'net11-ab12' (pid 4242) already works 'net11'"));
    }

    [Fact]
    public void a_runner_still_coming_up_is_never_started_twice()
    {
        var starting = new RunnerStartRecord(Guid.NewGuid(), Plan, Repository, Checkout, 777, "/logs/a.log", "stoat run-plan …", "jeremy", DateTimeOffset.UtcNow);

        decide(on: facts(starting: starting)).Refusals.ShouldContain(x => x.Contains("(pid 777) has not registered yet"));
    }

    [Fact]
    public void agent_args_naming_no_permission_posture_never_start_a_runner()
    {
        decide(settings(agentArgs: null)).Refusals.ShouldContain(x => x.StartsWith("the agent args name no permission posture for the 'claude' launcher"));
        decide(settings(agentArgs: "--permission-mode acceptEdits")).Refused.ShouldBeFalse();
    }

    [Fact]
    public void an_unknown_launcher_or_a_broken_quote_or_no_slots_never_starts_a_runner()
    {
        decide(settings(launcher: "cursor")).Refusals.ShouldContain(x => x.StartsWith("no launcher profile 'cursor'. Known: claude, codex, gemini"));
        decide(settings(agentArgs: "--allowedTools \"Bash")).Refused.ShouldBeTrue();
        decide(settings(parallel: 0)).Refusals.ShouldContain("parallel must be at least 1, not 0");
    }

    [Fact]
    public void a_server_that_starts_no_runners_says_so()
    {
        decide(on: facts() with { Disabled = "off here" }).Refusals.ShouldContain("off here");
        decide(on: facts() with { Supported = false }).Refusals.ShouldContain(x => x.Contains("needs macOS or Linux"));
    }

    [Fact]
    public void settings_come_from_the_dialog_then_this_machines_setting_then_the_last_runner_then_the_defaults()
    {
        var stored = new RepositoryRunnerLaunch("box", "/code/wolverine", "claude", 4, "--dangerously-skip-permissions", "jeremy", DateTimeOffset.UtcNow);
        var last = new PlanRunnerRegistration("r", Plan, "/code/wolverine-runner", Repository, "box", 1, false, Parallel: 2, Launcher: "codex", AgentArgs: "--full-auto");

        RunnerStarts.Resolve(new RunnerLaunchOverrides(Parallel: 6), stored, last).ShouldBe(
            new RunnerLaunchSettings("/code/wolverine", "claude", 6, "--dangerously-skip-permissions", "repository"));
        RunnerStarts.Resolve(new RunnerLaunchOverrides(), null, last).ShouldBe(
            new RunnerLaunchSettings("/code/wolverine-runner", "codex", 2, "--full-auto", "last-runner"));
        RunnerStarts.Resolve(new RunnerLaunchOverrides(Checkout: "/elsewhere", AgentArgs: ""), stored, last).ShouldBe(
            new RunnerLaunchSettings("/elsewhere", "claude", 4, null, "request"));
        RunnerStarts.Resolve(new RunnerLaunchOverrides(), null, null).ShouldBe(
            new RunnerLaunchSettings(null, "claude", RunnerStarts.DefaultParallel, null, "none"));
    }

    [Fact]
    public void the_executable_is_this_process_or_dotnet_with_its_entry_assembly()
    {
        RunnerStarts.Executable(null, "/Users/j/.dotnet/tools/stoat", "/x/Stoat.dll").ShouldBe(["/Users/j/.dotnet/tools/stoat"]);
        RunnerStarts.Executable(null, "/usr/local/share/dotnet/dotnet", "/x/Stoat.dll").ShouldBe(["/usr/local/share/dotnet/dotnet", "/x/Stoat.dll"]);
        RunnerStarts.Executable("/opt/stoat", "/usr/local/share/dotnet/dotnet", "/x/Stoat.dll").ShouldBe(["/opt/stoat"]);
    }

    [Fact]
    public void a_started_runners_log_is_named_for_its_plan_repository_and_time()
    {
        RunnerStarts.LogPath("/home/.stoat/runners", Plan, Repository, new DateTimeOffset(2026, 11, 12, 9, 30, 5, TimeSpan.Zero))
            .ShouldBe("/home/.stoat/runners/net11-JasperFx-wolverine-20261112-093005.log");
    }

    [Fact]
    public void the_registry_remembers_a_repositorys_last_runner_on_a_host_past_its_retirement()
    {
        var time = new Clock(DateTimeOffset.UtcNow);
        var registry = new PlanRunnerRegistry(time, _ => true);
        registry.Register(new PlanRunnerRegistration("r1", Plan, Checkout, Repository, "box", 1, false, Parallel: 3, Launcher: "claude", AgentArgs: "--dangerously-skip-permissions"));

        time.Now += TimeSpan.FromHours(2);

        registry.All().ShouldBeEmpty();
        registry.LastRegistration("jasperfx/wolverine", "BOX")!.AgentArgs.ShouldBe("--dangerously-skip-permissions");
        registry.LastRegistration(Repository, "other-box").ShouldBeNull();
    }

    // The browser checks (LocalPersonRequest): any web page in the person's browser can post to 5526.

    private static DefaultHttpContext request(string host = "localhost:5526", string? origin = "http://localhost:5526", bool header = true,
        string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString(host);
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        if (origin is not null) context.Request.Headers.Origin = origin;
        if (header) context.Request.Headers[LocalPersonRequest.Header] = "1";
        if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        return context;
    }

    [Fact]
    public void stoats_own_page_on_this_machine_may_start_a_runner()
    {
        LocalPersonRequest.Refusal(request()).ShouldBeNull();
        LocalPersonRequest.Refusal(request(origin: null)).ShouldBeNull();
        LocalPersonRequest.Refusal(request("127.0.0.1:5527", "http://127.0.0.1:5527")).ShouldBeNull();
    }

    [Fact]
    public void a_request_without_the_pages_header_never_starts_a_runner()
        => LocalPersonRequest.Refusal(request(header: false))!.ShouldContain("lacks the X-Stoat-Person header");

    [Fact]
    public void a_request_from_another_origin_never_starts_a_runner()
    {
        LocalPersonRequest.Refusal(request(origin: "https://evil.example"))!.ShouldContain("comes from https://evil.example");
        LocalPersonRequest.Refusal(request(origin: "null"))!.ShouldContain("comes from null");
        LocalPersonRequest.Refusal(request(origin: "http://localhost:5173"))!.ShouldContain("comes from http://localhost:5173");
    }

    [Fact]
    public void a_request_from_another_machine_never_starts_a_runner()
    {
        var remote = request();
        remote.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.7");
        LocalPersonRequest.Refusal(remote)!.ShouldContain("another machine");

        LocalPersonRequest.Refusal(request(forwardedFor: "10.0.0.7"))!.ShouldContain("another machine");
    }

    [Fact]
    public void a_request_naming_a_rebound_host_never_starts_a_runner()
        => LocalPersonRequest.Refusal(request("evil.example:5526", "http://evil.example:5526"))!.ShouldContain("host 'evil.example'");

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

/// <summary>stoat#245: the starter over a real store, with a launcher that records instead of starting anything.</summary>
public class RunnerStarterTests : IAsyncLifetime
{
    private const string Plan = "net11";
    private const string Repository = "JasperFx/wolverine";

    private StoatHost _host = null!;
    private string _folder = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("runner-start");
        _folder = Path.Combine(Path.GetTempPath(), "stoat-tests", $"runner-start-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_folder, "wolverine", ".git"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "wolverine", ".git", "config"),
            "[remote \"origin\"]\n\turl = https://github.com/JasperFx/wolverine.git\n");
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private sealed class RecordingLauncher : IRunnerProcessLauncher
    {
        public List<(IReadOnlyList<string> Arguments, string Directory, string Log)> Launches { get; } = [];

        public RunnerProcess Launch(IReadOnlyList<string> arguments, string workingDirectory, string logPath)
        {
            Launches.Add((arguments, workingDirectory, logPath));
            return new RunnerProcess(31337, null);
        }
    }

    private (PlanRunnerStarter Starter, RecordingLauncher Launcher, PlanRunnerRegistry Runners) starter()
    {
        var launcher = new RecordingLauncher();
        var runners = new PlanRunnerRegistry(gone: _ => false);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stoat:RunnerLogsPath"] = Path.Combine(_folder, "logs"),
            ["Stoat:LaunchersPath"] = Path.Combine(_folder, "no-launchers.json"),
            ["Stoat:RunnerExecutable"] = "/tools/stoat"
        }).Build();
        return (new PlanRunnerStarter(_host.Plans, _host.Services.GetRequiredService<IRepositoryReader>(), runners, new RunnerStartLog(), launcher,
            configuration, null, _ => true), launcher, runners);
    }

    private async Task givenThePlanAsync()
        => (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, """
            schema: 1
            plan: net11
            repos:
              wv: JasperFx/wolverine
            nodes:
              - id: fix
                kind: issue
                repo: wv
                issue: 5069
            """, "seed"), ct)).Succeeded.ShouldBeTrue();

    [Fact]
    public async Task a_start_launches_the_runner_once_remembers_its_settings_and_refuses_a_second_while_it_comes_up()
    {
        await givenThePlanAsync();
        var (start, launcher, _) = starter();
        var checkout = Path.Combine(_folder, "wolverine");

        var result = await start.StartAsync(new StartPlanRunner(Plan, Repository,
            new RunnerLaunchOverrides(checkout, null, 3, "--dangerously-skip-permissions"), "jeremy", "http://localhost:6001"), _host.Bus, ct);

        result!.Started!.Pid.ShouldBe(31337);
        launcher.Launches.ShouldHaveSingleItem().Directory.ShouldBe(checkout);
        launcher.Launches[0].Arguments.ShouldBe(["/tools/stoat", "run-plan", Plan, checkout, "--watch", "--url", "http://localhost:6001", "--parallel", "3",
            "--launcher", "claude", "--agent-args", "--dangerously-skip-permissions"]);
        launcher.Launches[0].Log.ShouldStartWith(Path.Combine(_folder, "logs", "net11-JasperFx-wolverine-"));

        // The repository was never registered: starting its runner registered it, with what worked as its setting on this machine.
        var stored = (await _host.Services.GetRequiredService<IRepositoryReader>().LoadAsync(ct)).Find(Repository)!.RunnerLaunchOn(PlanRunnerStarter.Machine)!;
        stored.ShouldBe(new RepositoryRunnerLaunch(PlanRunnerStarter.Machine, checkout, "claude", 3, "--dangerously-skip-permissions", "jeremy", stored.At));

        var again = await start.StartAsync(new StartPlanRunner(Plan, Repository, new RunnerLaunchOverrides(), "jeremy"), _host.Bus, ct);
        again!.Started.ShouldBeNull();
        again.Preview.Settings.Source.ShouldBe("repository");
        again.Preview.Refusals.ShouldContain(x => x.Contains("(pid 31337) has not registered yet"));
        launcher.Launches.Count.ShouldBe(1);
    }

    [Fact]
    public async Task a_runner_that_registered_takes_over_and_the_page_says_so()
    {
        await givenThePlanAsync();
        var (start, _, runners) = starter();
        var checkout = Path.Combine(_folder, "wolverine");
        (await start.StartAsync(new StartPlanRunner(Plan, Repository, new RunnerLaunchOverrides(checkout, null, 2, "--dangerously-skip-permissions"), "jeremy"),
            _host.Bus, ct))!.Succeeded.ShouldBeTrue();

        runners.Register(new PlanRunnerRegistration("net11-r1", Plan, checkout, Repository, PlanRunnerStarter.Machine, 31337, false));

        start.Latest(Plan, Repository)!.Registered.ShouldBeTrue();
        (await start.PreviewAsync(Plan, Repository, new RunnerLaunchOverrides(), null, ct))!.Refusals.ShouldNotContain(x => x.Contains("has not registered yet"));
    }

    [Fact]
    public async Task a_start_for_a_plan_that_is_not_active_answers_nothing()
    {
        var (start, launcher, _) = starter();
        (await start.StartAsync(new StartPlanRunner("nope", Repository, new RunnerLaunchOverrides(), "jeremy"), _host.Bus, ct)).ShouldBeNull();
        launcher.Launches.ShouldBeEmpty();
    }
}
