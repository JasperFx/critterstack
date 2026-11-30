using System.Text.Json.Nodes;
using Shouldly;
using Stoat.Coordination.Sessions;
using Stoat.Hosting.Setup;

namespace Stoat.Tests;

/// <summary>stoat#174: <c>stoat setup</c> merges into what is there, owns only what it wrote, and takes back exactly that.</summary>
public class SetupTests : IDisposable
{
    private const string Url = "http://localhost:5526";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stoat-setup-" + Guid.NewGuid().ToString("N"));
    private readonly string _claude;
    private readonly string _home;
    private readonly string _repo;
    private DateTimeOffset _now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    // Somebody's real settings: a top-level key, a hook of their own on an event setup also uses, and one setup never touches.
    private const string TheirSettings = """
        {
          "model": "opus",
          "permissions": { "allow": [ "Bash(git status)" ] },
          "hooks": {
            "SessionEnd": [ { "hooks": [ { "type": "command", "command": "say goodbye" } ] } ],
            "Stop": [ { "hooks": [ { "type": "command", "command": "say done" } ] } ]
          }
        }
        """;

    private const string TheirMcp = """
        {
          "mcpServers": {
            "github": { "type": "stdio", "command": "github-mcp" }
          }
        }
        """;

    public SetupTests()
    {
        _home = Path.Combine(_root, "home");
        _claude = Path.Combine(_home, ".claude");
        _repo = Path.Combine(_root, "repo");
        Directory.CreateDirectory(_claude);
        Directory.CreateDirectory(Path.Combine(_repo, ".git"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string settingsPath => Path.Combine(_claude, "settings.json");
    private string mcpPath => Path.Combine(_repo, ".mcp.json");
    private string backups => Path.Combine(_claude, "stoat", "backups");

    private SetupReport run(bool dryRun = false, bool uninstall = false, string url = Url, bool withRepo = true)
    {
        _now = _now.AddMinutes(1);
        return ClaudeSetup.Run(new SetupOptions(_claude, withRepo && !uninstall ? _repo : null, url, dryRun, uninstall, "0.5.0", _now), _home);
    }

    private static JsonObject read(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    private static IEnumerable<string> commands(JsonObject settings, string @event)
        => (settings["hooks"]?[@event] as JsonArray ?? [])
            .SelectMany(entry => entry!["hooks"]!.AsArray())
            .Select(hook => (string)hook!["command"]!);

    private string sidecar => ClaudeSetup.HooksFor(_claude, Url, _home)[0].Command;
    private string journal => ClaudeSetup.HooksFor(_claude, Url, _home)[2].Command;
    private string context => ClaudeSetup.HooksFor(_claude, Url, _home)[3].Command;

    [Fact]
    public void the_hooks_are_the_events_the_sidecar_source_and_the_journal_understand()
    {
        var hooks = ClaudeSetup.HooksFor(_claude, Url, _home);

        hooks.Select(h => h.Event).Distinct().ShouldBe(
            [HookEvents.Notification, HookEvents.SessionEnd, "SessionStart", "PostToolUse"], ignoreOrder: true);
        hooks.Single(h => h.Event == "PostToolUse").Matcher.ShouldBe("Bash");

        // The default config root writes exactly the form docs/guide/first-agent.md has always shown by hand.
        sidecar.ShouldBe("mkdir -p ~/.claude/stoat/hooks && cat > ~/.claude/stoat/hooks/$CLAUDE_CODE_SESSION_ID.json");
        journal.ShouldBe("curl -s -m 2 -o /dev/null -H 'Content-Type: application/json' --data-binary @- http://localhost:5526/api/agents/hooks || true");
    }

    [Fact]
    public void a_custom_config_root_puts_the_sidecars_where_the_server_reads_them()
    {
        var elsewhere = Path.Combine(_root, "it's elsewhere");

        var command = ClaudeSetup.HooksFor(elsewhere, Url, _home)[0].Command;

        var directory = Path.Combine(elsewhere, "stoat", "hooks").Replace("'", "'\\''");
        command.ShouldBe($"mkdir -p '{directory}' && cat > '{directory}'/$CLAUDE_CODE_SESSION_ID.json");
    }

    [Fact]
    public void it_merges_into_settings_with_hooks_of_their_own_and_keeps_every_one()
    {
        File.WriteAllText(settingsPath, TheirSettings);

        var report = run();

        report.Problems.ShouldBeEmpty();
        var settings = read(settingsPath);
        ((string)settings["model"]!).ShouldBe("opus");
        settings["permissions"]!["allow"]![0]!.GetValue<string>().ShouldBe("Bash(git status)");
        commands(settings, "Stop").ShouldBe(["say done"]);
        commands(settings, HookEvents.SessionEnd).ShouldBe(["say goodbye", sidecar, journal]);
        commands(settings, HookEvents.Notification).ShouldBe([sidecar]);
        commands(settings, "SessionStart").ShouldBe([journal, context]);
        commands(settings, "PostToolUse").ShouldBe([journal]);
        settings["hooks"]!["PostToolUse"]![0]!["matcher"]!.GetValue<string>().ShouldBe("Bash");
    }

    [Fact]
    public void it_merges_into_an_mcp_json_with_other_servers()
    {
        File.WriteAllText(mcpPath, TheirMcp);

        run();

        var mcp = read(mcpPath);
        mcp["mcpServers"]!["github"]!["command"]!.GetValue<string>().ShouldBe("github-mcp");
        mcp["mcpServers"]!["stoat"]!["type"]!.GetValue<string>().ShouldBe("http");
        mcp["mcpServers"]!["stoat"]!["url"]!.GetValue<string>().ShouldBe("http://localhost:5526/api/mcp");
    }

    [Fact]
    public void it_creates_both_files_when_neither_exists()
    {
        run();

        File.Exists(settingsPath).ShouldBeTrue();
        read(mcpPath)["mcpServers"]!["stoat"].ShouldNotBeNull();
        Directory.Exists(backups).ShouldBeFalse(); // nothing existed, so there was nothing to back up
    }

    [Fact]
    public void a_second_run_is_a_no_op()
    {
        File.WriteAllText(settingsPath, TheirSettings);
        File.WriteAllText(mcpPath, TheirMcp);
        run();
        var settingsAfterFirst = File.ReadAllText(settingsPath);
        var mcpAfterFirst = File.ReadAllText(mcpPath);
        var manifestAfterFirst = File.ReadAllText(ClaudeSetup.ManifestPath(_claude));
        var backupsAfterFirst = Directory.GetFiles(backups).Length;

        var second = run();

        second.Changed.ShouldBeFalse();
        second.Notes.ShouldBeEmpty();
        File.ReadAllText(settingsPath).ShouldBe(settingsAfterFirst);
        File.ReadAllText(mcpPath).ShouldBe(mcpAfterFirst);
        File.ReadAllText(ClaudeSetup.ManifestPath(_claude)).ShouldBe(manifestAfterFirst);
        Directory.GetFiles(backups).Length.ShouldBe(backupsAfterFirst);
    }

    [Fact]
    public void uninstall_takes_back_exactly_what_it_added()
    {
        File.WriteAllText(settingsPath, TheirSettings);
        File.WriteAllText(mcpPath, TheirMcp);
        run();

        var report = run(uninstall: true);

        report.Problems.ShouldBeEmpty();
        JsonNode.DeepEquals(read(settingsPath), JsonNode.Parse(TheirSettings)).ShouldBeTrue(File.ReadAllText(settingsPath));
        JsonNode.DeepEquals(read(mcpPath), JsonNode.Parse(TheirMcp)).ShouldBeTrue(File.ReadAllText(mcpPath));
        File.Exists(ClaudeSetup.ManifestPath(_claude)).ShouldBeFalse();
    }

    [Fact]
    public void uninstall_deletes_the_files_it_created()
    {
        run();

        run(uninstall: true);

        File.Exists(settingsPath).ShouldBeFalse();
        File.Exists(mcpPath).ShouldBeFalse();
    }

    [Fact]
    public void a_hook_already_written_by_hand_is_never_taken_by_uninstall()
    {
        var byHand = new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                [HookEvents.Notification] = new JsonArray(new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = sidecar }),
                }),
            },
        };
        File.WriteAllText(settingsPath, byHand.ToJsonString());

