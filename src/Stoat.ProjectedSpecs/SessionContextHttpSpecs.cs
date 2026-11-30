using System.Text.Json;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;

namespace Stoat.ProjectedSpecs;

/// <summary>stoat#186: the SessionStart hook posts its payload, and whatever comes back goes straight into the session.</summary>
[BobcatFeature("Session Context Http"), BobcatScenario]
public class SessionContextHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private static string checkout(string slug)
    {
        var root = Path.Combine(Path.GetTempPath(), "stoat-session-context-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "config"), $"[remote \"origin\"]\n\turl = https://github.com/{slug}.git\n");
        return root;
    }

    private async Task<string> sessionStart(string body)
    {
        var result = await Host.Scenario(x =>
        {
            x.Post.Text(body).ToUrl("/api/agents/session-context");
            x.StatusCodeShouldBe(200);
        });
        return await result.ReadAsTextAsync();
    }

    private static string payload(string cwd) => JsonSerializer.Serialize(new { session_id = "s1", hook_event_name = "SessionStart", source = "startup", cwd });

    [Fact]
    public async Task A_session_in_a_repository_a_plan_names_hears_what_is_ready_there()
    {
        // Given a plan on a repository, with a node ready to work
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("known", "Known", null, new Dictionary<string, string> { ["app"] = "JasperFx/known" }, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "import-board", Kind = "test-run-gate", Title = "Import the board", Skills = ["critterstack-sdd-event-model-import"], DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/known/nodes");
            x.StatusCodeShouldBe(201);
        });

        // When a session starts in a checkout of it
        var answer = await sessionStart(payload(checkout("JasperFx/known")));

        // Then the hook's output carries the node and its skills
        var output = JsonDocument.Parse(answer).RootElement.GetProperty("hookSpecificOutput");
        output.GetProperty("hookEventName").GetString().ShouldBe("SessionStart");
        var context = output.GetProperty("additionalContext").GetString()!;
        context.ShouldContain("known/import-board: Import the board (skills: critterstack-sdd-event-model-import)");
    }

    [Fact]
    public async Task A_session_in_a_repository_stoat_does_not_know_hears_nothing()
    {
        (await sessionStart(payload(checkout("Someone/else")))).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_session_outside_any_checkout_hears_nothing()
    {
        (await sessionStart(payload(Path.GetTempPath()))).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_payload_that_is_not_json_hears_nothing()
    {
        (await sessionStart("not json")).ShouldBeEmpty();
    }
}
