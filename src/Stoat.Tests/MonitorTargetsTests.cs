using Shouldly;
using Stoat.Console.Hosting;
using Stoat.Coordination.Bobcat;

namespace Stoat.Tests;

/// <summary>
/// stoat#128: what Stoat hands a launched process as <c>BOBCAT_MONITOR_URL</c> — whatever it already
/// had, plus Stoat's own run receiver, so a run reaches <c>bobcat ui</c> on 5525 and Stoat on 5527.
/// </summary>
public class MonitorTargetsTests
{
    private const string Receiver = "http://localhost:5527";

    [Fact]
    public void nothing_set_means_bobcat_ui_and_the_receiver()
    {
        // Setting the variable replaces a publisher's 5525 default, so the default has to be stated.
        MonitorTargets.Compose(null, Receiver).ShouldBe("http://localhost:5525,http://localhost:5527");
        MonitorTargets.Compose("  ", Receiver).ShouldBe("http://localhost:5525,http://localhost:5527");
    }

    [Fact]
    public void what_a_person_set_is_kept_and_the_receiver_appended()
    {
        MonitorTargets.Compose("http://ci-console:7000", Receiver).ShouldBe("http://ci-console:7000,http://localhost:5527");
        MonitorTargets.Compose("http://a:1; http://b:2", Receiver).ShouldBe("http://a:1,http://b:2,http://localhost:5527");
    }

    [Fact]
    public void the_receiver_is_never_listed_twice()
    {
        // run-plan's agent inherits the list and then runs `stoat gate exec`, which composes again.
        var once = MonitorTargets.Compose(null, Receiver);
        MonitorTargets.Compose(once, Receiver).ShouldBe(once);
        MonitorTargets.Compose("http://localhost:5527/", Receiver).ShouldBe("http://localhost:5527");
    }

    [Fact]
    public void a_resident_runner_gets_the_receiver_first_because_it_takes_commands_from_the_first_url()
    {
        MonitorTargets.Compose(null, Receiver, receiverFirst: true).ShouldBe("http://localhost:5527,http://localhost:5525");
        MonitorTargets.Compose("http://localhost:5525,http://localhost:5527", Receiver, receiverFirst: true)
            .ShouldBe("http://localhost:5527,http://localhost:5525");
    }

    [Fact]
    public void apply_keeps_what_the_process_inherited()
    {
        var environment = new Dictionary<string, string?> { [MonitorTargets.Variable] = "http://elsewhere:9" };
        MonitorTargets.Apply(environment, Receiver, checkout: null);
        environment[MonitorTargets.Variable].ShouldBe("http://elsewhere:9,http://localhost:5527");
    }

    [Theory]
    [InlineData("0.60.4", true)]
    [InlineData("0.41.0", true)]
    [InlineData("0.60.5", false)]
    [InlineData("0.61.0-alpha.1", false)]
    [InlineData("1.0.0", false)]
    public void a_checkout_pinning_a_bobcat_that_reads_one_url_gets_the_receiver_alone(string version, bool single)
    {
        var checkout = Directory.CreateTempSubdirectory("stoat-monitor-targets").FullName;
        Directory.CreateDirectory(Path.Combine(checkout, ".git"));
        try
        {
            File.WriteAllText(Path.Combine(checkout, "Directory.Packages.props"),
                $"""<Project><ItemGroup><PackageVersion Include="Bobcat.Xunit" Version="{version}" /></ItemGroup></Project>""");

            MonitorTargets.PinnedBobcat(checkout).ShouldBe(Version.Parse(version.Split('-')[0]));
            MonitorTargets.For(null, Receiver, checkout)
                .ShouldBe(single ? Receiver : "http://localhost:5525,http://localhost:5527");
        }
        finally
        {
            Directory.Delete(checkout, recursive: true);
        }
    }

    [Fact]
    public void a_pin_in_a_project_file_counts_and_a_property_version_does_not()
    {
        var checkout = Directory.CreateTempSubdirectory("stoat-monitor-targets").FullName;
        File.WriteAllText(Path.Combine(checkout, ".git"), "gitdir: elsewhere"); // a worktree's .git is a file
        try
        {
            var project = Directory.CreateDirectory(Path.Combine(checkout, "src", "Specs")).FullName;
            File.WriteAllText(Path.Combine(project, "Specs.csproj"),
                """<Project><ItemGroup><PackageReference Version="$(BobcatVersion)" Include="Bobcat" /></ItemGroup></Project>""");
            MonitorTargets.PinnedBobcat(checkout).ShouldBeNull();

            File.WriteAllText(Path.Combine(project, "Specs.csproj"),
                """<Project><ItemGroup><PackageReference Version="0.50.0" Include="Bobcat" /><PackageReference Include="Bobcatty" Version="0.1.0" /></ItemGroup></Project>""");
            MonitorTargets.PinnedBobcat(checkout).ShouldBe(new Version(0, 50, 0));
        }
        finally
        {
            Directory.Delete(checkout, recursive: true);
        }
    }

    [Fact]
    public void a_directory_in_no_git_checkout_is_not_walked()
    {
        var loose = Directory.CreateTempSubdirectory("stoat-monitor-targets").FullName;
        try
        {
            File.WriteAllText(Path.Combine(loose, "Directory.Packages.props"),
                """<Project><ItemGroup><PackageVersion Include="Bobcat" Version="0.50.0" /></ItemGroup></Project>""");
            // Unless the temp directory itself sits in a checkout, which it does not on any box that runs these.
            MonitorTargets.PinnedBobcat(loose).ShouldBeNull();
        }
        finally
        {
            Directory.Delete(loose, recursive: true);
        }
    }

    [Fact]
    public void the_receiver_resolves_from_the_one_variable_both_sides_read()
    {
        RunReceiver.Resolve(_ => null).ShouldBe("http://localhost:5527");
        RunReceiver.Resolve(name => name == RunReceiver.UrlVariable ? "http://box:6000/" : null).ShouldBe("http://box:6000");
    }
}
