using Microsoft.Extensions.Configuration;
using Shouldly;
using Stoat.Console.Hosting;
using Stoat.Hosting;
using Stoat.Security;

namespace Stoat.Tests;

/// <summary>
/// Neither of Stoat's ports has authentication, so what it listens on by default must be an address no other machine
/// can reach. Serving other machines is a person's configuration, never the default.
/// </summary>
public class ListenAddressesTests
{
    private static IConfiguration configuration(params (string Key, string Value)[] settings)
        => new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(x => x.Key, x => (string?)x.Value)).Build();

    private static readonly Func<string, string?> nothingSet = _ => null;

    [Fact]
    public void with_nothing_configured_the_host_never_listens_beyond_loopback()
    {
        var addresses = ListenAddresses.Defaults(configuration(), nothingSet);

        addresses.ShouldBe([StoatHostUrls.Coordination, RunReceiver.DefaultUrl]);
        addresses.ShouldAllBe(address => ListenAddresses.IsLoopback(address));
    }

    [Fact]
    public void the_run_receiver_moves_only_where_a_person_said()
    {
        ListenAddresses.Defaults(configuration((RunReceiver.ConfigurationKey, "http://localhost:6527/")), nothingSet)[1].ShouldBe("http://localhost:6527");
        ListenAddresses.Defaults(configuration(), name => name == RunReceiver.UrlVariable ? "http://127.0.0.1:7527" : null)[1].ShouldBe("http://127.0.0.1:7527");
    }

    [Theory]
    [InlineData("http://localhost:5526")]
    [InlineData("http://stoat.localhost:5526")]
    [InlineData("http://127.0.0.1:5526")]
    [InlineData("http://[::1]:5526")]
    [InlineData("https://localhost:7526")]
    public void an_address_only_this_machine_can_reach_is_loopback(string address) => ListenAddresses.IsLoopback(address).ShouldBeTrue();

    [Theory]
    [InlineData("http://*:5526")]
    [InlineData("http://+:5526")]
    [InlineData("http://0.0.0.0:5526")]
    [InlineData("http://[::]:5526")]
    [InlineData("http://192.168.1.20:5526")]
    [InlineData("http://stoat.example.com:5526")]
    [InlineData("http://unix:/tmp/stoat.sock")]
    [InlineData("not an address")]
    public void an_address_another_machine_could_reach_is_never_loopback(string address) => ListenAddresses.IsLoopback(address).ShouldBeFalse();

    [Fact]
    public void the_default_binding_says_nothing_at_startup()
        => ListenAddresses.Notice(["http://localhost:5526", "http://localhost:5527"], allowRemote: false).ShouldBeNull();

    [Fact]
    public void a_wider_address_alone_never_serves_other_machines_and_startup_says_so()
    {
        var notice = ListenAddresses.Notice(["http://0.0.0.0:5526", "http://localhost:5527"], allowRemote: false)!;

        notice.ShouldContain("http://0.0.0.0:5526");
        notice.ShouldNotContain("http://localhost:5527");
        notice.ShouldContain("their requests are refused");
        notice.ShouldContain(LocalRequestGuard.AllowRemoteSetting);
    }

    [Fact]
    public void serving_other_machines_is_never_silent()
    {
        ListenAddresses.Notice(["http://0.0.0.0:5526"], allowRemote: true)!.ShouldContain("NO authentication");
        ListenAddresses.Notice(["http://localhost:5526"], allowRemote: true)!.ShouldContain("a proxy on this machine");
    }
}
