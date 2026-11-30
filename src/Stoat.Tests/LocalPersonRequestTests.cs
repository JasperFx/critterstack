using Microsoft.AspNetCore.Http;
using Shouldly;
using Stoat.Security;

namespace Stoat.Tests;

/// <summary>
/// The browser checks (<see cref="LocalPersonRequest"/>): any web page in the person's browser can post to an
/// unauthenticated port on localhost, so a request counts as a person on this machine only from the server's own page.
/// Every rule is proved under both names of the page's header: <c>X-CritterStack-Person</c>, and the <c>X-Stoat-Person</c> an
/// earlier Stoat's page sent.
/// </summary>
public class LocalPersonRequestTests
{
    public static TheoryData<string> Headers => new() { LocalPersonRequest.Header, LocalPersonRequest.EarlierHeader };

    private static DefaultHttpContext request(string header, string host = "localhost:5526", string? origin = "http://localhost:5526",
        string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString(host);
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        if (origin is not null) context.Request.Headers.Origin = origin;
        if (header.Length > 0) context.Request.Headers[header] = "1";
        if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        return context;
    }

    [Theory, MemberData(nameof(Headers))]
    public void the_servers_own_page_on_this_machine_is_a_person_here(string header)
    {
        LocalPersonRequest.Refusal(request(header)).ShouldBeNull();
        LocalPersonRequest.Refusal(request(header, origin: null)).ShouldBeNull();
        LocalPersonRequest.Refusal(request(header, "127.0.0.1:5525", "http://127.0.0.1:5525")).ShouldBeNull();
    }

    [Fact]
    public void a_request_without_the_pages_header_is_never_a_person_here()
    {
        LocalPersonRequest.Refusal(request(""))!.ShouldContain("lacks the X-CritterStack-Person header");

        var someOtherHeader = request("");
        someOtherHeader.Request.Headers["X-Person"] = "1";
        LocalPersonRequest.Refusal(someOtherHeader)!.ShouldContain("lacks the X-CritterStack-Person header");
    }

    [Theory, MemberData(nameof(Headers))]
    public void a_request_from_another_origin_is_never_a_person_here(string header)
    {
        LocalPersonRequest.Refusal(request(header, origin: "https://evil.example"))!.ShouldContain("comes from https://evil.example");
        LocalPersonRequest.Refusal(request(header, origin: "null"))!.ShouldContain("comes from null");
        LocalPersonRequest.Refusal(request(header, origin: "http://localhost:5173"))!.ShouldContain("comes from http://localhost:5173");
    }

    [Theory, MemberData(nameof(Headers))]
    public void a_request_from_another_machine_is_never_a_person_here(string header)
    {
        var remote = request(header);
        remote.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.7");
        LocalPersonRequest.Refusal(remote)!.ShouldContain("another machine");

        LocalPersonRequest.Refusal(request(header, forwardedFor: "10.0.0.7"))!.ShouldContain("another machine");
    }

    [Theory, MemberData(nameof(Headers))]
    public void a_request_naming_a_rebound_host_is_never_a_person_here(string header)
        => LocalPersonRequest.Refusal(request(header, "evil.example:5526", "http://evil.example:5526"))!.ShouldContain("host 'evil.example'");
}
