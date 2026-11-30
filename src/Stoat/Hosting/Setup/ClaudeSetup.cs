using System.Text.Json;
using System.Text.Json.Nodes;

namespace Stoat.Hosting.Setup;

/// <summary>One hook an earlier <c>critterstack setup</c> installed: an event, Claude Code's own name verbatim, an optional matcher,
/// and the shell command. A hook is identified by all three, so the same command under another event is someone else's.</summary>
public record ManagedHook(string Event, string? Matcher, string Command, string Purpose)
{
    public bool SameAs(ManagedHook other)
        => Event == other.Event && Matcher == other.Matcher && Command == other.Command;
}

/// <summary>What <c>critterstack setup</c> wrote, kept at <c>{claude config}/critterstack/setup.json</c> (an earlier
/// Stoat's setup kept it under <c>{claude config}/stoat</c>) so a later run can upgrade it and <c>--uninstall</c> can take
/// back exactly that and nothing else.</summary>
public class SetupManifest
{
    public string Version { get; set; } = "";
    public DateTimeOffset WrittenAt { get; set; }
    public SettingsRecord? Settings { get; set; }
    public List<RepositoryRecord> Repositories { get; set; } = [];

    public class SettingsRecord
    {
        public string Path { get; set; } = "";
        public bool CreatedFile { get; set; }
        public bool CreatedHooksObject { get; set; }
        public List<HookRecord> Hooks { get; set; } = [];
    }

    public class HookRecord
    {
        public string Event { get; set; } = "";
        public string? Matcher { get; set; }
        public string Command { get; set; } = "";
    }

    public class RepositoryRecord
    {
        public string Path { get; set; } = "";
        public bool CreatedFile { get; set; }
        public bool CreatedServersObject { get; set; }
        public string Url { get; set; } = "";

        /// <summary>The server name the entry was written under; none in a record an earlier Stoat's setup wrote, which
        /// used <see cref="ClaudeSetup.EarlierServerName"/>.</summary>
        public string? Name { get; set; }
    }
}

public record SetupOptions(
    string ClaudeRoot,
    string? RepositoryRoot,
    string CoordinationUrl,
    bool DryRun,
    bool Uninstall,
    string Version,
    DateTimeOffset Now);

/// <summary>One line of what setup did, or would do under <c>--dry-run</c>, to one file.</summary>
public record SetupChange(string File, string Description);

public class SetupReport
{
    public List<SetupChange> Changes { get; } = [];

    /// <summary>Things left alone on purpose, said so the person knows why.</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Why setup refused to touch a file. Anything here means nothing was written to that file.</summary>
    public List<string> Problems { get; } = [];

    public List<string> Backups { get; } = [];

    public bool Changed => Changes.Count > 0;
}

/// <summary>
/// The file half of <c>critterstack setup</c>: the critterstack MCP server in a repository's <c>.mcp.json</c>, merged into
/// whatever is there and never clobbering it. It installs no hooks: the Claude Code hooks an earlier setup wrote into
/// <c>settings.json</c> are taken back out, by its record. An entry an earlier Stoat's setup wrote under the name
/// <c>stoat</c> is replaced by the <c>critterstack</c> one, by the same record.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ownership is by record, not by resemblance.</b> A hook or server entry is setup's only if the manifest says setup
/// wrote it. A hand-written hook with the very same command was never recorded, so setup cannot take away something a
/// person wrote. An entry setup wrote and a person then edited is theirs too: it no longer matches the record, so setup
/// never touches it.
/// </para>
/// <para>
/// A file that holds comments is refused rather than rewritten: Claude Code's files are JSON, and System.Text.Json
/// would drop the comments on the way back out. A file that does not parse is refused the same way. Either refusal
/// leaves the file exactly as it was.
/// </para>
/// </remarks>
public static class ClaudeSetup
{
    public const string ServerName = "critterstack";

    /// <summary>The name an earlier Stoat's setup wrote its server under.</summary>
    public const string EarlierServerName = "stoat";

    public const string McpPath = "/api/mcp";
    public const string ManifestFile = "setup.json";

    /// <summary>Setup's own folder in the Claude config folder: its records and backups.</summary>
    public const string DirectoryName = "critterstack";

