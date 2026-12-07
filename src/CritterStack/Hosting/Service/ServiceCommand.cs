using System.Diagnostics;
using Microsoft.Extensions.Configuration;

namespace CritterStack.Hosting.Service;

/// <summary>What a command run said: its exit code and its output, both streams.</summary>
public record ServiceRun(int ExitCode, string Output);

/// <summary>Runs <c>launchctl</c>, <c>systemctl</c> or <c>schtasks</c>. A seam, so no test installs a service on the machine it runs on.</summary>
public interface IServiceRunner
{
    Task<ServiceRun> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken ct);

    /// <summary>Waits between the checks that a service has gone. A seam so a test waits for nothing.</summary>
    Task PauseAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);
}

/// <summary>The real thing: the platform's own command, output captured.</summary>
public sealed class ProcessServiceRunner : IServiceRunner
{
    public async Task<ServiceRun> RunAsync(string file, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return new ServiceRun(-1, $"{file} did not start");
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return new ServiceRun(process.ExitCode, $"{await stdout}{await stderr}".Trim());
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return new ServiceRun(-1, $"{file} could not be run: {e.Message}");
        }
    }
}

/// <summary>Where the service command looks: the machine's facts, all of them a test can replace.</summary>
/// <param name="Executable">The <c>critterstack</c> the service runs; null when this one cannot say (run with <c>dotnet run</c>).</param>
/// <param name="Uid">The user's id, for launchd's <c>gui/{uid}</c> domain.</param>
public record ServiceEnvironment(
    ServicePlatform? Platform, string UserHome, string DataFolder, string? Executable, string? PathVariable, string? Uid,
    IReadOnlyDictionary<string, string> Carried, Func<string, bool> FileExists)
{
    /// <summary>This machine, as the command line finds it.</summary>
    public static ServiceEnvironment Current()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var home = CritterStackHome.UserHome;
        ServicePlatform? platform = OperatingSystem.IsMacOS() ? ServicePlatform.Launchd
            : OperatingSystem.IsLinux() ? ServicePlatform.Systemd
            : OperatingSystem.IsWindows() ? ServicePlatform.WindowsTask
            : null;

        // A packed tool runs as its own apphost; under `dotnet run` the process is dotnet itself, which says nothing about where
        // critterstack is installed.
        var process = Environment.ProcessPath;
        var executable = process is not null && !Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? process
            : null;

        // Where its data lives and where dotnet is, as this shell says. Never a token: the definition is a plain file.
        var carried = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { "CritterStack__Home", "CritterStack__DataPath", "DOTNET_ROOT" })
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) carried[name] = value;
        }

        return new ServiceEnvironment(platform, home, CritterStackHome.Folder(configuration), executable, Environment.GetEnvironmentVariable("PATH"),
            null, carried, File.Exists);
    }

}

/// <summary>
/// <c>critterstack service install|uninstall|status [--dry-run] [--command &lt;path&gt;]</c> (critterstack#30): keep the server running at login,
/// so runs always reach 5525 and plans keep observing GitHub. A launchd agent on macOS, a systemd user unit on Linux, a scheduled task at logon
/// on Windows; each with the PATH that <c>gh auth token</c> needs, restarted when it fails, its output in <c>~/.critterstack/logs/server.log</c>.
/// Answered before any host is built, like <c>setup</c>. <c>--dry-run</c> prints the file and the commands and changes nothing.
/// </summary>
public static class ServiceCommand
{
    public const string Usage = """
        usage: critterstack service install   [--dry-run] [--command <path to critterstack>]
               critterstack service uninstall [--dry-run]
               critterstack service status
        """;

    /// <summary>How long install and uninstall wait for launchd to let go of the service after <c>bootout</c>.</summary>
    public static readonly TimeSpan GoneWithin = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan pollEvery = TimeSpan.FromMilliseconds(250);

    public static bool Matches(string[] args) => args.Length >= 1 && args[0] == "service";

    public static Task<int> RunAsync(string[] args)
        => RunAsync(args, ServiceEnvironment.Current(), new ProcessServiceRunner(), Console.Out, Console.Error, CancellationToken.None);

