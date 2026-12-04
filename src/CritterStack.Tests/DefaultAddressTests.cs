using System.Net;
using System.Net.Sockets;
using Bobcat.Ui.Hosting;
using Shouldly;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary>
/// A server start that finds its default address taken says what holds it and stops, and never stops it. Every check
/// here uses a throwaway port: 5525 is never bound or probed by a test (a live `bobcat ui` or critterstack may own it).
/// </summary>
public class DefaultAddressTests
{
    [Fact]
    public void what_holds_the_address_is_named()
    {
        DefaultAddress.Describe("0.5.0", null).ShouldBe("another critterstack server (0.5.0)");
        DefaultAddress.Describe(null, new ListeningConsole("http://localhost:5525", "bobcat", "1.2.3")).ShouldBe("`bobcat ui` 1.2.3");
        DefaultAddress.Describe(null, new ListeningConsole("http://localhost:5525", "bobcat", "")).ShouldBe("`bobcat ui`");
        DefaultAddress.Describe(null, null).ShouldBe("a process that is neither critterstack nor `bobcat ui`");
    }

    [Fact]
    public void a_bobcat_ui_holding_the_address_is_named_with_its_process_and_how_to_stop_it()
    {
        // critterstack#31: a `bobcat ui` up for weeks took lsof to find.
        var holder = new AddressHolder("http://localhost:5525", DefaultAddress.Describe(null, new ListeningConsole("http://localhost:5525", "bobcat", "1.2.7"), 4242),
            4242, BobcatUi: true);

        holder.What.ShouldBe("`bobcat ui` 1.2.7 (process 4242)");
        var refusal = DefaultAddress.Refusal(holder, windows: false);
        refusal.ShouldContain("critterstack serves everything `bobcat ui` does");
        refusal.ShouldContain("stopping it loses nothing: `kill 4242`, or Ctrl+C in the terminal it runs in");
        refusal.ShouldContain("Nothing was stopped");
        DefaultAddress.Refusal(holder, windows: true).ShouldContain("`Stop-Process -Id 4242`");
    }

    [Fact]
    public void a_holder_whose_process_is_unknown_is_still_said()
    {
        var refusal = DefaultAddress.Refusal(new AddressHolder("http://localhost:5525", "`bobcat ui`", null, BobcatUi: true), windows: false);
        refusal.ShouldContain("stopping it loses nothing: Ctrl+C in the terminal it runs in");
        refusal.ShouldNotContain("kill");
    }

    [Fact]
    public void the_process_is_read_from_lsof_and_netstat()
    {
        ListeningProcess.FromLsof("p4242\nf12\n").ShouldBe(4242);
        ListeningProcess.FromLsof("").ShouldBeNull();
        ListeningProcess.FromNetstat(
            "  Proto  Local Address          Foreign Address        State           PID\r\n" +
            "  TCP    0.0.0.0:135            0.0.0.0:0              LISTENING       1012\r\n" +
            "  TCP    127.0.0.1:5525         0.0.0.0:0              LISTENING       4242\r\n", 5525).ShouldBe(4242);
        ListeningProcess.FromNetstat("  TCP    127.0.0.1:55250        0.0.0.0:0              LISTENING       9\r\n", 5525).ShouldBeNull();
    }

    [Fact]
    public async Task the_process_listening_on_a_throwaway_port_is_found()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("lsof is the macOS and Linux path; netstat's parse is pinned above");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var pid = await ListeningProcess.FindAsync(port, TestContext.Current.CancellationToken);
        if (pid is null) Assert.Skip("no lsof on this machine");

        pid.ShouldBe(Environment.ProcessId);
    }

    [Fact]
    public void the_refusal_says_nothing_was_stopped_and_how_to_go_on()
    {
        var refusal = DefaultAddress.Refusal(new AddressHolder("http://localhost:5525", "`bobcat ui` 1.2.3"));

        refusal.ShouldStartWith("http://localhost:5525 is taken: `bobcat ui` 1.2.3 is listening there.");
        refusal.ShouldContain("Nothing was stopped");
        refusal.ShouldContain("ASPNETCORE_URLS");
    }

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "run" }, true)]
    [InlineData(new[] { "--urls" }, true)]
    [InlineData(new[] { "codegen", "write" }, false)]
    [InlineData(new[] { "describe" }, false)]
    [InlineData(new[] { "db-compact" }, false)]
    public void only_a_start_that_serves_asks(string[] args, bool asks)
        => DefaultAddress.StartServes(args).ShouldBe(asks);

    [Fact]
    public async Task a_free_address_has_no_holder()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        (await DefaultAddress.HolderAsync($"http://127.0.0.1:{port}")).ShouldBeNull();
    }

    [Fact]
    public async Task an_address_held_by_something_that_answers_neither_route_is_said_so()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        // Accepts and hangs up at once, so each question fails fast instead of waiting out its timeout.
        var accepting = Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested) (await listener.AcceptSocketAsync(stop.Token)).Close();
            }
            catch (OperationCanceledException)
            {
            }
        });

        var holder = await DefaultAddress.HolderAsync($"http://127.0.0.1:{port}");

        stop.Cancel();
        await accepting;
        holder.ShouldNotBeNull().What.ShouldStartWith("a process that is neither critterstack nor `bobcat ui`");
        holder.BobcatUi.ShouldBeFalse();
        // With lsof (or netstat) to ask, the holder is this test's own process.
        if (holder.ProcessId is { } pid) holder.What.ShouldEndWith($"(process {pid})");
    }
}
