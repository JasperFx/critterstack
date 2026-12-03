using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Stoat.Security;

namespace Stoat.Tests;

/// <summary>
/// Stoat's ports have no authentication, so the one thing known about a caller is where its request came from. Only a
/// loopback address, or none (in process), with no forwarding header is this machine.
/// </summary>
public class LocalRequestGuardTests
{
    private static HttpContext caller(string? address, string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);
        if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        return context;
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData(null)] // in process: a test host, nothing on the network
    public void a_request_from_this_machine_is_local(string? address) => LocalRequestGuard.IsLocal(caller(address)).ShouldBeTrue();

    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("10.0.0.5")]
    [InlineData("fe80::1")]
    public void a_request_from_another_machine_is_never_local(string address) => LocalRequestGuard.IsLocal(caller(address)).ShouldBeFalse();

    [Fact]
    public void a_request_a_proxy_on_this_machine_forwarded_is_never_local()
    {
        LocalRequestGuard.IsLocal(caller("127.0.0.1", forwardedFor: "203.0.113.7")).ShouldBeFalse();

        var forwarded = caller("127.0.0.1");
        forwarded.Request.Headers["Forwarded"] = "for=203.0.113.7";
        LocalRequestGuard.IsLocal(forwarded).ShouldBeFalse();
    }

    // The rule every request passes first: this server has no authentication, so by default it serves this machine only.

    [Fact]
    public void a_request_from_another_machine_is_refused_until_the_server_is_told_to_serve_other_machines()
    {
        LocalRequestGuard.Refusal(caller("10.0.0.5"), allowRemote: false)!.ShouldContain("another machine");
        LocalRequestGuard.Refusal(caller("127.0.0.1", forwardedFor: "203.0.113.7"), allowRemote: false)!.ShouldContain("another machine");

        LocalRequestGuard.Refusal(caller("10.0.0.5"), allowRemote: true).ShouldBeNull();
        LocalRequestGuard.Refusal(caller("127.0.0.1", forwardedFor: "203.0.113.7"), allowRemote: true).ShouldBeNull();
    }

    [Fact]
    public void a_request_from_this_machine_is_never_refused()
    {
        LocalRequestGuard.Refusal(caller("127.0.0.1"), allowRemote: false).ShouldBeNull();
        LocalRequestGuard.Refusal(caller(null), allowRemote: false).ShouldBeNull();
    }

    [Fact]
    public void a_foreign_origin_is_refused_whatever_the_server_serves_and_its_own_never_is()
    {
        // critterstack#45: a web page in a browser on this machine is on loopback too.
        var page = caller("127.0.0.1");
        page.Request.Scheme = "http";
        page.Request.Host = new HostString("localhost", 5525);
        page.Request.Headers.Origin = "https://evil.example";

        LocalRequestGuard.Refusal(page, allowRemote: false).ShouldNotBeNull().ShouldContain("comes from https://evil.example");
        LocalRequestGuard.Refusal(page, allowRemote: true).ShouldNotBeNull();

        page.Request.Headers.Origin = "http://localhost:5525";
        LocalRequestGuard.Refusal(page, allowRemote: false).ShouldBeNull();
    }

    [Fact]
    public void a_host_that_is_not_loopback_is_refused_only_while_the_server_serves_its_own_machine()
    {
        var rebinding = caller("127.0.0.1");
        rebinding.Request.Host = new HostString("evil.example", 5525);

        LocalRequestGuard.Refusal(rebinding, allowRemote: false).ShouldNotBeNull().ShouldContain("names host 'evil.example'");
        // Told to serve other machines, it answers to whatever name it is reached by.
        LocalRequestGuard.Refusal(rebinding, allowRemote: true).ShouldBeNull();
    }

    [Fact]
    public void the_refusal_names_the_setting_that_serves_other_machines()
        => LocalRequestGuard.Refusal(caller("10.0.0.5"), allowRemote: false)!.ShouldContain(LocalRequestGuard.AllowRemoteSetting);

    [Fact]
    public void serving_other_machines_is_off_unless_configured()
    {
        LocalRequestGuard.AllowsRemote(new ConfigurationBuilder().Build()).ShouldBeFalse();
        LocalRequestGuard.AllowsRemote(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [LocalRequestGuard.AllowRemoteKey] = "true" }).Build()).ShouldBeTrue();
    }

    [Theory]
    [InlineData(LocalPersonRequest.Header)]
    [InlineData(LocalPersonRequest.EarlierHeader)]
    public void a_server_told_to_serve_other_machines_never_takes_one_for_a_person_here(string header)
    {
        var remote = caller("10.0.0.5");
        remote.Request.Scheme = "http";
        remote.Request.Host = new HostString("localhost:5526");
        remote.Request.Headers[header] = "1";

        LocalRequestGuard.Refusal(remote, allowRemote: true).ShouldBeNull();
        LocalPersonRequest.Refusal(remote)!.ShouldContain("another machine");
    }
}
