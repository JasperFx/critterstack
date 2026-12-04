using Shouldly;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using CritterStack.Coordination.Gates;
using CritterStack.Hosting;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary><c>critterstack gate run</c> runs a gate's declared steps through <c>gate exec</c>'s own path, N at once.</summary>
public class GateRunCommandTests
{
    private static GateRunCommand.Options? parse(string line, Dictionary<string, string>? environment = null)
    {
        var errors = new List<string>();
        var options = GateRunCommand.Parse(line.Split(' '), name => environment?.GetValueOrDefault(name), errors);
        if (options is null) errors.ShouldNotBeEmpty();
        return options;
    }

    [Fact]
    public void a_gate_its_parallelism_and_its_steps()
    {
        var options = parse("gate run epic/suite-green --parallel 4 --step core --step http --url http://box:9000")!;

        options.Plan.ShouldBe("epic");
        options.NodeId.ShouldBe("suite-green");
        options.Parallel.ShouldBe(4);
        options.Steps.ShouldBe(["core", "http"]);
        options.Url.ShouldBe("http://box:9000");
    }

    [Fact]
    public void one_step_at_a_time_and_every_step_unless_told_otherwise()
    {
        var options = parse("gate run epic/suite-green")!;

        options.Parallel.ShouldBe(1);
        options.Steps.ShouldBeEmpty();
        options.Url.ShouldBe(CritterStackHostUrls.Coordination);
    }

    [Fact]
    public void the_gate_comes_from_the_run_tag_when_none_is_named()
    {
        parse("gate run --parallel 2", new() { ["BOBCAT_RUN_TAG"] = "epic/suite-green" })!.NodeId.ShouldBe("suite-green");
    }

    [Theory]
    [InlineData("gate run")]                                // no gate, no run tag
    [InlineData("gate run epic")]                           // not plan/node
    [InlineData("gate run epic/a/b")]                       // a step's tag is not a gate
    [InlineData("gate run epic/a --parallel 0")]
    [InlineData("gate run epic/a --parallel many")]
    [InlineData("gate run epic/a --paralel 2")]             // a mistyped option is refused, never ignored
    [InlineData("gate run epic/a -- dotnet test")]          // the steps are the plan's, not the caller's
    public void a_command_line_that_names_no_gate_or_a_bad_option_is_refused(string line)
    {
        parse(line).ShouldBeNull();
    }

    [Fact]
    public void only_gate_run_is_matched()
    {
        GateRunCommand.Matches(["gate", "run", "epic/a"]).ShouldBeTrue();
        GateRunCommand.Matches(["gate", "exec", "--", "x"]).ShouldBeFalse();
        GateExec.Matches(["gate", "run", "epic/a"]).ShouldBeFalse();
    }

    [Fact]
    public void the_exit_code_is_the_worst_steps()
    {
        GateRunCommand.WorstExitCode([outcome("a", 0), outcome("b", 0)]).ShouldBe(0);
        GateRunCommand.WorstExitCode([outcome("a", 0), outcome("b", 1), outcome("c", 0)]).ShouldBe(1);
        GateRunCommand.WorstExitCode([outcome("a", 1), outcome("b", GateExec.TimeoutExitCode)]).ShouldBe(GateExec.TimeoutExitCode);
        GateRunCommand.WorstExitCode([outcome("a", 0), new GateRunCommand.StepOutcome("docs", "not run (no run: command)", null, TimeSpan.Zero)]).ShouldBe(0);
        GateRunCommand.WorstExitCode([]).ShouldBe(0);
    }

    private static GateRunCommand.StepOutcome outcome(string step, int exit)
        => new(step, exit == 0 ? "passed" : $"failed (exit {exit})", exit, TimeSpan.FromSeconds(3));

    [Fact]
    public void the_summary_is_a_line_per_step_with_its_verdict_and_duration()
    {
        var summary = GateRunCommand.Summary("epic/suite-green",
            [outcome("core", 0), new("postgres", "failed (exit 1)", 1, TimeSpan.FromSeconds(75))]);

        summary.Split(Environment.NewLine).ShouldBe([
            "critterstack: gate run epic/suite-green",
            "  core      passed           3s",
            "  postgres  failed (exit 1)  1m 15s"
        ]);
    }

    // ------------------------------------------------------------------- running the steps

