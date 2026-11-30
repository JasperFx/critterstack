using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Stoat.Coordination.Sessions;
using Stoat.Hosting.Setup;

namespace Stoat.Tests;

/// <summary>
/// <c>critterstack setup</c> merges the MCP server and the session hooks into what is there, owns only what it wrote, and takes
/// back exactly that. The hooks only report (critterstack#17): none prints into a session. An earlier setup's hooks that no longer
/// match are replaced by its record, its session-context hook among them. Every test runs against a temporary home folder.
/// </summary>
public class SetupTests : IDisposable
{
    private const string Url = "http://localhost:5526";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stoat-setup-" + Guid.NewGuid().ToString("N"));
    private readonly string _claude;
    private readonly string _home;
    private readonly string _repo;
    private DateTimeOffset _now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    // Somebody's real settings: a top-level key, a hook of their own on an event an earlier setup also used, and one it never touched.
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

    // Hooks an earlier Stoat's setup wrote, as it wrote them: its sidecars under stoat/, its journal, and the session context
    // it printed into a starting session.
    private const string Sidecar = "mkdir -p ~/.claude/stoat/hooks && cat > ~/.claude/stoat/hooks/$CLAUDE_CODE_SESSION_ID.json";
    private const string Journal = "curl -s -m 2 -o /dev/null -H 'Content-Type: application/json' --data-binary @- http://localhost:5526/api/agents/hooks || true";
    private const string Context = "curl -s -f -m 2 -H 'Content-Type: application/json' --data-binary @- http://localhost:5526/api/agents/session-context || true";

    private static readonly ManagedHook[] EarlierHooks =
    [
        new("Notification", null, Sidecar, ""),
        new("SessionEnd", null, Sidecar, ""),
        new("SessionStart", null, Journal, ""),
        new("SessionStart", "startup|clear|compact", Context, ""),
        new("SessionEnd", null, Journal, ""),
        new("PostToolUse", "Bash", Journal, ""),
    ];

    // What this setup writes.
    private string sidecar => ClaudeSetup.HooksFor(_claude, Url, _home)[0].Command;
    private string journal => ClaudeSetup.HooksFor(_claude, Url, _home)[2].Command;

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
    private string backups => Path.Combine(_claude, "critterstack", "backups");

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