        var install = run();
        install.Notes.ShouldContain(n => n.Contains("already in") && n.Contains(HookEvents.Notification));
        commands(read(settingsPath), HookEvents.Notification).ShouldBe([sidecar]); // not added twice

        run(uninstall: true);

        commands(read(settingsPath), HookEvents.Notification).ShouldBe([sidecar]);
        commands(read(settingsPath), "SessionStart").ShouldBeEmpty();
    }

    [Fact]
    public void a_hook_edited_since_setup_wrote_it_is_left_alone_by_uninstall()
    {
        run();
        var edited = File.ReadAllText(settingsPath).Replace("http://localhost:5526/api/agents/hooks || true\"", "http://localhost:7000/api/agents/hooks || true\"");
        File.WriteAllText(settingsPath, edited);

        var report = run(uninstall: true);

        report.Notes.ShouldContain(n => n.Contains("edited or removed since"));
        commands(read(settingsPath), "SessionStart").ShouldBe([journal.Replace("5526", "7000")]);
        commands(read(settingsPath), HookEvents.Notification).ShouldBeEmpty();
    }

    [Fact]
    public void dry_run_writes_nothing()
    {
        File.WriteAllText(settingsPath, TheirSettings);

        var report = run(dryRun: true);

        report.Changed.ShouldBeTrue();
        report.Changes.ShouldContain(c => c.File == mcpPath);
        File.ReadAllText(settingsPath).ShouldBe(TheirSettings);
        File.Exists(mcpPath).ShouldBeFalse();
        File.Exists(ClaudeSetup.ManifestPath(_claude)).ShouldBeFalse();
        Directory.Exists(Path.Combine(_claude, "stoat")).ShouldBeFalse();
    }

    [Fact]
    public void a_dry_run_uninstall_writes_nothing_either()
    {
        File.WriteAllText(settingsPath, TheirSettings);
        run();
        var installed = File.ReadAllText(settingsPath);
        var manifest = File.ReadAllText(ClaudeSetup.ManifestPath(_claude));

        var report = run(dryRun: true, uninstall: true);

        report.Changed.ShouldBeTrue();
        File.ReadAllText(settingsPath).ShouldBe(installed);
        File.ReadAllText(ClaudeSetup.ManifestPath(_claude)).ShouldBe(manifest);
    }

    [Fact]
    public void the_previous_file_is_backed_up_before_it_changes()
    {
        File.WriteAllText(settingsPath, TheirSettings);
        File.WriteAllText(mcpPath, TheirMcp);

        var report = run();

        report.Backups.Count.ShouldBe(2);
        File.ReadAllText(report.Backups.Single(b => Path.GetFileName(b).StartsWith("settings.json."))).ShouldBe(TheirSettings);
        File.ReadAllText(report.Backups.Single(b => Path.GetFileName(b).StartsWith("repo.mcp.json."))).ShouldBe(TheirMcp);
    }

    [Fact]
    public void a_later_setup_upgrades_what_an_earlier_one_wrote()
    {
        File.WriteAllText(settingsPath, TheirSettings);
        run(url: "http://localhost:5600");

        var report = run(url: Url);

        report.Problems.ShouldBeEmpty();
        var settings = read(settingsPath);
        commands(settings, HookEvents.SessionEnd).ShouldBe(["say goodbye", sidecar, journal]);
        commands(settings, "SessionStart").ShouldBe([journal, context]);
        settings.ToJsonString().ShouldNotContain("5600");
        read(mcpPath)["mcpServers"]!["stoat"]!["url"]!.GetValue<string>().ShouldBe("http://localhost:5526/api/mcp");

        // ...and what the upgrade wrote is what uninstall then takes back.
        run(uninstall: true);
        JsonNode.DeepEquals(read(settingsPath), JsonNode.Parse(TheirSettings)).ShouldBeTrue();
    }

    [Fact]
    public void a_stoat_server_somebody_else_wrote_is_left_alone()
    {
        File.WriteAllText(mcpPath, """{ "mcpServers": { "stoat": { "type": "http", "url": "http://devbox:5526/api/mcp" } } }""");
        var before = File.ReadAllText(mcpPath);

        var report = run();

        report.Problems.ShouldContain(p => p.Contains("that setup did not write"));
        File.ReadAllText(mcpPath).ShouldBe(before);
        File.Exists(settingsPath).ShouldBeTrue(); // the machine half still went in
    }

    [Fact]
    public void a_settings_file_with_comments_is_refused_rather_than_rewritten()
    {
        const string withComments = """
            {
              // my hooks
              "model": "opus"
            }
            """;
        File.WriteAllText(settingsPath, withComments);

        var report = run();

        report.Problems.ShouldContain(p => p.Contains("has comments"));
        File.ReadAllText(settingsPath).ShouldBe(withComments);
        Directory.Exists(backups).ShouldBeFalse();
    }

    [Fact]
    public void an_unparseable_settings_file_is_refused()
    {
        File.WriteAllText(settingsPath, "{ \"hooks\": ");

        var report = run();

        report.Problems.ShouldContain(p => p.Contains("not valid JSON"));
        File.ReadAllText(settingsPath).ShouldBe("{ \"hooks\": ");
    }

    [Fact]
    public void a_repository_root_is_the_git_root_above_including_a_worktree()
    {
        var nested = Path.Combine(_repo, "src", "deep");
        Directory.CreateDirectory(nested);
        ClaudeSetup.FindRepositoryRoot(nested).ShouldBe(_repo);

        var worktree = Path.Combine(_root, "worktree");
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: /elsewhere");
        ClaudeSetup.FindRepositoryRoot(worktree).ShouldBe(worktree);
    }

    [Fact]
    public void uninstall_reaches_every_repository_setup_wrote_to()
    {
        var second = Path.Combine(_root, "second");
        Directory.CreateDirectory(second);
        run();
        ClaudeSetup.Run(new SetupOptions(_claude, second, Url, false, false, "0.5.0", _now.AddMinutes(5)), _home);
        File.Exists(Path.Combine(second, ".mcp.json")).ShouldBeTrue();

        run(uninstall: true);

        File.Exists(mcpPath).ShouldBeFalse();
        File.Exists(Path.Combine(second, ".mcp.json")).ShouldBeFalse();
    }
}

