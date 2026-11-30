using Microsoft.Extensions.Configuration;
using Shouldly;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Hosting;
using Stoat.Persistence;

namespace Stoat.Tests;

/// <summary>
/// critterstack's folder is <c>~/.critterstack</c>, and an earlier Stoat's <c>~/.stoat</c> moves into it once. Every test
/// here runs against a temporary home folder it creates: none reads, writes or moves anything in the real one.
/// </summary>
public class CritterStackHomeTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("critterstack-home-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
    }

    private static IConfiguration configuration(params (string Key, string Value)[] settings)
        => new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(x => x.Key, x => (string?)x.Value)).Build();

    private static readonly Func<string, string?> nothingSet = _ => null;

    private static bool noServer() => false;

    private string earlier => Path.Combine(_home, ".stoat");

    private string home => Path.Combine(_home, ".critterstack");

    private void earlierStoat()
    {
        Directory.CreateDirectory(Path.Combine(earlier, "coordination"));
        File.WriteAllText(Path.Combine(earlier, "coordination", "stoat.db"), "the store");
        Directory.CreateDirectory(Path.Combine(earlier, "plans"));
        File.WriteAllText(Path.Combine(earlier, "plans", "epic.yaml"), "schema: 1");
        Directory.CreateDirectory(Path.Combine(earlier, "icons"));
        Directory.CreateDirectory(Path.Combine(earlier, "purged"));
    }

    private HomeMove move(IConfiguration? settings = null, Func<bool>? server = null, Action<string, string>? mover = null)
        => CritterStackHome.MoveEarlierFolder(settings ?? configuration(), _home, nothingSet, server ?? noServer, mover);

    [Fact]
    public void the_first_start_moves_the_earlier_folder_whole_and_says_so_once()
    {
        earlierStoat();

        var first = move();

        first.Outcome.ShouldBe(HomeMoveOutcome.Moved);
        first.Message.ShouldNotBeNull();
        first.Message.ShouldContain(earlier);
        first.Message.ShouldContain(home);
        Directory.Exists(earlier).ShouldBeFalse();
        File.ReadAllText(Path.Combine(home, "coordination", "stoat.db")).ShouldBe("the store");
        File.ReadAllText(Path.Combine(home, "plans", "epic.yaml")).ShouldBe("schema: 1");
        Directory.Exists(Path.Combine(home, "icons")).ShouldBeTrue();
        Directory.Exists(Path.Combine(home, "purged")).ShouldBeTrue();

        var second = move();
        second.Outcome.ShouldBe(HomeMoveOutcome.NotNeeded);
        second.Message.ShouldBeNull();
    }

    [Fact]
    public void with_both_folders_the_new_one_is_used_and_the_earlier_one_is_left_alone_and_said()
    {
        earlierStoat();
        Directory.CreateDirectory(home);

        var result = move();

        result.Outcome.ShouldBe(HomeMoveOutcome.BothExist);
        result.Folder.ShouldBe(home);
        result.Message.ShouldNotBeNull();
        result.Message.ShouldContain($"{earlier} was left alone");
        File.ReadAllText(Path.Combine(earlier, "coordination", "stoat.db")).ShouldBe("the store");
        Directory.Exists(Path.Combine(home, "coordination")).ShouldBeFalse();
    }

    [Fact]
    public void a_failed_move_leaves_the_earlier_folder_untouched_and_says_how_to_move_it_by_hand()
    {
        earlierStoat();

        var result = move(mover: (_, _) => throw new IOException("Invalid cross-device link"));

        result.Outcome.ShouldBe(HomeMoveOutcome.Failed);
        result.Message.ShouldNotBeNull();
        result.Message.ShouldContain("Invalid cross-device link");
        result.Message.ShouldContain(CritterStackHome.MoveByHand(earlier, home));
        result.Message.ShouldContain(CritterStackHome.HomeKey);
        File.ReadAllText(Path.Combine(earlier, "coordination", "stoat.db")).ShouldBe("the store");
        File.ReadAllText(Path.Combine(earlier, "plans", "epic.yaml")).ShouldBe("schema: 1");
        Directory.Exists(home).ShouldBeFalse();
    }

    [Fact]
    public void the_earlier_folder_is_never_moved_from_under_a_stoat_server_still_using_it()
    {
        earlierStoat();

        var result = move(server: () => true);

        result.Outcome.ShouldBe(HomeMoveOutcome.Failed);
        result.Message!.ShouldContain(CritterStackHome.EarlierServerUrl);
        Directory.Exists(earlier).ShouldBeTrue();
        Directory.Exists(home).ShouldBeFalse();
    }

    [Fact]
    public void a_start_with_every_path_set_never_looks_at_the_home_folder()
    {
        earlierStoat();
        var asked = false;

        var result = move(configuration(
            (StoatStorage.DataPathKey, "/elsewhere/data"),
            (PlanImporter.PlansPathKey, "/elsewhere/plans"),
            (RepositoryIconStore.IconsPathKey, "/elsewhere/icons"),
            (PlanPurger.PurgedPathKey, "/elsewhere/purged")), server: () => asked = true);

        result.Outcome.ShouldBe(HomeMoveOutcome.NotNeeded);
        result.Message.ShouldBeNull();
        asked.ShouldBeFalse();
        Directory.Exists(earlier).ShouldBeTrue();
        Directory.Exists(home).ShouldBeFalse();
    }

    [Fact]
    public void a_home_folder_set_by_a_person_is_never_moved_into()
    {
        earlierStoat();
        var chosen = Path.Combine(_home, "chosen");

        var result = move(configuration((CritterStackHome.HomeKey, chosen)));

        result.Outcome.ShouldBe(HomeMoveOutcome.NotNeeded);
        result.Folder.ShouldBe(chosen);
        Directory.Exists(earlier).ShouldBeTrue();
        Directory.Exists(chosen).ShouldBeFalse();
    }

    [Fact]
    public void no_earlier_folder_means_nothing_to_move_and_nothing_said()
    {
        var result = move();

        result.Outcome.ShouldBe(HomeMoveOutcome.NotNeeded);
        result.Message.ShouldBeNull();
        Directory.Exists(home).ShouldBeFalse();
    }

    [Fact]
    public void every_default_path_is_inside_the_one_home_folder()
    {
        var chosen = Path.Combine(_home, "chosen");
        var settings = configuration((CritterStackHome.HomeKey, chosen));

        CritterStackHome.Folder(configuration(), _home).ShouldBe(home);
        StoatStorage.ResolveConnectionString(settings).ShouldBe($"Data Source={Path.Combine(chosen, "coordination", "stoat.db")}");
        PlanImporter.ResolvePlansPath(settings).ShouldBe(Path.Combine(chosen, "plans"));
        new RepositoryIconStore(settings).ShouldNotBeNull();
        CritterStackHome.PathTo(settings, "icons").ShouldBe(Path.Combine(chosen, "icons"));
        CritterStackHome.PathTo(settings, "purged").ShouldBe(Path.Combine(chosen, "purged"));
    }

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "run" }, true)]
    [InlineData(new[] { "db-compact" }, true)]
    [InlineData(new[] { "--environment", "Development" }, true)]
    [InlineData(new[] { "codegen", "write" }, false)]
    [InlineData(new[] { "describe" }, false)]
    public void only_a_start_that_uses_the_data_moves_it(string[] args, bool uses)
        => CritterStackHome.StartUsesData(args).ShouldBe(uses);
}
