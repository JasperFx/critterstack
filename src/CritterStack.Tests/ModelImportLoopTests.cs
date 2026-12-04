using System.Text.Json;
using JasperFx.CommandLine;
using Shouldly;
using CritterStack.ModelImport;

namespace CritterStack.Tests;

/// <summary>
/// <c>critterstack model import</c> runs the Event Model loop from one place (critterstack#6): the import, then the
/// application's own <c>write-specs</c> and <c>scaffold</c> as child processes, stopping at the first that fails with its
/// exit code. The children are faked here (<see cref="ChildRunner"/>); critterstack references no Wolverine to run them.
/// </summary>
public class ModelImportLoopTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("critterstack-model-").FullName;
    private readonly List<(ChildCommand Command, bool Capture)> _ran = [];

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private string app => Path.Combine(_directory, "App");

    private static ModelInput parse(params string[] args)
        => (ModelInput)new ModelCommand().Usages.BuildInput(new Queue<string>(args), new ActivatorCommandCreator());

    private ModelInput shop(params string[] flags) => parse(["import", ImportEventModelCommandTests.Board("shop.yaml"), "--project", app, .. flags]);

    private ChildRunner answering(params (string Step, ChildResult Result)[] answers) => (command, capture, _) =>
    {
        _ran.Add((command, capture));
        var answer = answers.FirstOrDefault(x => x.Step == command.Step);
        return Task.FromResult(answer.Result ?? new ChildResult(0, capture ? "" : null, null));
    };

    private async Task<(int Code, string Output, string Error)> run(ModelInput input, ChildRunner runner)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await ModelLoop.RunAsync(input, runner, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void the_verb_is_model_import_and_takes_every_import_flag()
    {
        CommandFactory.CommandNameFor(typeof(ModelCommand)).ShouldBe("model");

        var flags = ImportEventModelCommandTests.FlagsOf(typeof(ModelCommand)).Select(x => x.Long).ToList();
        ImportEventModelCommandTests.FlagsOf(typeof(ImportEventModelCommand)).Select(x => x.Long)
            .Concat(["--project", "--store", "--acts", "--dry-run"]).Except(flags).ShouldBeEmpty();
    }

    [Fact]
    public void the_command_line_parses_the_verb_the_board_and_the_flags()
    {
        var input = parse("import", "board.json", "-p", "src/App", "--store", "marten", "--chapter", "A", "B", "--dry-run");

        input.Action.ShouldBe("import");
        input.FilePath.ShouldBe("board.json");
        input.ProjectFlag.ShouldBe("src/App");
        input.StoreFlag.ShouldBe("marten");
        input.ChapterFlag.ShouldBe(["A", "B"]);
        input.DryRunFlag.ShouldBeTrue();
    }

    [Fact]
    public async Task import_then_write_specs_then_scaffold_each_in_the_application()
    {
        var (code, output, error) = await run(shop("--chapter", "Ordering", "--store", "marten"), answering());

        code.ShouldBe(0, error);
        File.Exists(Path.Combine(app, "Features", "Ordering", "PlaceOrder.cs")).ShouldBeTrue();

        _ran.Select(x => x.Command.Step).ShouldBe([ModelLoop.WriteSpecsStep, ModelLoop.ScaffoldStep]);
        _ran.ShouldAllBe(x => !x.Capture);

        _ran[0].Command.FileName.ShouldBe("dotnet");
        _ran[0].Command.Arguments.ShouldBe(
        [
            "run", "--project", app, "--", "write-specs", ImportEventModelCommandTests.Board("shop.yaml"),
            "--out", app, "--chapter", "Ordering", "--store", "marten"
        ]);
        _ran[1].Command.Arguments.ShouldBe(["run", "--project", app, "--", "scaffold"]);

        output.ShouldContain("==> 1/3 critterstack import-event-model");
        output.ShouldContain("==> 2/3 dotnet run --project");
        output.ShouldContain("==> 3/3 dotnet run --project");
        output.ShouldContain("import, write-specs and scaffold all passed");
    }

    [Fact]
    public async Task write_specs_takes_the_import_flags_as_they_were_given()
    {
        await run(shop("-m", "Shop", "-n", "Shop.Core", "-o", Path.Combine(_directory, "Out"), "--aggregate", "CancelOrder=Order",
            "--starts-stream", "PlaceOrder=Order", "--single-definition", "--strong-typed-ids", "--force", "--acts", "http"), answering());

        var arguments = _ran[0].Command.Arguments;
        arguments.ShouldBe(
        [
            "run", "--project", app, "--", "write-specs", ImportEventModelCommandTests.Board("shop.yaml"),
            "--model", "Shop", "--namespace", "Shop.Core", "--out", Path.Combine(_directory, "Out"),
            "--aggregate", "CancelOrder=Order", "--starts-stream", "PlaceOrder=Order", "--single-definition", "--strong-typed-ids",
            "--acts", "http", "--force"
        ]);
        File.Exists(Path.Combine(_directory, "Out", "Features", "Ordering", "PlaceOrder.cs")).ShouldBeTrue();
    }

    [Fact]
    public void the_import_step_pushes_under_the_source_it_was_given_and_write_specs_is_told_nothing_of_it()
    {
        var input = shop("--url", "http://console.test", "--source", "wallet-board");

        ModelLoop.ImportFor(input).SourceFlag.ShouldBe("wallet-board");
        ModelLoop.ImportDisplay(ModelLoop.ImportFor(input)).ShouldContain("--url http://console.test --source wallet-board");
        ModelLoop.ChildrenFor(input, _directory).SelectMany(x => x.Arguments).ShouldNotContain("--source");
    }

    [Fact]
    public async Task a_failing_write_specs_stops_the_loop_with_its_exit_code()
    {
        var (code, _, error) = await run(shop(), answering((ModelLoop.WriteSpecsStep, new ChildResult(3, null, null))));

        code.ShouldBe(3);
        _ran.Select(x => x.Command.Step).ShouldBe([ModelLoop.WriteSpecsStep]);
        error.ShouldContain("write-specs failed with exit code 3; the steps after it did not run");
    }

    [Fact]
    public async Task a_failing_scaffold_is_the_loops_exit_code()
    {
        var (code, _, error) = await run(shop(), answering((ModelLoop.ScaffoldStep, new ChildResult(2, null, null))));

        code.ShouldBe(2);
        error.ShouldContain("scaffold failed with exit code 2");
    }

    [Fact]
    public async Task a_failing_import_runs_neither_of_the_applications_commands()
    {
        var input = parse("import", Path.Combine(_directory, "nope.yaml"), "--project", app);

        var (code, _, error) = await run(input, answering());

        code.ShouldBe(1);
        _ran.ShouldBeEmpty();
        error.ShouldContain("No file at");
        error.ShouldContain("import failed with exit code 1");
    }

    [Fact]
    public async Task no_project_is_refused_and_nothing_runs()
    {
        var (code, _, error) = await run(parse("import", ImportEventModelCommandTests.Board("shop.yaml")), answering());

        code.ShouldBe(1);
        error.ShouldContain("--project <app>");
        _ran.ShouldBeEmpty();
        Directory.Exists(app).ShouldBeFalse();
    }

    [Fact]
    public async Task a_dry_run_says_the_three_steps_and_runs_and_writes_nothing()
    {
        var (code, output, _) = await run(shop("--store", "fisher", "--dry-run"), answering());

        code.ShouldBe(0);
        _ran.ShouldBeEmpty();
        Directory.Exists(app).ShouldBeFalse();

        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimEnd('\r')).ToList();
        lines[1].ShouldStartWith("  1. critterstack import-event-model ");
        lines[2].ShouldStartWith($"  2. dotnet run --project {app} -- write-specs ");
        lines[2].ShouldEndWith("--store fisher");
        lines[3].ShouldBe($"  3. dotnet run --project {app} -- scaffold");
    }

    [Fact]
    public async Task a_dry_run_with_json_is_the_plan_as_json()
    {
        var (_, output, _) = await run(shop("--dry-run", "--json"), answering());

        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("dryRun").GetBoolean().ShouldBeTrue();
        json.RootElement.GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("step").GetString())
            .ShouldBe([ModelLoop.ImportStep, ModelLoop.WriteSpecsStep, ModelLoop.ScaffoldStep]);
    }

    [Fact]
    public async Task json_hands_json_to_each_step_and_gathers_their_reports_into_one()
    {
        var specs = "  Determining projects to restore...\n{\n  \"callouts\": [],\n  \"report\": [\"wrote 1 spec\"]\n}\n";
        var (code, output, _) = await run(shop("--json"), answering(
            (ModelLoop.WriteSpecsStep, new ChildResult(0, specs, "")),
            (ModelLoop.ScaffoldStep, new ChildResult(0, "{\"notices\": []}", ""))));

        code.ShouldBe(0);
        _ran.ShouldAllBe(x => x.Capture && x.Command.Arguments.Last() == "--json");

        using var json = JsonDocument.Parse(output);
        var root = json.RootElement;
        root.GetProperty("exitCode").GetInt32().ShouldBe(0);
        root.GetProperty("failedStep").ValueKind.ShouldBe(JsonValueKind.Null);

        var steps = root.GetProperty("steps").EnumerateArray().ToList();
        steps.Select(x => x.GetProperty("step").GetString()).ShouldBe([ModelLoop.ImportStep, ModelLoop.WriteSpecsStep, ModelLoop.ScaffoldStep]);
        steps[0].GetProperty("output").GetProperty("model").GetString().ShouldBe("Shop");
        steps[0].GetProperty("output").GetProperty("callouts").GetArrayLength().ShouldBe(3);
        steps[1].GetProperty("output").GetProperty("report")[0].GetString().ShouldBe("wrote 1 spec");
        steps[2].GetProperty("output").GetProperty("notices").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task json_names_the_failing_step_and_keeps_what_it_printed()
    {
        var (code, output, _) = await run(shop("--json"), answering(
            (ModelLoop.WriteSpecsStep, new ChildResult(1, "error CS0246: The type 'Order' could not be found", "build failed"))));

        code.ShouldBe(1);
        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("failedStep").GetString().ShouldBe(ModelLoop.WriteSpecsStep);
        var failed = json.RootElement.GetProperty("steps")[1];
        failed.GetProperty("exitCode").GetInt32().ShouldBe(1);
        failed.GetProperty("output").GetString().ShouldContain("CS0246");
        failed.GetProperty("error").GetString().ShouldBe("build failed");
    }

    [Fact]
    public void a_csproj_names_its_directory_and_a_directory_names_itself()
    {
        ModelLoop.ProjectDirectoryOf(Path.Combine(_directory, "App", "App.csproj")).ShouldBe(app);
        ModelLoop.ProjectDirectoryOf(app).ShouldBe(app);
    }

    [Fact]
    public void an_argument_with_a_space_is_quoted_where_the_command_is_shown()
    {
        new ChildCommand("x", "dotnet", ["run", "--project", "/my code/App"], "").Display
            .ShouldBe("dotnet run --project '/my code/App'");
    }

    [Fact]
    public async Task the_exit_code_through_the_command_line_is_the_failing_steps()
    {
        (await ModelCommand.RunAsync(["model", "import", Path.Combine(_directory, "nope.yaml"), "--project", app])).ShouldBe(1);
        (await ModelCommand.RunAsync(["model", "frobnicate", "board.yaml"])).ShouldBe(2);
        (await ModelCommand.RunAsync(["model", "plan", Path.Combine(_directory, "nope.json")])).ShouldBe(1);
    }

    [Fact]
    public async Task a_real_child_process_is_captured_when_asked()
    {
        var result = await ModelLoop.RunChildAsync(new ChildCommand("x", "dotnet", ["--version"], _directory), capture: true, CancellationToken.None);

        result.ExitCode.ShouldBe(0);
        result.Output!.Trim().ShouldNotBeEmpty();
    }
}
