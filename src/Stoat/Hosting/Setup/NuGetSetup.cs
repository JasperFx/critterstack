using System.Text.Json;
using System.Xml.Linq;

namespace Stoat.Hosting.Setup;

/// <summary>
/// The NuGet half of <c>critterstack setup</c>: each folder feed critterstack watches registered as a source in the user's NuGet config, so a
/// local pack restores in every checkout on this machine without a committed <c>nuget.config</c> naming a path on it. Ownership is by
/// record, exactly like the MCP entry: <c>{claude}/critterstack/nuget-setup.json</c> lists every entry setup added (an entry an earlier
/// Stoat's setup added keeps the <c>stoat-</c> key it was given), a source a person added by hand is
/// left as it is, and <c>--uninstall</c> takes back only what the record says setup wrote.
/// </summary>
/// <remarks>
/// A <c>packageSourceMapping</c> is exhaustive: a source no pattern names is inert. A config that maps packages gets a <c>*</c> pattern for
/// the feed's source as well, which is the whole difference between registering a feed and registering one that works. A local pack's
/// version is <c>-local.N</c>, which no real feed has, so the second <c>*</c> never shadows a release.
/// </remarks>
public static class NuGetSetup
{
    public const string RecordFile = "nuget-setup.json";
    public const string KeyPrefix = "critterstack-";

    public sealed class Record
    {
        public string ConfigPath { get; set; } = "";
        public bool CreatedFile { get; set; }
        public List<Entry> Sources { get; set; } = [];
        public List<string> Mappings { get; set; } = [];
    }

    public sealed record Entry(string Key, string Path);

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Register <paramref name="feeds"/> (name to folder) in the NuGet config at <paramref name="configPath"/>.</summary>
    public static void Install(SetupOptions options, IReadOnlyDictionary<string, string> feeds, string configPath, SetupReport report)
    {
        if (feeds.Count == 0) return;

        var record = read(options, report);
        if (record is null) return;

        var existed = File.Exists(configPath);
        XDocument document;
        try
        {
            document = existed
                ? XDocument.Load(configPath, LoadOptions.PreserveWhitespace)
                : new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("configuration"));
        }
        catch (Exception e) when (e is System.Xml.XmlException or IOException)
        {
            report.Problems.Add($"{configPath} does not parse as XML ({e.Message}); left it alone. Add the local feed by hand.");
            return;
        }

        var root = document.Root!;
        var sources = root.Element("packageSources") ?? add(root, new XElement("packageSources"));
        var mapping = root.Element("packageSourceMapping");
        var changed = false;

        foreach (var (name, folder) in feeds.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            var existing = sources.Elements("add").FirstOrDefault(x => samePath((string?)x.Attribute("value"), full, configPath));
            var key = (string?)existing?.Attribute("key");

            if (existing is null)
            {
                key = KeyPrefix + name;
                add(sources, new XElement("add", new XAttribute("key", key), new XAttribute("value", full)));
                record.Sources.Add(new Entry(key, full));
                report.Changes.Add(new SetupChange(configPath, $"added the folder feed {full} as NuGet source '{key}'"));
                changed = true;
            }
            else
            {
                report.Notes.Add($"{full} is already NuGet source '{key}' in {configPath}; left it as it is.");
            }

            if (mapping is not null && !mapping.Elements("packageSource").Any(x => (string?)x.Attribute("key") == key))
            {
                add(mapping, new XElement("packageSource", new XAttribute("key", key!), new XElement("package", new XAttribute("pattern", "*"))));
                record.Mappings.Add(key!);
                report.Changes.Add(new SetupChange(configPath, $"mapped every package to '{key}' (the config's packageSourceMapping names no pattern for it, which leaves a source inert)"));
                changed = true;
            }
        }

        if (!changed || options.DryRun) return;

        if (existed) ClaudeSetup.Backup(options, configPath, report);
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        document.Save(configPath, SaveOptions.DisableFormatting);
        record.ConfigPath = configPath;
        record.CreatedFile |= !existed;
        write(options, record);
    }

    /// <summary>Take back what the record says setup added, and only while it is still as setup wrote it.</summary>
    public static void Uninstall(SetupOptions options, SetupReport report)
    {
        var record = read(options, report);
        if (record is null || record.ConfigPath.Length == 0 || !File.Exists(record.ConfigPath)) return;

        var document = XDocument.Load(record.ConfigPath, LoadOptions.PreserveWhitespace);
        var root = document.Root!;
        var changed = false;

        foreach (var key in record.Mappings)
        {
            var entry = root.Element("packageSourceMapping")?.Elements("packageSource").FirstOrDefault(x => (string?)x.Attribute("key") == key);
            if (entry is null || entry.Elements("package").Select(x => (string?)x.Attribute("pattern")).SingleOrDefault() != "*") continue;
            remove(entry);
            report.Changes.Add(new SetupChange(record.ConfigPath, $"removed the '*' mapping setup added for '{key}'"));
            changed = true;
        }

        foreach (var source in record.Sources)
        {
            var entry = root.Element("packageSources")?.Elements("add").FirstOrDefault(x => (string?)x.Attribute("key") == source.Key);
            if (entry is null || !samePath((string?)entry.Attribute("value"), source.Path, record.ConfigPath)) continue;
            remove(entry);
            report.Changes.Add(new SetupChange(record.ConfigPath, $"removed NuGet source '{source.Key}' ({source.Path})"));
            changed = true;
        }

        if (options.DryRun) return;

        if (changed)
        {
            ClaudeSetup.Backup(options, record.ConfigPath, report);
            document.Save(record.ConfigPath, SaveOptions.DisableFormatting);
        }

        File.Delete(recordPath(options));
    }

    private static XElement add(XElement parent, XElement child)
    {
        // Indented like its siblings, so a hand-kept file still reads as hand-kept.
        var last = parent.Elements().LastOrDefault();
        if (last?.PreviousNode is XText lead && string.IsNullOrWhiteSpace(lead.Value) && lead.Value.Contains('\n'))
            last.AddAfterSelf(new XText("\n" + lead.Value[(lead.Value.LastIndexOf('\n') + 1)..]), child);
        else if (last is not null) last.AddAfterSelf(child);
        else parent.Add(child);
        return child;
    }

    private static void remove(XElement element)
    {
        if (element.PreviousNode is XText whitespace && string.IsNullOrWhiteSpace(whitespace.Value)) whitespace.Remove();
        element.Remove();
    }

    private static bool samePath(string? value, string path, string configPath)
    {
        if (value is null || value.Contains("://", StringComparison.Ordinal)) return false;
        var expanded = value.StartsWith('~') ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + value[1..] : value;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded, Path.GetDirectoryName(configPath)!));
        return string.Equals(full, Path.TrimEndingDirectorySeparator(path), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string recordPath(SetupOptions options) => Path.Combine(ClaudeSetup.RecordDirectory(options.ClaudeRoot), RecordFile);

    private static Record? read(SetupOptions options, SetupReport report)
    {
        var path = recordPath(options);
        if (!File.Exists(path)) return new Record();
        try
        {
            return JsonSerializer.Deserialize<Record>(File.ReadAllText(path), json) ?? new Record();
        }
        catch (JsonException e)
        {
            report.Problems.Add($"{path} (setup's record of the NuGet sources it added) does not parse ({e.Message}); left the NuGet config alone.");
            return null;
        }
    }

    private static void write(SetupOptions options, Record record)
    {
        Directory.CreateDirectory(ClaudeSetup.SetupDirectory(options.ClaudeRoot));
        File.WriteAllText(recordPath(options), JsonSerializer.Serialize(record, json) + Environment.NewLine);
    }
}
