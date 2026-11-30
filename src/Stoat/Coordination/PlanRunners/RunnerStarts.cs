using Stoat.Coordination.Gates;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;

namespace Stoat.Coordination.PlanRunners;

// Starting a plan runner from the plan page (stoat#245). This reverses "Stoat never launches a runner" (decided 2026-10-14):
// a person's Start on a repository's band runs `stoat run-plan <plan> <checkout> --watch ...` for that repository, on THIS
// machine, detached, with its output in ~/.stoat/runners. Once it registers, the runner wire (stoat#102) takes over exactly as
// for one started in a terminal. Everything here is pure: the settings, the refusals and the command line.

/// <summary>What a Start runs with.</summary>
/// <param name="Source">Where the checkout came from: <c>request</c>, <c>repository</c> (a person's stored setting on this machine),
/// <c>last-runner</c> (the last runner registered for the repository on this machine) or <c>none</c>.</param>
public record RunnerLaunchSettings(string? Checkout, string Launcher, int Parallel, string? AgentArgs, string Source);

/// <summary>What a person may change in the Start dialog. Null keeps what the repository's settings say.</summary>
public record RunnerLaunchOverrides(string? Checkout = null, string? Launcher = null, int? Parallel = null, string? AgentArgs = null);

/// <summary>What the machine says about a Start, read by <see cref="PlanRunnerStarter"/> and decided on here.</summary>
/// <param name="CheckoutExists">The checkout is a directory on this machine.</param>
/// <param name="CheckoutRepository">The <c>owner/name</c> its git remote names, or null when it is not a checkout with a remote.</param>
/// <param name="StopFile">A <c>.stoat-stop</c> sits in the checkout: a runner started there stops on its first poll (gotcha 28).</param>
/// <param name="LiveRunner">A connected runner already works this plan from this checkout on this machine.</param>
/// <param name="Starting">A runner Start launched for this plan and repository is still alive and has not registered yet.</param>
/// <param name="Launchers">The launcher profiles this machine has, built-in and from <c>~/.stoat/launchers.json</c>.</param>
/// <param name="Supported">The machine can start a detached process (macOS or Linux).</param>
/// <param name="Disabled">Why this server starts no runners (<c>Stoat:RunnerStarts</c> false), or null.</param>
public record RunnerStartFacts(
    bool CheckoutExists, string? CheckoutRepository, bool StopFile, PlanRunnerView? LiveRunner, RunnerStartRecord? Starting,
    IReadOnlyDictionary<string, LauncherProfile> Launchers, bool Supported = true, string? Disabled = null);

/// <summary>The command a Start runs (always, so the dialog can show it) and every reason it would be refused.</summary>
/// <param name="Arguments">The executable and its arguments, exactly as the process is started.</param>
/// <param name="Command">The same, quoted for a POSIX shell: what the dialog shows.</param>
public record RunnerStartDecision(IReadOnlyList<string> Arguments, string Command, IReadOnlyList<string> Refusals)
{
    public bool Refused => Refusals.Count > 0;
}

/// <summary>One runner the plan page started (memory only): what ran, where its output goes, and its pid.</summary>
public record RunnerStartRecord(
    Guid LaunchId, string Plan, string Repository, string Checkout, int Pid, string Log, string Command, string By, DateTimeOffset StartedAt);

public static class RunnerStarts
{
    public const int DefaultParallel = 2;

    /// <summary>The settings a Start runs with: the dialog's own word first, then what a person stored for this machine, then the last
    /// runner registered for the repository here, then the defaults. A setting stored for another machine is never read here.</summary>
    public static RunnerLaunchSettings Resolve(RunnerLaunchOverrides overrides, RepositoryRunnerLaunch? stored, PlanRunnerRegistration? lastRunner)
    {
        var (checkout, source) = overrides.Checkout is { Length: > 0 } asked
            ? (asked.Trim(), "request")
            : stored is not null
                ? (stored.Checkout, "repository")
                : lastRunner is not null
                    ? (lastRunner.ProjectDir, "last-runner")
                    : ((string?)null, "none");

        return new RunnerLaunchSettings(
            checkout,
            blank(overrides.Launcher) ?? stored?.Launcher ?? blank(lastRunner?.Launcher) ?? LauncherProfiles.DefaultName,
            overrides.Parallel ?? stored?.Parallel ?? lastRunner?.Parallel ?? DefaultParallel,
            overrides.AgentArgs is not null ? blank(overrides.AgentArgs) : stored is not null ? stored.AgentArgs : blank(lastRunner?.AgentArgs),
            source);
    }

