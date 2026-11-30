using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>Counts the whole process's descriptors, so nothing else may run beside it.</summary>
[CollectionDefinition(nameof(DescriptorCounting), DisableParallelization = true)]
public class DescriptorCounting;

/// <summary>
/// The resident runner died after about eight hours with "Too many open files": every git it ran for the
/// integration check (two per done node, every poll) left its redirected pipes open. Process.Dispose does
/// not close a redirected stream that was read synchronously, and a runner that allocates little seldom
/// runs the finalizer that would. So this counts WITHOUT forcing a collection, which is what hid the leak
/// the first time it was measured.
/// </summary>
[Collection(nameof(DescriptorCounting))]
public class ProcessDescriptorTests
{
    private static int open() => Directory.GetFileSystemEntries("/dev/fd").Length;

    [Fact]
    public void the_runners_git_leaves_no_descriptor_open_without_waiting_for_a_finalizer()
    {
        var directory = Directory.GetCurrentDirectory();
        IntegrationBranch.git(directory, "--version");
        var before = open();

        for (var i = 0; i < 100; i++) IntegrationBranch.git(directory, "rev-parse", "--verify", "--quiet", "refs/heads/none");

        // 100 calls leaked about 170 before the fix; a handful is the runtime's own noise.
        (open() - before).ShouldBeLessThan(20);
    }
}
