using System.Diagnostics;

namespace Stoat.Coordination.PlanRunners;

/// <summary>A started runner's pid, or why it did not start.</summary>
public record RunnerProcess(int? Pid, string? Error);

/// <summary>Starts a plan runner's process (stoat#245). A seam so no test ever starts a real <c>stoat run-plan</c>.</summary>
public interface IRunnerProcessLauncher
{
    RunnerProcess Launch(IReadOnlyList<string> arguments, string workingDirectory, string logPath);
}

/// <summary>
/// Starts the runner detached from this server, through <c>/bin/sh</c>: in a session of its own where <c>setsid</c> exists (Linux), else
/// in a process group of its own (<c>set -m</c>, macOS), under <c>nohup</c>, with both streams in the log and nothing on stdin. So the
/// runner outlives the request, a Ctrl-C to the terminal running Stoat never reaches it, and stopping Stoat leaves it running, as a
/// runner started in a terminal would be. The shell prints the runner's pid and exits; the runner is then launchd's or init's child.
/// </summary>
public sealed class DetachedRunnerProcessLauncher : IRunnerProcessLauncher
{
    // The arguments ride "$@", never the script's text, so nothing in a path or an agent arg is ever read by the shell.
    public const string Script = """
                                 log="$1"; shift
                                 if command -v setsid >/dev/null 2>&1; then
                                   setsid nohup "$@" > "$log" 2>&1 < /dev/null &
                                 else
                                   set -m
                                   nohup "$@" > "$log" 2>&1 < /dev/null &
                                 fi
                                 echo $!
                                 """;

    public RunnerProcess Launch(IReadOnlyList<string> arguments, string workingDirectory, string logPath)
    {
        if (OperatingSystem.IsWindows()) return new RunnerProcess(null, "starting a runner from the plan page needs macOS or Linux");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

            var start = new ProcessStartInfo("/bin/sh")
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var argument in (string[])["-c", Script, "stoat-runner", logPath, .. arguments]) start.ArgumentList.Add(argument);

            // The runner's agents are its own sessions, never this server's (the same as every launch run-plan makes).
            start.Environment.Remove("CLAUDE_CODE_SESSION_ID");

            using var shell = Process.Start(start);
            if (shell is null) return new RunnerProcess(null, "/bin/sh did not start");

            var output = shell.StandardOutput.ReadToEnd();
            var error = shell.StandardError.ReadToEnd();
            if (!shell.WaitForExit(10_000)) return new RunnerProcess(null, "/bin/sh did not return the runner's pid within 10 seconds");

            return int.TryParse(output.Trim(), out var pid) && pid > 0
                ? new RunnerProcess(pid, null)
                : new RunnerProcess(null, $"the runner did not start: {(error.Trim() is { Length: > 0 } e ? e : $"exit code {shell.ExitCode}")}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new RunnerProcess(null, $"the runner did not start: {e.Message}");
        }
    }
}

/// <summary>The runners the plan page started, in memory: what ran, its log and its pid, until the runner wire takes over.</summary>
public sealed class RunnerStartLog
{
    private readonly object _gate = new();
    private readonly List<RunnerStartRecord> _starts = [];
    private readonly HashSet<Guid> _registered = [];

    /// <summary>Once a started runner has registered it stays registered here, though the registry retires it later.</summary>
    public bool Registered(Guid launchId, bool now)
    {
        lock (_gate)
        {
            if (now) _registered.Add(launchId);
            return _registered.Contains(launchId);
        }
    }

    public void Record(RunnerStartRecord start)
    {
        lock (_gate)
        {
            _starts.Add(start);
            if (_starts.Count > 100) _starts.RemoveAt(0);
        }
    }

    /// <summary>The newest start for a plan and repository, or null.</summary>
    public RunnerStartRecord? Latest(string plan, string repository)
    {
        lock (_gate)
        {
            return _starts.LastOrDefault(x => x.Plan == plan && string.Equals(x.Repository, repository, StringComparison.OrdinalIgnoreCase));
        }
    }
}
