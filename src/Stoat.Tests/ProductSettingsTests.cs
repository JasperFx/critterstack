using Microsoft.Extensions.Configuration;
using Shouldly;
using Stoat.Console.Hosting;
using Stoat.Coordination.Gates;
using Stoat.Coordination.Plans;
using Stoat.Hosting;

namespace Stoat.Tests;

/// <summary>
/// critterstack's setting names beside the ones an earlier Stoat read: each family keeps its old name working, and where
/// both are set the new name wins.
/// </summary>
public class ProductSettingsTests
{
    private static IConfiguration settings(params (string Key, string Value)[] values)
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(values.ToDictionary(x => x.Key, x => (string?)x.Value));
        configuration.AddCritterStackSettings();
        return configuration;
    }

    private static Func<string, string?> environment(params (string Name, string Value)[] values)
        => name => values.FirstOrDefault(x => x.Name == name).Value;

    [Fact]
    public void the_critterstack_section_answers_for_the_stoat_one_and_wins_where_both_are_set()
    {
        settings(("Stoat:GitHubPollSeconds", "30"))["Stoat:GitHubPollSeconds"].ShouldBe("30");
        settings(("CritterStack:GitHubPollSeconds", "45"))["Stoat:GitHubPollSeconds"].ShouldBe("45");
        settings(("Stoat:GitHubPollSeconds", "30"), ("CritterStack:GitHubPollSeconds", "45"))["Stoat:GitHubPollSeconds"].ShouldBe("45");
        settings(("CritterStack:Pollers", "false")).GetValue("Stoat:Pollers", true).ShouldBeFalse();

        // A section reads both names' children: a feed named under either is a feed.
        var feeds = settings(("Stoat:Feeds:old:Path", "/feeds/old"), ("CritterStack:Feeds:new:Path", "/feeds/new"),
            ("Stoat:Feeds:both:Path", "/feeds/stoat"), ("CritterStack:Feeds:both:Path", "/feeds/critterstack"));
        feeds.GetSection("Stoat:Feeds").GetChildren().Select(x => x.Key).ShouldBe(["both", "new", "old"], ignoreOrder: true);
        feeds.GetSection("Stoat:Feeds:both")["Path"].ShouldBe("/feeds/critterstack");
        feeds.GetSection("Stoat:Feeds:new")["Path"].ShouldBe("/feeds/new");
    }

    [Fact]
    public void the_server_address_the_commands_post_to_reads_critterstack_url_then_stoat_url()
    {
        GateExec.Parse(["gate", "exec", "epic/a", "--", "x"], environment(("STOAT_URL", "http://old:5526")), [])!.Url.ShouldBe("http://old:5526");
        GateExec.Parse(["gate", "exec", "epic/a", "--", "x"], environment(("CRITTERSTACK_URL", "http://new:5526")), [])!.Url.ShouldBe("http://new:5526");
        GateExec.Parse(["gate", "exec", "epic/a", "--", "x"],
            environment(("STOAT_URL", "http://old:5526"), ("CRITTERSTACK_URL", "http://new:5526")), [])!.Url.ShouldBe("http://new:5526");
        GateRunCommand.Parse(["gate", "run", "epic/a"], environment(("STOAT_URL", "http://old:5526"), ("CRITTERSTACK_URL", "http://new:5526")), [])!
            .Url.ShouldBe("http://new:5526");
        WarningsPush.Parse(["warnings", "push"], environment(("STOAT_URL", "http://old:5526"), ("CRITTERSTACK_URL", "http://new:5526")), [])!
            .Url.ShouldBe("http://new:5526");
    }

    [Fact]
    public void the_run_receiver_reads_critterstack_run_receiver_url_then_stoat_run_receiver_url()
    {
        RunReceiver.Resolve(environment(("STOAT_RUN_RECEIVER_URL", "http://old:7527"))).ShouldBe("http://old:7527");
        RunReceiver.Resolve(environment(("CRITTERSTACK_RUN_RECEIVER_URL", "http://new:7527"))).ShouldBe("http://new:7527");
        RunReceiver.Resolve(environment(("STOAT_RUN_RECEIVER_URL", "http://old:7527"), ("CRITTERSTACK_RUN_RECEIVER_URL", "http://new:7527")))
            .ShouldBe("http://new:7527");

        // The server's own setting, by either section name.
        RunReceiver.Resolve(settings(("CritterStack:RunReceiverUrl", "http://new:8527"), ("Stoat:RunReceiverUrl", "http://old:8527")), environment())
            .ShouldBe("http://new:8527");
    }

    [Fact]
    public void the_plans_directory_reads_critterstack_plans_then_stoat_plans()
    {
        ProductSettings.Variable(environment(("STOAT_PLANS", "/old/plans")), PlanImporter.PlansPathVariable).ShouldBe("/old/plans");
        ProductSettings.Variable(environment(("CRITTERSTACK_PLANS", "/new/plans")), PlanImporter.PlansPathVariable).ShouldBe("/new/plans");
        ProductSettings.Variable(environment(("STOAT_PLANS", "/old/plans"), ("CRITTERSTACK_PLANS", "/new/plans")), PlanImporter.PlansPathVariable)
            .ShouldBe("/new/plans");

        // Either name keeps the plans directory out of the home folder.
        var elsewhere = settings(("Stoat:DataPath", "/d"), ("Stoat:IconsPath", "/i"), ("Stoat:PurgedPath", "/p"));
        CritterStackHome.AnythingDefaultsHere(elsewhere, environment(("STOAT_PLANS", "/old/plans"))).ShouldBeFalse();
        CritterStackHome.AnythingDefaultsHere(elsewhere, environment(("CRITTERSTACK_PLANS", "/new/plans"))).ShouldBeFalse();
        CritterStackHome.AnythingDefaultsHere(elsewhere, environment()).ShouldBeTrue();
    }

    [Fact]
    public void the_stores_and_folders_paths_are_set_by_either_section_name()
    {
        var home = Path.Combine(Path.GetTempPath(), "critterstack-settings", Guid.NewGuid().ToString("N"));
        Persistence.StoatStorage.ResolveConnectionString(settings(("CritterStack:DataPath", home), ("Stoat:DataPath", home + "-old")))
            .ShouldBe($"Data Source={Path.Combine(home, "stoat.db")}");
        CritterStackHome.AnythingDefaultsHere(
            settings(("CritterStack:DataPath", "/d"), ("CritterStack:PlansPath", "/pl"), ("CritterStack:IconsPath", "/i"), ("CritterStack:PurgedPath", "/p")),
            environment()).ShouldBeFalse();
        Directory.Delete(home, recursive: true);
    }
}
