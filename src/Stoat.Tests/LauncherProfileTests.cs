using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#69: launching through a profile. What matters is what a profile refuses — a spend cap it
/// cannot enforce, a template with no prompt — because each would otherwise fail silently mid-run.
/// </summary>
public class LauncherProfileTests
{
    private static LauncherProfile builtIn(string name) => LauncherProfiles.BuiltIn[name];

    [Fact]
    public void claude_is_todays_launch_with_the_budget_model_and_a_preset_session()
    {
        var errors = new List<string>();
        var launch = LauncherProfiles.Render(builtIn("claude"), "do the thing", 2.5, "opus", "abc", "--dangerously-skip-permissions", errors);

        errors.ShouldBeEmpty();
        launch.Command.ShouldBe("claude");
        launch.Arguments.ShouldBe(["-p", "do the thing", "--max-budget-usd", "2.5", "--model", "opus", "--session-id", "abc",
            "--output-format", "json", "--dangerously-skip-permissions"]);
    }

    [Fact]
    public void a_launched_claude_agent_is_handed_the_stoat_mcp_server_so_ask_person_exists_for_it()
    {
        // stoat#129: spawned agents got NO Stoat MCP server, so a prompt telling them to call ask_person was one
        // they could not follow. The config names the host the runner itself talks to.
        var config = LauncherProfiles.StoatMcpConfig("http://localhost:5526/");
        var launch = LauncherProfiles.Render(builtIn("claude"), "p", null, null, "abc", "--dangerously-skip-permissions", [], config);

        var at = launch.Arguments.ToList().IndexOf("--mcp-config");
        at.ShouldBeGreaterThan(0);
        using var json = System.Text.Json.JsonDocument.Parse(launch.Arguments[at + 1]);
        var stoat = json.RootElement.GetProperty("mcpServers").GetProperty("stoat");
        stoat.GetProperty("type").GetString().ShouldBe("http");
        stoat.GetProperty("url").GetString().ShouldBe("http://localhost:5526/api/mcp?profile=worker");
    }

    [Fact]
    public void a_launcher_that_takes_no_mcp_config_is_never_handed_one()
    {
        var launch = LauncherProfiles.Render(builtIn("codex"), "p", null, null, null, null, [], LauncherProfiles.StoatMcpConfig("http://x"));
        launch.Arguments.ShouldNotContain("--mcp-config");
        builtIn("codex").TakesMcp.ShouldBeFalse();
    }

    [Fact]
    public void resuming_an_agent_reopens_its_own_session_headless_rather_than_starting_one()
    {
        // stoat#129, #132: the runner resumes the agent that opened a red or conflicting PR, in its own context.
        var errors = new List<string>();
        var launch = LauncherProfiles.Render(builtIn("claude"), "fix CI", null, null, "abc", "--dangerously-skip-permissions", errors,
            resume: true);

        errors.ShouldBeEmpty();
        launch.Arguments.Take(2).ShouldBe(["-p", "fix CI"]);
        launch.Arguments.ShouldContain("--resume");
        launch.Arguments[launch.Arguments.ToList().IndexOf("--resume") + 1].ShouldBe("abc");
        launch.Arguments.ShouldNotContain("--session-id");

        var refused = new List<string>();
        LauncherProfiles.Render(builtIn("codex"), "p", null, null, "abc", null, refused, resume: true);
        refused.ShouldHaveSingleItem().ShouldContain("cannot resume");
    }

    [Fact]
    public void only_a_launcher_with_a_json_result_reports_one()
    {
        // stoat#115: an unverified launcher without a JSON mode keeps today's behaviour exactly.
        builtIn("claude").ReportsResult.ShouldBeTrue();
        builtIn("codex").ReportsResult.ShouldBeFalse();
        builtIn("gemini").ReportsResult.ShouldBeFalse();
        LauncherProfiles.Render(builtIn("codex"), "p", null, null, null, null, []).Arguments.ShouldNotContain("--output-format");
    }

    [Fact]
    public void a_budget_the_tool_cannot_enforce_is_refused_not_dropped()
    {
        var errors = new List<string>();
        LauncherProfiles.Render(builtIn("codex"), "p", 2.5, null, null, null, errors);

        errors.ShouldHaveSingleItem().ShouldContain("no spend cap");
    }

