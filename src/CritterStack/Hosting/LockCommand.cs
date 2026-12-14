using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CritterStack.Coordination.Gates;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack lock acquire|release|renew|status|wait</c> (critterstack#94): the machine lock from a script, over the running server's
/// REST routes. Answered in <c>Program.cs</c> before any host is built, like <c>gate exec</c>.
/// </summary>
/// <remarks>
/// <para>
/// <c>lock acquire … -- &lt;command&gt;</c> holds the lock while the command runs: it waits its turn (unless <c>--no-wait</c>), runs the
/// command with <c>CRITTERSTACK_MACHINE_LOCK</c> set to the acquisition's id (so a <c>critterstack gate exec</c> inside it is never held up
/// by its own lock), renews the lease while it runs and releases it when the command exits, whatever its exit code, which is this one's.
/// ⚠️ Like <c>gate exec</c>, an unreachable critterstack never stops the command: it is said, and the command runs.
/// </para>
/// <para>
/// The holder is <c>--holder</c>, else <c>CLAUDE_CODE_SESSION_ID</c>, else <c>{user}@{machine}</c>, so a session's <c>acquire</c> and
/// <c>release</c> name the same holder without saying it.
/// </para>
/// </remarks>
public static class LockCommand
{
    /// <summary>The acquisition id a command run under <c>lock acquire -- …</c> gets.</summary>
    public const string LockVariable = "CRITTERSTACK_MACHINE_LOCK";

    public const string Usage = """
        usage: critterstack lock acquire [--holder <id>] [--reason <text>] [--reserved-for <owner/name|tag>]... [--lease <duration>] [--wait]
                                         [--no-wait] [--url <critterstack url>] [-- <command> [args...]]
               critterstack lock release [--holder <id>] [--url <critterstack url>]
               critterstack lock renew   [--holder <id>] [--lease <duration>] [--url <critterstack url>]
               critterstack lock status  [--json] [--url <critterstack url>]
               critterstack lock wait    [--repository <owner/name>] [--tag <tag>] [--holder <id>] [--timeout <duration>] [--url <critterstack url>]
        """;

    /// <param name="Command">The command <c>acquire</c> holds the lock for, or null.</param>
    /// <param name="Wait"><c>acquire</c> queues and waits its turn: <c>--wait</c>, and always with a command unless <c>--no-wait</c>.</param>
    public record Options(string Verb, string Holder, string Url, string? Reason = null, IReadOnlyList<string>? ReservedFor = null,
        TimeSpan? Lease = null, bool Wait = false, IReadOnlyList<string>? Command = null, bool Json = false, string? Repository = null,
        string? Tag = null, TimeSpan? Timeout = null, bool HolderKnown = false);

    /// <summary>How often a waiting <c>acquire</c> or <c>wait</c> asks again.</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(5);

    /// <summary>How often a waiting one says again who it waits for.</summary>
    public static readonly TimeSpan SayEvery = TimeSpan.FromMinutes(5);

    public static bool Matches(string[] args) => args.Length >= 1 && args[0] == "lock";

    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        if (args.Count < 2 || args[1] is not ("acquire" or "release" or "renew" or "status" or "wait"))
        {
            errors.Add("name a verb: acquire, release, renew, status or wait");
            return null;
        }

        var verb = args[1];
        var separator = args.ToList().IndexOf("--");
        var end = separator < 0 ? args.Count : separator;
        if (separator >= 0 && verb != "acquire") errors.Add($"only lock acquire runs a command after `--`");
        if (separator == args.Count - 1) errors.Add("no command after `--`");

        string? holder = null, url = null, reason = null, repository = null, tag = null;
        TimeSpan? lease = null, timeout = null;
        bool wait = false, noWait = false, json = false;
        var reserved = new List<string>();

        for (var i = 2; i < end; i++)
        {
            string next()
            {
                if (i + 1 < end) return args[++i];
                errors.Add($"'{args[i]}' needs a value");
                return "";
            }

            TimeSpan? duration(string flag)
            {
                var text = next();
                if (Durations.Parse(text) is { } parsed && parsed > TimeSpan.Zero) return parsed;
                errors.Add($"{flag} '{text}' is not a duration ({Durations.Shape})");
                return null;
            }

            switch (args[i])
            {
                case "--holder": holder = next(); break;
                case "--url": url = next(); break;
                case "--reason" when verb == "acquire": reason = next(); break;
                case "--reserved-for" when verb == "acquire": reserved.Add(next()); break;
                case "--lease" when verb is "acquire" or "renew": lease = duration("--lease"); break;
                case "--wait" when verb == "acquire": wait = true; break;
                case "--no-wait" when verb == "acquire": noWait = true; break;
                case "--json" when verb == "status": json = true; break;
                case "--repository" when verb == "wait": repository = next(); break;
                case "--tag" when verb == "wait": tag = next(); break;
                case "--timeout" when verb == "wait": timeout = duration("--timeout"); break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"'{flag}' is not an option of lock {verb}"); break;
                case var extra: errors.Add($"unexpected argument '{extra}'"); break;
            }
        }

        if (wait && noWait) errors.Add("--wait and --no-wait together");
        if (errors.Count > 0) return null;

        var command = separator >= 0 ? args.Skip(separator + 1).ToList() : null;
        // A holder named, or a session's: one that could hold the lock, so `lock wait` lets it through its own.
        var known = holder is { Length: > 0 } || environment(GateExec.SessionVariable) is { Length: > 0 };
        holder = holder is { Length: > 0 } ? holder : DefaultHolder(environment);

        return new Options(verb, holder!, url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination,
            reason, reserved, lease, wait || command is not null && !noWait, command, json, repository, tag, timeout, known);
    }

    /// <summary><c>CLAUDE_CODE_SESSION_ID</c>, else <c>{user}@{machine}</c>.</summary>
    public static string DefaultHolder(Func<string, string?> environment)
        => environment(GateExec.SessionVariable) is { Length: > 0 } session ? session : $"{Environment.UserName}@{Environment.MachineName}";

    /// <summary>The entry point <c>Program.cs</c> calls.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, errors);
        if (options is null)
        {
            foreach (var error in errors) Console.Error.WriteLine($"critterstack lock: {error}");
            Console.Error.WriteLine(Usage);
            return 2;
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(10) };
        return await RunAsync(options, http, Console.Out, Console.Error);
    }

    /// <summary>Run one verb. Separate from the entry point so a test can hand it a client for an in-process server and its own clock.</summary>
    /// <param name="output">What a script reads: the acquisition id after <c>acquire</c>, the status after <c>status</c>.</param>
    /// <param name="log">What a person reads: standard error.</param>
    /// <param name="delay">How a wait waits; a test's own makes it instant.</param>
    public static async Task<int> RunAsync(Options options, HttpClient http, TextWriter output, TextWriter log, Func<TimeSpan, Task>? delay = null)
    {
        delay ??= span => Task.Delay(span);
        try
        {
            return options.Verb switch
            {
                "acquire" when options.Command is not null => await holdAsync(options, http, output, log, delay),
                "acquire" => (await acquireAsync(options, http, output, log, delay)).Exit,
                "release" => await simpleAsync("api/machine-lock/release", new { holder = options.Holder }, http, log, "release"),
                "renew" => await simpleAsync("api/machine-lock/renew", new { holder = options.Holder, leaseMinutes = options.Lease?.TotalMinutes }, http, log, "renew"),
                "status" => await statusAsync(options, http, output),
                _ => await waitAsync(options, http, log, delay)
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            await log.WriteLineAsync($"critterstack lock {options.Verb}: no critterstack answered at {http.BaseAddress} ({e.Message})");
            return 1;
        }
    }

    private record Acquired(int Exit, Guid? LockId, bool Reached);

    /// <summary>Take the lock, waiting in the queue when asked to. Prints the acquisition id on success.</summary>
    private static async Task<Acquired> acquireAsync(Options options, HttpClient http, TextWriter output, TextWriter log, Func<TimeSpan, Task> delay,
        bool printId = true)
    {
        var said = DateTimeOffset.MinValue;
        var waited = Stopwatch.StartNew();
        while (true)
        {
            using var response = await http.PostAsJsonAsync("api/machine-lock/acquire", new
            {
                holder = options.Holder, reason = options.Reason, reservedFor = options.ReservedFor, leaseMinutes = options.Lease?.TotalMinutes,
                wait = options.Wait
            });
            var body = await read(response);
            var outcome = text(body, "outcome");

            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                await log.WriteLineAsync($"critterstack lock acquire: refused: {errors(body)}");
                return new Acquired(2, null, true);
            }

            if (response.StatusCode == HttpStatusCode.Conflict || !response.IsSuccessStatusCode)
            {
                await log.WriteLineAsync($"critterstack lock acquire: {errors(body)}");
                return new Acquired(1, null, true);
            }

            if (outcome == "acquired")
            {
                var id = Guid.TryParse(body?["machineLock"]?["lockId"]?.GetValue<string>(), out var parsed) ? parsed : (Guid?)null;
                await log.WriteLineAsync($"critterstack lock: {text(body, "said")}");
                if (printId && id is not null) await output.WriteLineAsync(id.Value.ToString("N"));
                return new Acquired(0, id, true);
            }

            // Queued: ask again to keep the place, and say who it waits for every few minutes.
            if (DateTimeOffset.UtcNow - said >= SayEvery)
            {
                said = DateTimeOffset.UtcNow;
                await log.WriteLineAsync($"critterstack lock: waiting (for {GateOutput.Duration(waited.Elapsed)}): {text(body, "said")}");
            }

            await delay(PollEvery);
        }
    }

    /// <summary>Hold the lock while the command runs: acquire (waiting), run it under the lock's id, renew as it runs, release on exit.</summary>
    private static async Task<int> holdAsync(Options options, HttpClient http, TextWriter output, TextWriter log, Func<TimeSpan, Task> delay)
    {
        Acquired acquired;
        try
        {
            acquired = await acquireAsync(options, http, output, log, delay, printId: false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            // gate exec's rule: critterstack never stops the command. It runs, unlocked, and that is said.
            await log.WriteLineAsync($"critterstack lock: no critterstack answered at {http.BaseAddress} ({e.Message}) — running the command WITHOUT the machine lock");
            acquired = new Acquired(0, null, false);
        }

        if (acquired.Exit != 0) return acquired.Exit;

        var start = new ProcessStartInfo(options.Command![0]) { UseShellExecute = false };
        foreach (var argument in options.Command.Skip(1)) start.ArgumentList.Add(argument);
        if (acquired.LockId is { } id) start.Environment[LockVariable] = id.ToString("N");

        using var renewing = new CancellationTokenSource();
        var renewals = acquired.Reached ? renewAsync(options, http, log, renewing.Token) : Task.CompletedTask;
        int exit;
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("the process did not start");
            await process.WaitForExitAsync();
            exit = process.ExitCode;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            await log.WriteLineAsync($"critterstack lock: could not start '{options.Command[0]}': {e.Message}");
            exit = 127;
        }
        finally
        {
            await renewing.CancelAsync();
            await renewals;
        }

        if (acquired.Reached)
        {
            try
            {
                await simpleAsync("api/machine-lock/release", new { holder = options.Holder }, http, log, "release");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                await log.WriteLineAsync($"critterstack lock: could not release ({e.Message}) — its lease frees it");
            }
        }

        return exit;
    }

    /// <summary>Renew a third of the way into each lease while the command runs; a failed renewal is said, never fatal.</summary>
    private static async Task renewAsync(Options options, HttpClient http, TextWriter log, CancellationToken ct)
    {
        var every = (options.Lease ?? TimeSpan.FromMinutes(30)) / 3;
        if (every < TimeSpan.FromSeconds(1)) every = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, ct);
                using var response = await http.PostAsJsonAsync("api/machine-lock/renew", new { holder = options.Holder }, ct);
                if (!response.IsSuccessStatusCode) await log.WriteLineAsync($"critterstack lock: renewal refused: {errors(await read(response))}");
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is HttpRequestException or JsonException)
            {
                await log.WriteLineAsync($"critterstack lock: could not renew ({e.Message})");
            }
        }
    }

    private static async Task<int> simpleAsync(string route, object body, HttpClient http, TextWriter log, string verb)
    {
        using var response = await http.PostAsJsonAsync(route, body);
        var answer = await read(response);
        if (response.IsSuccessStatusCode)
        {
            await log.WriteLineAsync($"critterstack lock: {text(answer, "said")}");
            return text(answer, "outcome") == "free" && verb == "renew" ? 1 : 0;
        }

        await log.WriteLineAsync($"critterstack lock {verb}: {errors(answer)}");
        return response.StatusCode == HttpStatusCode.BadRequest ? 2 : 1;
    }

    private static async Task<int> statusAsync(Options options, HttpClient http, TextWriter output)
    {
        using var response = await http.GetAsync("api/machine-lock");
        response.EnsureSuccessStatusCode();
        var body = await read(response);
        if (options.Json)
        {
            await output.WriteLineAsync(body?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        await output.WriteLineAsync($"machine lock: {text(body, "sentence")}");
        foreach (var waiter in body?["waiters"]?.AsArray() ?? [])
            await output.WriteLineAsync($"  {waiter?["position"]}. {waiter?["waiter"]}{(waiter?["reason"] is { } reason ? $" ({reason})" : "")}");
        if (text(body, "mirrorPath") is { } path) await output.WriteLineAsync($"mirrored to {path}");
        return 0;
    }

    /// <summary>Wait until heavy work is allowed for the repository or tag (or holder): 0 when it is, 1 at the timeout.</summary>
    private static async Task<int> waitAsync(Options options, HttpClient http, TextWriter log, Func<TimeSpan, Task> delay)
    {
        var query = new List<string>();
        if (options.Repository is { } repository) query.Add($"repository={Uri.EscapeDataString(repository)}");
        if (options.Tag is { } tag) query.Add($"tag={Uri.EscapeDataString(tag)}");
        if (options.HolderKnown) query.Add($"holder={Uri.EscapeDataString(options.Holder)}");
        var route = "api/machine-lock/allowed" + (query.Count > 0 ? "?" + string.Join('&', query) : "");

        var waited = Stopwatch.StartNew();
        var said = DateTimeOffset.MinValue;
        while (true)
        {
            using var response = await http.GetAsync(route);
            response.EnsureSuccessStatusCode();
            var body = await read(response);
            if (body?["allowed"]?.GetValue<bool>() == true)
            {
                await log.WriteLineAsync($"critterstack lock: heavy work is allowed: the machine is {text(body?["machineLock"], "sentence")}");
                return 0;
            }

            if (options.Timeout is { } limit && waited.Elapsed >= limit)
            {
                await log.WriteLineAsync($"critterstack lock wait: timed out after {GateOutput.Duration(waited.Elapsed)}: {text(body, "blockedBy")}");
                return 1;
            }

            if (DateTimeOffset.UtcNow - said >= SayEvery)
            {
                said = DateTimeOffset.UtcNow;
                await log.WriteLineAsync($"critterstack lock: waiting: {text(body, "blockedBy")}");
            }

            await delay(PollEvery);
        }
    }

    private static async Task<JsonNode?> read(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        try
        {
            return text.Length == 0 ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return JsonValue.Create(text);
        }
    }

    private static string? text(JsonNode? node, string property)
        => node is JsonObject json && json[property] is JsonValue value && value.TryGetValue<string>(out var said) ? said : null;

    private static string errors(JsonNode? body)
        => body is JsonObject json && json["errors"] is JsonArray list
            ? string.Join("; ", list.Select(x => x?.ToString()))
            : body?.ToString() ?? "no answer";
}
