using System.Diagnostics;
using System.Net.Http.Json;
using CritterStack.Coordination.Bobcat;
using CritterStack.Hosting;
using CritterStack.Hosting;

namespace CritterStack.Coordination.Gates;

/// <summary>
/// <c>critterstack gate exec [plan/node] [--step id] [--url url] -- command [args...]</c>: run a
/// gate's suite, and tell critterstack it started and how it exited. What makes a gate's done observable
/// when its suite reports to no Bobcat monitor.
/// </summary>
/// <remarks>
/// <para>
/// Handled before the web host is built, from <c>Program.cs</c>: this wraps every test command an
/// agent runs, and building a host that binds two ports and runs a daemon to post two requests
/// would cost seconds a wrapper must not.
/// </para>
/// <para>
/// ⚠️ <b>critterstack never fails the command.</b> The command's exit code is this one's, whatever critterstack
/// said or whether it answered at all — the invariant Bobcat keeps for its monitor. A refusal (a
/// typo in the node, a node that is not a gate) is said loudly on standard error,
/// because evidence silently lost is the expensive failure: a gate that never goes done.
/// </para>
/// <para>
/// It says what it recorded, one line on standard error at each end: an agent that cannot
/// tell whether its evidence counted asks a person, or worse, assumes. The command's output is passed
/// through as it arrives and its last lines kept (<see cref="GateOutput"/>), so a failure's finish says
/// why it failed.
/// </para>
/// <para>
/// The target defaults to <c>BOBCAT_RUN_TAG</c>, so a session that set it to <c>{plan}/{node}</c> lands a plain
/// <c>critterstack gate exec -- dotnet test …</c> on its own gate.
/// </para>
/// </remarks>
public static class GateExec
{
    public const string UrlVariable = "CRITTERSTACK_URL";

    /// <summary>The exit code of a command killed at its timeout: <c>timeout(1)</c>'s, so a script reads it the same way.</summary>
    public const int TimeoutExitCode = 124;

    /// <param name="Cwd">Where the command runs, relative to the working directory; null for the working directory itself.</param>
    /// <param name="Env">Environment the command gets on top of this process's. critterstack's own <c>BOBCAT_RUN_TAG</c>
    /// is stamped after it, so nothing here can move the run to another gate.</param>
    /// <param name="Timeout">How long the command may run before it is killed and recorded as timed out.</param>
    /// <param name="NoWait">Start at once even while another node holds a machine resource this one uses; the run still takes it.</param>
    /// <param name="WaitPoll">How often a waiting start asks again; null for <see cref="WaitEvery"/>.</param>
    /// <param name="Session">The session running it (<c>CLAUDE_CODE_SESSION_ID</c>), and <paramref name="MachineLock"/> the machine lock
    /// acquisition it runs under (<c>CRITTERSTACK_MACHINE_LOCK</c>): the machine lock's holder is never held up by its own heavy gate.</param>
    public record Options(string Plan, string NodeId, string? Step, string Url, IReadOnlyList<string> Command,
        string? Cwd = null, IReadOnlyDictionary<string, string>? Env = null, TimeSpan? Timeout = null, bool NoWait = false, TimeSpan? WaitPoll = null,
        string? Session = null, Guid? MachineLock = null);

    /// <summary>The session a command runs in, as Claude Code sets it for every command it runs.</summary>
    public const string SessionVariable = "CLAUDE_CODE_SESSION_ID";

    /// <summary>Who is running a gate, for the machine lock: the session and the lock acquisition it runs under, from the environment.</summary>
    public static (string? Session, Guid? MachineLock) Holding(Func<string, string?> environment)
        => (environment(SessionVariable) is { Length: > 0 } session ? session : null,
            Guid.TryParse(environment(LockCommand.LockVariable), out var id) ? id : null);

    public static bool Matches(string[] args) => args.Length >= 2 && args[0] == "gate" && args[1] == "exec";

    /// <summary>How often a start waiting on a machine resource asks again.</summary>
    public static readonly TimeSpan WaitEvery = TimeSpan.FromSeconds(15);