/// <summary>What <c>stoat setup</c> says about the server and this machine's skills.</summary>
public class SetupServerTests
{
    [Fact]
    public void with_no_server_at_another_address_setup_says_how_to_start_it_there()
    {
        var elsewhere = new StringWriter();
        SetupCommand.PrintServer(new SetupCommand.ServerProbe("http://localhost:5626", "http://localhost:5628", false, false), elsewhere);
        elsewhere.ToString().ShouldContain("This setup points at http://localhost:5626 (receiver http://localhost:5628), so start it there");

        var defaults = new StringWriter();
        SetupCommand.PrintServer(new SetupCommand.ServerProbe("http://localhost:5526", "http://localhost:5527", false, false), defaults);
        defaults.ToString().ShouldNotContain("This setup points at");
    }

    // stoat#185: a worker is only told about the skills it can load, so setup says which ones this machine lacks.
    [Fact]
    public void setup_says_which_skills_the_plans_use_that_are_not_installed()
    {
        var root = Path.Combine(Path.GetTempPath(), "stoat-setup-skills-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "skills", "here"));
        try
        {
            var output = new StringWriter();
            SetupCommand.PrintSkills(["here", "gone"], root, output);
            output.ToString().ShouldContain("1 of 2 that plans here use not installed: gone");

            output = new StringWriter();
            SetupCommand.PrintSkills(["here"], root, output);
            output.ToString().ShouldContain("all 1 that plans here use are installed");

            output = new StringWriter();
            SetupCommand.PrintSkills([], root, output);
            output.ToString().ShouldBeEmpty();
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