    /// <summary>Where an earlier Stoat's setup kept the same records; moved to <see cref="DirectoryName"/> once.</summary>
    public const string EarlierDirectoryName = "stoat";

    private static readonly JsonSerializerOptions _manifestJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static readonly JsonSerializerOptions _settingsJson = new()
    {
        WriteIndented = true,
        // Claude Code writes these files itself, unescaped; '&&' as && would be a diff nobody asked for.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Setup's folder, written to. Read from <see cref="RecordDirectory"/>, which is the same once any run has
    /// moved an earlier folder.</summary>
    public static string SetupDirectory(string claudeRoot) => Path.Combine(claudeRoot, DirectoryName);

    public static string EarlierSetupDirectory(string claudeRoot) => Path.Combine(claudeRoot, EarlierDirectoryName);

    /// <summary>Where setup's records are read from: its own folder, or an earlier Stoat's while that has not moved yet
    /// (a dry run moves nothing, so it reads the earlier one).</summary>
    public static string RecordDirectory(string claudeRoot)
        => !Directory.Exists(SetupDirectory(claudeRoot)) && Directory.Exists(EarlierSetupDirectory(claudeRoot))
            ? EarlierSetupDirectory(claudeRoot)
            : SetupDirectory(claudeRoot);

    public static string ManifestPath(string claudeRoot) => Path.Combine(RecordDirectory(claudeRoot), ManifestFile);

    public static string SettingsPath(string claudeRoot) => Path.Combine(claudeRoot, "settings.json");

    public static string McpUrl(string coordinationUrl) => coordinationUrl.TrimEnd('/') + McpPath;

    private static bool samePath(string a, string b)
        => string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal);

    /// <summary>Install or upgrade (or with <see cref="SetupOptions.Uninstall"/>, remove), writing nothing under
    /// <see cref="SetupOptions.DryRun"/>.</summary>
    public static SetupReport Run(SetupOptions options)
    {
        var report = new SetupReport();
        if (!moveEarlierDirectory(options, report)) return report;

        var manifest = readManifest(options.ClaudeRoot, report);
        if (manifest is null) return report;

        if (options.Uninstall)
        {
            uninstallSettings(options, manifest, report);
            foreach (var repository in manifest.Repositories.ToList())
            {
                uninstallRepository(options, manifest, repository, report);
            }

            if (!options.DryRun)
            {
                if (manifest.Settings is null && manifest.Repositories.Count == 0)
                {
                    File.Delete(ManifestPath(options.ClaudeRoot));
                }
                else
                {
                    writeManifest(options, manifest);
                }
            }

            return report;
        }

        // Setup installs no hooks now. The ones an earlier setup wrote are taken back out, exactly as recorded.
        if (manifest.Settings is not null)
        {
            uninstallSettings(options, manifest, report);
            if (report.Changed) report.Notes.Add("Removed the Claude Code hooks an earlier setup wrote: nothing reads them now.");
        }

        if (options.RepositoryRoot is { } root)
        {
            installRepository(options, manifest, root, report);
        }

        if (!options.DryRun && (report.Changed || !File.Exists(ManifestPath(options.ClaudeRoot)) || manifest.Version != options.Version))
        {
            if (manifest.Settings is not null || manifest.Repositories.Count > 0)
            {
                writeManifest(options, manifest);
            }
            else if (File.Exists(ManifestPath(options.ClaudeRoot)))
            {
                // It recorded only the hooks just taken out.
                File.Delete(ManifestPath(options.ClaudeRoot));
            }
        }

        return report;
    }

    // ---- settings.json -------------------------------------------------------------------------------------------

