using System.Net;
using System.Net.Sockets;
using Bobcat.Ui.Hosting;
using Shouldly;
using Stoat.Hosting;

namespace Stoat.Tests;

/// <summary>
/// A server start that finds its default address taken says what holds it and stops, and never stops it. Every check
/// here uses a throwaway port: 5525 is never bound or probed by a test (a live `bobcat ui` or Stoat may own it).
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
        holder.ShouldNotBeNull().What.ShouldBe("a process that is neither critterstack nor `bobcat ui`");
    }
}
