using Bobcat.Ui.EventModel;
using Shouldly;
using CritterStack.Coordination.EventModel;

namespace CritterStack.Tests;

/// <summary>
/// The Event Model's halves, as critterstack judges them over the composed console's store (Bobcat.Ui's
/// <see cref="EventModelStore.Models"/>): stale is a flag, never a drop, and a half is judged only on what both pushes said.
/// </summary>
public class EventModelHalvesTests : IDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-halves-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static EventModelSourceSummary half(string source, DateTimeOffset at, string? root = null, string? repository = null, string? branch = null)
        => new(source, at, false, root, repository, branch) { Slices = 1 };

    private static EventModelSummary model(string name, params EventModelSourceSummary[] sources)
        => new(name, sources.Max(x => x.PushedAt), 2, sources);

    [Fact]
    public void a_stale_half_is_flagged_and_still_merged()
    {
        var halves = EventModelHalves.For([model("Wallets", half("host", Monday), half("Wallets-Specs", Monday.AddDays(9)))], "Wallets", Week);

        var host = halves.Single(x => x.Source == "host");
        host.Stale.ShouldBe("last pushed 9 days before the newest half of Wallets");
        host.Merged.ShouldBeTrue();
        halves.Single(x => x.Source == "Wallets-Specs").Stale.ShouldBeNull();
    }

    [Fact]
    public void a_half_inside_the_window_is_never_stale()
    {
        var halves = EventModelHalves.For([model("Wallets", half("host", Monday), half("Wallets-Specs", Monday.AddDays(6)))], "Wallets", Week);

        halves.ShouldAllBe(x => x.Stale == null);
    }

    [Fact]
    public void a_half_from_another_repository_than_the_newest_is_flagged_and_still_merged()
    {
        var halves = EventModelHalves.For([model("Wallets",
            half("host", Monday, "/code/old-clone", "JasperFx/wallets-old"),
            half("Wallets-Specs", Monday.AddDays(1), "/code/wallets", "JasperFx/wallets", "main"))], "Wallets", Week);

        var host = halves.Single(x => x.Source == "host");
        host.Stale.ShouldBe("pushed from JasperFx/wallets-old, not JasperFx/wallets like the newest half");
        host.Repository.ShouldBe("JasperFx/wallets-old");
        host.Merged.ShouldBeTrue();
        halves.Single(x => x.Source == "Wallets-Specs").Stale.ShouldBeNull();
    }

    [Fact]
    public void a_half_from_another_checkout_of_the_same_repository_is_flagged()
    {
        // The repository is resolved from the root, the way a run's path is, when the producer sends only the root.
        var halves = EventModelHalves.For([model("Wallets",
                half("host", Monday, "/code/_worktrees/old"),
                half("Wallets-Specs", Monday.AddDays(1), "/code/wallets"))], "Wallets", Week,
            _ => "JasperFx/wallets");

        var host = halves.Single(x => x.Source == "host");
        host.Repository.ShouldBe("JasperFx/wallets");
        host.Stale.ShouldBe("pushed from the checkout at /code/_worktrees/old, not /code/wallets like the newest half");
    }

    // critterstack#87: which spelling of a Windows root a producer sends depends on what started it (PowerShell says C:\, an editor
    // may say c:\), not on the checkout, so two Windows roots that differ only in case or in the slashes are one checkout.
    [Theory]
    [InlineData(@"C:\Private\shop", @"c:\Private\shop")]
    [InlineData(@"C:\Private\Shop", @"c:\private\shop")]
    [InlineData(@"C:\Private\shop", "C:/Private/shop")]
    [InlineData(@"\\server\Share\shop", @"\\SERVER\share\shop")]
    public void windows_roots_that_differ_only_in_case_or_slashes_are_one_checkout(string older, string newer)
    {
        var halves = EventModelHalves.For([model("Shop",
            half("default", Monday, older),
            half("Shop-Specs", Monday.AddDays(1), newer))], "Shop", Week);

        halves.ShouldAllBe(x => x.Stale == null);
    }

    [Fact]
    public void posix_roots_that_differ_only_in_case_are_still_two_checkouts()
    {
        // POSIX paths are case-sensitive: /code/Shop and /code/shop are two folders.
        var halves = EventModelHalves.For([model("Shop",
            half("default", Monday, "/code/Shop"),
            half("Shop-Specs", Monday.AddDays(1), "/code/shop"))], "Shop", Week);

        halves.Single(x => x.Source == "default").Stale.ShouldBe("pushed from the checkout at /code/Shop, not /code/shop like the newest half");
    }

    [Fact]
    public void two_different_windows_checkouts_are_still_two()
    {
        var halves = EventModelHalves.For([model("Shop",
            half("default", Monday, @"C:\code\old-shop"),
            half("Shop-Specs", Monday.AddDays(1), @"c:\code\shop"))], "Shop", Week);

        halves.Single(x => x.Source == "default").Stale.ShouldBe(@"pushed from the checkout at C:\code\old-shop, not c:\code\shop like the newest half");
    }

    [Fact]
    public void a_half_that_names_no_provenance_is_never_judged_by_it()
    {
        var halves = EventModelHalves.For([model("Wallets",
            half("host", Monday),
            half("Wallets-Specs", Monday.AddDays(1), "/code/wallets", "JasperFx/wallets"))], "Wallets", Week);

        halves.ShouldAllBe(x => x.Stale == null);
    }

    [Fact]
    public void an_old_and_misplaced_half_says_both()
    {
        var halves = EventModelHalves.For([model("Wallets",
            half("host", Monday, "/code/old", "JasperFx/wallets-old"),
            half("Wallets-Specs", Monday.AddDays(10), "/code/wallets", "JasperFx/wallets"))], "Wallets", Week);

        halves.Single(x => x.Source == "host").Stale
            .ShouldBe("last pushed 10 days before the newest half of Wallets, and pushed from JasperFx/wallets-old, not JasperFx/wallets like the newest half");
    }

    [Fact]
    public void a_half_naming_another_model_is_listed_unmerged_and_judged_within_its_own_model()
    {
        // critterstack#58: the page picks any model, so each is judged against its own newest half, never another model's.
        var halves = EventModelHalves.For([
            model("Wallets", half("Wallets-Specs", Monday.AddDays(30))),
            model("Shop", half("default", Monday), half("Shop-Specs", Monday.AddDays(20), "/code/shop", "JasperFx/shop"))], "Wallets", Week);

        var shop = halves.Where(x => x.Model == "Shop").ToList();
        shop.Count.ShouldBe(2);
        shop.ShouldAllBe(x => !x.Merged);
        shop.Single(x => x.Source == "default").Stale.ShouldBe("last pushed 20 days before the newest half of Shop");
        shop.Single(x => x.Source == "Shop-Specs").Stale.ShouldBeNull();
        halves.Single(x => x.Model == "Wallets").Merged.ShouldBeTrue();
    }

    [Fact]
    public void a_half_pushed_from_a_checkout_no_longer_on_this_machine_is_flagged_and_still_merged()
    {
        var halves = EventModelHalves.For([model("Wallets",
            half("Wallets-Specs", Monday, "/tmp/wallets-scratch"),
            half("host", Monday))], "Wallets", Week, rootIsHere: root => root == "/code/wallets");

        var gone = halves.Single(x => x.Source == "Wallets-Specs");
        gone.Stale!.ShouldContain("pushed from /tmp/wallets-scratch, which is no longer on this machine");
        gone.Merged.ShouldBeTrue();
        halves.Single(x => x.Source == "host").Stale.ShouldBeNull();
    }

    [Fact]
    public void the_picker_lists_every_model_with_its_slices_halves_newest_push_and_where_it_came_from()
    {
        var models = new[]
        {
            model("Wallets", half("Wallets-Specs", Monday.AddDays(3), "/code/wallets", "JasperFx/wallets"), half("default", Monday)),
            model("critterstack", half("CritterStack-Specs", Monday.AddDays(5), "/code/critterstack", "JasperFx/critterstack")),
        };

        var choices = EventModelHalves.Choices(models, "critterstack", EventModelHalves.For(models, "critterstack", Week));

        choices.Select(x => x.Name).ShouldBe(["critterstack", "Wallets"]);
        var wallets = choices.Single(x => x.Name == "Wallets");
        wallets.Halves.ShouldBe(2);
        wallets.Slices.ShouldBe(2);
        wallets.LastPushedAt.ShouldBe(Monday.AddDays(3));
        wallets.Repositories.ShouldBe(["JasperFx/wallets"]);
        wallets.Current.ShouldBeFalse();
        choices.Single(x => x.Name == "critterstack").Current.ShouldBeTrue();
    }

    [Fact]
    public void a_root_on_another_machine_or_no_path_at_all_is_never_judged_gone()
        => EventModelHalves.RootIsHere("not-a-rooted-path").ShouldBeTrue();

    [Fact]
    public void halves_list_newest_first()
    {
        var halves = EventModelHalves.For([model("Wallets", half("host", Monday), half("Wallets-Specs", Monday.AddDays(2)))], "Wallets", Week);

        halves.Select(x => x.Source).ShouldBe(["Wallets-Specs", "host"]);
    }

    [Fact]
    public void the_composed_store_lists_what_a_push_said_and_when()
    {
        // Through Bobcat.Ui's own store, the way the endpoint reads it: a push's origin and time come back as a half.
        var store = new EventModelStore(_dataPath);
        store.TryStore("""{ "name": "Wallets", "slices": [] }""", "Wallets-Specs",
            EventModelPushOrigin.From("/code/wallets", "JasperFx/wallets", "main")).ShouldBeNull();

        var half = EventModelHalves.For(store.Models(), store.Name, Week).ShouldHaveSingleItem();
        half.Source.ShouldBe("Wallets-Specs");
        half.Model.ShouldBe("Wallets");
        half.Merged.ShouldBeTrue();
        half.Repository.ShouldBe("JasperFx/wallets");
        half.Branch.ShouldBe("main");
        half.Root.ShouldBe("/code/wallets");
        half.Slices.ShouldBe(0);
    }

    [Fact]
    public void each_half_says_how_many_slices_it_carries_on_its_own()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore("""{ "name": "Wallets", "slices": [{ "name": "CreditWallet" }, { "name": "DebitWallet" }] }""", "host").ShouldBeNull();
        store.TryStore("""{ "name": "Wallets", "slices": [{ "name": "CreditWallet" }] }""", "Wallets-Specs").ShouldBeNull();

        var halves = EventModelHalves.For(store.Models(), store.Name, Week);

        halves.Single(x => x.Source == "host").Slices.ShouldBe(2);
        halves.Single(x => x.Source == "Wallets-Specs").Slices.ShouldBe(1);
    }

    [Fact]
    public void a_half_a_person_removes_leaves_the_list_and_the_rest_stay()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore("""{ "name": "Wallets", "slices": [] }""", "host").ShouldBeNull();
        store.TryStore("""{ "name": "Wallets", "slices": [] }""", "Wallets-Specs").ShouldBeNull();

        store.Remove("host", "Wallets").ShouldBeTrue();

        EventModelHalves.For(store.Models(), store.Name, Week).ShouldHaveSingleItem().Source.ShouldBe("Wallets-Specs");
    }
}
