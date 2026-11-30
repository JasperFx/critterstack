using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Stoat.Security;

namespace Stoat.ProjectedSpecs;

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
        ("POST", "/api/runners/events"),
        ("POST", "/api/mcp"),
        ("POST", "/api/messages/negotiate"),
        ("GET", "/"),
    ];

    private async Task<HttpResponseMessage> send(string method, string path, string? forwardedFor)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method == "POST") request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);
        return await Host.Server.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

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
            errors.ShouldHaveSingleItem()!.GetValue<string>().ShouldContain(LocalRequestGuard.AllowRemoteKey);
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
}
