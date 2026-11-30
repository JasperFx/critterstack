using Microsoft.AspNetCore.Http;
using Shouldly;
using Stoat.Security;

namespace Stoat.Tests;

/// <summary>
/// The browser checks (<see cref="LocalPersonRequest"/>): any web page in the person's browser can post to an
/// unauthenticated port on localhost, so a request counts as a person on this machine only from the server's own page.
/// </summary>
public class LocalPersonRequestTests
{
    private static DefaultHttpContext request(string host = "localhost:5526", string? origin = "http://localhost:5526", bool header = true,
        string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString(host);
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        if (origin is not null) context.Request.Headers.Origin = origin;
        if (header) context.Request.Headers[LocalPersonRequest.Header] = "1";
        if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        return context;
    }

    [Fact]
    public void the_servers_own_page_on_this_machine_is_a_person_here()
    {
        LocalPersonRequest.Refusal(request()).ShouldBeNull();
        LocalPersonRequest.Refusal(request(origin: null)).ShouldBeNull();
        LocalPersonRequest.Refusal(request("127.0.0.1:5527", "http://127.0.0.1:5527")).ShouldBeNull();
    }

    [Fact]
    public void a_request_without_the_pages_header_is_never_a_person_here()
        => LocalPersonRequest.Refusal(request(header: false))!.ShouldContain("lacks the X-Stoat-Person header");

    [Fact]
    public void a_request_from_another_origin_is_never_a_person_here()
    {
        LocalPersonRequest.Refusal(request(origin: "https://evil.example"))!.ShouldContain("comes from https://evil.example");
        LocalPersonRequest.Refusal(request(origin: "null"))!.ShouldContain("comes from null");
        LocalPersonRequest.Refusal(request(origin: "http://localhost:5173"))!.ShouldContain("comes from http://localhost:5173");
    }

    [Fact]
    public void a_request_from_another_machine_is_never_a_person_here()
    {
        var remote = request();
        remote.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.7");
        LocalPersonRequest.Refusal(remote)!.ShouldContain("another machine");

        LocalPersonRequest.Refusal(request(forwardedFor: "10.0.0.7"))!.ShouldContain("another machine");
    }

    [Fact]
    public void a_request_naming_a_rebound_host_is_never_a_person_here()
        => LocalPersonRequest.Refusal(request("evil.example:5526", "http://evil.example:5526"))!.ShouldContain("host 'evil.example'");
}
