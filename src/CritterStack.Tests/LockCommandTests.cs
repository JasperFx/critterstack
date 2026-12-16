using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.MachineLocks;
using CritterStack.Hosting;
using JasperFx.Events.Documents;

namespace CritterStack.Tests;

/// <summary>
/// <c>critterstack lock</c> (critterstack#94): its command line, and each verb against the real routes over a real store (the client's
/// requests are handed to <see cref="MachineLockEndpoints"/>, as the server would), so what the command prints and exits with is what
/// a script would see.
/// </summary>
public class LockCommandTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;
    private readonly string _gate = Path.Combine(Path.GetTempPath(), "critterstack-tests", $"critter-gate-{Guid.NewGuid():N}");

    public async ValueTask InitializeAsync()
        => _host = await CritterStackHost.StartAsync("lock-command", opts => opts.Services.AddSingleton(new MachineLockMirror(_gate)));

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        try { Directory.Delete(_gate, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private MachineLockService locks => _host.Services.GetRequiredService<MachineLockService>();

    private static Func<string, string?> env(params (string Name, string Value)[] values)
        => name => values.FirstOrDefault(x => x.Name == name).Value;

    private static LockCommand.Options parse(string commandLine, Func<string, string?>? environment = null)
    {
        var errors = new List<string>();
        var options = LockCommand.Parse(commandLine.Split(' '), environment ?? env(), errors);
        errors.ShouldBeEmpty();
        return options.ShouldNotBeNull();
    }

    private static List<string> refusals(string commandLine)
    {
        var errors = new List<string>();
        LockCommand.Parse(commandLine.Split(' '), env(), errors).ShouldBeNull();
        return errors;
    }

    // ------------------------------------------------------------------- the command line

    [Fact]
    public void the_holder_is_the_session_unless_one_is_named()
    {
        parse("lock acquire", env(("CLAUDE_CODE_SESSION_ID", "s-1"))).Holder.ShouldBe("s-1");
        parse("lock acquire --holder marten-release", env(("CLAUDE_CODE_SESSION_ID", "s-1"))).Holder.ShouldBe("marten-release");
        parse("lock release").Holder.ShouldBe($"{Environment.UserName}@{Environment.MachineName}");
    }

    [Fact]
    public void a_command_after_the_separator_waits_its_turn_unless_told_not_to()
    {
        var holding = parse("lock acquire --reason release --reserved-for JasperFx/marten --reserved-for train --lease 45m -- dotnet test");
        holding.Command.ShouldBe(["dotnet", "test"]);
        holding.Wait.ShouldBeTrue();
        holding.ReservedFor.ShouldBe(["JasperFx/marten", "train"]);
        holding.Lease.ShouldBe(TimeSpan.FromMinutes(45));
        holding.Reason.ShouldBe("release");

        parse("lock acquire --no-wait -- dotnet test").Wait.ShouldBeFalse();
        parse("lock acquire").Wait.ShouldBeFalse();
        parse("lock acquire --wait").Wait.ShouldBeTrue();
    }

    [Fact]
    public void a_command_line_it_cannot_read_is_refused()
    {
        refusals("lock").ShouldHaveSingleItem().ShouldContain("name a verb");
        refusals("lock release -- x").ShouldContain(x => x.Contains("only lock acquire runs a command"));
        refusals("lock acquire --").ShouldContain(x => x.Contains("no command"));
        refusals("lock acquire --lease soon").ShouldContain(x => x.Contains("not a duration"));
        refusals("lock status --reason x").ShouldContain(x => x.Contains("'--reason' is not an option of lock status"));
        refusals("lock acquire --wait --no-wait").ShouldContain(x => x.Contains("together"));
    }

    // ------------------------------------------------------------------- against the routes

    /// <summary>Hands each request to the route the server would, over the test's store.</summary>
    private sealed class Routes(MachineLockService locks, IDocumentSessionFactory store) : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            object answer = path switch
            {
                "/api/machine-lock" => await MachineLockEndpoints.Status(locks, cancellationToken),
                "/api/machine-lock/allowed" => await allowed(request.RequestUri, cancellationToken),
                "/api/machine-lock/acquire" => (await MachineLockEndpoints.Acquire(JsonSerializer.Deserialize<AcquireMachineLockRequest>(body, json)!, locks,
                    cancellationToken)).Value!,
                "/api/machine-lock/release" => (await MachineLockEndpoints.Release(JsonSerializer.Deserialize<ReleaseMachineLockRequest>(body, json)!, locks,
                    cancellationToken)).Value!,
                "/api/machine-lock/renew" => (await MachineLockEndpoints.Renew(JsonSerializer.Deserialize<RenewMachineLockRequest>(body, json)!, locks,
                    cancellationToken)).Value!,
                _ => throw new InvalidOperationException($"no route {path}")
            };

            var status = answer switch
            {
                MachineLockConflict => HttpStatusCode.Conflict,
                BadRequestErrors => HttpStatusCode.BadRequest,
                _ => HttpStatusCode.OK
            };
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(JsonSerializer.Serialize(answer, answer.GetType(), json), Encoding.UTF8, "application/json")
            };
        }

        private async Task<MachineLockAllowed> allowed(Uri uri, CancellationToken ct)
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            string? one(string name) => query[name];
            var ask = await MachineLockTools.AskFor(store, one("repository"), one("tag"), one("session"), one("holder"), ct);
            var blocked = await locks.BlocksAsync(ask, ct);
            return new MachineLockAllowed(blocked is null, blocked, await locks.StatusAsync(ct));
        }
    }

    private Task<(int Exit, string Output, string Log)> run(string commandLine) => run(commandLine.Split(' '));

    private async Task<(int Exit, string Output, string Log)> run(string[] args, Func<TimeSpan, Task>? delay = null,
        LockCommand.Interrupt? interrupt = null)
    {
        var errors = new List<string>();
        var options = LockCommand.Parse(args, env(), errors).ShouldNotBeNull();
        using var http = new HttpClient(routes()) { BaseAddress = new Uri("http://localhost:5525/") };
        var output = new StringWriter();
        var log = new StringWriter();
        var exit = await LockCommand.RunAsync(options, http, output, log, delay ?? (_ => Task.Delay(10)), interrupt);
        return (exit, output.ToString(), log.ToString());
    }

    private Routes routes() => new(locks, _host.Services.GetRequiredService<IDocumentSessionFactory>());

    [Fact]
    public async Task acquire_prints_the_acquisition_id_and_release_frees_it()
    {
        var (exit, output, log) = await run("lock acquire --holder marten-release --reason release --reserved-for JasperFx/marten");

        exit.ShouldBe(0);
        Guid.TryParseExact(output.Trim(), "N", out var id).ShouldBeTrue();
        id.ShouldBe((await locks.LoadAsync(ct))!.LockId!.Value);
        log.ShouldContain("you hold the machine lock");

        var status = await run("lock status");
        status.Output.ShouldContain("machine lock: held by marten-release (release)");
        status.Output.ShouldContain("reserved for JasperFx/marten");

        (await run("lock release --holder marten-release")).Exit.ShouldBe(0);
        (await locks.StatusAsync(ct)).State.ShouldBe(MachineLockView.Free);
    }

    [Fact]
    public async Task acquire_without_waiting_on_a_held_lock_exits_1_and_says_who_holds_it()
    {
        await run("lock acquire --holder first");

        var (exit, output, log) = await run("lock acquire --holder second");

        exit.ShouldBe(1);
        output.ShouldBeEmpty();
        log.ShouldContain("held by first");
        (await run("lock release --holder second")).Exit.ShouldBe(1, "not the holder");
    }

    [Fact]
    public async Task acquire_with_a_command_holds_the_lock_while_it_runs_under_the_locks_id_and_releases_it_after()
    {
        var seen = Path.Combine(Path.GetTempPath(), "critterstack-tests", $"lock-env-{Guid.NewGuid():N}.txt");
        var lockFile = Path.Combine(_gate, MachineLockMirror.FileName);
        try
        {
            // The command sees the lock's id, and the LOCK file, while it runs.
            var (exit, _, _) = await run(["lock", "acquire", "--holder", "runner", "--", "/bin/sh", "-c",
                $"printf %s \"$CRITTERSTACK_MACHINE_LOCK\" > '{seen}'; test -f '{lockFile}' || exit 9; exit 3"]);

            exit.ShouldBe(3, "the command's exit code is this one's");
            var state = (await locks.LoadAsync(ct))!;
            state.LockId.ShouldBeNull("released when the command exited");
            File.ReadAllText(seen).ShouldBe(state.Ended.Last().ToString("N"));
            File.Exists(lockFile).ShouldBeFalse();
        }
        finally
        {
            if (File.Exists(seen)) File.Delete(seen);
        }
    }

    [Fact]
    public async Task wait_returns_at_once_for_the_reservation_and_times_out_for_everyone_else()
    {
        await run("lock acquire --holder marten-release --reserved-for JasperFx/marten");

        (await run("lock wait --repository JasperFx/marten")).Exit.ShouldBe(0);
        (await run("lock wait --holder marten-release")).Exit.ShouldBe(0);

        var other = await run("lock wait --repository JasperFx/wolverine --timeout 1s");
        other.Exit.ShouldBe(1);
        other.Log.ShouldContain("held by marten-release");
    }

    // ------------------------------------------------------------------- a waiter that goes away (critterstack#96)

    [Fact]
    public async Task a_waiting_acquire_asks_for_a_short_place_and_leaves_the_queue_when_it_is_stopped()
    {
        await run("lock acquire --holder first");
        using var interrupt = new LockCommand.Interrupt();
        MachineLockWaiter? place = null;

        // Stopped (as SIGTERM would) while it waits its turn, after its first ask.
        var (exit, output, log) = await run("lock acquire --holder second --wait".Split(' '), async _ =>
        {
            place ??= (await locks.LoadAsync(ct))!.Waiters.Single(x => x.Waiter == "second");
            interrupt.Stop(15);
            await Task.Delay(10);
        }, interrupt);

        place.ShouldNotBeNull().Lease.ShouldBe(LockCommand.WaiterLease);
        exit.ShouldBe(143, "128 + SIGTERM, as a shell reports a process the signal ended");
        output.ShouldBeEmpty();
        log.ShouldContain("stopped while waiting: you left the queue");
        (await locks.StatusAsync(ct)).Waiters.ShouldBeEmpty();
        (await locks.StatusAsync(ct)).Holder.ShouldBe("first");
    }

    [Fact]
    public async Task a_command_waiting_for_the_lock_never_runs_once_it_is_stopped()
    {
        await run("lock acquire --holder first");
        using var interrupt = new LockCommand.Interrupt();
        var ran = Path.Combine(Path.GetTempPath(), "critterstack-tests", $"lock-ran-{Guid.NewGuid():N}.txt");

        var (exit, _, _) = await run(["lock", "acquire", "--holder", "second", "--", "/bin/sh", "-c", $"touch '{ran}'"], _ =>
        {
            interrupt.Stop(2);
            return Task.Delay(10);
        }, interrupt);

        exit.ShouldBe(130, "128 + SIGINT");
        File.Exists(ran).ShouldBeFalse();
        (await locks.StatusAsync(ct)).Waiters.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_waiting_acquire_process_that_is_terminated_leaves_the_queue_before_it_exits()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("POSIX signals");
        await run("lock acquire --holder first");
        await using var server = await Served.StartAsync(routes());

        using var waiter = startLockProcess(server, "victim");
        await queuedAsync("victim", waiter);

        // What TaskStop, `kill` or a closing terminal sends.
        using (var kill = Process.Start(new ProcessStartInfo("/bin/kill", $"-TERM {waiter.Id}") { UseShellExecute = false })!)
            await kill.WaitForExitAsync(ct);
        await waiter.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(30), ct);

        waiter.ExitCode.ShouldBe(143);
        (await waiter.StandardError.ReadToEndAsync(ct)).ShouldContain("stopped while waiting: you left the queue");
        (await locks.StatusAsync(ct)).Waiters.ShouldBeEmpty("gone at once, not when its place lapses");
    }

    [Fact]
    public async Task a_waiting_acquire_process_that_is_killed_outright_loses_its_place_within_its_short_lease()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("POSIX signals");
        await run("lock acquire --holder first");
        await using var server = await Served.StartAsync(routes());

        using var waiter = startLockProcess(server, "victim");
        await queuedAsync("victim", waiter);
        (await locks.AcquireAsync(new AcquireMachineLock("next", null, null, null, Wait: true), ct)).Outcome.ShouldBe(MachineLockOutcomes.Queued);

        // SIGKILL: nothing in the process runs, so only the short place it asked for frees the queue.
        waiter.Kill();
        await waiter.WaitForExitAsync(ct);
        var killedAt = DateTimeOffset.UtcNow;

        var state = (await locks.LoadAsync(ct))!;
        state.LiveWaiters(killedAt).Select(x => x.Waiter).ShouldBe(["victim", "next"], "still queued until its place lapses");
        var place = state.Waiters.Single(x => x.Waiter == "victim");
        place.Lease.ShouldBe(LockCommand.WaiterLease);
        place.ExpiresAt.ShouldBeLessThanOrEqualTo(killedAt + LockCommand.WaiterLease);

        // The holder lets go, and once the dead waiter's place lapsed the next live waiter takes the lock: it is never kept for the dead.
        MachineLockRules.Release(state, "first", place.ExpiresAt);
        MachineLockRules.Acquire(state, "next", null, null, null, wait: true, external: null, place.ExpiresAt, Guid.NewGuid())
            .Outcome.ShouldBe(MachineLockOutcomes.Acquired);
    }

    // ------------------------------------------------------------------- a holder that is stopped while its command runs (critterstack#98)

    /// <summary>A command that says it started, and, when <paramref name="trap"/>, answers SIGTERM by writing it down and exiting 7.</summary>
    private static string[] command(string started, string? trapped, bool trap)
        => ["/bin/sh", "-c", (trap ? $"trap \"echo TERM > '{trapped}'; exit 7\" TERM; " : "") + $"touch '{started}'; while :; do sleep 0.1; done"];

    private static async Task startedAsync(string started, Task running)
    {
        var waited = Stopwatch.StartNew();
        while (!File.Exists(started))
        {
            if (running.IsCompleted) await running;
            if (waited.Elapsed > TimeSpan.FromSeconds(60)) throw new ShouldAssertException("the command never started");
            await Task.Delay(50, ct);
        }
    }

    private static string scratch(string what) => Path.Combine(Path.GetTempPath(), "critterstack-tests", $"{what}-{Guid.NewGuid():N}.txt");

    [Fact]
    public async Task a_holder_stopped_while_its_command_runs_passes_the_signal_on_and_releases_the_lock_when_the_command_exits()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("POSIX signals");
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "critterstack-tests"));
        string started = scratch("lock-started"), trapped = scratch("lock-trapped");
        using var interrupt = new LockCommand.Interrupt();
        try
        {
            var running = run(["lock", "acquire", "--holder", "runner", "--", .. command(started, trapped, trap: true)], interrupt: interrupt);
            await startedAsync(started, running);
            (await locks.StatusAsync(ct)).Holder.ShouldBe("runner");

            // As SIGTERM would, while the command runs.
            interrupt.Stop(15);
            var (exit, _, log) = await running.WaitAsync(TimeSpan.FromSeconds(30), ct);

            File.ReadAllText(trapped).Trim().ShouldBe("TERM", "the signal was passed on to the command");
            exit.ShouldBe(7, "the command's exit code is still this one's");
            log.ShouldContain("passing it to the command");
            (await locks.StatusAsync(ct)).State.ShouldBe(MachineLockView.Free, "released once the command exited, not when its lease ran out");
        }
        finally
        {
            foreach (var file in new[] { started, trapped }) if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public async Task a_command_the_passed_on_signal_ends_exits_as_the_signal_would_and_the_lock_is_released()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("POSIX signals");
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "critterstack-tests"));
        var started = scratch("lock-started");
        using var interrupt = new LockCommand.Interrupt();
        try
        {
            var running = run(["lock", "acquire", "--holder", "runner", "--", .. command(started, null, trap: false)], interrupt: interrupt);
            await startedAsync(started, running);

            interrupt.Stop(1);
            var (exit, _, _) = await running.WaitAsync(TimeSpan.FromSeconds(30), ct);

            exit.ShouldBe(129, "128 + SIGHUP: the command ended by the signal, as a shell reports it");
            (await locks.StatusAsync(ct)).State.ShouldBe(MachineLockView.Free);
        }
        finally
        {
            if (File.Exists(started)) File.Delete(started);
        }
    }

    [Fact]
    public async Task a_holder_process_that_is_terminated_while_its_command_runs_releases_the_lock_before_it_exits()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("POSIX signals");
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "critterstack-tests"));
        string started = scratch("lock-started"), trapped = scratch("lock-trapped");
        await using var server = await Served.StartAsync(routes());
        try
        {
            // The rehearsal's `critterstack lock acquire --holder rehearsal-2-r2 … -- dotnet run`, as a background task that is stopped.
            using var holder = startLockProcess(server, "rehearsal", ["--", .. command(started, trapped, trap: true)]);
            await startedAsync(started, holder.WaitForExitAsync(ct));
            (await locks.StatusAsync(ct)).Holder.ShouldBe("rehearsal");

            using (var kill = Process.Start(new ProcessStartInfo("/bin/kill", $"-TERM {holder.Id}") { UseShellExecute = false })!)
                await kill.WaitForExitAsync(ct);
            await holder.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(30), ct);

            holder.ExitCode.ShouldBe(7, "the command's exit code passes through");
            File.ReadAllText(trapped).Trim().ShouldBe("TERM");
            (await holder.StandardError.ReadToEndAsync(ct)).ShouldContain("critterstack lock: released");
            (await locks.StatusAsync(ct)).State.ShouldBe(MachineLockView.Free, "free at once, not when its lease runs out");
        }
        finally
        {
            foreach (var file in new[] { started, trapped }) if (File.Exists(file)) File.Delete(file);
        }
    }

    /// <summary>`critterstack lock acquire --holder {holder} --wait` as its own process, against <paramref name="server"/>.</summary>
    private static Process startLockProcess(Served server, string holder, string[]? command = null)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "CritterStack.dll");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var argument in new[] { dll, "lock", "acquire", "--holder", holder, "--wait", "--url", server.Url }.Concat(command ?? []))
            start.ArgumentList.Add(argument);
        start.Environment.Remove("CLAUDE_CODE_SESSION_ID");
        return Process.Start(start).ShouldNotBeNull();
    }

    private async Task queuedAsync(string holder, Process process)
    {
        var waited = Stopwatch.StartNew();
        while ((await locks.StatusAsync(ct)).Waiters.All(x => x.Waiter != holder))
        {
            if (process.HasExited) throw new ShouldAssertException($"the lock process exited {process.ExitCode}: {await process.StandardError.ReadToEndAsync(ct)}");
            if (waited.Elapsed > TimeSpan.FromSeconds(60)) throw new ShouldAssertException($"{holder} never queued");
            await Task.Delay(100, ct);
        }
    }

    /// <summary>The routes on a real loopback port, so a separate `critterstack lock` process can reach them.</summary>
    private sealed class Served : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly HttpMessageInvoker _routes;
        private Task _loop = Task.CompletedTask;

        private Served(HttpMessageHandler routes) => _routes = new HttpMessageInvoker(routes);

        public string Url { get; private set; } = "";

        public static Task<Served> StartAsync(HttpMessageHandler routes)
        {
            var served = new Served(routes);
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            served.Url = $"http://127.0.0.1:{port}/";
            served._listener.Prefixes.Add(served.Url);
            served._listener.Start();
            served._loop = served.serveAsync();
            return Task.FromResult(served);
        }

        private async Task serveAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _ = answerAsync(context);
            }
        }

        private async Task answerAsync(HttpListenerContext context)
        {
            try
            {
                using var request = new HttpRequestMessage(new HttpMethod(context.Request.HttpMethod), new Uri(new Uri(Url), context.Request.RawUrl));
                if (context.Request.HasEntityBody)
                {
                    using var reader = new StreamReader(context.Request.InputStream);
                    request.Content = new StringContent(await reader.ReadToEndAsync(), Encoding.UTF8, "application/json");
                }

                using var response = await _routes.SendAsync(request, CancellationToken.None);
                context.Response.StatusCode = (int)response.StatusCode;
                context.Response.ContentType = "application/json";
                var body = await response.Content.ReadAsByteArrayAsync();
                await context.Response.OutputStream.WriteAsync(body);
            }
            catch (Exception e)
            {
                context.Response.StatusCode = 500;
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(e.Message));
            }
            finally
            {
                context.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            await _loop;
            _routes.Dispose();
        }
    }
}
