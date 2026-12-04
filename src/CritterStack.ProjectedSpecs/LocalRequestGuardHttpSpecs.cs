using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using CritterStack.Security;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The host as it boots with nothing configured: it listens on loopback only, and a request that did not come from this
/// machine is refused on every surface, because neither port has authentication. The test server has no remote address,
/// so another machine is a request a proxy forwarded, which is the case a loopback binding does not cover by itself.
/// </summary>
[BobcatFeature("Local Request Guard Http"), BobcatScenario]
public class LocalRequestGuardHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private static readonly (string Method, string Path)[] surfaces =
    [
        ("GET", "/api/plans"),
        ("POST", "/api/plans"),
        ("GET", "/api/agents"),
        ("GET", "/api/memories"),
        ("GET", "/api/about"),
        ("GET", "/api/runs"),
        ("POST", "/api/ingest"),
        ("POST", "/api/mcp"),
        ("POST", "/api/messages/negotiate"),
        ("GET", "/"),
    ];

    private async Task<HttpResponseMessage> send(string method, string path, string? forwardedFor, string? origin = null, string? host = null,
        string contentType = "application/json")
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = new StringContent("{}", Encoding.UTF8, contentType);
        if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (host is not null) request.Headers.Host = host;
        return await Host.Server.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<string> refusal(HttpResponseMessage response)
        => JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["errors"]!.AsArray().Single()!.GetValue<string>();

    [Fact]
    public void With_nothing_configured_the_host_asks_to_listen_on_loopback_only()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") is { Length: > 0 }, "this shell sets ASPNETCORE_URLS, so the host's own default is not what it binds");

        // Given the host as the spec suite boots it, with no address configured
        // When it says where it listens
        var urls = Host.Services.GetRequiredService<IConfiguration>()[WebHostDefaults.ServerUrlsKey];

        // Then every address is one only this machine can reach
        urls.ShouldNotBeNullOrWhiteSpace();
        urls.Split(';').ShouldAllBe(address => ListenAddresses.IsLoopback(address));
    }

    [Fact]
    public async Task A_request_forwarded_for_another_machine_is_refused_on_every_surface()
    {
        foreach (var (method, path) in surfaces)
        {
            // When a proxy on this machine forwards another machine's request
            using var response = await send(method, path, forwardedFor: "203.0.113.7");

            // Then it is refused, and told which setting serves other machines
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
            var errors = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["errors"]!.AsArray();
            errors.ShouldHaveSingleItem()!.GetValue<string>().ShouldContain(LocalRequestGuard.AllowRemoteSetting);
        }
    }

    [Fact]
    public async Task A_request_from_this_machine_is_never_refused_by_the_guard()
    {
        foreach (var (method, path) in surfaces)
        {
            // When this machine asks
            using var response = await send(method, path, forwardedFor: null);

            // Then the guard lets it through: whatever the route answers, it is not the guard's refusal
            response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden, $"{method} {path}");
        }
    }

    // ------------------------------------------------------------------- critterstack#45: a page in a browser on this machine

    [Fact]
    public async Task A_page_on_another_origin_is_refused_on_every_surface_mcp_and_the_hub_included()
    {
        foreach (var (method, path) in surfaces)
        {
            // When a web page open in a browser on this machine sends to the port, as a "simple" request that needs no preflight
            using var response = await send(method, path, forwardedFor: null, origin: "https://evil.example", contentType: "text/plain");

            // Then it is refused, naming where it came from
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
            (await refusal(response)).ShouldContain("comes from https://evil.example");
        }
    }

    [Fact]
    public async Task A_page_that_renamed_itself_to_reach_this_port_is_refused_by_its_host()
    {
        // When a DNS-rebinding page names its own host, from loopback, with a matching Origin
        using var response = await send("POST", "/api/plans", forwardedFor: null, origin: "http://evil.example:5525", host: "evil.example:5525");

        // Then the host is not this machine's loopback, and it is refused
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await refusal(response)).ShouldContain("names host 'evil.example'");
    }

    [Fact]
    public async Task Critterstacks_own_page_and_an_mcp_client_still_pass()
    {
        // The page sends its own origin; an MCP client, curl and the command line send none.
        using var page = await send("POST", "/api/plans", forwardedFor: null, origin: "http://localhost");
        page.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);

        using var mcp = await send("POST", "/api/mcp", forwardedFor: null);
        mcp.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);

        using var loopbackAddress = await send("GET", "/api/about", forwardedFor: null, origin: "http://127.0.0.1:5525", host: "127.0.0.1:5525");
        loopbackAddress.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
