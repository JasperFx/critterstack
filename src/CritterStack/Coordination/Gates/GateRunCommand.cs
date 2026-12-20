using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Bobcat.Ui.Repositories;
using CritterStack.Coordination.Bobcat;
using CritterStack.Hosting;
using CritterStack.Hosting;

namespace CritterStack.Coordination.Gates;

/// <summary>
/// <c>critterstack gate run &lt;plan&gt;/&lt;node&gt; [--parallel N] [--step id]... [--url url]</c>: run every
/// declared step of a test-run gate, each exactly as <c>critterstack gate exec --step</c> runs it, at most N at once. On an issue or pr node
/// the steps are its repository's commit gates, or the gates <c>--step</c> names.
/// </summary>
/// <remarks>
/// <para>
/// The steps come from critterstack, not from the caller: the gate's <c>steps:</c> as the plan declares them, with their
/// <c>run</c>, <c>cwd</c>, <c>env</c> and <c>timeout</c>. Each goes through <see cref="GateExec.RunAsync(GateExec.Options, HttpClient, string, TextWriter, TextWriter?)"/>,
/// the same code path the agent's own <c>gate exec</c> line takes, so its start and finish land on the gate's stream
/// as they happen and the board sees the steps move while the rest are still running. Nothing waits for the
/// whole gate before it reports.
/// </para>
/// <para>
/// Steps start in declaration order, at most <c>--parallel</c> at once (default 1: one after another, what an agent
/// running the lines by hand does). Every selected step runs, whatever an earlier one did: the gate's verdict needs
/// each step's own evidence. The exit code is the worst of theirs.
/// </para>
/// <para>
/// A step's <c>cwd</c> is relative to the root of the checkout this runs in. A gate naming its <c>repo:</c> runs only
/// from a checkout of that repository, and is refused otherwise (<see cref="NotThisCheckout"/>).
/// </para>
/// </remarks>
public static class GateRunCommand
{
    /// <param name="Steps">The steps to run, by id; empty for every declared step.</param>
    /// <param name="NoWait">Start each step at once even while another node holds a machine resource this one uses.</param>
    /// <param name="Session">The session running it and <paramref name="MachineLock"/> the machine lock acquisition it runs under
    /// (<see cref="GateExec.Holding"/>), handed to every step.</param>
    public record Options(string Plan, string NodeId, int Parallel, IReadOnlyList<string> Steps, string Url, bool NoWait = false,
        string? Session = null, Guid? MachineLock = null);

    /// <summary>How one step ended. <see cref="ExitCode"/> is null for a step that ran nothing.</summary>
    public record StepOutcome(string Step, string Verdict, int? ExitCode, TimeSpan Duration);

    public const string Usage = "usage: critterstack gate run [<plan>/<node>] [--parallel <n>] [--step <id>]... [--no-wait] [--url <critterstack url>]";

    public static bool Matches(string[] args) => args.Length >= 2 && args[0] == "gate" && args[1] == "run";

    /// <summary>Why a gate naming another repository is not this checkout's to run.</summary>
    public static string NotThisCheckout(string? repository, string? checkout)
        => $"in {repository ?? "no repository"}, not this checkout ({checkout ?? "no remote"}) — run it from a checkout of that repository";

    /// <summary>The options, or null with the reasons in <paramref name="errors"/>.</summary>
    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        string? target = null, url = null;
        var parallel = 1;
        var noWait = false;
        var steps = new List<string>();
        for (var i = 2; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--parallel" when i + 1 < args.Count:
                    var count = args[++i];
                    if (int.TryParse(count, out var n) && n > 0) parallel = n;
                    else errors.Add($"parallel '{count}' is not a whole number above zero");
                    break;
                case "--step" when i + 1 < args.Count: steps.Add(args[++i]); break;
                case "--url" when i + 1 < args.Count: url = args[++i]; break;
                case "--no-wait": noWait = true; break;
                case "--":
                    errors.Add("gate run takes no command: it runs the gate's declared steps (use `critterstack gate exec` for a command of your own)");
                    i = args.Count;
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

        var parts = target.Split('/');
        if (parts.Length != 2 || parts.Any(string.IsNullOrEmpty))
        {
            errors.Add($"'{target}' is not <plan>/<node>");
            return null;
        }

        if (errors.Count > 0) return null;

        var (session, machineLock) = GateExec.Holding(environment);
        return new Options(parts[0], parts[1], parallel, steps.Distinct(StringComparer.Ordinal).ToList(),
            url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination, noWait, session, machineLock);
    }