    public static async Task<int> RunAsync(string[] args, ServiceEnvironment environment, IServiceRunner runner, TextWriter output, TextWriter log,
        CancellationToken ct)
    {
        var verb = args.Length >= 2 ? args[1] : null;
        var dryRun = args.Contains("--dry-run");
        var command = args.SkipWhile(x => x != "--command").Skip(1).FirstOrDefault();
        if (verb is not ("install" or "uninstall" or "status") || (args.Contains("--command") && command is null))
        {
            await log.WriteLineAsync(Usage);
            return 2;
        }

        if (environment.Platform is not { } platform)
        {
            await log.WriteLineAsync("critterstack service knows launchd (macOS), systemd (Linux) and scheduled tasks (Windows), and this is none of them.");
            return 1;
        }

        // launchd's domain is the user's: gui/{uid}.
        if (platform == ServicePlatform.Launchd && environment.Uid is null)
        {
            var id = await runner.RunAsync("id", ["-u"], ct);
            if (id.ExitCode != 0 || id.Output.Trim() is not { Length: > 0 } uid)
            {
                await log.WriteLineAsync($"cannot read this user's id (id -u: {id.Output})");
                return 1;
            }

            environment = environment with { Uid = uid };
        }

        var file = FileFor(platform, environment.UserHome);
        return verb switch
        {
            "install" => await installAsync(platform, environment, runner, file, command, dryRun, output, log, ct),
            "uninstall" => await uninstallAsync(platform, environment, runner, file, dryRun, output, log, ct),
            _ => await statusAsync(platform, environment, runner, file, output, ct)
        };
    }

    /// <summary>Where the definition lives: the plist, the unit, or none for a scheduled task (schtasks keeps it).</summary>
    public static string? FileFor(ServicePlatform platform, string userHome) => platform switch
    {
        ServicePlatform.Launchd => Path.Combine(userHome, "Library", "LaunchAgents", $"{ServiceDefinitions.Label}.plist"),
        ServicePlatform.Systemd => Path.Combine(userHome, ".config", "systemd", "user", ServiceDefinitions.UnitName),
        _ => null
    };

    /// <summary>The service as this machine would run it.</summary>
    public static ServiceDefinition DefinitionFor(ServicePlatform platform, ServiceEnvironment environment, string executable)
        => new(platform, [executable],
            ServiceDefinitions.PathFor(platform, environment.UserHome, environment.PathVariable, environment.FileExists),
            LogFor(environment.DataFolder), environment.DataFolder, environment.Carried);

    public static string LogFor(string dataFolder) => Path.Combine(dataFolder, "logs", "server.log");