    private static void uninstallSettings(SetupOptions options, SetupManifest manifest, SetupReport report)
    {
        if (manifest.Settings is not { } record) return;

        var path = record.Path;
        if (!File.Exists(path))
        {
            report.Notes.Add($"{path} is gone already; nothing to remove from it.");
            manifest.Settings = null;
            return;
        }

        if (!tryRead(path, report, out var root)) return;

        var changes = new List<string>();
        if (root["hooks"] is JsonObject hooks)
        {
            foreach (var hook in record.Hooks.Select(toHook))
            {
                if (removeHook(hooks, hook))
                {
                    changes.Add($"- {hook.Event}{matcherLabel(hook)} hook");
                }
                else
                {
                    report.Notes.Add($"{hook.Event}{matcherLabel(hook)} hook is not in {path} as setup wrote it (edited or removed since); left alone.");
                }
            }

            if (record.CreatedHooksObject && hooks.Count == 0) root.Remove("hooks");
        }

        manifest.Settings = null;
        foreach (var change in changes) report.Changes.Add(new SetupChange(path, change));

        if (record.CreatedFile && root.Count == 0)
        {
            report.Changes.Add(new SetupChange(path, "- the file (setup created it, and it is empty again)"));
            if (!options.DryRun)
            {
                backup(options, path, report);
                File.Delete(path);
            }

            return;
        }

        if (changes.Count == 0) return;
        save(options, path, true, root, report);
    }

    private static string matcherLabel(ManagedHook hook) => hook.Matcher is null ? "" : $" ({hook.Matcher})";

    private static ManagedHook toHook(SetupManifest.HookRecord record) => new(record.Event, record.Matcher, record.Command, "");

    private static string? matcherOf(JsonObject entry)
        => entry["matcher"] is JsonValue value && value.TryGetValue<string>(out var matcher) && matcher.Length > 0 ? matcher : null;

    private static bool isCommand(JsonNode? node, string command)
        => node is JsonObject hook
           && hook["command"] is JsonValue value && value.TryGetValue<string>(out var text) && text == command;

    // Takes out the one hook object; an entry is dropped only when that leaves it with no hooks (a person may have put
    // their own hook in the entry setup wrote), and an event's array only when that leaves it empty.
    private static bool removeHook(JsonObject hooks, ManagedHook hook)
    {
        if (hooks[hook.Event] is not JsonArray array) return false;

        var removed = false;
        foreach (var entry in array.OfType<JsonObject>().Where(e => matcherOf(e) == hook.Matcher).ToList())
        {
            if (entry["hooks"] is not JsonArray commands) continue;

            var mine = commands.FirstOrDefault(c => isCommand(c, hook.Command));
            if (mine is null) continue;

            commands.Remove(mine);
            removed = true;
            if (commands.Count == 0) array.Remove(entry);
            break;
        }

        if (removed && array.Count == 0) hooks.Remove(hook.Event);
        return removed;
    }

    // ---- .mcp.json -----------------------------------------------------------------------------------------------

    private static void installRepository(SetupOptions options, SetupManifest manifest, string repositoryRoot, SetupReport report)
    {
        var path = Path.Combine(repositoryRoot, ".mcp.json");
        var exists = File.Exists(path);
        if (!tryRead(path, report, out var root)) return;

        var url = McpUrl(options.CoordinationUrl);
        var record = manifest.Repositories.FirstOrDefault(r => samePath(r.Path, path));

        var servers = root["mcpServers"] as JsonObject;
        if (root["mcpServers"] is not null && servers is null)
        {
            report.Problems.Add($"{path}: \"mcpServers\" is not an object; left the file alone.");
            return;
        }

        // An entry an earlier Stoat's setup wrote under its old name gives way to the new one, while it is still as that
        // setup wrote it. Edited since, it is a person's, and stays.
        var renamed = false;
        var recordOwnsServer = record is not null && (record.Name ?? EarlierServerName) == ServerName;
        if (record is not null && !recordOwnsServer && servers is not null)
        {
            var earlierName = record.Name ?? EarlierServerName;
            if (servers[earlierName] is JsonObject earlierEntry && urlOf(earlierEntry) == record.Url)
            {
                servers.Remove(earlierName);
                report.Changes.Add(new SetupChange(path, $"- mcpServers.{earlierName} (the entry an earlier setup wrote, now named {ServerName})"));
                renamed = true;
            }
            else if (servers[earlierName] is not null)
            {
                report.Notes.Add($"{path}: the \"{earlierName}\" server an earlier setup wrote was edited since; left it alone.");
            }
        }
        else if (servers?[EarlierServerName] is not null)
        {
            report.Notes.Add($"{path} also names a \"{EarlierServerName}\" server setup did not write; left it alone.");
        }

        var createdServers = false;
        if (servers is null)
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
            createdServers = true;
        }

