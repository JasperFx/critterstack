using Shouldly;
using Stoat.Coordination.Runners;

namespace Stoat.Tests;

/// <summary>
/// stoat#85: when <c>stoat runner</c> builds, launches, kills and reports. Each rule refuses a
/// specific wrong answer, and the test is named for it.
/// </summary>
public class RunnerSupervisorTests
{
    private static RunnerSupervisor running()
    {
        var supervisor = new RunnerSupervisor();
        supervisor.Start();
        supervisor.BuildFinished(true, null);
        return supervisor;
    }

    [Fact]
    public void it_starts_by_saying_it_is_rebuilding_and_building()
    {
        new RunnerSupervisor().Start().ShouldBe([new SupervisorEffect.Report(RunnerWire.Rebuilding, null), new SupervisorEffect.Build()]);
    }

    [Fact]
    public void a_good_build_launches()
    {
        var supervisor = new RunnerSupervisor();
        supervisor.Start();

        supervisor.BuildFinished(true, null).ShouldBe([new SupervisorEffect.Launch()]);
        supervisor.State.ShouldBe(RunnerSupervisor.Phase.Running);
    }

    [Fact]
    public void a_failed_build_is_reported_and_nothing_is_launched()
    {
        var supervisor = new RunnerSupervisor();
        supervisor.Start();

        supervisor.BuildFinished(false, "CS1002: ; expected").ShouldBe(
            [new SupervisorEffect.Report(RunnerWire.BuildFailed, "CS1002: ; expected")]);
        supervisor.State.ShouldBe(RunnerSupervisor.Phase.Waiting);
    }

    [Fact]
    public void a_change_while_running_kills_the_runner_before_it_builds()
    {
        // The build would fail on the runner's locked assemblies otherwise.
        running().FilesChanged().ShouldBe(
            [new SupervisorEffect.Report(RunnerWire.Rebuilding, null), new SupervisorEffect.Kill(), new SupervisorEffect.Build()]);
    }

    [Fact]
    public void a_change_during_a_build_is_never_launched_as_stale_code()
    {
        var supervisor = new RunnerSupervisor();
        supervisor.Start();

        supervisor.FilesChanged().ShouldBeEmpty();

        // The build that was in flight succeeded — but it is older than what is on disk.
        supervisor.BuildFinished(true, null).ShouldBe([new SupervisorEffect.Build()]);
        supervisor.BuildFinished(true, null).ShouldBe([new SupervisorEffect.Launch()]);
    }

    [Fact]
    public void a_change_during_a_failing_build_builds_again_rather_than_reporting_a_failure_already_fixed()
    {
        var supervisor = new RunnerSupervisor();
        supervisor.Start();
        supervisor.FilesChanged();

        supervisor.BuildFinished(false, "old error").ShouldBe([new SupervisorEffect.Build()]);
    }

    [Fact]
    public void after_a_failed_build_the_next_edit_rebuilds()
    {
        var supervisor = new RunnerSupervisor();
        supervisor.Start();
        supervisor.BuildFinished(false, "broken");

        supervisor.FilesChanged().ShouldBe([new SupervisorEffect.Report(RunnerWire.Rebuilding, null), new SupervisorEffect.Build()]);
    }

    [Fact]
    public void a_restart_exit_relaunches_at_once_without_waiting_for_a_file_change()
    {
        // Exactly what dotnet watch would not do: it waits for an edit.
        var supervisor = running();
        supervisor.RunnerExited(RunnerWire.RestartExitCode, registered: true).ShouldBe([new SupervisorEffect.Launch()]);
        supervisor.State.ShouldBe(RunnerSupervisor.Phase.Running);
    }

    [Fact]
    public void bobcats_restart_exit_of_0_relaunches_a_runner_that_registered()
    {
        // Bobcat 0.29.0 exits 0 after a restart command.
        var supervisor = running();
        supervisor.RunnerExited(0, registered: true).ShouldBe([new SupervisorEffect.Launch()]);
    }

