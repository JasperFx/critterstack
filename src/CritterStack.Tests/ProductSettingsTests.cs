using Microsoft.Extensions.Configuration;
using Shouldly;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary>critterstack's setting names: the <c>CritterStack</c> section and the <c>CRITTERSTACK_</c> variables.</summary>
public class ProductSettingsTests
{
    private static IConfiguration settings(params (string Key, string Value)[] values)
        => new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(x => x.Key, x => (string?)x.Value)).Build();

    private static Func<string, string?> environment(params (string Name, string Value)[] values)
        => name => values.FirstOrDefault(x => x.Name == name).Value;

    [Fact]
    public void the_server_address_the_commands_post_to_reads_critterstack_url()
    {
        GateExec.Parse(["gate", "exec", "epic/a", "--", "x"], environment(("CRITTERSTACK_URL", "http://new:5526")), [])!.Url.ShouldBe("http://new:5526");
        GateRunCommand.Parse(["gate", "run", "epic/a"], environment(("CRITTERSTACK_URL", "http://new:5526")), [])!.Url.ShouldBe("http://new:5526");
        WarningsPush.Parse(["warnings", "push"], environment(("CRITTERSTACK_URL", "http://new:5526")), [])!.Url.ShouldBe("http://new:5526");
    }

    [Fact]
    public void a_blank_variable_is_no_setting()
    {
        ProductSettings.Variable(environment(("CRITTERSTACK_URL", " ")), "CRITTERSTACK_URL").ShouldBeNull();
        GateExec.Parse(["gate", "exec", "epic/a", "--", "x"], environment(("CRITTERSTACK_URL", "")), [])!.Url
            .ShouldBe(CritterStackHostUrls.Coordination);
    }

    [Fact]
    public void with_no_plans_folder_a_plans_setting_keeps_nothing_out_of_the_home_folder()
    {
        // critterstack#43: the server reads no plans folder, so CritterStack:PlansPath and CRITTERSTACK_PLANS say nothing any more.
        var elsewhere = settings(("CritterStack:DataPath", "/d"), ("CritterStack:IconsPath", "/i"), ("CritterStack:PurgedPath", "/p"));
        CritterStackHome.AnythingDefaultsHere(elsewhere, environment(("CRITTERSTACK_PLANS", "/new/plans"))).ShouldBeFalse();
        CritterStackHome.AnythingDefaultsHere(settings(("CritterStack:IconsPath", "/i"), ("CritterStack:PurgedPath", "/p")),
            environment(("CRITTERSTACK_PLANS", "/new/plans"))).ShouldBeTrue();
    }

    [Fact]
    public void the_stores_path_is_set_by_the_critterstack_section()
    {
        var home = Path.Combine(Path.GetTempPath(), "critterstack-settings", Guid.NewGuid().ToString("N"));
        Persistence.CritterStackStorage.ResolveConnectionString(settings(("CritterStack:DataPath", home)))
            .ShouldBe($"Data Source={Path.Combine(home, Persistence.CritterStackStorage.DatabaseFileName)}");
        Directory.Delete(home, recursive: true);
    }
}
