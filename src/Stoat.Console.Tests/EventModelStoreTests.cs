using System.Text.Json;
using Stoat.Console.EventModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Shouldly;

namespace Stoat.Console.Tests;

/// <summary>
/// Issue #108, the descriptor wire: PUT /api/event-model validates and stores the current
/// descriptor (latest wins, normalized to the shape the shared renderer types), GET reads it
/// back, and the document survives a restart beside the run archives.
/// </summary>
public class EventModelStoreTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-event-model-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private const string wallets =
        """
        {
          "name": "Wallets",
          "slices": [
            {
              "name": "CreditWallet",
              "domain": "Wallets",
              "pattern": "Command",
              "commandType": { "name": "CreditWallet", "fullName": "Wallets.CreditWallet", "assemblyName": "Wallets" },
              "emittedEvents": [{ "name": "WalletCredited", "fullName": "Wallets.WalletCredited", "assemblyName": "Wallets" }],
              "projectionTypes": [],
              "readModelTypes": [],
              "specifications": [{ "identity": "Wallet/Crediting a wallet", "resolvedTypes": [] }]
            }
          ]
        }
        """;

    [Fact]
    public void an_empty_store_reads_null_and_the_endpoint_404s()
    {
        var store = new EventModelStore(_dataPath);
        store.Read().ShouldBeNull();
        EventModelEndpoints.Get(store).ShouldBeOfType<NotFound>();
    }

    [Fact]
    public void a_descriptor_round_trips_normalized_with_the_computed_elements_on_it()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();

        var stored = JsonDocument.Parse(store.Read()!).RootElement;
        stored.GetProperty("name").GetString().ShouldBe("Wallets");

        var slice = stored.GetProperty("slices")[0];
        // Enum values stay PascalCase — the casing the shared renderer's TS mirror types.
        slice.GetProperty("pattern").GetString().ShouldBe("Command");
        // The typed round trip regenerates Elements/Edges — the rendering contract the SPA
        // draws from — so a producer that omitted them still yields a drawable document.
        slice.GetProperty("elements").EnumerateArray()
            .Select(e => e.GetProperty("kind").GetString())
            .ShouldBe(["Command", "Event"]);
        slice.GetProperty("edges").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public void camelCase_enum_values_from_another_producer_are_normalized_not_rejected()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets.Replace("\"Command\"", "\"command\"")).ShouldBeNull();

        JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("pattern").GetString().ShouldBe("Command");
    }

    // Wolverine 6.50's shape for a read-only GET (jasperfx#1003): a Query slice naming what it reads.
    private const string walletReads =
        """
        {
          "name": "Wallets",
          "slices": [
            {
              "name": "GetWallet",
              "domain": "Wallets",
              "pattern": "Query",
              "triggerKind": "Http",
              "triggerLabel": "GET /wallets/{id}",
              "readsFrom": [{ "name": "WalletView", "fullName": "Wallets.WalletView", "assemblyName": "Wallets" }],
              "specifications": []
            }
          ]
        }
        """;

    [Fact]
    public void a_query_slice_is_stored_as_a_query_rather_than_refused_or_folded_into_a_view()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(walletReads).ShouldBeNull();

        var slice = JsonDocument.Parse(store.Read()!).RootElement.GetProperty("slices")[0];
        slice.GetProperty("pattern").GetString().ShouldBe("Query");
        slice.GetProperty("readsFrom")[0].GetProperty("name").GetString().ShouldBe("WalletView");
        slice.GetProperty("patternViolations").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public void the_wire_ordinal_4_reads_as_query()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(walletReads.Replace("\"pattern\": \"Query\"", "\"pattern\": 4")).ShouldBeNull();

        JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("pattern").GetString().ShouldBe("Query");
    }

    [Fact]
    public void a_query_that_emits_events_carries_its_pattern_violation_to_the_viewer()
    {
        var store = new EventModelStore(_dataPath);
        var writing = walletReads.Replace("\"specifications\": []",
            "\"emittedEvents\": [{ \"name\": \"WalletRead\", \"fullName\": \"Wallets.WalletRead\", \"assemblyName\": \"Wallets\" }], \"specifications\": []");
        store.TryStore(writing).ShouldBeNull();

        var violation = JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("patternViolations")[0];
        violation.GetProperty("origin").GetString().ShouldBe("PatternViolation");
        violation.GetProperty("role").GetString().ShouldBe("EmittedEvents");
    }

    [Fact]
    public void a_pattern_this_build_does_not_name_reads_as_underived_instead_of_refusing_the_model()
    {
        // The next pattern JasperFx appends must not 400 every push from a newer producer.
        var store = new EventModelStore(_dataPath);
        store.TryStore(walletReads.Replace("\"Query\"", "\"Saga\"")).ShouldBeNull();

        var slice = JsonDocument.Parse(store.Read()!).RootElement.GetProperty("slices")[0];
        slice.GetProperty("name").GetString().ShouldBe("GetWallet");
        slice.GetProperty("pattern").ValueKind.ShouldBe(JsonValueKind.Null);

        // And an ordinal past the end is kept as given, not thrown on.
        store.TryStore(walletReads.Replace("\"pattern\": \"Query\"", "\"pattern\": 17")).ShouldBeNull();
        JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("pattern").GetInt32().ShouldBe(17);
    }

    [Fact]
    public void garbage_is_rejected_with_the_reason_and_the_stored_document_stands()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();

        store.TryStore("not json at all").ShouldNotBeNull();
        store.TryStore("{}").ShouldBe("the descriptor has no name");

        JsonDocument.Parse(store.Read()!).RootElement.GetProperty("name").GetString().ShouldBe("Wallets");
    }

    [Fact]
    public void the_document_survives_a_restart()
    {
        new EventModelStore(_dataPath).TryStore(wallets).ShouldBeNull();

        var restarted = new EventModelStore(_dataPath);
        JsonDocument.Parse(restarted.Read()!).RootElement.GetProperty("name").GetString().ShouldBe("Wallets");
    }

    [Fact]
    public void latest_push_wins_wholesale()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();
        store.TryStore("""{ "name": "Orders", "slices": [] }""").ShouldBeNull();

        var stored = JsonDocument.Parse(store.Read()!).RootElement;
        stored.GetProperty("name").GetString().ShouldBe("Orders");
        stored.GetProperty("slices").GetArrayLength().ShouldBe(0);
    }
    // Issue #169 — the change broadcast names the model it is about, so a console watching more
    // than one producer can say WHICH one moved rather than just "something changed".
    [Fact]
    public void the_stored_name_is_available_for_the_change_broadcast()
    {
        var store = new EventModelStore(_dataPath);
        store.Name.ShouldBeNull("nothing has been published yet");

        store.TryStore(wallets).ShouldBeNull();
        store.Name.ShouldBe("Wallets");

        store.TryStore("""{ "name": "Orders", "slices": [] }""").ShouldBeNull();
        store.Name.ShouldBe("Orders", "latest wins, for the name as much as for the document");
    }

    [Fact]
    public void a_rejected_push_leaves_the_name_alone()
    {
        // The broadcast only fires on success, but the name must not move either — a 400 has not
        // changed what the page would load.
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();

        store.TryStore("not json at all").ShouldNotBeNull();

        store.Name.ShouldBe("Wallets");
    }

    [Fact]
    public void the_name_survives_a_restart()
    {
        // Recovered from disk on construction, so the first broadcast after a console restart is
        // not anonymous.
        new EventModelStore(_dataPath).TryStore(wallets).ShouldBeNull();

        new EventModelStore(_dataPath).Name.ShouldBe("Wallets");
    }

    [Fact]
    public void a_corrupt_document_on_disk_does_not_stop_the_console_booting()
    {
        // Best-effort by design: a bad file on disk must not turn into a crash on the way up.
        Directory.CreateDirectory(_dataPath);
        File.WriteAllText(Path.Combine(_dataPath, "event-model.json"), "{ this is not json");

        var store = new EventModelStore(_dataPath);

        store.Name.ShouldBeNull();

        // ⚠️ This used to assert Read() handed the corrupt bytes back UNTOUCHED. It cannot any
        // more, and that is a consequence rather than a regression: Read() merges the sources
        // (CritterWatch#1212), and merging means parsing, so a document that does not parse cannot
        // participate. The stated intent of this test — the console still boots — is unchanged.
        store.Read().ShouldBeNull();
    }

    /// <summary>
    /// The other half of the same change: one corrupt source must not take the parseable ones with
    /// it. This is what the merge buys that verbatim passthrough could not.
    /// </summary>
    [Fact]
    public void a_corrupt_source_does_not_suppress_the_ones_that_parse()
    {
        Directory.CreateDirectory(_dataPath);
        new EventModelStore(_dataPath).TryStore(wallets).ShouldBeNull();
        File.WriteAllText(Path.Combine(_dataPath, "event-model.rubbish.json"), "{ this is not json");

        var store = new EventModelStore(_dataPath);

        store.Name.ShouldBe("Wallets");
        store.Read().ShouldNotBeNull();
    }

    // ------------------------------------------------------------------ the halves (stoat#92)

    private static readonly DateTimeOffset Monday = new(2026, 10, 5, 9, 0, 0, TimeSpan.Zero);

    private static string sliceNames(EventModelStore store)
        => string.Join(",", JsonDocument.Parse(store.Read()!).RootElement.GetProperty("slices").EnumerateArray()
            .Select(x => x.GetProperty("name").GetString()).Order());

    [Fact]
    public void a_stale_half_is_flagged_and_still_merged()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets, "host", Monday).ShouldBeNull();
        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(9)).ShouldBeNull();

        var host = store.Halves().Single(x => x.Source == "host");
        host.Stale.ShouldBe("last pushed 9 days before the newest half of Wallets");

        // Flagged, never dropped: the host's export may simply be pushed less often, and it is the model's backbone.
        sliceNames(store).ShouldBe("CreditWallet,GetWallet");
        store.Halves().Single(x => x.Source == "Wallets-Specs").Stale.ShouldBeNull();
    }

    // ------------------------------------------------------------------- stoat#126: a half pushed from elsewhere

    private static HalfProvenance from(string? root = null, string? repository = null, string? branch = null) => new(root, repository, branch);

    [Fact]
    public void a_half_from_another_repository_than_the_newest_is_flagged_and_still_merged()
    {
        var store = new EventModelStore(_dataPath, repositoryOf: _ => null);
        store.TryStore(wallets, "host", Monday, from("/code/old-clone", "JasperFx/wallets-old")).ShouldBeNull();
        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(1), from("/code/wallets", "JasperFx/wallets", "main")).ShouldBeNull();

        var host = store.Halves().Single(x => x.Source == "host");
        host.Stale.ShouldBe("pushed from JasperFx/wallets-old, not JasperFx/wallets like the newest half");
        host.Repository.ShouldBe("JasperFx/wallets-old");
        sliceNames(store).ShouldBe("CreditWallet,GetWallet");
        store.Halves().Single(x => x.Source == "Wallets-Specs").Stale.ShouldBeNull();
    }

    [Fact]
    public void a_half_from_another_checkout_of_the_same_repository_is_flagged()
    {
        // The repository is resolved from the root, the way a run's path is, when the producer sends only the root.
        var store = new EventModelStore(_dataPath, repositoryOf: _ => "JasperFx/wallets");
        store.TryStore(wallets, "host", Monday, from("/code/_worktrees/stale-branch/")).ShouldBeNull();
        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(1), from("/code/wallets")).ShouldBeNull();

        var host = store.Halves().Single(x => x.Source == "host");
        host.Stale.ShouldBe("pushed from the checkout at /code/_worktrees/stale-branch, not /code/wallets like the newest half");
        host.Repository.ShouldBe("JasperFx/wallets");
    }

    [Fact]
    public void a_half_that_names_no_provenance_is_never_judged_by_it()
    {
        var store = new EventModelStore(_dataPath, repositoryOf: _ => null);
        store.TryStore(wallets, "host", Monday).ShouldBeNull();
        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(1), from("/code/wallets", "JasperFx/wallets")).ShouldBeNull();
        store.Halves().ShouldAllBe(x => x.Stale == null);

        // ...and a newest half that names none judges nobody either.
        store.TryStore(wallets, "host", Monday.AddDays(2)).ShouldBeNull();
        store.Halves().ShouldAllBe(x => x.Stale == null);
    }

    [Fact]
    public void an_old_and_misplaced_half_says_both_and_a_push_from_the_right_place_clears_it()
    {
        var store = new EventModelStore(_dataPath, repositoryOf: _ => null);
        store.TryStore(wallets, "host", Monday, from(repository: "JasperFx/wallets-old")).ShouldBeNull();
        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(9), from(repository: "JasperFx/wallets")).ShouldBeNull();
        store.Halves().Single(x => x.Source == "host").Stale.ShouldBe(
            "last pushed 9 days before the newest half of Wallets, and pushed from JasperFx/wallets-old, not JasperFx/wallets like the newest half");

        store.TryStore(wallets, "host", Monday.AddDays(9), from(repository: "JasperFx/wallets")).ShouldBeNull();
        store.Halves().ShouldAllBe(x => x.Stale == null);
    }

    [Fact]
    public void provenance_survives_a_restart_and_goes_with_a_removed_half()
    {
        new EventModelStore(_dataPath, repositoryOf: _ => null).TryStore(wallets, "host", Monday, from("/code/wallets", "JasperFx/wallets", "main"));

        var restarted = new EventModelStore(_dataPath, repositoryOf: _ => null);
        restarted.Halves().Single().Branch.ShouldBe("main");

        restarted.Remove("host").ShouldBeTrue();
        new EventModelStore(_dataPath, repositoryOf: _ => null).Halves().ShouldBeEmpty();
    }

    [Fact]
    public void a_half_inside_the_window_or_pushed_again_is_never_stale()
    {
        var store = new EventModelStore(_dataPath, TimeSpan.FromDays(7));
        store.TryStore(wallets, "host", Monday);
        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(6));
        store.Halves().ShouldAllBe(x => x.Stale == null);

        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(9));
        store.Halves().Single(x => x.Source == "host").Stale.ShouldNotBeNull();

        store.TryStore(wallets, "host", Monday.AddDays(9));
        store.Halves().ShouldAllBe(x => x.Stale == null);
    }

    [Fact]
    public void a_half_naming_another_model_is_listed_unmerged_and_never_judged_stale()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets.Replace("\"name\": \"Wallets\"", "\"name\": \"Ledger\""), "old", Monday);
        store.TryStore(wallets, "host", Monday.AddDays(30));

        var old = store.Halves().Single(x => x.Source == "old");
        (old.Model, old.Merged, old.Stale).ShouldBe(("Ledger", false, (string?)null));
        store.Halves().Select(x => x.Source).ShouldBe(["host", "old"]);
    }

    [Fact]
    public void a_person_removes_a_half_and_its_next_push_brings_it_back()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets, "host", Monday);
        store.TryStore(walletReads, "Wallets-Specs", Monday.AddDays(9));

        store.Remove("HOST").ShouldBeTrue();
        store.Remove("host").ShouldBeFalse();
        sliceNames(store).ShouldBe("GetWallet");
        new EventModelStore(_dataPath).Halves().Select(x => x.Source).ShouldBe(["Wallets-Specs"]);

        store.TryStore(wallets, "host", Monday.AddDays(10));
        sliceNames(store).ShouldBe("CreditWallet,GetWallet");
    }

    [Fact]
    public void removing_every_half_of_the_current_model_falls_back_to_the_newest_remaining()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets.Replace("\"name\": \"Wallets\"", "\"name\": \"Ledger\""), "ledger", Monday);
        store.TryStore(wallets, "host", Monday.AddDays(1));

        store.Remove("host");
        store.Name.ShouldBe("Ledger");
        sliceNames(store).ShouldBe("CreditWallet");
    }

    [Fact]
    public void when_a_half_was_pushed_survives_a_restart_and_a_half_from_before_falls_back_to_its_file_time()
    {
        new EventModelStore(_dataPath).TryStore(wallets, "host", Monday);
        new EventModelStore(_dataPath).Halves().Single().PublishedAt.ShouldBe(Monday);

        File.Delete(Path.Combine(_dataPath, "model-halves.json"));
        File.SetLastWriteTimeUtc(Path.Combine(_dataPath, "event-model.host.json"), Monday.AddDays(2).UtcDateTime);
        new EventModelStore(_dataPath).Halves().Single().PublishedAt.ShouldBe(Monday.AddDays(2));
    }
}