    private const string Plan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: suite-green
            kind: test-run-gate
            steps:
        {0}
        """;

    /// <summary>A critterstack that serves the plan's export and records every gate-run post, in arrival order.</summary>
    private sealed class FakeCritterStack(string yaml, HttpStatusCode export = HttpStatusCode.OK) : HttpMessageHandler
    {
        public ConcurrentQueue<(string Path, JsonElement Body)> Posts { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                // An issue or pr node reads its repository's gates from the status.
                if (request.RequestUri!.AbsolutePath == "/api/plans/epic/status") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"nodes":[]}""") };

                request.RequestUri!.AbsolutePath.ShouldBe("/api/plans/epic/export");
                return new HttpResponseMessage(export) { Content = new StringContent(export == HttpStatusCode.OK ? yaml : "{}") };
            }

            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
            Posts.Enqueue((request.RequestUri!.AbsolutePath, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }

        public IReadOnlyList<(string Step, Guid RunId)> Starts
            => Posts.Where(x => x.Path.EndsWith("/gate-runs", StringComparison.Ordinal))
                .Select(x => (x.Body.GetProperty("step").GetString()!, x.Body.GetProperty("runId").GetGuid())).ToList();

        public IReadOnlyList<(Guid RunId, int ExitCode)> Finishes
            => Posts.Where(x => x.Path.EndsWith("/finish", StringComparison.Ordinal))
                .Select(x => (Guid.Parse(x.Path.Split('/')[^2]), x.Body.GetProperty("exitCode").GetInt32())).ToList();
    }

    private static string steps(params string[] lines) => string.Format(Plan, string.Join("\n", lines.Select(x => "      " + x)));

    private sealed class Checkout : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "critterstack-gate-run", Guid.NewGuid().ToString("N"));

        public Checkout(string? remote = null)
        {
            Directory.CreateDirectory(Root);
            if (remote is null) return;
            Directory.CreateDirectory(Path.Combine(Root, ".git"));
            File.WriteAllText(Path.Combine(Root, ".git", "config"), $"[remote \"origin\"]\n\turl = https://github.com/{remote}.git\n");
        }

        public string Read(string file) => File.ReadAllText(Path.Combine(Root, file));

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static async Task<(int Exit, string Log, string Output, FakeCritterStack critterstack)> runAsync(
        string yaml, string directory, int parallel = 1, string[]? only = null)
    {
        var critterstack = new FakeCritterStack(yaml);
        using var http = new HttpClient(critterstack) { BaseAddress = new Uri("http://localhost:5526/") };
        var log = new StringWriter();
        var output = new StringWriter();
        var exit = await GateRunCommand.RunAsync(
            new GateRunCommand.Options("epic", "suite-green", parallel, only ?? [], "http://localhost:5525"),
            http, directory, log, output);
        return (exit, log.ToString(), output.ToString(), critterstack);
    }

    [Fact]
    public async Task every_declared_step_runs_through_gate_exec_in_declaration_order_and_the_worst_exit_code_is_the_runs()
    {
        using var checkout = new Checkout();
        var (exit, log, _, critterstack) = await runAsync(steps(
            "- id: core",
            "  run: /bin/sh -c 'exit 0'",
            "- id: http",
            "  run: /bin/sh -c 'exit 3'",
            "- id: docs",
            "  run: /bin/sh -c 'exit 0'"), checkout.Root);

        exit.ShouldBe(3);
        critterstack.Starts.Select(x => x.Step).ShouldBe(["core", "http", "docs"]);
        critterstack.Finishes.Select(x => x.ExitCode).ShouldBe([0, 3, 0]);

        // Each start names the step's declared run: word for word, so the command check never calls it a mismatch.
        critterstack.Posts.First().Body.GetProperty("command").GetString().ShouldBe("/bin/sh -c exit 0");
        GateCommands.Matches("/bin/sh -c 'exit 0'", critterstack.Posts.First().Body.GetProperty("command").GetString()).ShouldBeTrue();

        log.ShouldContain("critterstack: running 3 steps of epic/suite-green: core, http, docs");
        log.ShouldMatch(@"\n  core  passed +\d+s");
        log.ShouldMatch(@"\n  http  failed \(exit 3\)  \d+s");
    }

    [Fact]
    public async Task one_at_a_time_each_step_finishes_before_the_next_starts()
    {
        using var checkout = new Checkout();
        var (_, _, _, critterstack) = await runAsync(steps(
            "- id: a",
            "  run: /bin/sh -c 'sleep 0.2'",
            "- id: b",
            "  run: /bin/sh -c 'sleep 0.2'"), checkout.Root);

        critterstack.Posts.Select(x => x.Path.EndsWith("/finish", StringComparison.Ordinal) ? "finish" : "start")
            .ShouldBe(["start", "finish", "start", "finish"]);
    }

    [Fact]
    public async Task in_parallel_every_steps_start_is_recorded_before_any_finishes_and_never_more_than_n_run_at_once()
    {
        using var checkout = new Checkout();
        // Each step notes how many were running alongside it by the files present while it sleeps.
        const string step = "/bin/sh -c 'touch running.$0; sleep 0.6; ls running.* | wc -l > seen.$0; rm running.$0'";
        var (exit, _, _, critterstack) = await runAsync(steps(
            "- id: a", $"  run: \"{step.Replace("$0", "a")}\"",
            "- id: b", $"  run: \"{step.Replace("$0", "b")}\"",
            "- id: c", $"  run: \"{step.Replace("$0", "c")}\"",
            "- id: d", $"  run: \"{step.Replace("$0", "d")}\"",
            "- id: e", $"  run: \"{step.Replace("$0", "e")}\""), checkout.Root, parallel: 2);

        exit.ShouldBe(0);
        critterstack.Starts.Count.ShouldBe(5);
        critterstack.Finishes.Count.ShouldBe(5);
        critterstack.Finishes.Select(x => x.RunId).ShouldBe(critterstack.Starts.Select(x => x.RunId), ignoreOrder: true);

        // The first two start side by side: both starts land before either finish, so the board sees both moving.
        var kinds = critterstack.Posts.Select(x => x.Path.EndsWith("/finish", StringComparison.Ordinal) ? "finish" : "start").ToList();
        kinds.Take(2).ShouldBe(["start", "start"]);
        // The first two declared take the two slots; side by side, which posts first is a race.
        critterstack.Starts.Select(x => x.Step).Take(2).ShouldBe(["a", "b"], ignoreOrder: true);

        foreach (var id in new[] { "a", "b", "c", "d", "e" })
            int.Parse(checkout.Read($"seen.{id}").Trim()).ShouldBeLessThanOrEqualTo(2, $"step {id} ran beside more than --parallel 2");
    }

    [Fact]
    public async Task in_parallel_each_line_of_output_says_its_step()
    {
        using var checkout = new Checkout();
        var (_, log, output, _) = await runAsync(steps(
            "- id: core",
            "  run: /bin/sh -c 'echo one; echo two'",
            "- id: http",
            "  run: /bin/sh -c 'printf partial'"), checkout.Root, parallel: 2);

        output.ShouldContain("[core] one\n");
        output.ShouldContain("[core] two\n");
        output.ShouldContain("[http] partial\n");
        log.ShouldContain("[core] critterstack: step core for epic/suite-green is running");
    }

    [Fact]
    public async Task a_steps_cwd_env_and_timeout_are_applied_from_the_checkout_root()
    {
        using var checkout = new Checkout(remote: "JasperFx/critterstack");
        Directory.CreateDirectory(Path.Combine(checkout.Root, "src", "Http"));
        Directory.CreateDirectory(Path.Combine(checkout.Root, "docs"));

        // Run from a directory below the root: cwd is still the root's.
        var (exit, _, _, critterstack) = await runAsync(steps(
            "- id: http",
            "  run: /bin/sh -c 'printf \"%s|%s|%s\" \"$PWD\" \"$CI_JOB_NAME\" \"$BOBCAT_RUN_TAG\" > ../../seen.txt'",
            "  cwd: src/Http",
            "  env:",
            "    CI_JOB_NAME: http",
            "- id: slow",
            "  run: /bin/sh -c 'sleep 30'",
            "  timeout: 1s"), Path.Combine(checkout.Root, "docs"));

        exit.ShouldBe(GateExec.TimeoutExitCode);
        var seen = checkout.Read("seen.txt").Split('|');
        Path.GetFullPath(seen[0]).ShouldEndWith(Path.Combine("src", "Http"));
        seen[1].ShouldBe("http");
        seen[2].ShouldBe("epic/suite-green/http");

        var slow = critterstack.Posts.Single(x => x.Path.EndsWith("/finish", StringComparison.Ordinal) && x.Body.GetProperty("exitCode").GetInt32() == GateExec.TimeoutExitCode);
        slow.Body.GetProperty("timeoutSeconds").GetDouble().ShouldBe(1);
    }

    [Fact]
    public async Task only_the_named_steps_run()
    {
        using var checkout = new Checkout();
        var (exit, _, _, critterstack) = await runAsync(steps(
            "- id: core",
            "  run: /bin/sh -c 'exit 1'",
            "- id: http",
            "  run: /bin/sh -c 'exit 0'"), checkout.Root, only: ["http"]);

        exit.ShouldBe(0);
        critterstack.Starts.Select(x => x.Step).ShouldBe(["http"]);
    }

    [Fact]
    public async Task a_step_the_gate_does_not_declare_is_refused_before_anything_runs()
    {
        using var checkout = new Checkout();
        var (exit, log, _, critterstack) = await runAsync(steps("- id: core", "  run: /bin/sh -c 'exit 0'"), checkout.Root, only: ["cor"]);

        exit.ShouldBe(2);
        log.ShouldContain("epic/suite-green declares no step 'cor' (it declares core)");
        critterstack.Posts.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_step_with_no_run_command_is_said_and_runs_nothing()
    {
        using var checkout = new Checkout();
        var (exit, log, _, critterstack) = await runAsync(steps("- id: core", "  run: /bin/sh -c 'exit 0'", "- id: docs"), checkout.Root);

        exit.ShouldBe(0);
        critterstack.Starts.Select(x => x.Step).ShouldBe(["core"]);
        log.ShouldContain("step docs declares no run: command");
        log.ShouldContain("  docs  not run (no run: command)");
    }

    [Fact]
    public async Task a_gate_in_another_repository_is_refused()
    {
        using var checkout = new Checkout(remote: "JasperFx/critterstack");
        var yaml = steps("- id: core", "  run: /bin/sh -c 'exit 0'").Replace("kind: test-run-gate", "kind: test-run-gate\n    repo: JasperFx/marten");

        var (exit, log, _, critterstack) = await runAsync(yaml, checkout.Root);

        exit.ShouldBe(2);
        log.ShouldContain($"epic/suite-green is {GateRunCommand.NotThisCheckout("JasperFx/marten", "JasperFx/critterstack")}");
        log.ShouldContain("in JasperFx/marten, not this checkout (JasperFx/critterstack) — run it from a checkout of that repository");
        critterstack.Posts.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_gate_in_this_repository_runs()
    {
        using var checkout = new Checkout(remote: "jasperfx/CRITTERSTACK");
        var yaml = steps("- id: core", "  run: /bin/sh -c 'exit 0'").Replace("kind: test-run-gate", "kind: test-run-gate\n    repo: JasperFx/critterstack");

        var (exit, _, _, critterstack) = await runAsync(yaml, checkout.Root);

        exit.ShouldBe(0);
        critterstack.Starts.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("  - id: suite-green\n    kind: issue\n    repo: JasperFx/critterstack\n    issue: 1", "is a issue node")]
    [InlineData("  - id: other\n    kind: test-run-gate", "has no node 'suite-green'")]
    public async Task a_node_that_is_not_a_gate_with_steps_is_refused(string nodes, string said)
    {
        using var checkout = new Checkout();
        var (exit, log, _, _) = await runAsync($"schema: 1\nplan: epic\nnodes:\n{nodes}\n", checkout.Root);

        exit.ShouldBe(2);
        log.ShouldContain(said);
    }

    [Fact]
    public async Task a_gate_with_no_steps_points_at_gate_exec()
    {
        using var checkout = new Checkout();
        var (exit, log, _, _) = await runAsync("schema: 1\nplan: epic\nnodes:\n  - id: suite-green\n    kind: test-run-gate\n", checkout.Root);

        exit.ShouldBe(2);
        log.ShouldContain("epic/suite-green declares no steps — run its suite with `critterstack gate exec epic/suite-green -- <command>`");
    }

    [Fact]
    public async Task an_unreachable_critterstack_is_said_and_nothing_runs()
    {
        using var checkout = new Checkout();
        using var http = new HttpClient { BaseAddress = new Uri("http://localhost:1/"), Timeout = TimeSpan.FromSeconds(2) };
        var log = new StringWriter();

        var exit = await GateRunCommand.RunAsync(new GateRunCommand.Options("epic", "suite-green", 1, [], "http://localhost:1"),
            http, checkout.Root, log, TextWriter.Null);

        exit.ShouldBe(2);
        log.ToString().ShouldContain("could not reach critterstack at http://localhost:1/");
    }

    // What a Content-Length mismatch looks like from here: the status arrived, and the body never finished.
    private sealed class BrokenBody : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
            => throw new IOException("The response ended prematurely.");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class BrokenExport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenBody() });
    }

    [Fact]
    public async Task a_response_that_breaks_off_is_never_said_to_be_an_unreachable_critterstack()
    {
        using var checkout = new Checkout();
        using var http = new HttpClient(new BrokenExport()) { BaseAddress = new Uri("http://localhost:5526/") };
        var log = new StringWriter();

        var exit = await GateRunCommand.RunAsync(new GateRunCommand.Options("epic", "suite-green", 1, [], "http://localhost:5526"),
            http, checkout.Root, log, TextWriter.Null);

        exit.ShouldBe(2);
        log.ToString().ShouldContain("answered, but its response broke off");
        log.ToString().ShouldNotContain("could not reach critterstack");
    }
}