        if (servers[ServerName] is JsonObject existing)
        {
            var existingUrl = urlOf(existing);
            if (existingUrl == url)
            {
                if (!recordOwnsServer) report.Notes.Add($"{path} already names the {ServerName} server at {url}; left as yours.");
                if (renamed)
                {
                    // Only the earlier entry was setup's; the one under the new name is the person's.
                    manifest.Repositories.Remove(record!);
                    save(options, path, exists, root, report);
                }

                return;
            }

            // Setup's own entry from an earlier run, pointing somewhere else now: an upgrade. Anything else is a
            // person's choice of server under the same name, and is left alone.
            if (!recordOwnsServer || existingUrl != record!.Url)
            {
                report.Problems.Add($"{path} already has a \"{ServerName}\" server ({existingUrl ?? "no url"}) that setup did not write; left it alone. Remove or rename it and run setup again.");
                return;
            }

            servers[ServerName] = serverEntry(url);
            record.Url = url;
            report.Changes.Add(new SetupChange(path, $"~ mcpServers.{ServerName} -> {url} (was {existingUrl})"));
            save(options, path, exists, root, report);
            return;
        }

        if (servers[ServerName] is not null)
        {
            report.Problems.Add($"{path}: mcpServers.{ServerName} is not an object; left the file alone.");
            return;
        }

        servers[ServerName] = serverEntry(url);
        if (record is null)
        {
            manifest.Repositories.Add(new SetupManifest.RepositoryRecord
            {
                Path = path, CreatedFile = !exists, CreatedServersObject = createdServers, Url = url, Name = ServerName,
            });
        }
        else
        {
            record.Url = url;
            record.Name = ServerName;
        }

