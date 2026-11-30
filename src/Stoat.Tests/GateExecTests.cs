using Shouldly;
using Stoat.Coordination.Gates;
using Stoat.Console.Hosting;
using Stoat.Hosting;

namespace Stoat.Tests;

/// <summary>stoat#98: how <c>critterstack gate exec</c> reads its command line.</summary>
public class GateExecTests
{
    private static GateExec.Options? parse(string line, Dictionary<string, string>? environment = null)
    {
        var errors = new List<string>();
        var options = GateExec.Parse(line.Split(' '), name => environment?.GetValueOrDefault(name), errors);
        if (options is null) errors.ShouldNotBeEmpty();
        return options;
    }

    [Fact]
    public void a_named_gate_and_its_command()
    {
        var options = parse("gate exec epic/suite-green --step core -- dotnet test --project src/CoreTests")!;

        options.Plan.ShouldBe("epic");
        options.NodeId.ShouldBe("suite-green");
        options.Step.ShouldBe("core");
        options.Command.ShouldBe(["dotnet", "test", "--project", "src/CoreTests"]);
        options.Url.ShouldBe(StoatHostUrls.Coordination);
    }

    [Fact]
    public void the_gate_comes_from_the_run_tag_in_the_environment()
    {
        var options = parse("gate exec -- dotnet test", new() { ["BOBCAT_RUN_TAG"] = "serverless-with-outbox/core-mode" })!;

        options.Plan.ShouldBe("serverless-with-outbox");
        options.NodeId.ShouldBe("core-mode");
    }

    [Fact]
    public void a_named_gate_wins_over_the_run_tag()
    {
        parse("gate exec epic/other -- x", new() { ["BOBCAT_RUN_TAG"] = "epic/suite-green" })!.NodeId.ShouldBe("other");
    }

    [Fact]
    public void the_stoat_url_comes_from_the_flag_then_the_environment()
    {
        parse("gate exec epic/a --url http://box:9000 -- x")!.Url.ShouldBe("http://box:9000");
        parse("gate exec epic/a -- x", new() { ["STOAT_URL"] = "http://other:5526" })!.Url.ShouldBe("http://other:5526");
    }

    [Fact]
    public void the_options_after_the_separator_are_the_commands_not_ours()
    {
        // `--step` after `--` belongs to the command; reading it as ours would run the wrong thing.
        var options = parse("gate exec epic/a -- tool --step x")!;

        options.Step.ShouldBeNull();
        options.Command.ShouldBe(["tool", "--step", "x"]);
    }

    [Theory]
    [InlineData("gate exec epic/a dotnet test")]   // no separator
    [InlineData("gate exec epic/a --")]            // nothing after it
    [InlineData("gate exec -- dotnet test")]       // no gate, and no run tag
    [InlineData("gate exec suite-green -- x")]     // not plan/node
    [InlineData("gate exec a/b/c -- x")]           // too many parts
    [InlineData("gate exec epic/a --sstep x -- y")] // a mistyped option is refused, never ignored
    public void a_command_line_that_names_no_gate_or_no_command_is_refused(string line)
    {
        parse(line).ShouldBeNull();
    }

    [Fact]
    public void only_gate_exec_is_handled_before_the_host()
    {
        GateExec.Matches(["gate", "exec", "--", "x"]).ShouldBeTrue();
        GateExec.Matches(["run-plan", "x"]).ShouldBeFalse();
        GateExec.Matches(["gate"]).ShouldBeFalse();
    }

