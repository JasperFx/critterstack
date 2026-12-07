using Shouldly;
using CritterStack.Hosting.Service;

namespace CritterStack.Tests;

/// <summary>
/// <c>critterstack service install|uninstall|status</c> (critterstack#30): the server kept running at login. Every test runs against a
/// temporary home folder and a fake runner: ⚠️ nothing here may install a launchd agent, a systemd unit or a scheduled task on the
/// machine running the tests, or run launchctl, systemctl or schtasks at all.
/// </summary>
public class ServiceCommandTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("critterstack-service-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    /// <summary>Answers every command as told, and records what it was asked. <c>launchctl print</c> says the service is there for the
    /// first <see cref="StillThere"/> asks.</summary>
    private sealed class FakeRunner : IServiceRunner
    {
        public List<string> Ran { get; } = [];
        public int StillThere { get; set; }
        public int Failing { get; set; } = -1;
        public int Paused { get; private set; }

        public Task<ServiceRun> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            var line = $"{file} {string.Join(' ', arguments)}";
            Ran.Add(line);
            if (file == "id") return Task.FromResult(new ServiceRun(0, "501\n"));
            if (line.StartsWith("launchctl print", StringComparison.Ordinal))
                return Task.FromResult(new ServiceRun(StillThere-- > 0 ? 0 : 113, "Could not find service"));
            return Task.FromResult(new ServiceRun(Ran.Count - 1 == Failing ? 5 : 0, Ran.Count - 1 == Failing ? "5: Input/output error" : ""));
        }

        public Task PauseAsync(TimeSpan delay, CancellationToken ct)
        {
            Paused++;
            return Task.CompletedTask;
        }
    }

    private const string Tool = "/Users/someone/.dotnet/tools/critterstack";

    // Only the folders named here hold gh and dotnet: never this machine's own, so the answers do not depend on where the tests run.
    private ServiceEnvironment environment(ServicePlatform platform, string? executable = Tool, bool gh = true)
    {
        var ghFolder = platform == ServicePlatform.WindowsTask ? @"C:\Program Files\GitHub CLI" : "/opt/homebrew/bin";
        var separator = platform == ServicePlatform.WindowsTask ? ";" : ":";
        return new ServiceEnvironment(platform, _home, Path.Combine(_home, ".critterstack"), executable,
            string.Join(separator, ghFolder, "/usr/local/share/dotnet", "/usr/bin"), null,
            new Dictionary<string, string> { ["CritterStack__Home"] = Path.Combine(_home, ".critterstack") },
            file => (gh && file == Path.Combine(ghFolder, platform == ServicePlatform.WindowsTask ? "gh.exe" : "gh"))
                    || file == Path.Combine("/usr/local/share/dotnet", platform == ServicePlatform.WindowsTask ? "dotnet.exe" : "dotnet"));
    }

    private async Task<(int Exit, string Output, string Log)> run(ServiceEnvironment environment, FakeRunner runner, params string[] args)
    {
        var output = new StringWriter();
        var log = new StringWriter();
        var exit = await ServiceCommand.RunAsync(args, environment, runner, output, log, ct);
        return (exit, output.ToString(), log.ToString());
    }

    private string plist => Path.Combine(_home, "Library", "LaunchAgents", "net.jasperfx.critterstack.plist");

    // ------------------------------------------------------------------- the definitions, pure

    [Fact]
    public void the_launchd_agent_starts_at_login_restarts_on_failure_and_carries_the_path_gh_needs()
    {
        var service = ServiceCommand.DefinitionFor(ServicePlatform.Launchd, environment(ServicePlatform.Launchd), Tool);
        var text = ServiceDefinitions.LaunchdPlist(service);

        text.ShouldContain("<key>Label</key>\n  <string>net.jasperfx.critterstack</string>");
        text.ShouldContain($"<string>{Tool}</string>");
        text.ShouldContain("<key>RunAtLoad</key>\n  <true/>");
        text.ShouldContain("<key>SuccessfulExit</key>\n    <false/>");
        text.ShouldContain("<key>ThrottleInterval</key>\n  <integer>10</integer>");
        text.ShouldContain($"<string>{Path.Combine(_home, ".critterstack", "logs", "server.log")}</string>");

        // gh's folder first (GitHub's token comes from `gh auth token` under launchd), then dotnet's and the tools folder.
        service.Path.Split(':').Take(3).ShouldBe(["/opt/homebrew/bin", "/usr/local/share/dotnet", Path.Combine(_home, ".dotnet", "tools")]);
        text.ShouldContain("<key>CritterStack__Home</key>");
    }

    [Fact]
    public void the_systemd_unit_runs_as_the_user_and_appends_to_the_log()
    {
        var service = ServiceCommand.DefinitionFor(ServicePlatform.Systemd, environment(ServicePlatform.Systemd), Tool);
        var text = ServiceDefinitions.SystemdUnit(service);

        text.ShouldContain($"ExecStart={Tool}");
        text.ShouldContain("Restart=on-failure");
        text.ShouldContain("RestartSec=10");
        text.ShouldContain($"StandardOutput=append:{Path.Combine(_home, ".critterstack", "logs", "server.log")}");
        text.ShouldContain("WantedBy=default.target");
        text.ShouldContain("Environment=PATH=/opt/homebrew/bin:");
    }

    [Fact]
    public void the_windows_task_runs_at_logon_as_the_user_without_elevation()
    {
        var service = ServiceCommand.DefinitionFor(ServicePlatform.WindowsTask, environment(ServicePlatform.WindowsTask), @"C:\Users\me\.dotnet\tools\critterstack.exe");
        var create = ServiceDefinitions.WindowsTaskCreate(service);

        create.ShouldBe(["/Create", "/TN", "critterstack", "/TR", ServiceDefinitions.WindowsTaskCommand(service), "/SC", "ONLOGON", "/RL", "LIMITED", "/F"]);
        ServiceDefinitions.WindowsTaskCommand(service).ShouldContain(@"""C:\Users\me\.dotnet\tools\critterstack.exe"" >> ");
    }

    [Fact]
    public void an_argument_with_xml_in_it_is_escaped_in_the_plist()
    {
        var service = ServiceCommand.DefinitionFor(ServicePlatform.Launchd, environment(ServicePlatform.Launchd), "/odd/a&b<c>/critterstack");
        ServiceDefinitions.LaunchdPlist(service).ShouldContain("<string>/odd/a&amp;b&lt;c&gt;/critterstack</string>");
    }

    // ------------------------------------------------------------------- the command, against a fake runner

    [Fact]
    public async Task install_on_macos_writes_the_agent_waits_for_launchd_to_let_go_then_bootstraps_it()
    {
        var runner = new FakeRunner { StillThere = 3 };

        var (exit, output, _) = await run(environment(ServicePlatform.Launchd), runner, "service", "install");

        exit.ShouldBe(0);
        File.Exists(plist).ShouldBeTrue();
        File.ReadAllText(plist).ShouldContain(Tool);
        Directory.Exists(Path.Combine(_home, ".critterstack", "logs")).ShouldBeTrue();
        output.ShouldContain("starts at login");

        // bootout, print until gone (critterstack#30: a bootstrap straight after a bootout can fail with "5: Input/output error"), bootstrap.
        runner.Ran.ShouldBe([
            "id -u",
            "launchctl bootout gui/501/net.jasperfx.critterstack",
            "launchctl print gui/501/net.jasperfx.critterstack",
            "launchctl print gui/501/net.jasperfx.critterstack",
            "launchctl print gui/501/net.jasperfx.critterstack",
            "launchctl print gui/501/net.jasperfx.critterstack",
            $"launchctl bootstrap gui/501 {plist}"
        ]);
        runner.Paused.ShouldBe(3);
    }

    [Fact]
    public async Task install_never_bootstraps_while_launchd_still_holds_the_service()
    {
        var runner = new FakeRunner { StillThere = int.MaxValue };

        var (exit, _, log) = await run(environment(ServicePlatform.Launchd), runner, "service", "install");

        exit.ShouldBe(1);
        log.ShouldContain("still has net.jasperfx.critterstack");
        runner.Ran.ShouldNotContain(x => x.StartsWith("launchctl bootstrap", StringComparison.Ordinal));
        runner.Paused.ShouldBeLessThanOrEqualTo(41);
    }

    [Fact]
    public async Task a_dry_run_says_what_it_would_do_and_changes_nothing()
    {
        var runner = new FakeRunner();

        var (exit, output, _) = await run(environment(ServicePlatform.Launchd), runner, "service", "install", "--dry-run");

        exit.ShouldBe(0);
        output.ShouldContain($"would write {plist}");
        output.ShouldContain("<key>RunAtLoad</key>");
        output.ShouldContain("would run: launchctl bootstrap gui/501");
        File.Exists(plist).ShouldBeFalse();
        Directory.Exists(Path.Combine(_home, ".critterstack")).ShouldBeFalse();
        runner.Ran.ShouldBe(["id -u"]);
    }

    [Fact]
    public async Task install_on_linux_writes_the_unit_and_enables_it()
    {
        var runner = new FakeRunner();

        (await run(environment(ServicePlatform.Systemd), runner, "service", "install")).Exit.ShouldBe(0);

        File.Exists(Path.Combine(_home, ".config", "systemd", "user", "critterstack.service")).ShouldBeTrue();
        runner.Ran.ShouldBe(["systemctl --user daemon-reload", "systemctl --user enable --now critterstack.service"]);
    }

    [Fact]
    public async Task install_says_when_the_service_could_see_no_github()
    {
        var (exit, _, log) = await run(environment(ServicePlatform.Systemd, gh: false), new FakeRunner(), "service", "install", "--dry-run");

        exit.ShouldBe(0);
        log.ShouldContain("gh is not on this shell's PATH");
    }

    [Fact]
    public async Task install_refuses_when_it_cannot_tell_where_critterstack_is()
    {
        var (exit, _, log) = await run(environment(ServicePlatform.Systemd, executable: null), new FakeRunner(), "service", "install");

        exit.ShouldBe(1);
        log.ShouldContain("--command");

        (await run(environment(ServicePlatform.Systemd, executable: null), new FakeRunner(), "service", "install", "--command", "/opt/cs/critterstack", "--dry-run"))
            .Output.ShouldContain("ExecStart=/opt/cs/critterstack");
    }

    [Fact]
    public async Task a_failing_platform_command_fails_the_install_and_says_why()
    {
        var runner = new FakeRunner { Failing = 1 };

        var (exit, _, log) = await run(environment(ServicePlatform.Systemd), runner, "service", "install");

        exit.ShouldBe(1);
        log.ShouldContain("5: Input/output error");
    }

    [Fact]
    public async Task uninstall_on_macos_boots_it_out_waits_and_deletes_the_agent()
    {
        var runner = new FakeRunner();
        await run(environment(ServicePlatform.Launchd), runner, "service", "install");
        runner.Ran.Clear();
        runner.StillThere = 1;

        var (exit, output, _) = await run(environment(ServicePlatform.Launchd), runner, "service", "uninstall");

        exit.ShouldBe(0);
        File.Exists(plist).ShouldBeFalse();
        output.ShouldContain("no longer starts at login");
        runner.Ran.ShouldBe([
            "id -u",
            "launchctl bootout gui/501/net.jasperfx.critterstack",
            "launchctl print gui/501/net.jasperfx.critterstack",
            "launchctl print gui/501/net.jasperfx.critterstack"
        ]);
    }

    [Fact]
    public async Task uninstall_on_windows_ends_and_deletes_the_task()
    {
        var runner = new FakeRunner();

        (await run(environment(ServicePlatform.WindowsTask), runner, "service", "uninstall")).Exit.ShouldBe(0);

        runner.Ran.ShouldBe(["schtasks /End /TN critterstack", "schtasks /Delete /TN critterstack /F"]);
    }

    [Fact]
    public async Task status_says_whether_it_is_installed_and_loaded()
    {
        var runner = new FakeRunner();
        var (notInstalled, said, _) = await run(environment(ServicePlatform.Launchd), runner, "service", "status");
        notInstalled.ShouldBe(3);
        said.ShouldContain("not installed");

        await run(environment(ServicePlatform.Launchd), runner, "service", "install");
        runner.StillThere = 1;
        var (loaded, output, _) = await run(environment(ServicePlatform.Launchd), runner, "service", "status");
        loaded.ShouldBe(0);
        output.ShouldContain("installed and loaded");
        output.ShouldContain("server.log");
    }

    [Fact]
    public async Task an_unknown_verb_prints_the_usage()
        => (await run(environment(ServicePlatform.Systemd), new FakeRunner(), "service", "restart")).Log.ShouldContain("usage: critterstack service install");
}