    private static async Task<int> installAsync(ServicePlatform platform, ServiceEnvironment environment, IServiceRunner runner, string? file,
        string? command, bool dryRun, TextWriter output, TextWriter log, CancellationToken ct)
    {
        var executable = command ?? environment.Executable;
        if (executable is null)
        {
            await log.WriteLineAsync("Cannot tell where critterstack is installed (this is `dotnet run`): install the tool, or name it with --command <path>.");
            return 1;
        }

        var service = DefinitionFor(platform, environment, executable);
        if (!service.Path.Split(platform == ServicePlatform.WindowsTask ? ';' : ':')
                .Any(folder => environment.FileExists(Path.Combine(folder, platform == ServicePlatform.WindowsTask ? "gh.exe" : "gh"))))
        {
            await log.WriteLineAsync("⚠ gh is not on this shell's PATH: the service's GitHub token comes from `gh auth token`, so with no gh and no " +
                                     "CritterStack__GitHubToken the server observes no GitHub. Install the GitHub CLI and sign in, then install again.");
        }

        var steps = installSteps(platform, environment, service, file);
        if (dryRun)
        {
            if (file is not null)
            {
                await output.WriteLineAsync($"would write {file}:");
                await output.WriteLineAsync(contents(service));
            }

            foreach (var (name, arguments, _) in steps) await output.WriteLineAsync($"would run: {name} {string.Join(' ', arguments.Select(quote))}");
            await output.WriteLineAsync($"the server's output would go to {service.Log}");
            return 0;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(service.Log)!);
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, contents(service), ct);
            await output.WriteLineAsync($"wrote {file}");
        }

        // launchd still unloading a service it was just told to drop answers "5: Input/output error" to a bootstrap (critterstack#30, seen
        // on 2026-12-05): wait, bounded, until it says the service is gone.
        if (platform == ServicePlatform.Launchd && environment.Uid is { } uid)
        {
            await runner.RunAsync("launchctl", ["bootout", $"gui/{uid}/{ServiceDefinitions.Label}"], ct);
            if (!await goneAsync(runner, uid, ct))
            {
                await log.WriteLineAsync($"launchd still has {ServiceDefinitions.Label} after {GoneWithin.TotalSeconds:0}s: try again in a moment.");
                return 1;
            }
        }

        foreach (var (name, arguments, required) in steps)
        {
            var run = await runner.RunAsync(name, arguments, ct);
            if (run.ExitCode != 0 && required)
            {
                await log.WriteLineAsync($"{name} {string.Join(' ', arguments)} failed (exit {run.ExitCode}): {run.Output}");
                return 1;
            }
        }

        await output.WriteLineAsync($"critterstack now starts at login and runs on http://localhost:5525; its output goes to {service.Log}");
        await output.WriteLineAsync("A critterstack you started by hand still holds the port: stop it, and the service's own takes over.");
        return 0;
    }

    private static IReadOnlyList<(string File, IReadOnlyList<string> Arguments, bool Required)> installSteps(ServicePlatform platform,
        ServiceEnvironment environment, ServiceDefinition service, string? file) => platform switch
    {
        ServicePlatform.Launchd => [("launchctl", ["bootstrap", $"gui/{environment.Uid}", file!], true)],
        ServicePlatform.Systemd =>
        [
            ("systemctl", ["--user", "daemon-reload"], true),
            ("systemctl", ["--user", "enable", "--now", ServiceDefinitions.UnitName], true)
        ],
        _ =>
        [
            ("schtasks", ServiceDefinitions.WindowsTaskCreate(service), true),
            ("schtasks", ["/Run", "/TN", ServiceDefinitions.TaskName], false)
        ]
    };

    private static async Task<int> uninstallAsync(ServicePlatform platform, ServiceEnvironment environment, IServiceRunner runner, string? file,
        bool dryRun, TextWriter output, TextWriter log, CancellationToken ct)
    {
        IReadOnlyList<(string File, IReadOnlyList<string> Arguments)> steps = platform switch
        {
            ServicePlatform.Launchd => [("launchctl", ["bootout", $"gui/{environment.Uid}/{ServiceDefinitions.Label}"])],
            ServicePlatform.Systemd => [("systemctl", ["--user", "disable", "--now", ServiceDefinitions.UnitName])],
            _ => [("schtasks", ["/End", "/TN", ServiceDefinitions.TaskName]), ("schtasks", ["/Delete", "/TN", ServiceDefinitions.TaskName, "/F"])]
        };

        if (dryRun)
        {
            foreach (var (name, arguments) in steps) await output.WriteLineAsync($"would run: {name} {string.Join(' ', arguments.Select(quote))}");
            if (file is not null) await output.WriteLineAsync($"would delete {file}");
            return 0;
        }

        foreach (var (name, arguments) in steps) await runner.RunAsync(name, arguments, ct);
        if (platform == ServicePlatform.Launchd && environment.Uid is { } uid && !await goneAsync(runner, uid, ct))
        {
            await log.WriteLineAsync($"launchd still has {ServiceDefinitions.Label} after {GoneWithin.TotalSeconds:0}s: run uninstall again in a moment.");
            return 1;
        }

        if (file is not null && File.Exists(file))
        {
            File.Delete(file);
            await output.WriteLineAsync($"deleted {file}");
        }

        if (platform == ServicePlatform.Systemd) await runner.RunAsync("systemctl", ["--user", "daemon-reload"], ct);
        await output.WriteLineAsync("critterstack no longer starts at login. Its data folder and log are left as they are.");
        return 0;
    }

    private static async Task<int> statusAsync(ServicePlatform platform, ServiceEnvironment environment, IServiceRunner runner, string? file,
        TextWriter output, CancellationToken ct)
    {
        var (name, arguments) = platform switch
        {
            ServicePlatform.Launchd => ("launchctl", (IReadOnlyList<string>)["print", $"gui/{environment.Uid}/{ServiceDefinitions.Label}"]),
            ServicePlatform.Systemd => ("systemctl", (IReadOnlyList<string>)["--user", "is-active", ServiceDefinitions.UnitName]),
            _ => ("schtasks", (IReadOnlyList<string>)["/Query", "/TN", ServiceDefinitions.TaskName])
        };

        var installed = file is null || File.Exists(file);
        var run = await runner.RunAsync(name, arguments, ct);
        var loaded = run.ExitCode == 0;
        await output.WriteLineAsync(loaded
            ? $"installed and loaded ({(file is null ? $"task {ServiceDefinitions.TaskName}" : file)})"
            : installed && file is not null ? $"installed ({file}) but not loaded: run `critterstack service install` again" : "not installed");
        await output.WriteLineAsync($"log: {LogFor(environment.DataFolder)}");
        return loaded ? 0 : 3;
    }

    /// <summary>Until <c>launchctl print</c> no longer finds the service, checked every quarter second for at most <see cref="GoneWithin"/>.</summary>
    private static async Task<bool> goneAsync(IServiceRunner runner, string uid, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; waited <= GoneWithin; waited += pollEvery)
        {
            if ((await runner.RunAsync("launchctl", ["print", $"gui/{uid}/{ServiceDefinitions.Label}"], ct)).ExitCode != 0) return true;
            await runner.PauseAsync(pollEvery, ct);
        }

        return false;
    }

    private static string contents(ServiceDefinition service) => service.Platform switch
    {
        ServicePlatform.Launchd => ServiceDefinitions.LaunchdPlist(service),
        ServicePlatform.Systemd => ServiceDefinitions.SystemdUnit(service),
        _ => string.Join(' ', ServiceDefinitions.WindowsTaskCreate(service))
    };

    private static string quote(string text) => text.Contains(' ') ? $"'{text}'" : text;
}