        report.Changes.Add(new SetupChange(path, $"+ mcpServers.{ServerName} -> {url}"));
        save(options, path, exists, root, report);
    }

    private static void uninstallRepository(SetupOptions options, SetupManifest manifest, SetupManifest.RepositoryRecord record, SetupReport report)
    {
        var path = record.Path;
        manifest.Repositories.Remove(record);

        if (!File.Exists(path))
        {
            report.Notes.Add($"{path} is gone already; nothing to remove from it.");
            return;
        }

        if (!tryRead(path, report, out var root))
        {
            manifest.Repositories.Add(record);
            return;
        }

        var name = record.Name ?? EarlierServerName;
        if (root["mcpServers"] is not JsonObject servers || servers[name] is not JsonObject entry || urlOf(entry) != record.Url)
        {
            report.Notes.Add($"{path} no longer has the {name} server setup wrote (edited or removed since); left alone.");
            return;
        }

        servers.Remove(name);
        if (record.CreatedServersObject && servers.Count == 0) root.Remove("mcpServers");

        report.Changes.Add(new SetupChange(path, $"- mcpServers.{name}"));

        if (record.CreatedFile && root.Count == 0)
        {
            report.Changes.Add(new SetupChange(path, "- the file (setup created it, and it is empty again)"));
            if (!options.DryRun)
            {
                backup(options, path, report);
                File.Delete(path);
            }

            return;
        }

        save(options, path, true, root, report);
    }

    private static JsonObject serverEntry(string url) => new() { ["type"] = "http", ["url"] = url };

    private static string? urlOf(JsonObject server)
        => server["url"] is JsonValue value && value.TryGetValue<string>(out var url) ? url : null;

    // ---- files ---------------------------------------------------------------------------------------------------

    private static bool tryRead(string path, SetupReport report, out JsonObject root)
    {
        root = new JsonObject();
        if (!File.Exists(path)) return true;

        var text = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text)) return true;

        try
        {
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true });
            if (node is not JsonObject obj)
            {
                report.Problems.Add($"{path} is not a JSON object; left it alone.");
                return false;
            }

            root = obj;
            return true;
        }
        catch (JsonException e)
        {
            var hasComments = false;
            try
            {
                JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip,
                });
                hasComments = true;
            }
            catch (JsonException)
            {
            }

            report.Problems.Add(hasComments
                ? $"{path} has comments, which rewriting it would lose; left it alone. Add the entries by hand (docs/guide/first-agent.md) or remove the comments and run setup again."
                : $"{path} is not valid JSON ({e.Message}); left it alone.");
            return false;
        }
    }

    private static void save(SetupOptions options, string path, bool existed, JsonObject root, SetupReport report)
    {
        if (options.DryRun) return;

        if (existed) backup(options, path, report);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, root.ToJsonString(_settingsJson) + Environment.NewLine);
    }

    internal static void Backup(SetupOptions options, string path, SetupReport report) => backup(options, path, report);

    private static void backup(SetupOptions options, string path, SetupReport report)
    {
        // Never twice for one file in one run: an uninstall touching settings.json once is one backup.
        if (report.Backups.Any(b => b.StartsWith(backupStem(options, path), StringComparison.Ordinal))) return;

        var directory = Path.Combine(SetupDirectory(options.ClaudeRoot), "backups");
        Directory.CreateDirectory(directory);

        var target = backupStem(options, path) + options.Now.ToUniversalTime().ToString("yyyyMMdd-HHmmss");
        var suffix = 1;
        var candidate = target;
        while (File.Exists(candidate)) candidate = $"{target}-{++suffix}";

        File.Copy(path, candidate);
        report.Backups.Add(candidate);
    }

    // settings.json backs up as settings.json.{stamp}; a repository's .mcp.json as {repo folder}.mcp.json.{stamp}.
    private static string backupStem(SetupOptions options, string path)
    {
        var name = Path.GetFileName(path);
        if (name == ".mcp.json") name = Path.GetFileName(Path.GetDirectoryName(path)) + ".mcp.json";
        return Path.Combine(SetupDirectory(options.ClaudeRoot), "backups", name + ".");
    }

    private static SetupManifest? readManifest(string claudeRoot, SetupReport report)
    {
        var path = ManifestPath(claudeRoot);
        if (!File.Exists(path)) return new SetupManifest();

        try
        {
            return JsonSerializer.Deserialize<SetupManifest>(File.ReadAllText(path), _manifestJson) ?? new SetupManifest();
        }
        catch (JsonException e)
        {
            report.Problems.Add($"{path} (setup's record of what it wrote) does not parse ({e.Message}). Nothing was changed; move it aside to start over.");
            return null;
        }
    }

    private static void writeManifest(SetupOptions options, SetupManifest manifest)
    {
        manifest.Version = options.Version;
        manifest.WrittenAt = options.Now;
        Directory.CreateDirectory(SetupDirectory(options.ClaudeRoot));
        File.WriteAllText(ManifestPath(options.ClaudeRoot), JsonSerializer.Serialize(manifest, _manifestJson) + Environment.NewLine);
    }

    // An earlier Stoat's setup kept its records in {claude}/stoat. The first run that is not a dry run moves the folder,
    // whole, to {claude}/critterstack, and says so; a dry run says it would and reads the earlier folder. With both
    // folders there, the earlier one is left alone. A failed move changes nothing at all.
    private static bool moveEarlierDirectory(SetupOptions options, SetupReport report)
    {
        var earlier = EarlierSetupDirectory(options.ClaudeRoot);
        var current = SetupDirectory(options.ClaudeRoot);
        if (!Directory.Exists(earlier)) return true;

        if (Directory.Exists(current))
        {
            report.Notes.Add($"{earlier} (an earlier Stoat setup's records) was left alone: setup's records are in {current}.");
            return true;
        }

        if (options.DryRun)
        {
            report.Notes.Add($"Would move {earlier} (an earlier Stoat setup's records and backups) to {current}.");
            return true;
        }

        try
        {
            Directory.Move(earlier, current);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            report.Problems.Add($"{earlier} could not be moved to {current} ({e.Message}); nothing was changed. Move it by hand and run setup again.");
            return false;
        }

        report.Notes.Add($"Moved {earlier} to {current}: setup's records of what it wrote, and its backups, are kept there now.");
        return true;
    }

    /// <summary>The repository a run wires: the git root above <paramref name="start"/>, a worktree's own root
    /// included (its <c>.git</c> is a file), or null outside a repository.</summary>
    public static string? FindRepositoryRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var git = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return directory.FullName;
        }

        return null;
    }
}