    [Fact]
    public void a_project_that_never_went_resident_is_not_relaunched_into_running_its_suite_forever()
    {
        // A suite on BobcatRunner.Run (no resident mode in 0.29.0) runs every spec and exits 0.
        var supervisor = running();

        var report = supervisor.RunnerExited(0, registered: false).ShouldHaveSingleItem().ShouldBeOfType<SupervisorEffect.Report>();

        report.State.ShouldBe(RunnerWire.Exited);
        report.Detail.ShouldContain("without registering");
        supervisor.State.ShouldBe(RunnerSupervisor.Phase.Waiting);
    }

    [Fact]
    public void a_crash_is_never_relaunched_into_a_loop()
    {
        var supervisor = running();

        var effects = supervisor.RunnerExited(1, registered: true);

        effects.ShouldHaveSingleItem().ShouldBeOfType<SupervisorEffect.Report>().State.ShouldBe(RunnerWire.Exited);
        supervisor.State.ShouldBe(RunnerSupervisor.Phase.Waiting);

        // And an edit is what brings it back.
        supervisor.FilesChanged().ShouldContain(new SupervisorEffect.Build());
    }

    [Fact]
    public void an_exit_while_not_running_is_ignored()
    {
        // The command never reports an exit it caused, but a late one must not relaunch anything.
        var supervisor = new RunnerSupervisor();
        supervisor.Start();
        supervisor.RunnerExited(RunnerWire.RestartExitCode, registered: true).ShouldBeEmpty();
    }
}

public class RunnerCheckoutTests
{
    [Fact]
    public void a_project_keeps_its_runner_id_across_starts_and_no_two_projects_or_worktrees_share_one()
    {
        RunnerCheckout.RunnerIdFor("/code/stoat", "/code/stoat/src/Stoat.Specs/Stoat.Specs.csproj")
            .ShouldBe(RunnerCheckout.RunnerIdFor("/code/stoat/", "/code/stoat/src/Stoat.Specs/Stoat.Specs.csproj"));
        RunnerCheckout.RunnerIdFor("/code/stoat", "/code/stoat/src/Stoat.Specs/Stoat.Specs.csproj").ShouldStartWith("stoat-stoat-specs-");

        // Two suites in one repository: found live, when both got the checkout's id.
        RunnerCheckout.RunnerIdFor("/code/stoat", "/code/stoat/src/Stoat.Specs/Stoat.Specs.csproj")
            .ShouldNotBe(RunnerCheckout.RunnerIdFor("/code/stoat", "/code/stoat/src/Stoat.ProjectedSpecs/Stoat.ProjectedSpecs.csproj"));

        // Two worktrees of one repository.
        RunnerCheckout.RunnerIdFor("/code/a/stoat", "/code/a/stoat/Specs.csproj")
            .ShouldNotBe(RunnerCheckout.RunnerIdFor("/code/b/stoat", "/code/b/stoat/Specs.csproj"));
    }

    [Fact]
    public void a_folder_with_two_projects_is_refused_by_name_rather_than_guessed()
    {
        var (project, error) = RunnerCheckout.ResolveProject("/code/x", _ => ["/code/x/A.csproj", "/code/x/B.csproj"]);
        project.ShouldBeNull();
        error.ShouldContain("A.csproj, B.csproj");

        RunnerCheckout.ResolveProject("/code/x", _ => ["/code/x/A.csproj"]).Project.ShouldBe("/code/x/A.csproj");
        RunnerCheckout.ResolveProject("/code/x/B.csproj", _ => throw new InvalidOperationException()).Project.ShouldBe("/code/x/B.csproj");
        RunnerCheckout.ResolveProject("/code/x", _ => []).Error.ShouldContain("no .csproj");
    }

    [Fact]
    public void an_agents_worktree_is_recognised_by_where_it_is_or_by_run_plans_branch()
    {
        RunnerCheckout.IsAgentCheckout("/code/stoat/.claude/worktrees/brave-x", "claude/brave-x").ShouldBeTrue();
        RunnerCheckout.IsAgentCheckout("/code/crittercrush-book", "stoat/appointments/book").ShouldBeTrue();
        RunnerCheckout.IsAgentCheckout("/code/stoat", "main").ShouldBeFalse();
    }

