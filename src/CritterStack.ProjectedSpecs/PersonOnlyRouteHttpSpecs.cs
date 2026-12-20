using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Security;
using Shouldly;
using Wolverine.Attributes;
using Wolverine.Http;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// Every REST route only a person may use (critterstack#91) carries <see cref="PersonAtThisMachine"/>: over MCP only a plan's live lead
/// relays these controls, and over REST an agent with curl must not make a person's decision under a <c>by</c> it chose itself. Each one
/// refuses anything but a person at this machine on critterstack's own page with a 403, before it reads the body, so even a body that
/// is not JSON is answered 403 rather than 400.
/// </summary>
[BobcatFeature("Person Only Route Http"), BobcatScenario]
public class PersonOnlyRouteHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    /// <summary>Every person-only route, as its attribute spells it. Adding one is a decision: say it here.</summary>
    public static readonly (string Method, string Template)[] PersonOnly =
    [
        ("POST", "/api/plans/{slug}/nodes/{id}/allow-asserted"),
        ("DELETE", "/api/plans/{slug}/nodes/{id}/allow-asserted"),
        ("POST", "/api/plans/{slug}/nodes/{id}/merge"),
        ("POST", "/api/plans/{slug}/nodes/{id}/accept-partial"),
        ("DELETE", "/api/plans/{slug}/nodes/{id}/accept-partial"),
        ("POST", "/api/plans/{slug}/nodes/{id}/done"),
        ("DELETE", "/api/plans/{slug}/nodes/{id}/done"),
        ("POST", "/api/plans/{slug}/nodes/{id}/reverify"),
        ("POST", "/api/plans/{slug}/nodes/{id}/accept-stale"),
        ("DELETE", "/api/plans/{slug}/nodes/{id}/accept-stale"),
        ("POST", "/api/repositories/{owner}/{name}/ci-off"),
        ("DELETE", "/api/repositories/{owner}/{name}/ci-off"),
        ("POST", "/api/repositories/{owner}/{name}/gates/{gate}/stand-in"),
        ("DELETE", "/api/repositories/{owner}/{name}/gates/{gate}/stand-in"),
        ("POST", "/api/repositories/{owner}/{name}/may-cancel"),
        ("DELETE", "/api/repositories/{owner}/{name}/may-cancel"),
        ("POST", "/api/repositories/{owner}/{name}/may-fail"),
        ("DELETE", "/api/repositories/{owner}/{name}/may-fail"),
        ("POST", "/api/plans/{slug}/nodes/{id}/review/sign-off"),
        ("POST", "/api/plans/{slug}/nodes/{id}/findings/{findingId}/accept"),
        ("POST", "/api/plans/{slug}/nodes/{id}/findings/{findingId}/reject"),
        ("DELETE", "/api/plans/{slug}/lead"),
        ("POST", "/api/voice/on"),
        ("POST", "/api/voice/off"),
        ("POST", "/api/voice/mute"),
        ("DELETE", "/api/voice/mute"),
        ("PUT", "/api/voice/events"),
        ("POST", "/api/voice/browser"),
        ("DELETE", "/api/voice/browser"),
    ];

    private static string pathOf(string template)
        => template.Replace("{slug}", "outbox").Replace("{id}", "fix").Replace("{owner}", "JasperFx").Replace("{name}", "wolverine")
            .Replace("{gate}", "CommitGate").Replace("{findingId}", "f1");

    private async Task<HttpResponseMessage> send(string method, string template, bool person, string? origin = null)
    {
        // A body that is not JSON: a route that read it before asking who is calling would answer 400.
        var request = new HttpRequestMessage(new HttpMethod(method), pathOf(template) + "?by=agent-a&check=CIRabbitMQ")
        {
            Content = new StringContent("{ not json", Encoding.UTF8, "application/json")
        };
        if (person) request.Headers.Add(LocalPersonRequest.Header, "page");
        if (origin is not null) request.Headers.Add("Origin", origin);
        return await Host.Server.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<string> refusal(HttpResponseMessage response)
        => JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["errors"]!.AsArray().Single()!.GetValue<string>();

    [Fact]
    public void Every_person_only_route_carries_the_person_check_and_no_other_does()
    {
        // When every Wolverine route in critterstack is read for the middleware it names
        var guarded = typeof(PersonAtThisMachine).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.CustomAttributes.Any(a => a.AttributeType == typeof(MiddlewareAttribute)
                && a.ConstructorArguments.Any(arg => arg.Value is IEnumerable<CustomAttributeTypedArgument> types
                    && types.Any(t => (Type?)t.Value == typeof(PersonAtThisMachine)))))
            .SelectMany(m => m.GetCustomAttributes<WolverineHttpMethodAttribute>().Select(r => (r.HttpMethod, r.Template)))
            .Order()
            .ToArray();

        // Then the person-only routes are exactly the ones said here
        guarded.ShouldBe(PersonOnly.Order().ToArray());
    }

    [Fact]
    public async Task Every_person_only_route_refuses_a_caller_that_is_not_a_person_before_reading_its_body()
    {
        foreach (var (method, template) in PersonOnly)
        {
            // When an agent calls it itself, with no person header and a body that is not JSON
            using var response = await send(method, template, person: false);

            // Then it is a 403 naming the header, never the 400 the body would earn
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {template}");
            (await refusal(response)).ShouldContain(LocalPersonRequest.Header, customMessage: $"{method} {template}");
        }
    }

    [Fact]
    public async Task A_page_on_another_origin_never_passes_for_a_person_even_with_the_header()
    {
        foreach (var (method, template) in PersonOnly)
        {
            // When a page elsewhere manages to send the header (it cannot without a preflight, which critterstack never answers)
            using var response = await send(method, template, person: true, origin: "https://evil.example");

            // Then it is refused all the same
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {template}");
        }
    }

    [Fact]
    public async Task A_person_on_critterstacks_own_page_gets_past_the_check()
    {
        foreach (var (method, template) in PersonOnly)
        {
            // When the page sends it, header and all
            using var response = await send(method, template, person: true);

            // Then whatever the route answers (no such plan, a body it cannot read), it is not the person check's refusal
            response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden, $"{method} {template}");
        }
    }
}