    /// <summary>What is wrong with launch settings on their own, before any machine is asked: the checks a stored setting must pass too.</summary>
    public static List<string> SettingErrors(string? checkout, string? launcher, int parallel, string? agentArgs)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(checkout)) errors.Add("no checkout: name the directory of a checkout of the repository on this machine");
        else if (!Path.IsPathRooted(checkout)) errors.Add($"the checkout '{checkout}' must be an absolute path");
        if (string.IsNullOrWhiteSpace(launcher)) errors.Add("no launcher profile named");
        if (parallel < 1) errors.Add($"parallel must be at least 1, not {parallel}");
        ShellWords.Split(agentArgs, errors);
        return errors;
    }

    /// <summary>
    /// Decide a Start: the command line it runs, and every reason not to run it. Refused when the checkout is missing or is another
    /// repository's, a <c>.stoat-stop</c> would end the runner at once, a runner already works the plan from that checkout, one this page
    /// started is still coming up, or the agents would stop at their first write for want of a permission posture (run-plan refuses that
    /// itself, after the page had already said "started").
    /// </summary>
    public static RunnerStartDecision Decide(string plan, string repository, RunnerLaunchSettings settings, RunnerStartFacts facts,
        IReadOnlyList<string> executable, string stoatUrl)
    {
        var refusals = new List<string>();
        if (facts.Disabled is { } disabled) refusals.Add(disabled);
        if (!facts.Supported) refusals.Add("starting a runner from the plan page needs macOS or Linux: start it in a terminal");

        refusals.AddRange(SettingErrors(settings.Checkout, settings.Launcher, settings.Parallel, settings.AgentArgs));
        if (settings.Checkout is { Length: > 0 } checkout && Path.IsPathRooted(checkout))
        {
            if (!facts.CheckoutExists) refusals.Add($"the checkout {checkout} does not exist on this machine");
            else if (facts.CheckoutRepository is null) refusals.Add($"{checkout} is not a git checkout with a remote naming {repository}");
            else if (!string.Equals(facts.CheckoutRepository, repository, StringComparison.OrdinalIgnoreCase))
                refusals.Add($"{checkout} is a checkout of {facts.CheckoutRepository}, not {repository}");

            if (facts.StopFile)
                refusals.Add($".stoat-stop is present in {checkout}: a runner started there would stop on its first poll. Remove the file, then Start");
        }

        if (facts.LiveRunner is { } live)
            refusals.Add($"runner '{live.RunnerId}' (pid {live.Pid}) already works '{plan}' from {live.ProjectDir}: two runners in one checkout launch into one working tree");

        if (facts.Starting is { } starting)
            refusals.Add($"a runner started from this page at {starting.StartedAt:HH:mm:ss} (pid {starting.Pid}) has not registered yet: its log is {starting.Log}");

        if (!string.IsNullOrWhiteSpace(settings.Launcher))
        {
            if (!facts.Launchers.TryGetValue(settings.Launcher, out var profile))
            {
                refusals.Add($"no launcher profile '{settings.Launcher}'. Known: {string.Join(", ", facts.Launchers.Keys.Order(StringComparer.Ordinal))}");
            }
            else if (profile.Cloud)
            {
                refusals.Add($"'{profile.Name}' is a cloud launcher, never a run's own: name a local one");
            }
            else if (!LauncherProfiles.NamesAPermissionPosture(profile, settings.AgentArgs))
            {
                refusals.Add($"the agent args name no permission posture for the '{profile.Name}' launcher ({string.Join(", ", profile.PostureFlags ?? [])}), "
                             + "so every agent would stop at its first write: run-plan refuses to start that way");
            }
        }

        var arguments = Arguments(executable, plan, settings.Checkout ?? "<checkout>", stoatUrl, settings);
        return new RunnerStartDecision(arguments, Render(arguments), refusals);
    }

    /// <summary>The command line: <c>run-plan &lt;plan&gt; &lt;checkout&gt; --watch --url … --parallel … --launcher …</c>, and the agent args when there are any.</summary>
    public static IReadOnlyList<string> Arguments(IReadOnlyList<string> executable, string plan, string checkout, string stoatUrl, RunnerLaunchSettings settings)
    {
        var arguments = new List<string>(executable)
        {
            "run-plan", plan, checkout, "--watch",
            "--url", stoatUrl,
            "--parallel", settings.Parallel.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--launcher", settings.Launcher
        };
        if (settings.AgentArgs is { Length: > 0 } agentArgs) arguments.AddRange(["--agent-args", agentArgs]);
        return arguments;
    }

    /// <summary>Arguments as a POSIX shell would read them back: bare when safe, else single-quoted.</summary>
    public static string Render(IReadOnlyList<string> arguments) => string.Join(' ', arguments.Select(shellWord));

    /// <summary>Where a started runner's output goes: <c>{folder}/{plan}-{owner}-{name}-{yyyyMMdd-HHmmss}.log</c>.</summary>
    public static string LogPath(string folder, string plan, string repository, DateTimeOffset at)
        => Path.Combine(folder, $"{plan}-{repository.Replace('/', '-')}-{at.UtcDateTime:yyyyMMdd-HHmmss}.log");

    /// <summary>The default folder for started runners' logs: <c>~/.stoat/runners</c>.</summary>
    public static string DefaultLogFolder
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".stoat", "runners");

    /// <summary>
    /// How this process starts another of itself: the apphost it runs as (a packed tool's shim, or <c>bin/…/Stoat</c>), or
    /// <c>dotnet Stoat.dll</c> when it was started through the muxer.
    /// </summary>
    public static IReadOnlyList<string> Executable(string? configured, string? processPath, string? entryAssembly)
    {
        if (configured is { Length: > 0 }) return [configured];
        if (processPath is null) return ["stoat"];

        var name = Path.GetFileNameWithoutExtension(processPath);
        return string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase) && entryAssembly is { Length: > 0 }
            ? [processPath, entryAssembly]
            : [processPath];
    }

    /// <summary>The last <paramref name="count"/> lines of a log, for the band header to show while the runner starts.</summary>
    public static IReadOnlyList<string> Tail(string path, int count = 40)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int window = 64 * 1024;
            if (stream.Length > window) stream.Seek(-window, SeekOrigin.End);
            using var reader = new StreamReader(stream);
            var lines = reader.ReadToEnd().Split('\n').Select(x => x.TrimEnd('\r')).ToList();
            if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines.TakeLast(count).ToList();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string? blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string shellWord(string word)
        => word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || "-_./:=@%+,".Contains(c))
            ? word
            : $"'{word.Replace("'", "'\\''")}'";
}
