using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Hosting;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The progress wire contract (critterstack#51, docs/reference/progress.md, version 1) against the booted host: start, add, report,
/// finish and read, the answers' shapes, and the command line a script runs. No port is bound.
/// </summary>
[BobcatFeature("Progress Http"), BobcatScenario]
public class ProgressHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private async Task<(HttpStatusCode Status, JsonNode Body)> post(string route, string json)
    {
        using var response = await Host.Server.CreateClient().PostAsync(route, new StringContent(json, Encoding.UTF8, "application/json"), ct);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!);
    }

    [Fact]
    public async Task A_script_starts_a_progress_reports_through_its_steps_and_finishes_it()
    {
        var id = $"pushgate-{Guid.NewGuid():N}"[..20];

        // When a script starts a progress with nested steps
        var (status, started) = await post("/api/progress", $$"""
            { "name": "PushGate", "id": "{{id}}", "by": "push-gate.sh",
              "steps": [ { "id": "frontend", "title": "Frontend checks" },
                         { "id": "suites", "title": "Gate suites", "steps": [ { "id": "core" }, { "id": "explorer" } ] } ] }
            """);
        status.ShouldBe(HttpStatusCode.OK);
        started["v"]!.GetValue<int>().ShouldBe(1);
        started["started"]!.GetValue<bool>().ShouldBeTrue();
        started["progress"]!["counts"]!["queued"]!.GetValue<int>().ShouldBe(3);

        // And reports one step running with progress inside it, and a total it does not know yet
        (await post($"/api/progress/{id}/report", """{ "step": "explorer", "state": "running", "done": 37, "total": 120, "unit": "tests" }""")).Status
            .ShouldBe(HttpStatusCode.OK);
        var (_, unknown) = await post($"/api/progress/{id}/report", """{ "step": "explorer", "total": null }""");
        unknown["progress"]!["steps"]![1]!["steps"]![1]!["total"].ShouldBeNull();

        // Then a read nests the steps, names the running one and leaves out what has no value
        var read = JsonNode.Parse(await Host.Server.CreateClient().GetStringAsync($"/api/progress/{id}", ct))!;
        read["current"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["explorer"]);
        read["steps"]![0]!.AsObject().ContainsKey("note").ShouldBeFalse();
        read["state"]!.GetValue<string>().ShouldBe("running");

        // And when it finishes, the list leaves it among the recently finished, and it takes no more reports
        var (_, finished) = await post($"/api/progress/{id}/finish", """{ "state": "done" }""");
        finished["progress"]!["state"]!.GetValue<string>().ShouldBe("done");
        (await post($"/api/progress/{id}/report", """{ "step": "core", "state": "done" }""")).Status.ShouldBe(HttpStatusCode.Conflict);

        var list = JsonNode.Parse(await Host.Server.CreateClient().GetStringAsync("/api/progress?state=finished", ct))!.AsArray();
        list.ShouldContain(x => x!["id"]!.GetValue<string>() == id);
    }

    [Fact]
    public async Task A_report_to_no_progress_is_a_404_and_one_out_of_shape_is_a_400_saying_why()
    {
        var (missing, body) = await post("/api/progress/no-such-progress/report", """{ "message": "hello" }""");
        missing.ShouldBe(HttpStatusCode.NotFound);
        // The one error body (critterstack#90): its reasons in `errors`, the contract version beside them.
        body["errors"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["no progress 'no-such-progress'"]);
        body["v"]!.GetValue<int>().ShouldBe(1);

        var (refused, why) = await post("/api/progress", """{ "name": "", "id": "Not An Id" }""");
        refused.ShouldBe(HttpStatusCode.BadRequest);
        why["errors"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldContain("'name' is required");
    }

    [Fact]
    public async Task A_progress_tied_to_a_node_no_plan_has_is_refused()
    {
        var (status, body) = await post("/api/progress", """{ "name": "PushGate", "plan": "no-such-plan", "node": "gate" }""");

        status.ShouldBe(HttpStatusCode.BadRequest);
        body["errors"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["no plan 'no-such-plan'"]);
    }

    [Fact]
    public async Task The_command_line_prints_the_id_it_started_and_reports_by_it()
    {
        var output = new StringWriter();
        var log = new StringWriter();
        var errors = new List<string>();
        var start = ProgressCommand.Parse(["progress", "start", "Docs build", "--step", "site:Site"], _ => null, errors)!;

        (await ProgressCommand.RunAsync(start, Host.Server.CreateClient(), output, log)).ShouldBe(0);
        var id = output.ToString().Trim();
        id.ShouldStartWith("docs-build-");
        log.ToString().ShouldBeEmpty();

        var report = ProgressCommand.Parse(["progress", "report", "--id", id, "--step", "site", "--state", "done"], _ => null, errors)!;
        (await ProgressCommand.RunAsync(report, Host.Server.CreateClient(), new StringWriter(), log)).ShouldBe(0);
        log.ToString().ShouldBeEmpty();

        var read = await Host.Server.CreateClient().GetFromJsonAsync<JsonNode>($"/api/progress/{id}", ct);
        read!["steps"]![0]!["state"]!.GetValue<string>().ShouldBe("done");
    }
}
