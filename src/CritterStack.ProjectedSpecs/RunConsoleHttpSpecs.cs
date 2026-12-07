using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Ui.Runs;
using Bobcat.Xunit;
using Microsoft.Extensions.DependencyInjection;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The run console is Bobcat's, composed into this host (Bobcat.Ui, critterstack#5): every route <c>bobcat ui</c> serves
/// answers here, a publisher's batch lands in the composed registry, and critterstack's own layers above it (the rows
/// index, the Event Model's halves, the tools' warnings) read the same data.
/// </summary>
[BobcatFeature("Run Console"), BobcatScenario]
public class RunConsoleHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private HttpClient client() => Host.Server.CreateClient();

    [Theory]
    [InlineData("/api/runs")]
    [InlineData("/api/retention")]
    [InlineData("/api/event-models")]
    [InlineData("/api/runners")]
    [InlineData("/api/build-status")]
    [InlineData("/api/agent/runs")]
    [InlineData("/api/event-model/halves")]
    [InlineData("/api/event-model/models")]
    [InlineData("/api/timeline")]
    [InlineData("/api/progress")]
    [InlineData("/api/event-model-warnings")]
    public async Task Every_console_route_and_critterstacks_own_are_served_by_the_one_host(string route)
    {
        var response = await client().GetAsync(route);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {route}");
    }

    [Fact]
    public void The_composed_console_settles_a_finished_run_after_thirty_quiet_seconds_as_bobcat_ui_does()
    {
        // critterstack#60: every finished-run reader reads Outcomes or ReadDetailAsync, so settling is on (Monitor:SettleSeconds).
        var registry = Host.Services.GetRequiredService<MonitorRunRegistry>();
        registry.SettlingEnabled.ShouldBeTrue();
        registry.SettleAfter.ShouldBe(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_publishers_batch_lands_in_the_composed_registry_and_its_theory_rows_fold_under_their_method()
    {
        var runId = Guid.NewGuid();
        var at = "2026-11-30T12:00:00+00:00";

        // When a Bobcat publisher posts a run with a theory row, exactly as it posts to `bobcat ui`
        var batch = $$"""
            { "events": [
              { "type": "run_started", "runId": "{{runId}}", "suite": "Shop.Specs", "repository": "/repo", "mode": "in-process", "at": "{{at}}", "totalScenarios": 1 },
              { "type": "scenario_started", "runId": "{{runId}}", "uid": "Discounts/applied (tier: Gold)", "feature": "Discounts", "scenario": "applied (tier: Gold)", "attempt": 1, "at": "{{at}}", "parentSpecId": "Discounts/applied" },
              { "type": "scenario_finished", "runId": "{{runId}}", "uid": "Discounts/applied (tier: Gold)", "outcome": "Failed", "attempt": 1, "durationMs": 5, "errorMessage": "expected 5", "parentSpecId": "Discounts/applied" }
            ] }
            """;
        var response = await client().PostAsync("/api/ingest", new StringContent(batch, Encoding.UTF8, "application/json"));

        // Then Bobcat.Ui's endpoint took the whole body
        response.IsSuccessStatusCode.ShouldBeTrue();
        var registry = Host.Services.GetRequiredService<MonitorRunRegistry>();
        registry.Read(runId, run => run.ResidentScenarios!.Single().Uid).ShouldBe("Discounts/applied (tier: Gold)");

        // And the row names the method it folds under
        registry.Read(runId, run => run.ResidentScenarios!.Single().ParentSpecId).ShouldBe("Discounts/applied");
    }

    [Fact]
    public async Task A_half_pushed_with_where_it_came_from_is_listed_with_its_origin()
    {
        var source = $"Halves-{Guid.NewGuid():N}";

        // When a producer pushes its half to the console's own route, saying where it came from
        var pushed = await client().PutAsync($"/api/event-model/{source}?root=/code/wallets&repository=JasperFx/wallets&branch=main",
            new StringContent("""{ "name": "HalvesSpec", "slices": [] }""", Encoding.UTF8, "application/json"));
        pushed.IsSuccessStatusCode.ShouldBeTrue();

        // Then critterstack's halves list carries it, with its model and origin
        var halves = JsonNode.Parse(await client().GetStringAsync("/api/event-model/halves"))!.AsArray();
        var half = halves.Single(x => x!["source"]!.GetValue<string>() == source)!;
        half["model"]!.GetValue<string>().ShouldBe("HalvesSpec");
        half["repository"]!.GetValue<string>().ShouldBe("JasperFx/wallets");
        half["branch"]!.GetValue<string>().ShouldBe("main");
        half["slices"]!.GetValue<int>().ShouldBe(0);

        // And a person taking it out of its model, through the console's own route, leaves it off the list
        var removed = await client().DeleteAsync($"/api/event-model/{source}?name=HalvesSpec");
        removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        JsonNode.Parse(await client().GetStringAsync("/api/event-model/halves"))!.AsArray()
            .ShouldNotContain(x => x!["source"]!.GetValue<string>() == source);
    }

    [Theory]
    [InlineData("/runs")]
    [InlineData("/runs/7f3a0000-0000-0000-0000-000000000001")]
    [InlineData("/runs/7f3a0000-0000-0000-0000-000000000001/specs/Orders%2Fa%20refund")]
    [InlineData("/runners/box-1")]
    public async Task A_console_page_is_bobcats_own_page_under_critterstacks_bar_and_colours(string route)
    {
        // When a browser opens one of the run console's pages on critterstack's address
        var response = await client().GetAsync(route);

        // Then it is Bobcat.Ui's page, light, with critterstack's stylesheet and bar
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("<div id=\"app\">");
        html.ShouldContain("data-critterstack-shell");
        html.ShouldContain($"href=\"{CritterStack.Hosting.ConsoleShell.ThemeStylesheet}\"");
        html.ShouldContain("<a class=\"cs-shell-tab is-active\" href=\"/runs\">Runs</a>");
        html.ShouldNotContain("class=\"dark\"");
        html.ShouldContain("<title>critterstack · runs</title>");
    }

    [Fact]
    public async Task The_console_page_follows_the_persons_theme_before_it_paints()
    {
        // critterstack#73: when anyone opens the run board
        var html = await client().GetStringAsync("/runs");

        // Then the stored Light / Dark / System choice is applied in the head, before the console's own stylesheet
        var script = html.IndexOf($"<script data-cs-theme>{CritterStack.Hosting.ConsoleShell.ThemeScript}</script>", StringComparison.Ordinal);
        script.ShouldBeGreaterThan(0);
        script.ShouldBeLessThan(html.IndexOf("rel=\"stylesheet\"", StringComparison.Ordinal));

        // And the bar carries the control that changes it
        html.ShouldContain("data-cs-theme-toggle");
    }

    [Fact]
    public async Task The_console_pages_own_scripts_and_styles_are_served_beside_it()
    {
        var html = await client().GetStringAsync("/runs");

        // Every script and stylesheet the page names answers, as what it is
        var assets = Regex.Matches(html, "(?:src|href)=\"(/assets/[^\"]+)\"").Select(x => x.Groups[1].Value).ToList();
        assets.ShouldNotBeEmpty();
        foreach (var asset in assets)
        {
            var response = await client().GetAsync(asset);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, asset);
            response.Content.Headers.ContentType!.MediaType.ShouldNotBe("text/html", asset);
        }
    }

    [Fact]
    public async Task A_route_of_critterstacks_own_is_never_given_the_console_page()
    {
        foreach (var route in new[] { "/", "/plans/epic", "/event-model", "/runsheet" })
        {
            var response = await client().GetAsync(route);
            if (response.StatusCode == HttpStatusCode.OK)
                (await response.Content.ReadAsStringAsync()).ShouldNotContain("data-critterstack-shell", customMessage: route);
        }
    }
}