    /// <summary>The entry point <c>Program.cs</c> calls.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, errors);
        if (options is null)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"critterstack gate run: {error}");
            System.Console.Error.WriteLine(Usage);
            return 2;
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(5) };
        return await RunAsync(options, http, Directory.GetCurrentDirectory(), System.Console.Error);
    }

    /// <summary>Read the gate's steps, run them, say how each went. Separate from the entry point so a test can hand it a
    /// client for an in-process host and a directory of its own.</summary>
    /// <param name="directory">Where this runs: the steps run from the root of the checkout it is in (itself, outside one).</param>
    public static async Task<int> RunAsync(Options options, HttpClient http, string directory, TextWriter log, TextWriter? output = null)
    {
        output ??= System.Console.Out;
        var gate = $"{options.Plan}/{options.NodeId}";

        var (node, refusal, primaryOnly) = await loadGateAsync(http, options);
        if (node is null)
        {
            await log.WriteLineAsync($"critterstack gate run: {refusal}");
            return 2;
        }

        var root = GitRemotes.FindRoot(directory) ?? directory;
        if (primaryOnly.FirstOrDefault(options.Steps.Contains) is { } primary && IsWorktree(root))
        {
            await log.WriteLineAsync($"critterstack gate run: {primary} runs only from the repository's primary checkout, and {root} is a worktree");
            return 2;
        }

        if (node.Repo is { } repository)
        {
            var checkout = GitRemotes.SlugForRoot(root);
            if (!string.Equals(repository, checkout, StringComparison.OrdinalIgnoreCase))
            {
                await log.WriteLineAsync($"critterstack gate run: {gate} is {NotThisCheckout(repository, checkout)}");
                return 2;
            }
        }

        var unknown = options.Steps.Where(x => node.Steps.All(step => step.Id != x)).ToList();
        if (unknown.Count > 0)
        {
            await log.WriteLineAsync(
                $"critterstack gate run: {gate} declares no step {string.Join(", ", unknown.Select(x => $"'{x}'"))} (it declares {string.Join(", ", node.Steps.Select(x => x.Id))})");
            return 2;
        }

        var selected = node.Steps.Where(x => options.Steps.Count == 0 || options.Steps.Contains(x.Id)).ToList();
        await log.WriteLineAsync(
            $"critterstack: running {selected.Count} step{(selected.Count == 1 ? "" : "s")} of {gate}{(options.Parallel > 1 ? $", up to {options.Parallel} at once" : "")}: {string.Join(", ", selected.Select(x => x.Id))}");

        // With steps side by side their output would interleave mid-line; each line says whose it is. One at a time,
        // the output is the command's own, as `gate exec` prints it.
        var shared = new object();
        var outcomes = new StepOutcome[selected.Count];
        using var slots = new SemaphoreSlim(options.Parallel);
        var running = new List<Task>();

        for (var i = 0; i < selected.Count; i++)
        {
            // Acquired here, in declaration order, so the steps start in the order the plan states them.
            await slots.WaitAsync();
            var index = i;
            running.Add(Task.Run(async () =>
            {
                try
                {
                    outcomes[index] = await runStepAsync(options, selected[index], http, root, log, output, options.Parallel > 1, shared);
                }
                catch (Exception e)
                {
                    // gate exec answers for its own failures; anything past it still ends in the summary, never a lost step.
                    lock (shared) log.WriteLine($"critterstack gate run: step {selected[index].Id} could not be run: {e.Message}");
                    outcomes[index] = new StepOutcome(selected[index].Id, "errored", 1, TimeSpan.Zero);
                }
                finally
                {
                    slots.Release();
                }
            }));
        }

        await Task.WhenAll(running);

        await log.WriteLineAsync(Summary(gate, outcomes));
        return WorstExitCode(outcomes);
    }

    private static async Task<StepOutcome> runStepAsync(Options options, GateStep step, HttpClient http, string root, TextWriter log,
        TextWriter output, bool prefix, object shared)
    {
        if (string.IsNullOrWhiteSpace(step.Run))
        {
            lock (shared) log.WriteLine($"critterstack gate run: step {step.Id} declares no run: command, so there is nothing to run — run it by hand with `critterstack gate exec --step {step.Id} -- …`");
            return new StepOutcome(step.Id, "not run (no run: command)", null, TimeSpan.Zero);
        }

        var errors = new List<string>();
        var command = ShellWords.Split(step.Run, errors);
        if (errors.Count > 0 || command.Count == 0)
        {
            lock (shared) log.WriteLine($"critterstack gate run: step {step.Id}'s run: is not a command a shell could split ({string.Join("; ", errors)})");
            return new StepOutcome(step.Id, "not run (unreadable run:)", 2, TimeSpan.Zero);
        }

        var stepLog = prefix ? new PrefixedWriter(log, step.Id, shared) : (TextWriter)new LockedWriter(log, shared);
        var stepOutput = prefix ? new PrefixedWriter(output, step.Id, shared) : (TextWriter)new LockedWriter(output, shared);

        var clock = Stopwatch.StartNew();
        var exit = await GateExec.RunAsync(
            new GateExec.Options(options.Plan, options.NodeId, step.Id, options.Url, command, step.Cwd, step.Env, step.Timeout, options.NoWait,
                Session: options.Session, MachineLock: options.MachineLock),
            http, root, stepLog, stepOutput);
        (stepLog as PrefixedWriter)?.Finish();
        (stepOutput as PrefixedWriter)?.Finish();

        var verdict = exit == 0 ? "passed"
            : exit == GateExec.TimeoutExitCode && step.Timeout is { } limit ? $"timed out (limit {Durations.Format(limit)})"
            : $"failed (exit {exit})";
        return new StepOutcome(step.Id, verdict, exit, clock.Elapsed);
    }

    /// <summary>The worst exit code of the steps: 0 only when every step that ran passed.</summary>
    public static int WorstExitCode(IEnumerable<StepOutcome> outcomes)
        => outcomes.Select(x => x.ExitCode ?? 0).DefaultIfEmpty(0).MaxBy(x => x == 0 ? int.MinValue : Math.Abs(x));

    /// <summary>The closing table: a line per step, its verdict and how long it took.</summary>
    public static string Summary(string gate, IReadOnlyList<StepOutcome> outcomes)
    {
        var width = outcomes.Select(x => x.Step.Length).DefaultIfEmpty(4).Max();
        var verdictWidth = outcomes.Select(x => x.Verdict.Length).DefaultIfEmpty(7).Max();
        var lines = new List<string> { $"critterstack: gate run {gate}" };
        lines.AddRange(outcomes.Select(x => $"  {x.Step.PadRight(width)}  {x.Verdict.PadRight(verdictWidth)}  {GateOutput.Duration(x.Duration)}"));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>A worktree's <c>.git</c> is a file naming the real one.</summary>
    public static bool IsWorktree(string root) => File.Exists(Path.Combine(root, ".git"));

    /// <summary>The node's repository gates, from its status: what <see cref="LocalGates"/> stamped, so the commands are the declared ones.</summary>
    private static async Task<IReadOnlyList<LocalGateView>?> localGatesAsync(HttpClient http, Options options)
    {
        using var response = await http.GetAsync($"api/plans/{Uri.EscapeDataString(options.Plan)}/status");
        if (!response.IsSuccessStatusCode) return null;

        using var status = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return status.RootElement.GetProperty("nodes").EnumerateArray()
            .FirstOrDefault(x => x.GetProperty("id").GetString() == options.NodeId) is { ValueKind: JsonValueKind.Object } node
            && node.TryGetProperty("localGates", out var gates) && gates.ValueKind == JsonValueKind.Array
                ? gates.Deserialize<List<LocalGateView>>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                : null;
    }

    /// <summary>The gate's node as the plan declares it, read from the plan's export (the schema-1 document, so every
    /// step field is exactly what an import would read), or why not. An issue or pr node comes back with its repository's gates as its steps.</summary>
    private static async Task<(PlanNode? Node, string? Refusal, IReadOnlyList<string> PrimaryOnly)> loadGateAsync(HttpClient http, Options options)
    {
        var (node, refusal) = await loadNodeAsync(http, options);
        if (node is null || !LocalGates.Applies(node.Kind)) return (node, refusal, []);

        var gate = $"{options.Plan}/{options.NodeId}";
        IReadOnlyList<LocalGateView>? gates;
        try
        {
            gates = await localGatesAsync(http, options);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (null, $"could not read {gate}'s repository gates ({e.Message})", []);
        }

        if (gates is not { Count: > 0 }) return (null, $"{gate} is a {PlanWire.ToWire(node.Kind)} node, and its repository declares no gate with a role", []);

        // Left to itself this runs what a worker owes: a gate only the primary checkout can run is named with --step.
        var chosen = gates.Where(x => options.Steps.Count > 0 ? options.Steps.Contains(x.Name) : x is { Role: RepositoryGateRoles.Commit, Primary: false }).ToList();
        if (options.Steps.Count == 0 && chosen.Count == 0) return (null, $"{gate}'s repository declares no commit gate a worktree can run", []);

        var steps = (options.Steps.Count > 0 ? gates : chosen).Select(x => new GateStep(x.Name, null, x.Command, Timeout: x.Timeout)).ToList();
        return (new PlanNode { Id = node.Id, Kind = node.Kind, Title = node.Title, DependsOn = node.DependsOn, Repo = node.Repo, Steps = steps }, null,
            gates.Where(x => x.Primary).Select(x => x.Name).ToList());
    }

    private static async Task<(PlanNode? Node, string? Refusal)> loadNodeAsync(HttpClient http, Options options)
    {
        var gate = $"{options.Plan}/{options.NodeId}";
        HttpResponseMessage response;
        try
        {
            // Headers first: the default buffers the body inside this call, which made a response that broke off
            // read as an unreachable server.
            response = await http.GetAsync($"api/plans/{Uri.EscapeDataString(options.Plan)}/export", HttpCompletionOption.ResponseHeadersRead);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return (null, $"could not reach critterstack at {http.BaseAddress} ({e.Message}) to read {gate}'s steps");
        }

        string yaml;
        using (response)
        {
            try
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return (null, $"no active plan '{options.Plan}' at {http.BaseAddress}");
                if (!response.IsSuccessStatusCode)
                    return (null, $"critterstack refused to read plan '{options.Plan}' ({(int)response.StatusCode}): {Refusals.ReasonIn(await response.Content.ReadAsStringAsync())}");
                yaml = await response.Content.ReadAsStringAsync();
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
            {
                return (null, $"critterstack at {http.BaseAddress} answered, but its response broke off ({e.Message}), so {gate}'s steps could not be read");
            }
        }

        var parsed = PlanParser.Parse(yaml);
        if (parsed.Document is null) return (null, $"plan '{options.Plan}' did not read back: {string.Join("; ", parsed.Errors)}");

        var node = parsed.Document.FindNode(options.NodeId);
        if (node is null) return (null, $"plan '{options.Plan}' has no node '{options.NodeId}'");
        if (LocalGates.Applies(node.Kind)) return (node, null);
        if (node.Kind != PlanNodeKind.TestRunGate)
            return (null, $"node '{options.NodeId}' is a {PlanWire.ToWire(node.Kind)} node — only a test-run gate has steps to run");
        if (node.Steps.Count == 0)
            return (null, $"{gate} declares no steps — run its suite with `critterstack gate exec {gate} -- <command>`");

        return (node, null);
    }

    /// <summary>Writes through to a writer shared by steps running at once, a whole write at a time.</summary>
    private sealed class LockedWriter(TextWriter inner, object shared) : TextWriter
    {
        public override System.Text.Encoding Encoding => inner.Encoding;

        public override void Write(char value)
        {
            lock (shared) inner.Write(value);
        }

        public override void Write(string? value)
        {
            lock (shared) inner.Write(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            lock (shared) inner.Write(buffer, index, count);
        }

        public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.ToArray(), 0, buffer.Length);
            return Task.CompletedTask;
        }

        public override Task WriteLineAsync(string? value)
        {
            lock (shared) inner.WriteLine(value);
            return Task.CompletedTask;
        }

        public override Task FlushAsync()
        {
            lock (shared) inner.Flush();
            return Task.CompletedTask;
        }
    }

    /// <summary>Starts every line with <c>[step]</c>, whole lines at a time, so steps running at once never split one
    /// another's lines. A partial line waits for its newline (or the step's end).</summary>
    private sealed class PrefixedWriter(TextWriter inner, string step, object shared) : TextWriter
    {
        private readonly System.Text.StringBuilder _pending = new();

        public override System.Text.Encoding Encoding => inner.Encoding;

        public override void Write(char value) => Write(new[] { value }, 0, 1);

        public override void Write(string? value)
        {
            if (value is not null) Write(value.ToCharArray(), 0, value.Length);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            lock (shared)
            {
                _pending.Append(buffer, index, count);
                var text = _pending.ToString();
                var end = text.LastIndexOf('\n');
                if (end < 0) return;

                foreach (var line in text[..end].Split('\n')) inner.Write($"[{step}] {line.TrimEnd('\r')}\n");
                _pending.Clear().Append(text[(end + 1)..]);
            }
        }

        public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.ToArray(), 0, buffer.Length);
            return Task.CompletedTask;
        }

        public override Task WriteLineAsync(string? value)
        {
            Write((value ?? "") + "\n");
            return Task.CompletedTask;
        }

        // `gate exec` flushes after every chunk it passes through; a flush must not cut a line in two.
        public override Task FlushAsync()
        {
            lock (shared) inner.Flush();
            return Task.CompletedTask;
        }

        /// <summary>The step is over: a last line with no newline is written as it stands.</summary>
        public void Finish()
        {
            lock (shared)
            {
                if (_pending.Length > 0) inner.Write($"[{step}] {_pending}\n");
                _pending.Clear();
                inner.Flush();
            }
        }
    }
}
