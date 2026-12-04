using Shouldly;
using CritterStack.Coordination.GitHub;

namespace CritterStack.Tests;

/// <summary>
/// bobcat-1-0, 2026-10-18: marten#5697 merged Marten onto Bobcat 1.0.0-rc.1, but <c>marten-takes-rc1</c> stayed waiting,
/// because Marten pins Bobcat's four packages through one property (<c>Version="$(BobcatVersion)"</c>), and the pin was
/// read as the literal text <c>$(BobcatVersion)</c>, which is never a version.
/// </summary>
public class PackagePinPropertyTests
{
    private const string MartenStyle = """
        <Project>
          <PropertyGroup>
            <BobcatVersion>1.0.0-rc.1</BobcatVersion>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Bobcat" Version="$(BobcatVersion)" />
            <PackageVersion Include="Bobcat.Supervisor" Version="$(BobcatVersion)" />
          </ItemGroup>
        </Project>
        """;

    [Fact]
    public void a_version_written_as_a_property_reads_as_the_propertys_value()
    {
        PackagePins.FindPin([("Directory.Packages.props", MartenStyle)], "Bobcat")
            .ShouldBe(("1.0.0-rc.1", "Directory.Packages.props"));
        PackagePins.FindPin([("Directory.Packages.props", MartenStyle)], "Bobcat.Supervisor").Version.ShouldBe("1.0.0-rc.1");
    }

    [Fact]
    public void the_property_may_live_in_another_of_the_files()
    {
        const string pins = """<Project><ItemGroup><PackageVersion Include="Bobcat" Version="$(BobcatVersion)" /></ItemGroup></Project>""";
        const string props = """<Project><PropertyGroup><BobcatVersion>1.0.0-rc.1</BobcatVersion></PropertyGroup></Project>""";

        PackagePins.FindPin([("src/Directory.Packages.props", pins), ("Directory.Build.props", props)], "Bobcat")
            .ShouldBe(("1.0.0-rc.1", "src/Directory.Packages.props"));
    }

    [Fact]
    public void the_pinning_files_own_property_wins()
    {
        const string pins = """<Project><PropertyGroup><V>2.0.0</V></PropertyGroup><ItemGroup><PackageVersion Include="X" Version="$(V)" /></ItemGroup></Project>""";
        const string other = """<Project><PropertyGroup><V>1.0.0</V></PropertyGroup></Project>""";

        PackagePins.FindPin([("a.props", other), ("b.props", pins)], "X").Version.ShouldBe("2.0.0");
    }

    [Fact]
    public void a_property_that_resolves_nowhere_stays_as_written()
        => PackagePins.FindPin([("p.props", """<Project><ItemGroup><PackageVersion Include="X" Version="$(Missing)" /></ItemGroup></Project>""")], "X")
            .Version.ShouldBe("$(Missing)");

    [Fact]
    public void a_literal_version_is_untouched()
        => PackagePins.FindPin([("p.props", """<Project><ItemGroup><PackageVersion Include="X" Version="1.2.3" /></ItemGroup></Project>""")], "X")
            .Version.ShouldBe("1.2.3");
}
