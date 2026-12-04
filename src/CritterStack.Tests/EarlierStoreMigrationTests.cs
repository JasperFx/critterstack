using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Shouldly;
using CritterStack.Persistence;

namespace CritterStack.Tests;

/// <summary>
/// The one-time move of a store written under the earlier names to today's (critterstack#72). Every test works on copies of
/// the fixtures in a temporary folder it creates; nothing here resolves or touches a real home folder.
/// <see cref="EarlierStoreTests"/> opens the migrated fixtures with today's code; these pin what the migration itself does.
/// ⚠️ The earlier names appear here (through <see cref="EarlierStoreMigration"/>'s constants and in the type names below)
/// because a migration's tests name what it migrates from.
/// </summary>
public class EarlierStoreMigrationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("critterstack-migration-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    public static TheoryData<string> Fixtures => EarlierStoreTests.Fixtures;

    private string target => Path.Combine(_folder, CritterStackStorage.DatabaseFileName);

    private string earlier => Path.Combine(_folder, EarlierStoreMigration.EarlierFileName);

    private static string fixture(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "critterstack.slnx"))) directory = directory.Parent;
        return Path.Combine(directory!.FullName, "src", "CritterStack.Tests", "Fixtures", name, EarlierStoreMigration.EarlierFileName);
    }

    private void copy(string name) => File.Copy(fixture(name), earlier);

    private static SqliteConnection open(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        return connection;
    }

    private static List<string> strings(string path, string sql)
    {
        using var connection = open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read()) values.Add(reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0))!);
        return values;
    }

    private static void execute(string path, string sql)
    {
        using var connection = open(path);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private StoreMigrationResult run() => EarlierStoreMigration.Run($"Data Source={target}");

    [Theory, MemberData(nameof(Fixtures))]
    public void the_earlier_file_is_never_written_to(string name)
    {
        copy(name);
        var before = hash(earlier);

        var result = run();

        result.Migrated.ShouldBeTrue(result.Message);
        result.Message.ShouldNotBeNull().ShouldContain("left exactly as it was");
        SqliteConnection.ClearAllPools();
        hash(earlier).ShouldBe(before);
        File.Exists(target).ShouldBeTrue();
        File.Exists(target + ".migrating").ShouldBeFalse();
    }

    [Theory, MemberData(nameof(Fixtures))]
    public void a_store_already_migrated_is_never_migrated_again(string name)
    {
        copy(name);
        run().Migrated.ShouldBeTrue();
        var migrated = hash(target);

        run().ShouldBe(StoreMigrationResult.NotNeeded);
        hash(target).ShouldBe(migrated);
    }

    [Theory, MemberData(nameof(Fixtures))]
    public void no_object_in_a_migrated_store_still_says_the_earlier_name(string name)
    {
        copy(name);
        run();

        strings(target, $"select name from sqlite_master where instr(lower(name), '{EarlierStoreMigration.EarlierPrefix}') > 0 "
                        + $"or instr(lower(sql), '{EarlierStoreMigration.EarlierPrefix}') > 0").ShouldBeEmpty();
        strings(target, "select count(*) from sqlite_master where name = 'critterstack_fi_events'").ShouldBe(["1"]);
    }

    [Theory, MemberData(nameof(Fixtures))]
    public void every_row_is_copied_and_every_type_a_migrated_store_names_resolves(string name)
    {
        copy(name);
        var events = strings(earlier, $"select count(*) from {EarlierStoreMigration.EarlierPrefix}fi_events").Single();
        run();

        strings(target, "select count(*) from critterstack_fi_events").Single().ShouldBe(events);

        var types = strings(target, "select distinct dotnet_type from critterstack_fi_events");
        types.ShouldContain(x => x.StartsWith("JasperFx.Events.Compacted`1[[CritterStack."), "the fixture holds a compacted stream");
        foreach (var type in types) Type.GetType(type).ShouldNotBeNull(type);

        foreach (var type in strings(target, "select distinct dotnet_type from critterstack_fi_doc_planrecord"))
        {
            typeof(CritterStackStorage).Assembly.GetType(type).ShouldNotBeNull(type);
        }
    }

    [Theory, MemberData(nameof(Fixtures))]
    public void the_live_subscription_keeps_its_place_so_nothing_replays(string name)
    {
        copy(name);
        var position = strings(earlier, $"select last_seq_id from {EarlierStoreMigration.EarlierPrefix}fi_event_progression "
                                        + $"where name like '{EarlierStoreMigration.EarlierSubscription}%'").Single();
        run();

        strings(target, $"select last_seq_id from critterstack_fi_event_progression where name = '{CritterStackStorage.LiveSubscription}:All'")
            .ShouldBe([position]);
    }

    [Theory, MemberData(nameof(Fixtures))]
    public void the_event_sequence_keeps_its_high_water_mark_past_deleted_events(string name)
    {
        copy(name);
        // Compaction deletes events, so the sequence can be ahead of every row left: make it so.
        execute(earlier, $"update sqlite_sequence set seq = seq + 100 where name = '{EarlierStoreMigration.EarlierPrefix}fi_events'");
        var sequence = strings(earlier, $"select seq from sqlite_sequence where name = '{EarlierStoreMigration.EarlierPrefix}fi_events'").Single();

        run();

        strings(target, "select seq from sqlite_sequence where name = 'critterstack_fi_events'").ShouldBe([sequence]);
    }

    [Fact]
    public void the_anonymous_actor_and_the_base_fix_marker_are_rewritten_in_events_and_documents()
    {
        copy("before-rename");
        execute(earlier, $"""update {EarlierStoreMigration.EarlierPrefix}fi_events set data = replace(data, '"seed"', '"{EarlierStoreMigration.EarlierAnonymousActor}"')""");
        execute(earlier, $"update {EarlierStoreMigration.EarlierPrefix}fi_doc_planrecord "
                         + $"set data = replace(data, 'Do the fix.', 'Do the fix. {EarlierStoreMigration.EarlierBaseFixMarker}JasperFx/jasperfx@abc1234')");

        run().Migrated.ShouldBeTrue();

        strings(target, "select count(*) from critterstack_fi_events where instr(data, '\"critterstack-ui\"') > 0").Single().ShouldNotBe("0");
        strings(target, "select count(*) from critterstack_fi_doc_planrecord where instr(data, 'critterstack-base-red:JasperFx/jasperfx@abc1234') > 0")
            .ShouldBe(["1"]);
        strings(target, "select count(*) from critterstack_fi_events where instr(data, 'stoat') > 0").ShouldBe(["0"]);
    }

    [Fact]
    public void memories_still_recall_through_the_rebuilt_full_text_index()
    {
        copy("before-rename");
        run();

        strings(target, "select count(*) from critterstack_fi_fts_memoryrecord where critterstack_fi_fts_memoryrecord match 'busy'")
            .Single().ShouldNotBe("0");
        strings(target, "select name from sqlite_master where type = 'trigger' and tbl_name = 'critterstack_fi_doc_memoryrecord' order by name")
            .ShouldBe(["critterstack_fi_fts_memoryrecord_ad", "critterstack_fi_fts_memoryrecord_ai", "critterstack_fi_fts_memoryrecord_au"]);
    }

    [Fact]
    public void a_file_named_outright_is_migrated_in_place_and_the_earlier_file_kept_beside_it()
    {
        var named = Path.Combine(_folder, "coordination.db");
        File.Copy(fixture("before-rename"), named);
        var before = hash(named);

        var result = EarlierStoreMigration.Run($"Data Source={named}");

        result.Migrated.ShouldBeTrue(result.Message);
        SqliteConnection.ClearAllPools();
        hash(named + EarlierStoreMigration.BackupSuffix).ShouldBe(before);
        strings(named, "select count(*) from sqlite_master where name = 'critterstack_fi_events'").ShouldBe(["1"]);
        EarlierStoreMigration.Run($"Data Source={named}").ShouldBe(StoreMigrationResult.NotNeeded);
    }

    [Fact]
    public void a_failed_migration_never_touches_the_earlier_file_and_leaves_no_new_one()
    {
        // A store the migration cannot copy whole: a full-text table that keeps its own content.
        execute(earlier, $"create table {EarlierStoreMigration.EarlierPrefix}fi_events (seq_id integer primary key, data text)");
        execute(earlier, $"create virtual table {EarlierStoreMigration.EarlierPrefix}fi_fts_own using fts5(body)");
        var before = hash(earlier);

        var result = run();

        result.Failed.ShouldBeTrue();
        result.Message.ShouldNotBeNull().ShouldContain("did not start");
        SqliteConnection.ClearAllPools();
        hash(earlier).ShouldBe(before);
        File.Exists(target).ShouldBeFalse();
        File.Exists(target + ".migrating").ShouldBeFalse();
    }

    [Fact]
    public void with_no_earlier_store_nothing_is_done_and_nothing_created()
    {
        run().ShouldBe(StoreMigrationResult.NotNeeded);
        Directory.GetFiles(_folder).ShouldBeEmpty();
    }

    [Fact]
    public void the_earlier_models_event_model_halves_are_forgotten_and_no_other_models()
    {
        var store = new global::Bobcat.Ui.EventModel.EventModelStore(Path.Combine(_folder, "monitor"));
        string half(string model, string slice) => $$"""{"name":"{{model}}","slices":[{"name":"{{slice}}","pattern":"Command"}]}""";
        store.TryStore(half(EarlierStoreMigration.EarlierModelName, "ClaimNode")).ShouldBeNull();
        store.TryStore(half(EarlierStoreMigration.EarlierModelName, "ClaimNode"), "Earlier-Specs").ShouldBeNull();
        store.TryStore(half("Wallets", "CreditWallet"), "Wallets-Specs").ShouldBeNull();

        EarlierStoreMigration.ForgetEarlierModel(store).ShouldBe(2);

        store.Models().Select(x => x.Name).ShouldBe(["Wallets"]);
        EarlierStoreMigration.ForgetEarlierModel(store).ShouldBe(0);
    }

    [Theory]
    [InlineData("Stoat.Coordination.Plans.PlanCreated, Stoat", "CritterStack.Coordination.Plans.PlanCreated, CritterStack")]
    [InlineData("Stoat.Coordination.Plans.PlanRecord", "CritterStack.Coordination.Plans.PlanRecord")]
    [InlineData(
        "JasperFx.Events.Compacted`1[[Stoat.Coordination.Observations.GitHubIssueState, Stoat, Version=0.6.0.0, Culture=neutral, PublicKeyToken=null]], JasperFx.Events",
        "JasperFx.Events.Compacted`1[[CritterStack.Coordination.Observations.GitHubIssueState, CritterStack, Version=0.6.0.0, Culture=neutral, PublicKeyToken=null]], JasperFx.Events")]
    [InlineData("Wolverine.Runtime.Agents.CheckAgentHealth, Wolverine", "Wolverine.Runtime.Agents.CheckAgentHealth, Wolverine")]
    [InlineData("Stoaty.Something, Stoaty", "Stoaty.Something, Stoaty")]
    public void a_type_name_moves_to_todays_names_and_no_other_type_does(string earlierName, string renamed)
        => EarlierStoreMigration.RenameType(earlierName).ShouldBe(renamed);
}
