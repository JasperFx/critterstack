using System.Net;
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

    private async Task<(int Exit, string Output, string Log)> run(string[] args)
    {
        var errors = new List<string>();
        var options = LockCommand.Parse(args, env(), errors).ShouldNotBeNull();
        using var http = new HttpClient(new Routes(locks, _host.Services.GetRequiredService<IDocumentSessionFactory>()))
            { BaseAddress = new Uri("http://localhost:5525/") };
        var output = new StringWriter();
        var log = new StringWriter();
        var exit = await LockCommand.RunAsync(options, http, output, log, _ => Task.Delay(10));
        return (exit, output.ToString(), log.ToString());
    }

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
}