    private sealed class Recording(System.Net.HttpStatusCode finish = System.Net.HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var status = request.RequestUri!.AbsolutePath.EndsWith("/finish", StringComparison.Ordinal) ? finish : System.Net.HttpStatusCode.OK;
            return new HttpResponseMessage(status) { Content = new StringContent("{}") };
        }
    }

    private static async Task<(int Exit, string Log, string Output, Recording Recording)> execAsync(
        string? step, string script, Recording? recording = null, string url = "http://localhost:5526/")
    {
        recording ??= new Recording();
        using var http = url.Contains(":1/")
            ? new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(2) }
            : new HttpClient(recording) { BaseAddress = new Uri(url) };
        var log = new StringWriter();
        var output = new StringWriter();

        var exit = await GateExec.RunAsync(new GateExec.Options("epic", "suite-green", step, url, ["/bin/sh", "-c", script]),
            http, Path.GetTempPath(), log, output);
        return (exit, log.ToString(), output.ToString(), recording);
    }

    // ------------------------------------------------------------------- stoat#121: says what it recorded

    [Fact]
    public async Task it_says_what_it_recorded_at_the_start_and_how_it_ended()
    {
        var (_, log, _, recording) = await execAsync("http", "exit 0");

        var runId = System.Text.Json.JsonDocument.Parse(recording.Bodies[0]).RootElement.GetProperty("runId").GetGuid();
        log.ShouldContain($"critterstack: step http for epic/suite-green is running (run {runId.ToString("N")[..8]}) — it has no result until this prints its exit code");
        log.ShouldMatch(@"critterstack: step http for epic/suite-green finished: passed after \d+s, exit code 0 — recorded");
    }

    [Fact]
    public async Task a_failure_says_its_exit_code_and_a_run_with_no_step_says_so()
    {
        var (exit, log, _, _) = await execAsync(null, "exit 4");

        exit.ShouldBe(4);
        log.ShouldContain("critterstack: a run for epic/suite-green is running (run ");
        log.ShouldMatch(@"critterstack: a run for epic/suite-green finished: failed \(exit 4\) after \d+s, exit code 4 — recorded");
    }

    [Fact]
    public async Task an_unreachable_stoat_is_said_and_never_called_recorded()
    {
        var (exit, log, _, _) = await execAsync("http", "exit 1", url: "http://localhost:1/");

        exit.ShouldBe(1);
        log.ShouldContain("could not reach critterstack");
        log.ShouldNotContain("— recorded");
        log.ShouldMatch(@"critterstack: step http for epic/suite-green failed \(exit 1\) after \d+s — NOT recorded");
    }

    [Fact]
    public async Task a_refused_finish_is_never_called_recorded()
    {
        var (_, log, _, _) = await execAsync("http", "exit 0", new Recording(System.Net.HttpStatusCode.BadRequest));

        log.ShouldContain("critterstack refused the evidence");
        log.ShouldContain("passed after");
        log.ShouldContain("— NOT recorded");
    }

    [Fact]
    public async Task the_output_passes_through_and_the_finish_carries_its_tail_and_duration()
    {
        var (_, log, output, recording) = await execAsync("http",
            "echo 'Restoring...'; echo 'Http.csproj : error NETSDK1005: no net9.0 target'; echo 'Build FAILED.' >&2; exit 1");

        output.ShouldContain("Restoring...");
        output.ShouldContain("error NETSDK1005");
        log.ShouldContain("Build FAILED.");

        var finish = System.Text.Json.JsonDocument.Parse(recording.Bodies[1]).RootElement;
        finish.GetProperty("exitCode").GetInt32().ShouldBe(1);
        finish.GetProperty("durationSeconds").GetDouble().ShouldBeGreaterThanOrEqualTo(0);
        var tail = finish.GetProperty("outputTail").GetString()!;
        tail.ShouldContain("Http.csproj : error NETSDK1005: no net9.0 target");
        tail.ShouldContain("Build FAILED.");
    }

    [Fact]
    public async Task the_start_names_the_exec_process_so_a_dead_one_can_be_told_from_a_running_one()
    {
        var recording = new Recording();
        using var http = new HttpClient(recording) { BaseAddress = new Uri("http://localhost:5526/") };

        await GateExec.RunAsync(new GateExec.Options("epic", "suite-green", "core", "http://localhost:5526", ["/bin/sh", "-c", "true"]),
            http, Path.GetTempPath(), TextWriter.Null);

        var start = System.Text.Json.JsonDocument.Parse(recording.Bodies[0]).RootElement;
        start.GetProperty("pid").GetInt32().ShouldBe(Environment.ProcessId);
        start.GetProperty("processStartedAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddDays(-1));
    }

    [Theory]
    [InlineData("core", "epic/suite-green/core")]
    [InlineData(null, "epic/suite-green")]
    public async Task the_command_runs_under_its_steps_own_run_tag_so_a_bobcat_suite_reports_per_step(string? step, string expected)
    {
        var directory = Path.Combine(Path.GetTempPath(), "stoat-gate-exec", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // No Stoat answers on this port: the command still runs, which is the other half of the point.
            using var http = new HttpClient { BaseAddress = new Uri("http://localhost:1/"), Timeout = TimeSpan.FromSeconds(2) };
            var exit = await GateExec.RunAsync(
                new GateExec.Options("epic", "suite-green", step, "http://localhost:1", ["/bin/sh", "-c", "printf %s \"$BOBCAT_RUN_TAG\" > tag.txt"]),
                http, directory, TextWriter.Null);

            exit.ShouldBe(0);
            (await File.ReadAllTextAsync(Path.Combine(directory, "tag.txt"))).ShouldBe(expected);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task the_command_publishes_to_stoats_run_receiver_as_well_as_anywhere_it_already_did()
    {
        var directory = Path.Combine(Path.GetTempPath(), "stoat-gate-exec", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri("http://localhost:1/"), Timeout = TimeSpan.FromSeconds(2) };
            var exit = await GateExec.RunAsync(
                new GateExec.Options("epic", "suite-green", null, "http://localhost:1",
                    ["/bin/sh", "-c", "printf %s \"$BOBCAT_MONITOR_URL\" > monitors.txt"], Receiver: "http://localhost:59127"),
                http, directory, TextWriter.Null);

            exit.ShouldBe(0);
            var monitors = (await File.ReadAllTextAsync(Path.Combine(directory, "monitors.txt"))).Split(',');
            monitors.ShouldContain("http://localhost:59127");
            monitors.Length.ShouldBeGreaterThan(1, "the receiver is added to the list, never put in place of it");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void the_receiver_is_5527_unless_the_environment_names_another()
    {
        parse("gate exec epic/suite-green -- x")!.Receiver.ShouldBe(RunReceiver.DefaultUrl);
        parse("gate exec epic/suite-green -- x", new() { [RunReceiver.UrlVariable] = "http://box:6000/" })!.Receiver.ShouldBe("http://box:6000");
    }

    // ------------------------------------------------------------------- stoat#154: a step's cwd, env and timeout

    [Fact]
    public void a_steps_cwd_env_and_timeout_ride_the_command_line()
    {
        var options = parse("gate exec epic/suite-green --step http --cwd src/Http --env CI_JOB_NAME=http --env A=b=c --timeout 20m -- dotnet test")!;

        options.Cwd.ShouldBe("src/Http");
        options.Env!.ShouldBe(new Dictionary<string, string> { ["A"] = "b=c", ["CI_JOB_NAME"] = "http" });
        options.Timeout.ShouldBe(TimeSpan.FromMinutes(20));
        options.Command.ShouldBe(["dotnet", "test"]);

        var bare = parse("gate exec epic/suite-green -- x")!;
        bare.Cwd.ShouldBeNull();
        bare.Env.ShouldBeNull();
        bare.Timeout.ShouldBeNull();
    }

    [Theory]
    [InlineData("gate exec epic/a --env NOEQUALS -- x")]
    [InlineData("gate exec epic/a --timeout soon -- x")]
    [InlineData("gate exec epic/a --timeout 0s -- x")]
    public void an_env_that_is_not_an_assignment_and_a_timeout_that_is_not_a_duration_are_refused(string line)
    {
        parse(line).ShouldBeNull();
    }

    // ------------------------------------------------------------------- stoat#155: a step's own run tag loses to Stoat's, and the step runs

    [Fact]
    public void an_env_setting_the_run_tag_is_taken_rather_than_refused()
    {
        // It used to exit 2. A nested runner (a Nuke target) that sets its own tag still runs; the tag Stoat stamps wins.
        parse("gate exec epic/a --step core --env BOBCAT_RUN_TAG=mine -- x")!.Env!["BOBCAT_RUN_TAG"].ShouldBe("mine");
    }

    [Fact]
    public void leading_assignments_are_read_the_way_a_shell_reads_them()
    {
        var (assigned, command) = GateExec.LeadingAssignments(["BOBCAT_RUN_TAG=inner/tag", "CI=true", "./build.sh", "Gate", "--x=1"]);

        assigned.ShouldBe([new("BOBCAT_RUN_TAG", "inner/tag"), new("CI", "true")]);
        command.ShouldBe(["./build.sh", "Gate", "--x=1"]);

        GateExec.LeadingAssignments(["dotnet", "test", "A=b"]).Assigned.ShouldBeEmpty();
        GateExec.LeadingAssignments(["--opt=1", "x"]).Assigned.ShouldBeEmpty("not a shell name before the =");
        GateExec.LeadingAssignments(["1A=b", "x"]).Assigned.ShouldBeEmpty("a name never starts with a digit");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task a_step_that_sets_its_own_run_tag_still_runs_under_stoats_and_the_replacement_is_said_once(bool inTheCommand)
    {
        var directory = Path.Combine(Path.GetTempPath(), "stoat-gate-exec", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var recording = new Recording();
            using var http = new HttpClient(recording) { BaseAddress = new Uri("http://localhost:5526/") };
            var log = new StringWriter();
            string[] script = ["/bin/sh", "-c", "printf '%s|%s' \"$BOBCAT_RUN_TAG\" \"$CI\" > tag.txt"];

            // `BOBCAT_RUN_TAG=… command` as a step's run: would spell it, or --env BOBCAT_RUN_TAG=… on the exec line.
            var options = inTheCommand
                ? new GateExec.Options("epic", "suite-green", "core", "http://localhost:5526", ["BOBCAT_RUN_TAG=nuke/inner", "CI=true", .. script])
                : new GateExec.Options("epic", "suite-green", "core", "http://localhost:5526", script,
                    Env: new Dictionary<string, string> { ["BOBCAT_RUN_TAG"] = "nuke/inner", ["CI"] = "true" });

            var exit = await GateExec.RunAsync(options, http, directory, log, TextWriter.Null);

            exit.ShouldBe(0);
            (await File.ReadAllTextAsync(Path.Combine(directory, "tag.txt"), TestContext.Current.CancellationToken)).ShouldBe("epic/suite-green/core|true");
            var said = log.ToString().Split('\n').Where(x => x.Contains("replaced")).ToList();
            said.ShouldHaveSingleItem().ShouldBe("critterstack gate exec: step core set BOBCAT_RUN_TAG=nuke/inner; replaced with epic/suite-green/core, the tag critterstack stamps");

            // The recorded command is the command as written, assignments and all, so it still matches the step's run:.
            var command = System.Text.Json.JsonDocument.Parse(recording.Bodies[0]).RootElement.GetProperty("command").GetString();
            command.ShouldBe(string.Join(' ', options.Command));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task a_step_that_sets_no_tag_of_its_own_hears_nothing_about_one()
    {
        // The tag this process inherited ({plan}/{node}) is narrowed to the step's without a word: no news.
        var log = new StringWriter();
        using var http = new HttpClient(new Recording()) { BaseAddress = new Uri("http://localhost:5526/") };

        await GateExec.RunAsync(new GateExec.Options("epic", "suite-green", "core", "http://localhost:5526", ["/bin/sh", "-c", "true"]),
            http, Path.GetTempPath(), log, TextWriter.Null);

        log.ToString().ShouldNotContain("replaced");
    }

    [Fact]
    public void the_flags_a_prompt_writes_are_the_flags_parse_reads_back()
    {
        var flags = GateExec.Flags("src/Http", new Dictionary<string, string> { ["CI_JOB_NAME"] = "http tests", ["PLAIN"] = "x" }, TimeSpan.FromMinutes(20));
        flags.ShouldBe(" --cwd src/Http --env 'CI_JOB_NAME=http tests' --env PLAIN=x --timeout 20m");
        GateExec.Flags(null, null, null).ShouldBe("");

        // Back through a shell's own splitting, the quoted value is one argument again.
        var errors = new List<string>();
        var line = Stoat.Coordination.Gates.ShellWords.Split($"gate exec epic/a --step http{flags} -- dotnet test", errors);
        errors.ShouldBeEmpty();
        var options = GateExec.Parse(line, _ => null, errors)!;
        options.Env!["CI_JOB_NAME"].ShouldBe("http tests");
        options.Cwd.ShouldBe("src/Http");
        options.Timeout.ShouldBe(TimeSpan.FromMinutes(20));
    }

    [Fact]
    public async Task the_command_runs_in_the_steps_cwd_with_its_env_and_stoat_still_stamps_the_tag()
    {
        var root = Path.Combine(Path.GetTempPath(), "stoat-gate-exec", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "src", "Http"));
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri("http://localhost:1/"), Timeout = TimeSpan.FromSeconds(2) };
            var exit = await GateExec.RunAsync(
                new GateExec.Options("epic", "suite-green", "http", "http://localhost:1",
                    ["/bin/sh", "-c", "printf '%s\\n%s\\n%s' \"$PWD\" \"$CI_JOB_NAME\" \"$BOBCAT_RUN_TAG\" > ../../seen.txt"],
                    Cwd: "src/Http",
                    // The tag in a step's env is refused by the parser; handed in anyway, Stoat's own still wins.
                    Env: new Dictionary<string, string> { ["CI_JOB_NAME"] = "http", ["BOBCAT_RUN_TAG"] = "mine/anything" }),
                http, root, TextWriter.Null);

            exit.ShouldBe(0);
            var seen = (await File.ReadAllTextAsync(Path.Combine(root, "seen.txt"))).Split('\n');
            Path.GetFullPath(seen[0]).TrimEnd(Path.DirectorySeparatorChar).ShouldEndWith(Path.Combine("src", "Http"));
            seen[1].ShouldBe("http");
            seen[2].ShouldBe("epic/suite-green/http");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task a_cwd_that_is_not_there_fails_the_run_and_says_so_in_its_tail()
    {
        var recording = new Recording();
        using var http = new HttpClient(recording) { BaseAddress = new Uri("http://localhost:5526/") };
        var log = new StringWriter();

        var exit = await GateExec.RunAsync(new GateExec.Options("epic", "suite-green", "http", "http://localhost:5526", ["/bin/sh", "-c", "true"], Cwd: "src/Nowhere"),
            http, Path.GetTempPath(), log);

        exit.ShouldBe(127);
        log.ToString().ShouldContain("cwd 'src/Nowhere' is not a directory under");
        System.Text.Json.JsonDocument.Parse(recording.Bodies[1]).RootElement.GetProperty("outputTail").GetString()!.ShouldContain("cwd 'src/Nowhere' is not a directory");
    }

    [Fact]
    public async Task a_command_past_its_timeout_is_killed_and_its_finish_says_the_limit()
    {
        var recording = new Recording();
        using var http = new HttpClient(recording) { BaseAddress = new Uri("http://localhost:5526/") };
        var log = new StringWriter();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var exit = await GateExec.RunAsync(
            new GateExec.Options("epic", "suite-green", "slow", "http://localhost:5526", ["/bin/sh", "-c", "echo started; sleep 30; echo never"], Timeout: TimeSpan.FromSeconds(1)),
            http, Path.GetTempPath(), log, new StringWriter());

        exit.ShouldBe(GateExec.TimeoutExitCode);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20), "the sleep was killed, not waited out");
        log.ToString().ShouldContain("exceeded its 1s timeout — killed");
        log.ToString().ShouldMatch(@"critterstack: step slow for epic/suite-green finished: timed out \(limit 1s\) after \d+s, exit code 124 — recorded");

        var finish = System.Text.Json.JsonDocument.Parse(recording.Bodies[1]).RootElement;
        finish.GetProperty("exitCode").GetInt32().ShouldBe(GateExec.TimeoutExitCode);
        finish.GetProperty("timeoutSeconds").GetDouble().ShouldBe(1);
        finish.GetProperty("outputTail").GetString()!.ShouldContain("started");
        finish.GetProperty("outputTail").GetString()!.ShouldNotContain("never");
    }

    [Fact]
    public async Task a_command_that_finishes_inside_its_timeout_is_an_ordinary_run()
    {
        var recording = new Recording();
        using var http = new HttpClient(recording) { BaseAddress = new Uri("http://localhost:5526/") };

        var exit = await GateExec.RunAsync(
            new GateExec.Options("epic", "suite-green", "quick", "http://localhost:5526", ["/bin/sh", "-c", "exit 0"], Timeout: TimeSpan.FromMinutes(5)),
            http, Path.GetTempPath(), TextWriter.Null);

        exit.ShouldBe(0);
        System.Text.Json.JsonDocument.Parse(recording.Bodies[1]).RootElement.TryGetProperty("timeoutSeconds", out var limit).ShouldBeTrue();
        limit.ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }
}