    /// <summary>How often a waiting start says again who it is waiting for.</summary>
    public static readonly TimeSpan SayWaitingEvery = TimeSpan.FromMinutes(5);

    public const string Usage =
        "usage: critterstack gate exec [<plan>/<node>] [--step <id>] [--cwd <dir>] [--env NAME=VALUE]... [--timeout <duration>] [--no-wait] [--url <critterstack url>] -- <command> [args...]";

    /// <summary>The options, or null with the reasons in <paramref name="errors"/>.</summary>
    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        var separator = args.ToList().IndexOf("--");
        if (separator < 0 || separator == args.Count - 1)
        {
            errors.Add("no command: put it after `--`");
            return null;
        }

        string? target = null, step = null, url = null, cwd = null;
        TimeSpan? timeout = null;
        var noWait = false;
        var env = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = 2; i < separator; i++)
        {
            switch (args[i])
            {
                case "--step" when i + 1 < separator: step = args[++i]; break;
                case "--url" when i + 1 < separator: url = args[++i]; break;
                case "--cwd" when i + 1 < separator: cwd = args[++i]; break;
                case "--no-wait": noWait = true; break;
                case "--env" when i + 1 < separator:
                    var assignment = args[++i];
                    var equals = assignment.IndexOf('=');
                    // An env naming BOBCAT_RUN_TAG is taken and then overridden by the tag critterstack stamps, said in one line when the
                    // command runs: a nested runner (a Nuke target) that sets its own used to make this exit 2.
                    if (equals <= 0) errors.Add($"env '{assignment}' is not NAME=VALUE");
                    else env[assignment[..equals]] = assignment[(equals + 1)..];
                    break;
                case "--timeout" when i + 1 < separator:
                    var limit = args[++i];
                    if (Durations.Parse(limit) is { } parsed && parsed > TimeSpan.Zero) timeout = parsed;
                    else errors.Add($"timeout '{limit}' is not a duration ({Durations.Shape})");
                    break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"unknown or incomplete option '{flag}'"); break;
                case var positional when target is null: target = positional; break;
                case var extra: errors.Add($"unexpected argument '{extra}'"); break;
            }
        }

        target ??= environment(RunTag.Variable);
        if (string.IsNullOrWhiteSpace(target))
        {
            errors.Add($"no gate: name it as <plan>/<node>, or run under {RunTag.Variable}");
            return null;
        }

        var slash = target.IndexOf('/');
        if (slash <= 0 || slash == target.Length - 1 || target.IndexOf('/', slash + 1) >= 0)
        {
            errors.Add($"'{target}' is not <plan>/<node>");
            return null;
        }

        if (errors.Count > 0) return null;

        var (session, machineLock) = Holding(environment);
        return new Options(target[..slash], target[(slash + 1)..], step,
            url ?? ProductSettings.Variable(environment, UrlVariable) ?? CritterStackHostUrls.Coordination, args.Skip(separator + 1).ToList(),
            string.IsNullOrWhiteSpace(cwd) ? null : cwd, env.Count > 0 ? env : null, timeout, noWait, Session: session, MachineLock: machineLock);
    }

    /// <summary>
    /// A declared step's <c>cwd</c>, <c>env</c> and <c>timeout</c> as the options <see cref="Parse"/> reads them back
    ///: what goes between <c>--step id</c> and <c>--</c>, so the command line
    /// and the plan agree. Empty when the step declares none. Shell-quoted where a value needs it.
    /// </summary>
    public static string Flags(string? cwd, IReadOnlyDictionary<string, string>? env, TimeSpan? timeout)
    {
        var parts = new List<string>();
        if (cwd is { Length: > 0 }) parts.Add($"--cwd {quote(cwd)}");
        foreach (var (name, value) in (env ?? new Dictionary<string, string>()).OrderBy(x => x.Key, StringComparer.Ordinal))
            parts.Add($"--env {quote($"{name}={value}")}");
        if (timeout is { } limit) parts.Add($"--timeout {Durations.Format(limit)}");
        return parts.Count == 0 ? "" : " " + string.Join(' ', parts);
    }

    private static string quote(string value)
        => value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || "_-./:=@%+,".Contains(c))
            ? value
            : "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>The entry point <c>Program.cs</c> calls.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, errors);
        if (options is null)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"critterstack gate exec: {error}");
            System.Console.Error.WriteLine(Usage);
            return 2;
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(5) };
        return await RunAsync(options, http, Directory.GetCurrentDirectory(), System.Console.Error);
    }

    /// <summary>Run the command and report it. Separate from the entry point so a test can hand it a
    /// client for an in-process host.</summary>
    /// <param name="log">Where critterstack's own lines go, and the command's standard error: standard error.</param>
    /// <param name="output">Where the command's standard output goes: standard output, unless a test says otherwise.</param>
    public static async Task<int> RunAsync(Options options, HttpClient http, string workingDirectory, TextWriter log, TextWriter? output = null)
    {
        output ??= System.Console.Out;
        var runId = Guid.NewGuid();
        var gate = $"{options.Plan}/{options.NodeId}";
        var what = options.Step is { } named ? $"step {named}" : "a run";
        var route = $"api/plans/{Uri.EscapeDataString(options.Plan)}/nodes/{Uri.EscapeDataString(options.NodeId)}/gate-runs";
        var (commit, dirty) = gitState(workingDirectory);

        string? reserved = null;
        bool reporting;
        var said = DateTimeOffset.MinValue;
        var waited = Stopwatch.StartNew();
        while (true)
        {
            // A machine resource the node uses is the run's to take: while another node holds it, critterstack records nothing and says who
            // holds it, and this waits rather than piling a second heavy suite onto the box. It never fails the command: --no-wait runs it now.
            string? waitFor = null;
            reporting = await postAsync(http, route,
                new GateRunStartRequest(runId, options.Step, string.Join(' ', options.Command), commit, dirty, Environment.MachineName,
                    Environment.ProcessId, ProcessStartedAt(), Wait: !options.NoWait, options.Session, options.MachineLock),
                gate, log, body => (reserved, waitFor) = (Reserved(body), WaitFor(body)));
            if (!reporting || waitFor is null) break;

            if (DateTimeOffset.UtcNow - said >= SayWaitingEvery)
            {
                said = DateTimeOffset.UtcNow;
                await log.WriteLineAsync($"critterstack: {what} for {gate} has not started: {waitFor} — it starts when there is room "
                                         + $"(waited {GateOutput.Duration(waited.Elapsed)}; --no-wait runs it now)");
            }

            await Task.Delay(options.WaitPoll ?? WaitEvery);
        }

        // Running, never a result: a worker read "recorded step CommitGate" at the start as a pass and finished on a gate with no result.
        if (reporting)
            await log.WriteLineAsync($"critterstack: {what} for {gate} is running (run {runId.ToString("N")[..8]}) — it has no result until this prints its exit code");
        // Said, never enforced: the command runs whatever critterstack thinks of it.
        if (reserved is not null) await log.WriteLineAsync($"critterstack: {reserved} — this run goes ahead, and that node waits for it to finish");

        var printed = new GateOutput();
        var clock = Stopwatch.StartNew();
        int exitCode;
        var timedOut = false;

        // What this wrapper itself has to say about the failure goes to the tail as well as the log,
        // so the gate's detail says why — a tail is description, never evidence, exactly as the command's own.
        async Task sayAsync(string line)
        {
            await log.WriteLineAsync(line);
            printed.Append(1, line + "\n");
        }

        // A step's cwd is relative to the repository root; the commit is the root's either way.
        var directory = options.Cwd is { } cwd ? Path.GetFullPath(Path.Combine(workingDirectory, cwd)) : workingDirectory;

        if (!Directory.Exists(directory))
        {
            await sayAsync($"critterstack gate exec: cwd '{options.Cwd}' is not a directory under {workingDirectory}");
            exitCode = 127;
        }
        else
        {
            try
            {
                // A command written the shell's way, `NAME=VALUE command args` (a step's `run:` as `critterstack gate run` hands it
                // over), sets those variables for the command: the recorded command keeps them, word for word.
                var (assigned, command) = LeadingAssignments(options.Command);
                if (command.Count == 0) throw new InvalidOperationException("the command is only variable assignments");

                var start = new ProcessStartInfo(command[0])
                {
                    WorkingDirectory = directory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (var argument in command.Skip(1)) start.ArgumentList.Add(argument);

                // The step's own environment first, so what critterstack stamps below is never overridden by it.
                foreach (var (name, value) in options.Env ?? new Dictionary<string, string>()) start.Environment[name] = value;
                foreach (var (name, value) in assigned) start.Environment[name] = value;

                // A suite that reports to Bobcat lands under the step's own tag: that run carries
                // which tests ran, so it outranks this exit code for the step it ran.
                var tag = options.Step is { } step
                    ? RunTag.ForStep(options.Plan, options.NodeId, step)
                    : RunTag.For(options.Plan, options.NodeId);

                // The step's own BOBCAT_RUN_TAG (an --env, or `BOBCAT_RUN_TAG=… command`) loses to critterstack's, which is how the
                // gate finds the run; the step still runs, and the replacement is said once.
                var inner = assigned.LastOrDefault(x => isRunTag(x.Key)).Value
                            ?? options.Env?.FirstOrDefault(x => isRunTag(x.Key)).Value;
                foreach (var name in start.Environment.Keys.Where(isRunTag).ToList()) start.Environment.Remove(name);
                if (inner is not null && inner != tag)
                    await log.WriteLineAsync($"critterstack gate exec: {what} set {RunTag.Variable}={inner}; replaced with {tag}, the tag critterstack stamps");
                start.Environment[RunTag.Variable] = tag;

                // BOBCAT_MONITOR_URL is left as the command inherited it: a Bobcat publisher sends to 5525 by default, which
                // is critterstack's own address (critterstack#5), so the run reaches this server with nothing added.

                using var process = Process.Start(start) ?? throw new InvalidOperationException("the process did not start");
                // The redirected streams are this method's to dispose (see IntegrationBranch.git).
                using var stdout = process.StandardOutput;
                using var stderr = process.StandardError;
                var pumps = Task.WhenAll(pumpAsync(stdout, output, printed, 0), pumpAsync(stderr, log, printed, 1));

                // Past its timeout the command is killed, tree and all: a hung suite must not hold the gate
                // "running" for the 6h stale rule to end, and the finish says the limit, not a bare exit code.
                using var deadline = new CancellationTokenSource();
                if (options.Timeout is { } limit) deadline.CancelAfter(limit);
                try
                {
                    await process.WaitForExitAsync(deadline.Token);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested)
                {
                    if (!process.HasExited)
                    {
                        timedOut = true;
                        await log.WriteLineAsync($"critterstack gate exec: {what} for {gate} exceeded its {Durations.Format(options.Timeout!.Value)} timeout — killed");
                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                        }

                        await process.WaitForExitAsync(CancellationToken.None);
                    }
                }

                await pumps;
                exitCode = timedOut ? TimeoutExitCode : process.ExitCode;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                await sayAsync($"critterstack gate exec: could not start '{options.Command[0]}': {e.Message}");
                exitCode = 127;
            }
        }

        var took = clock.Elapsed;
        var outcome = (timedOut ? $"timed out (limit {Durations.Format(options.Timeout!.Value)})" : exitCode == 0 ? "passed" : $"failed (exit {exitCode})")
                      + $" after {GateOutput.Duration(took)}";

        // Only a run critterstack recorded can be finished; a refused start has already been said.
        if (reporting
            && await postAsync(http, $"{route}/{runId}/finish",
                new GateRunFinishRequest(exitCode, took.TotalSeconds, printed.Tail(), timedOut ? options.Timeout!.Value.TotalSeconds : null), gate, log))
        {
            await log.WriteLineAsync($"critterstack: {what} for {gate} finished: {outcome}, exit code {exitCode} — recorded");
        }
        else
        {
            await log.WriteLineAsync($"critterstack: {what} for {gate} {outcome} — NOT recorded, see above");
        }

        return exitCode;
    }

    private static bool isRunTag(string name) => string.Equals(name, RunTag.Variable, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The <c>NAME=VALUE</c> words a shell would read as assignments ahead of the command, and the command
    /// after them. A word is an assignment when what precedes its first <c>=</c> is a shell name: a letter or underscore,
    /// then letters, digits and underscores. The first word that is not one starts the command.
    /// </summary>
    public static (IReadOnlyList<KeyValuePair<string, string>> Assigned, IReadOnlyList<string> Command) LeadingAssignments(IReadOnlyList<string> words)
    {
        var assigned = new List<KeyValuePair<string, string>>();
        var i = 0;
        for (; i < words.Count; i++)
        {
            var equals = words[i].IndexOf('=');
            if (equals <= 0 || !isShellName(words[i].AsSpan(0, equals))) break;
            assigned.Add(new(words[i][..equals], words[i][(equals + 1)..]));
        }

        return (assigned, words.Skip(i).ToList());
    }

    private static bool isShellName(ReadOnlySpan<char> name)
    {
        if (!(char.IsAsciiLetter(name[0]) || name[0] == '_')) return false;
        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
        }

        return true;
    }

    /// <summary>Pass a stream through as it arrives (a prompt or a progress line has no newline to wait
    /// for) and keep what it said for the tail.</summary>
    private static async Task pumpAsync(StreamReader from, TextWriter to, GateOutput printed, int stream)
    {
        var buffer = new char[4096];
        int read;
        while ((read = await from.ReadAsync(buffer)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, read));
            await to.FlushAsync();
            printed.Append(stream, buffer.AsSpan(0, read));
        }
    }

    /// <summary>When this process started, so critterstack can tell it from a later one that reused the pid.</summary>
    internal static DateTimeOffset? ProcessStartedAt()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            return new DateTimeOffset(self.StartTime.ToUniversalTime(), TimeSpan.Zero);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> postAsync(HttpClient http, string route, object body, string gate, TextWriter log, Action<string>? answered = null)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(route, body);
            if (response.IsSuccessStatusCode)
            {
                answered?.Invoke(await response.Content.ReadAsStringAsync());
                return true;
            }

            var said = Refusals.ReasonIn(await response.Content.ReadAsStringAsync());
            await log.WriteLineAsync(
                $"critterstack gate exec: critterstack refused the evidence for {gate} ({(int)response.StatusCode}): {said} — the command's result stands, but this gate will not see it");
            return false;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            await log.WriteLineAsync(
                $"critterstack gate exec: could not reach critterstack at {http.BaseAddress} ({e.Message}) — the command's result stands, but {gate} will not see it");
            return false;
        }
    }

    /// <summary>The reservation a start's answer names, or null: an answer that is not JSON, or a critterstack that predates it, names none.</summary>
    public static string? Reserved(string answer) => textOf(answer, "reserved");

    /// <summary>What a start that asked to wait is waiting for, or null: it was recorded, or the critterstack predates it.</summary>
    public static string? WaitFor(string answer) => textOf(answer, "wait");

    private static string? textOf(string answer, string property)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(answer);
            return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                   && json.RootElement.TryGetProperty(property, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The commit the run is of, and whether the tree carries changes no commit does. Null
    /// and false outside a git checkout: the run still counts as a run.</summary>
    private static (string? Commit, bool Dirty) gitState(string workingDirectory)
    {
        var commit = git(workingDirectory, "rev-parse HEAD");
        return (commit, commit is not null && git(workingDirectory, "status --porcelain") is { Length: > 0 });
    }

    private static string? git(string workingDirectory, string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            if (process is null) return null;
            // The redirected streams are the caller's to dispose (see IntegrationBranch.git).
            using var stdout = process.StandardOutput;
            using var stderr = process.StandardError;
            var output = stdout.ReadToEnd().Trim();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