    [Fact]
    public void a_tool_with_no_preset_session_simply_gets_none()
    {
        var errors = new List<string>();
        var launch = LauncherProfiles.Render(builtIn("gemini"), "p", null, null, "abc", null, errors);

        errors.ShouldBeEmpty();
        launch.Arguments.ShouldBe(["--prompt", "p"]);
        builtIn("gemini").TakesSession.ShouldBeFalse();
    }

    [Fact]
    public void only_claude_is_marked_verified_until_someone_runs_the_others()
    {
        LauncherProfiles.BuiltIn.Values.Where(p => p.Verified).Select(p => p.Name).ShouldBe(["claude"]);
    }

    [Fact]
    public void the_permission_posture_is_each_tools_own_vocabulary()
    {
        LauncherProfiles.NamesAPermissionPosture(builtIn("codex"), "--full-auto").ShouldBeTrue();
        LauncherProfiles.NamesAPermissionPosture(builtIn("gemini"), "--approval-mode=yolo").ShouldBeTrue();

        // Claude's flag means nothing to Codex: passing it would start agents that stall on every write.
        LauncherProfiles.NamesAPermissionPosture(builtIn("codex"), "--dangerously-skip-permissions").ShouldBeFalse();
    }

    [Fact]
    public void a_profiles_file_adds_a_tool_and_can_replace_a_built_in()
    {
        var path = Path.Combine(Path.GetTempPath(), $"launchers-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            [
              { "name": "aider", "command": "aider", "arguments": ["--message", "{prompt}", "--yes"], "postureFlags": ["--yes"] },
              { "name": "claude", "command": "/opt/claude-wrapper", "arguments": ["-p", "{prompt}"] }
            ]
            """);
        try
        {
            var errors = new List<string>();
            var profiles = LauncherProfiles.Load(path, errors);

            errors.ShouldBeEmpty();
            profiles["aider"].Command.ShouldBe("aider");
            profiles["claude"].Command.ShouldBe("/opt/claude-wrapper");
            profiles["codex"].ShouldNotBeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void a_profile_that_never_passes_the_prompt_is_rejected()
    {
        var path = Path.Combine(Path.GetTempPath(), $"launchers-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """[ { "name": "mute", "command": "mute", "arguments": ["--go"] } ]""");
        try
        {
            var errors = new List<string>();
            LauncherProfiles.Load(path, errors).ContainsKey("mute").ShouldBeFalse();
            errors.ShouldHaveSingleItem().ShouldContain("never passes {prompt}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ------------------------------------------------------------------- stoat#113: resuming the agent

    [Fact]
    public void a_claude_agent_is_resumed_from_its_own_worktree_by_its_preset_session()
    {
        var resume = LauncherProfiles.Resume(builtIn("claude"), "0d7c6a3e-5b0f", "/code/wolverine-core-mode")!;

        resume.Command.ShouldBe("cd /code/wolverine-core-mode && claude --resume 0d7c6a3e-5b0f");
        resume.Session.ShouldBe("0d7c6a3e-5b0f");
        resume.Worktree.ShouldBe("/code/wolverine-core-mode");
    }

    [Fact]
    public void a_worktree_path_with_spaces_or_quotes_is_quoted_for_the_shell()
    {
        LauncherProfiles.Resume(builtIn("claude"), "s1", "/Users/me/My Code/it's-here")!.Command
            .ShouldBe("cd '/Users/me/My Code/it'\\''s-here' && claude --resume s1");
    }

    [Fact]
    public void no_resume_is_offered_without_a_preset_session_or_a_way_to_resume_one()
    {
        // Codex and Gemini take no preset session, so there is nothing to resume; a guess would open the wrong one.
        LauncherProfiles.Resume(builtIn("codex"), "s1", "/code/x").ShouldBeNull();
        LauncherProfiles.Resume(builtIn("claude"), null, "/code/x").ShouldBeNull();
        LauncherProfiles.Resume(builtIn("claude") with { ResumeArguments = null }, "s1", "/code/x").ShouldBeNull();
    }
}
