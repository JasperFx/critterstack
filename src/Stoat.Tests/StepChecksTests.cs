using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Gates;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#122: a gate step's command is checked twice — against what <c>stoat gate exec</c> recorded running,
/// and, when it is written, against the plan's checkout. Each refusal has a test named for it.
/// </summary>
public class StepChecksTests : IDisposable
{
    private readonly string _checkout = Path.Combine(Path.GetTempPath(), "stoat-step-checks", Guid.NewGuid().ToString("N"));

    public StepChecksTests() => Directory.CreateDirectory(_checkout);

    public void Dispose() => Directory.Delete(_checkout, recursive: true);

    private void project(string path, string body)
    {
        var file = Path.Combine(_checkout, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"<Project Sdk=\"Microsoft.NET.Sdk\">{body}</Project>");
    }

    private const string XunitOnNet10 =
        "<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"xunit.v3\" Version=\"4.0.2\" /></ItemGroup>";

    private static PlanNode gate(params (string Id, string Run)[] steps) => new()
    {
        Id = "pass-safety", Kind = PlanNodeKind.TestRunGate, Title = "Pass safety", DependsOn = [],
        Steps = steps.Select(x => new GateStep(x.Id, null, x.Run)).ToList()
    };

    // ------------------------------------------------------------------- the command that ran

    [Theory]
    [InlineData("dotnet test --project src/Http.Tests -f net9.0", "dotnet test --project src/Http.Tests -f net9.0", true)]
    [InlineData("dotnet test  --project   src/Http.Tests", "dotnet test --project src/Http.Tests", true)]
    [InlineData("dotnet test --filter-class '*Outbox Tests'", "dotnet test --filter-class *Outbox Tests", true)]
    [InlineData("dotnet test --project src/Http.Tests -f net9.0", "dotnet test --project src/Http.Tests -f net10.0", false)]
    [InlineData("dotnet test --project src/Http.Tests", "dotnet test --project src/Http.Tests --filter-class *Smoke", false)]
    [InlineData(null, "anything at all", true)]
    public void a_command_matches_its_declaration_word_for_word(string? declared, string ran, bool matches)
    {
        GateCommands.Matches(declared, ran).ShouldBe(matches);
    }

    // ------------------------------------------------------------------- the step when it is written

    [Fact]
    public void a_step_asking_a_framework_its_project_does_not_target_is_warned()
    {
        project("src/Http/Wolverine.Http.Tests/Wolverine.Http.Tests.csproj", XunitOnNet10);

        StepChecks.For(gate(("http", "dotnet test --project src/Http/Wolverine.Http.Tests/ -f net9.0")), _checkout)
            .ShouldHaveSingleItem().ShouldBe("pass-safety/http: src/Http/Wolverine.Http.Tests/Wolverine.Http.Tests.csproj targets net10.0, not net9.0");
    }

    [Fact]
    public void a_good_step_is_not_warned()
    {
        project("src/CoreTests/CoreTests.csproj",
            "<PropertyGroup><TargetFrameworks>net9.0;net10.0</TargetFrameworks></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" /></ItemGroup>");

        StepChecks.For(gate(("core", "dotnet test --project src/CoreTests/CoreTests.csproj -f net9.0"), ("all", "dotnet build")), _checkout).ShouldBeEmpty();
    }

    [Fact]
    public void a_missing_project_and_a_project_with_no_tests_are_warned()
    {
        // The overnight multi-tenant-outbox steps named web apps with no tests: `dotnet test` runs nothing and passes.
        project("src/Samples/MultiTenantedEfCoreWithPostgreSQL/MultiTenantedEfCoreWithPostgreSQL.csproj",
            "<PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>");

        var warnings = StepChecks.For(gate(
            ("web", "dotnet test --project src/Samples/MultiTenantedEfCoreWithPostgreSQL"),
            ("gone", "dotnet test --project src/Nowhere/Nowhere.Tests")), _checkout);

        warnings.ShouldBe([
            "pass-safety/web: src/Samples/MultiTenantedEfCoreWithPostgreSQL/MultiTenantedEfCoreWithPostgreSQL.csproj does not look like a test project (no test framework reference) — `dotnet test` would run nothing",
            $"pass-safety/gone: 'src/Nowhere/Nowhere.Tests' is not a project in {_checkout}"]);
    }

    [Fact]
    public void the_framework_and_test_markers_come_from_directory_build_props_too()
    {
        File.WriteAllText(Path.Combine(_checkout, "Directory.Build.props"),
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><UseMicrosoftTestingPlatformRunner>true</UseMicrosoftTestingPlatformRunner></PropertyGroup></Project>");
        project("src/Stoat.Tests/Stoat.Tests.csproj", "");

        StepChecks.For(gate(("unit", "dotnet test --project src/Stoat.Tests/ -f net9.0")), _checkout)
            .ShouldHaveSingleItem().ShouldEndWith("targets net10.0, not net9.0");
    }

    [Fact]
    public void a_framework_built_from_a_property_is_not_second_guessed()
    {
        project("src/Tests/Tests.csproj",
            "<PropertyGroup><TargetFrameworks>$(StoatFrameworks)</TargetFrameworks></PropertyGroup><ItemGroup><PackageReference Include=\"NUnit\" /></ItemGroup>");

        StepChecks.For(gate(("t", "dotnet test --project src/Tests -f net8.0")), _checkout).ShouldBeEmpty();
    }

    [Fact]
    public void no_checkout_never_blocks_authoring()
    {
        StepChecks.For(gate(("http", "dotnet test --project src/Http.Tests -f net9.0")), null).ShouldBeEmpty();
        PlanCheckouts.For("outbox", null, null).ShouldBeNull();
        PlanCheckouts.For("outbox", null, "/no/such/checkout").ShouldBeNull();
        PlanCheckouts.For("outbox", null, _checkout).ShouldBe(_checkout);
    }

    [Fact]
    public void a_steps_project_is_looked_for_from_its_cwd()
    {
        // stoat#154: the command runs in the step's cwd, so that is where its relative project path starts.
        project("src/Http/Wolverine.Http.Tests/Wolverine.Http.Tests.csproj", XunitOnNet10);
        var node = gate(("http", "dotnet test --project Wolverine.Http.Tests -f net9.0")) with
        {
            Steps = [new GateStep("http", null, "dotnet test --project Wolverine.Http.Tests -f net9.0", Cwd: "src/Http")]
        };

        StepChecks.For(node, _checkout).ShouldHaveSingleItem().ShouldEndWith("targets net10.0, not net9.0");
        StepChecks.For(gate(("http", "dotnet test --project Wolverine.Http.Tests -f net9.0")), _checkout)
            .ShouldHaveSingleItem().ShouldStartWith("pass-safety/http: 'Wolverine.Http.Tests' is not a project in");
    }
}