    /// <summary>What an earlier setup left: its hooks merged into <paramref name="settings"/>, and its record of them.</summary>
    private void earlierSetup(string settings, bool createdFile = false)
    {
        var root = JsonNode.Parse(settings)!.AsObject();
        var createdHooks = root["hooks"] is null;
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        root["hooks"] = hooks;
        foreach (var hook in EarlierHooks)
        {
            if (hooks[hook.Event] is not JsonArray array) hooks[hook.Event] = array = new JsonArray();
            var entry = new JsonObject();
            if (hook.Matcher is not null) entry["matcher"] = hook.Matcher;
            entry["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = hook.Command });
            array.Add(entry);
        }
        File.WriteAllText(settingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var manifest = new SetupManifest
        {
            Version = "0.6.0",
            WrittenAt = _now,
            Settings = new SetupManifest.SettingsRecord
            {
                Path = settingsPath,
                CreatedFile = createdFile,
                CreatedHooksObject = createdHooks,
                Hooks = EarlierHooks.Select(h => new SetupManifest.HookRecord { Event = h.Event, Matcher = h.Matcher, Command = h.Command }).ToList()
            }
        };
        // Where an earlier Stoat's setup kept its record.
        Directory.CreateDirectory(ClaudeSetup.EarlierSetupDirectory(_claude));
        File.WriteAllText(Path.Combine(ClaudeSetup.EarlierSetupDirectory(_claude), ClaudeSetup.ManifestFile),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void the_hooks_are_the_events_the_sidecar_source_and_the_journal_understand()
    {
        var hooks = ClaudeSetup.HooksFor(_claude, Url, _home);

        hooks.Select(h => h.Event).Distinct().ShouldBe(
            [HookEvents.Notification, HookEvents.SessionEnd, "SessionStart", "PostToolUse"], ignoreOrder: true);
        hooks.Single(h => h.Event == "PostToolUse").Matcher.ShouldBe("Bash");

        // The default config root writes the short form a person would write by hand, under critterstack's own folder.
        sidecar.ShouldBe("mkdir -p ~/.claude/critterstack/hooks && cat > ~/.claude/critterstack/hooks/$CLAUDE_CODE_SESSION_ID.json");
        journal.ShouldBe("curl -s -m 2 -o /dev/null -H 'Content-Type: application/json' --data-binary @- http://localhost:5526/api/agents/hooks || true");
    }

    [Fact]
    public void a_hook_never_tells_a_session_anything()
    {
        // The rule of thumb (critterstack#1): critterstack watches sessions and never steers one, so no hook prints into it.
        foreach (var hook in ClaudeSetup.HooksFor(_claude, Url, _home))
        {
            (hook.Command.Contains("-o /dev/null") || hook.Command.Contains(" cat > ")).ShouldBeTrue(hook.Command);
            hook.Command.ShouldNotContain("session-context");
        }
    }

    [Fact]
    public void a_custom_config_root_puts_the_sidecars_where_the_server_reads_them()
    {
        var elsewhere = Path.Combine(_root, "it's elsewhere");

        var command = ClaudeSetup.HooksFor(elsewhere, Url, _home)[0].Command;

        var directory = Path.Combine(elsewhere, "critterstack", "hooks").Replace("'", "'\\''");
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
        commands(settings, "SessionStart").ShouldBe([journal]);
        commands(settings, "PostToolUse").ShouldBe([journal]);
        settings["hooks"]!["PostToolUse"]![0]!["matcher"]!.GetValue<string>().ShouldBe("Bash");
    }

    [Fact]
    public void an_earlier_setups_hooks_are_upgraded_by_record_and_its_session_context_hook_taken_out()
    {
        earlierSetup(TheirSettings);
        commands(read(settingsPath), "SessionStart").ShouldBe([Journal, Context]);

        var report = run();

        report.Problems.ShouldBeEmpty();
        var settings = read(settingsPath);
        // The journal is the same command and stays; the sidecar moved to critterstack's folder; the context hook is gone.
        commands(settings, "SessionStart").ShouldBe([journal]);
        commands(settings, HookEvents.SessionEnd).ShouldBe(["say goodbye", journal, sidecar]);
        commands(settings, HookEvents.Notification).ShouldBe([sidecar]);
        commands(settings, "Stop").ShouldBe(["say done"]);
        File.ReadAllText(ClaudeSetup.ManifestPath(_claude)).ShouldNotContain("session-context");
        File.ReadAllText(ClaudeSetup.ManifestPath(_claude)).ShouldNotContain("stoat/hooks");
    }

    [Fact]
    public void a_hook_written_by_hand_is_never_taken()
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
    public void it_merges_into_an_mcp_json_with_other_servers()
    {
        File.WriteAllText(mcpPath, TheirMcp);

        run();

        var mcp = read(mcpPath);
        mcp["mcpServers"]!["github"]!["command"]!.GetValue<string>().ShouldBe("github-mcp");
        mcp["mcpServers"]!["critterstack"]!["type"]!.GetValue<string>().ShouldBe("http");
        mcp["mcpServers"]!["critterstack"]!["url"]!.GetValue<string>().ShouldBe("http://localhost:5526/api/mcp");
    }

    [Fact]
    public void it_creates_both_files_when_neither_exists()
    {
        run();

        read(mcpPath)["mcpServers"]!["critterstack"].ShouldNotBeNull();
        File.Exists(settingsPath).ShouldBeTrue();
        Directory.Exists(backups).ShouldBeFalse(); // nothing existed, so there was nothing to back up
    }

    [Fact]
    public void a_second_run_is_a_no_op()
    {
        earlierSetup(TheirSettings);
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
        earlierSetup(TheirSettings);
        File.WriteAllText(mcpPath, TheirMcp);
        run();

        var report = run(uninstall: true);

        report.Problems.ShouldBeEmpty();
        JsonNode.DeepEquals(read(settingsPath), JsonNode.Parse(TheirSettings)).ShouldBeTrue(File.ReadAllText(settingsPath));
        JsonNode.DeepEquals(read(mcpPath), JsonNode.Parse(TheirMcp)).ShouldBeTrue(File.ReadAllText(mcpPath));
        File.Exists(ClaudeSetup.ManifestPath(_claude)).ShouldBeFalse();
    }

    [Fact]
    public void uninstall_takes_out_an_earlier_setups_hooks_too_and_nothing_of_theirs()
    {
        earlierSetup(TheirSettings);

        run(uninstall: true);

        JsonNode.DeepEquals(read(settingsPath), JsonNode.Parse(TheirSettings)).ShouldBeTrue(File.ReadAllText(settingsPath));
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
    public void dry_run_writes_nothing()
    {
        earlierSetup(TheirSettings);
        var before = File.ReadAllText(settingsPath);
        var manifest = File.ReadAllText(ClaudeSetup.ManifestPath(_claude));

        var report = run(dryRun: true);

        report.Changed.ShouldBeTrue();
        report.Changes.ShouldContain(c => c.File == mcpPath);
        report.Changes.ShouldContain(c => c.File == settingsPath);
        File.ReadAllText(settingsPath).ShouldBe(before);
        File.Exists(mcpPath).ShouldBeFalse();
        File.ReadAllText(ClaudeSetup.ManifestPath(_claude)).ShouldBe(manifest);
        Directory.Exists(backups).ShouldBeFalse();
    }

    [Fact]
    public void a_dry_run_uninstall_writes_nothing_either()
    {
        File.WriteAllText(mcpPath, TheirMcp);
        run();
        var installed = File.ReadAllText(mcpPath);
        var manifest = File.ReadAllText(ClaudeSetup.ManifestPath(_claude));

        var report = run(dryRun: true, uninstall: true);

        report.Changed.ShouldBeTrue();
        File.ReadAllText(mcpPath).ShouldBe(installed);
        File.ReadAllText(ClaudeSetup.ManifestPath(_claude)).ShouldBe(manifest);
    }

    [Fact]
    public void the_previous_file_is_backed_up_before_it_changes()
    {
        earlierSetup(TheirSettings);
        var withHooks = File.ReadAllText(settingsPath);
        File.WriteAllText(mcpPath, TheirMcp);

        var report = run();

        report.Backups.Count.ShouldBe(2);
        File.ReadAllText(report.Backups.Single(b => Path.GetFileName(b).StartsWith("settings.json."))).ShouldBe(withHooks);
        File.ReadAllText(report.Backups.Single(b => Path.GetFileName(b).StartsWith("repo.mcp.json."))).ShouldBe(TheirMcp);
    }

    [Fact]
    public void a_later_setup_upgrades_what_an_earlier_one_wrote()
    {
        run(url: "http://localhost:5600");

        var report = run(url: Url);

        report.Problems.ShouldBeEmpty();
        read(mcpPath)["mcpServers"]!["critterstack"]!["url"]!.GetValue<string>().ShouldBe("http://localhost:5526/api/mcp");

        // ...and what the upgrade wrote is what uninstall then takes back.
        run(uninstall: true);
        File.Exists(mcpPath).ShouldBeFalse();
    }

    [Fact]
    public void a_critterstack_server_somebody_else_wrote_is_left_alone()
    {
        File.WriteAllText(mcpPath, """{ "mcpServers": { "critterstack": { "type": "http", "url": "http://devbox:5526/api/mcp" } } }""");
        var before = File.ReadAllText(mcpPath);

        var report = run();

        report.Problems.ShouldContain(p => p.Contains("that setup did not write"));
        File.ReadAllText(mcpPath).ShouldBe(before);
    }

    [Fact]
    public void a_settings_file_with_comments_is_refused_rather_than_rewritten()
    {
        earlierSetup(TheirSettings);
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
        earlierSetup(TheirSettings);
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
        ClaudeSetup.Run(new SetupOptions(_claude, second, Url, false, false, "0.5.0", _now.AddMinutes(5)));
        File.Exists(Path.Combine(second, ".mcp.json")).ShouldBeTrue();

        run(uninstall: true);

        File.Exists(mcpPath).ShouldBeFalse();
        File.Exists(Path.Combine(second, ".mcp.json")).ShouldBeFalse();
    }

    /// <summary>What an earlier Stoat's setup left in a repository: its <c>stoat</c> server beside the person's own, and
    /// its record of it under <c>{claude}/stoat</c>, with no server name (it only ever wrote <c>stoat</c>).</summary>
    private void earlierStoatServer(string url = "http://localhost:5526/api/mcp")
    {
        var mcp = JsonNode.Parse(TheirMcp)!.AsObject();
        mcp["mcpServers"]!["stoat"] = new JsonObject { ["type"] = "http", ["url"] = url };
        File.WriteAllText(mcpPath, mcp.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var manifest = new SetupManifest
        {
            Version = "0.6.0",
            WrittenAt = _now,
            Repositories = [new SetupManifest.RepositoryRecord { Path = mcpPath, Url = "http://localhost:5526/api/mcp" }],
        };
        Directory.CreateDirectory(ClaudeSetup.EarlierSetupDirectory(_claude));
        File.WriteAllText(Path.Combine(ClaudeSetup.EarlierSetupDirectory(_claude), ClaudeSetup.ManifestFile),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void the_stoat_server_an_earlier_setup_wrote_is_replaced_by_the_critterstack_one()
    {
        earlierStoatServer();

        var report = run();

        report.Problems.ShouldBeEmpty();
        var servers = read(mcpPath)["mcpServers"]!.AsObject();
        servers.ContainsKey("stoat").ShouldBeFalse();
        servers["critterstack"]!["url"]!.GetValue<string>().ShouldBe("http://localhost:5526/api/mcp");
        servers["github"]!["command"]!.GetValue<string>().ShouldBe("github-mcp");
        report.Changes.ShouldContain(c => c.Description.StartsWith("- mcpServers.stoat"));
        report.Changes.ShouldContain(c => c.Description.StartsWith("+ mcpServers.critterstack"));

        // The record moved with its folder, and now says what it wrote under the new name...
        Directory.Exists(ClaudeSetup.EarlierSetupDirectory(_claude)).ShouldBeFalse();
        File.ReadAllText(ClaudeSetup.ManifestPath(_claude)).ShouldContain("\"name\": \"critterstack\"");
        report.Notes.ShouldContain(n => n.StartsWith("Moved " + ClaudeSetup.EarlierSetupDirectory(_claude)));

        // ...so uninstall takes back exactly that, leaving the person's servers as they were.
        run(uninstall: true);
        JsonNode.DeepEquals(read(mcpPath), JsonNode.Parse(TheirMcp)).ShouldBeTrue(File.ReadAllText(mcpPath));
    }

    [Fact]
    public void an_earlier_stoat_entry_a_person_edited_since_is_left_alone()
    {
        earlierStoatServer(url: "http://devbox:5526/api/mcp");

        var report = run();

        var servers = read(mcpPath)["mcpServers"]!.AsObject();
        servers["stoat"]!["url"]!.GetValue<string>().ShouldBe("http://devbox:5526/api/mcp");
        servers["critterstack"]!["url"]!.GetValue<string>().ShouldBe("http://localhost:5526/api/mcp");
        report.Notes.ShouldContain(n => n.Contains("\"stoat\" server an earlier setup wrote was edited since"));
    }

    [Fact]
    public void a_stoat_server_setup_never_wrote_is_left_alone()
    {
        File.WriteAllText(mcpPath, """{ "mcpServers": { "stoat": { "type": "http", "url": "http://localhost:5526/api/mcp" } } }""");

        var report = run();

        var servers = read(mcpPath)["mcpServers"]!.AsObject();
        servers["stoat"]!["url"]!.GetValue<string>().ShouldBe("http://localhost:5526/api/mcp");
        servers["critterstack"].ShouldNotBeNull();
        report.Notes.ShouldContain(n => n.Contains("\"stoat\" server setup did not write"));
    }

    [Fact]
    public void a_dry_run_moves_no_earlier_records_and_reads_them_where_they_are()
    {
        earlierStoatServer();
        var before = File.ReadAllText(mcpPath);

        var report = run(dryRun: true);

        report.Notes.ShouldContain(n => n.StartsWith("Would move " + ClaudeSetup.EarlierSetupDirectory(_claude)));
        report.Changes.ShouldContain(c => c.Description.StartsWith("- mcpServers.stoat"));
        Directory.Exists(ClaudeSetup.EarlierSetupDirectory(_claude)).ShouldBeTrue();
        Directory.Exists(ClaudeSetup.SetupDirectory(_claude)).ShouldBeFalse();
        File.ReadAllText(mcpPath).ShouldBe(before);
    }

    [Fact]
    public void with_both_record_folders_the_earlier_one_is_left_alone()
    {
        earlierStoatServer();
        Directory.CreateDirectory(ClaudeSetup.SetupDirectory(_claude));

        var report = run();

        report.Notes.ShouldContain(n => n.Contains("was left alone: setup's records are in"));
        Directory.Exists(ClaudeSetup.EarlierSetupDirectory(_claude)).ShouldBeTrue();
    }
}

/// <summary>What <c>critterstack setup</c> says about the server and this machine's skills.</summary>
public class SetupServerTests
{
    [Fact]
    public void with_no_server_at_another_address_setup_says_how_to_start_it_there()
    {
        var elsewhere = new StringWriter();
        SetupCommand.PrintServer(new SetupCommand.ServerProbe("http://localhost:5626", false), elsewhere);
        elsewhere.ToString().ShouldContain("This setup points at http://localhost:5626, so start it there");

        var defaults = new StringWriter();
        SetupCommand.PrintServer(new SetupCommand.ServerProbe("http://localhost:5525", false), defaults);
        defaults.ToString().ShouldNotContain("This setup points at");
        defaults.ToString().ShouldContain("critterstack is not running");
    }

    [Fact]
    public void a_bobcat_ui_holding_the_address_is_named_rather_than_called_critterstack_not_running()
    {
        var output = new StringWriter();
        SetupCommand.PrintServer(new SetupCommand.ServerProbe("http://localhost:5525", false, OtherConsole: true), output);

        output.ToString().ShouldContain("`bobcat ui` is answering at http://localhost:5525, not critterstack");
    }

    // A worker is only told about the skills it can load, so setup says which ones this machine lacks.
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
