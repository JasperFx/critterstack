using Microsoft.Extensions.Configuration;
using Shouldly;
using CritterStack.Coordination.MachineLocks;

namespace CritterStack.Tests;

/// <summary>
/// The machine lock mirrored to the <c>~/.critter-gate/LOCK</c> convention (critterstack#94), in a temporary folder: never this
/// machine's own. One line while held, gone when released or expired, and a LOCK someone else wrote is never deleted.
/// </summary>
public sealed class MachineLockMirrorTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "critterstack-tests", $"critter-gate-{Guid.NewGuid():N}");

    private string lockFile => Path.Combine(_directory, MachineLockMirror.FileName);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    private static MachineLock held(string holder = "marten-release", string? reason = "Marten 10.2", params string[] reservedFor)
    {
        var state = new MachineLock();
        MachineLockRules.Acquire(state, holder, reason, reservedFor, null, false, null, T0, Guid.NewGuid());
        return state;
    }

    [Fact]
    public void a_held_lock_writes_one_line_and_its_release_deletes_it()
    {
        var mirror = new MachineLockMirror(_directory);
        var state = held(reservedFor: "JasperFx/marten");

        mirror.Sync(state, T0);

        var line = File.ReadAllText(lockFile).TrimEnd('\n');
        line.ShouldNotContain("\n");
        line.ShouldStartWith(MachineLockMirror.Prefix);
        line.ShouldContain("held by marten-release (Marten 10.2), reserved for JasperFx/marten, since 2026-12-14 15:00Z");
        MachineLockMirror.OwnId(line).ShouldBe(state.LockId);
        mirror.ExternalHolder(state).ShouldBeNull("its own line is not someone else's");

        MachineLockRules.Release(state, "marten-release", T0.AddMinutes(1));
        mirror.Sync(state, T0.AddMinutes(1));

        File.Exists(lockFile).ShouldBeFalse();
    }

    [Fact]
    public void an_expired_lease_deletes_the_line()
    {
        var mirror = new MachineLockMirror(_directory);
        var state = held();
        mirror.Sync(state, T0);

        MachineLockRules.Expire(state, T0.AddHours(1));
        mirror.Sync(state, T0.AddHours(1));

        File.Exists(lockFile).ShouldBeFalse();
    }

    [Fact]
    public void a_hand_written_lock_is_never_deleted_and_holds_the_machine()
    {
        Directory.CreateDirectory(_directory);
        const string theirs = "supervisor-net11 (wolverine session 4e2e72f2): Wolverine LocalGate, started 2026-12-14 14:33";
        File.WriteAllText(lockFile, theirs + "\n");
        var mirror = new MachineLockMirror(_directory);

        mirror.ExternalHolder(new MachineLock()).ShouldBe(theirs);
        mirror.ExternalHolder(null).ShouldBe(theirs);

        // Free: nothing of ours to delete. Held (it was taken before the file appeared): the file is theirs, and stays.
        mirror.Sync(new MachineLock(), T0);
        File.ReadAllText(lockFile).ShouldBe(theirs + "\n");

        var state = held();
        mirror.Sync(state, T0);
        File.ReadAllText(lockFile).ShouldBe(theirs + "\n");

        MachineLockRules.Release(state, "marten-release", T0.AddMinutes(1));
        mirror.Sync(state, T0.AddMinutes(1));
        File.ReadAllText(lockFile).ShouldBe(theirs + "\n");
    }

    [Fact]
    public void an_empty_lock_file_still_holds_the_machine()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(lockFile, "");

        new MachineLockMirror(_directory).ExternalHolder(new MachineLock()).ShouldNotBeNull();
    }

    [Fact]
    public void a_line_another_critterstack_wrote_is_someone_elses()
    {
        var other = held("other-instance");
        new MachineLockMirror(_directory).Sync(other, T0);

        var mirror = new MachineLockMirror(_directory);
        var mine = new MachineLock();

        mirror.ExternalHolder(mine).ShouldStartWith(MachineLockMirror.Prefix);
        mirror.Sync(mine, T0);
        File.Exists(lockFile).ShouldBeTrue("an acquisition this store does not know is not this store's to delete");
    }

    [Fact]
    public void a_line_left_behind_by_this_stores_ended_acquisition_is_cleared_and_never_holds_the_machine()
    {
        var mirror = new MachineLockMirror(_directory);
        var state = held();
        mirror.Sync(state, T0);

        // Released while the file could not be touched: the line outlives the lock.
        MachineLockRules.Release(state, "marten-release", T0.AddMinutes(1));
        mirror.ExternalHolder(state).ShouldBeNull();

        mirror.Sync(state, T0.AddMinutes(2));
        File.Exists(lockFile).ShouldBeFalse();
    }

    [Fact]
    public void a_renewal_rewrites_the_line_with_its_new_lease()
    {
        var mirror = new MachineLockMirror(_directory);
        var state = held();
        mirror.Sync(state, T0);
        var before = File.ReadAllText(lockFile);

        MachineLockRules.Renew(state, ["marten-release"], null, T0.AddMinutes(20));
        mirror.Sync(state, T0.AddMinutes(20));

        File.ReadAllText(lockFile).ShouldNotBe(before);
        File.ReadAllText(lockFile).ShouldContain("lease until 2026-12-14 15:50Z");
    }

    [Fact]
    public void a_mirror_with_no_folder_reads_and_writes_nothing()
    {
        var mirror = new MachineLockMirror(null);

        mirror.Sync(held(), T0);
        mirror.ReadLine().ShouldBeNull();
        mirror.FilePath.ShouldBeNull();
    }

    [Fact]
    public void only_a_server_that_binds_with_kestrel_or_names_a_folder_mirrors_the_lock()
    {
        IConfiguration settings(params (string Key, string Value)[] values)
            => new ConfigurationBuilder().AddInMemoryCollection(values.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))).Build();

        MachineLockMirror.From(settings(), bindsSockets: false).Directory.ShouldBeNull("an in-process test host never touches ~/.critter-gate");
        MachineLockMirror.From(settings(), bindsSockets: true).Directory.ShouldBe(MachineLockMirror.DefaultDirectory);
        MachineLockMirror.From(settings((MachineLockMirror.PathSetting, _directory)), bindsSockets: false).Directory.ShouldBe(_directory);
        MachineLockMirror.From(settings((MachineLockMirror.EnabledSetting, "false")), bindsSockets: true).Directory.ShouldBeNull();
        MachineLockMirror.DefaultDirectory.ShouldEndWith(".critter-gate");
    }
}
