using System.Text.Json;
using Shouldly;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#20: the Web SDK turns Server GC on, which on the measured store held about twice the footprint at start-up
/// and nine times the live heap a minute after a burst. The server runs on workstation GC; this reads the runtimeconfig the
/// build wrote beside the server's assembly (the test project references it, so both frameworks copy it here).
/// </summary>
public class ServerGarbageCollectorTests
{
    [Fact]
    public void the_server_runs_on_workstation_gc_with_concurrent_gc_on()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "CritterStack.runtimeconfig.json");
        File.Exists(path).ShouldBeTrue($"the server's runtimeconfig was not copied beside the tests: {path}");

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var options = document.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties");

        options.GetProperty("System.GC.Server").GetBoolean().ShouldBeFalse(
            "critterstack#20: Server GC kept about twice the memory; the server stays on workstation GC");

        // Concurrent GC is on by default and the build writes the property only when it is turned off.
        if (options.TryGetProperty("System.GC.Concurrent", out var concurrent))
        {
            concurrent.GetBoolean().ShouldBeTrue();
        }
    }
}