    [Fact]
    public void build_output_and_editor_files_never_trigger_a_rebuild()
    {
        // A build writing its own output would otherwise trigger the next build, forever.
        RunnerCheckout.Counts("src/App/bin/Debug/net10.0/App.dll").ShouldBeFalse();
        RunnerCheckout.Counts("src/App/obj/project.assets.json").ShouldBeFalse();
        RunnerCheckout.Counts(".git/index").ShouldBeFalse();
        RunnerCheckout.Counts("src/App/Program.cs.swp").ShouldBeFalse();
        RunnerCheckout.Counts("src/App/.Program.cs.kate-swp").ShouldBeFalse();

        RunnerCheckout.Counts("src/App/Program.cs").ShouldBeTrue();
        RunnerCheckout.Counts("src/App.Specs/Features/Booking.feature").ShouldBeTrue();
    }

    [Fact]
    public void the_runner_this_launch_started_is_found_by_its_id_or_by_its_checkout_but_never_an_older_one()
    {
        var launched = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);

        // Bobcat 0.29.0 mints its own id: the checkout and the time are what tie it to this launch.
        RunnerCheckout.IsThisLaunch("a1b2", "/code/stoat", launched.AddSeconds(3), "stoat-1234", "/code/stoat", launched).ShouldBeTrue();
        RunnerCheckout.IsThisLaunch("stoat-1234", "/elsewhere", launched.AddSeconds(3), "stoat-1234", "/code/stoat", launched).ShouldBeTrue();

        // The previous process's registration is not this launch's.
        RunnerCheckout.IsThisLaunch("a1b2", "/code/stoat", launched.AddMinutes(-5), "stoat-1234", "/code/stoat", launched).ShouldBeFalse();
        RunnerCheckout.IsThisLaunch("a1b2", "/code/other", launched.AddSeconds(3), "stoat-1234", "/code/stoat", launched).ShouldBeFalse();

        // macOS names one temp folder two ways.
        RunnerCheckout.IsThisLaunch("a1b2", "/private/var/folders/x/specs", launched, "s", "/var/folders/x/specs/", launched).ShouldBeTrue();
    }

    [Fact]
    public void a_failed_build_is_summed_up_by_its_first_errors()
    {
        RunnerCheckout.BuildFailureDetail([
            "  Determining projects to restore...",
            "/code/x/A.cs(3,1): error CS1002: ; expected [/code/x/A.csproj]",
            "/code/x/A.cs(3,1): error CS1002: ; expected [/code/x/A.csproj]",
            "Build FAILED.",
        ]).ShouldBe("/code/x/A.cs(3,1): error CS1002: ; expected [/code/x/A.csproj]");
    }
}

public class ResidentHostTests
{
    [Fact]
    public void a_gherkin_suite_goes_resident_itself_and_a_projected_one_beside_its_test_framework()
    {
        // Stoat.Specs: BobcatRunner.Run, resident since bobcat#398.
        RunnerCheckout.HostFor("""
            <ItemGroup><PackageReference Include="Bobcat" /><PackageReference Include="Bobcat.Alba" /></ItemGroup>
            """).ShouldBe(ResidentHost.InProcess);

        // A Gherkin suite on the MTP host.
        RunnerCheckout.HostFor("""<PackageReference Include="Bobcat.Mtp" Version="0.30.0" />""").ShouldBe(ResidentHost.InProcess);

        // Stoat.ProjectedSpecs: xUnit owns the entry point (bobcat#399).
        RunnerCheckout.HostFor("""
            <PackageReference Include="xunit.v3" PrivateAssets="all" /><PackageReference Include="Bobcat.Xunit" />
            """).ShouldBe(ResidentHost.OutOfProcess);
        RunnerCheckout.HostFor("""<PackageReference Include="TUnit.Engine" />""").ShouldBe(ResidentHost.OutOfProcess);

        // A name that merely starts like one is not one.
        RunnerCheckout.HostFor("""<PackageReference Include="xunitish" />""").ShouldBe(ResidentHost.InProcess);
    }
}
