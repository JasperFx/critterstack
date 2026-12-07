using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CritterStack.Coordination.EventModel;

// The warnings the Event Model's own tools raise: what `wolverine scaffold` and `critterstack import-event-model` (moved
// from `bobcat import-event-model`, critterstack#6) could not decide on their own. Both write them as --json (wolverine#4928,
// bobcat#454), and a person pipes that here, exactly as an Event Model half is pushed: the server never runs either tool. Each tool's report is OBSERVED and replaces the
// last one from the same source, so fixing a warning and running the tool again is what clears it. A person's dismissal
// is the one asserted thing here, for a warning they checked and judged fine (an inference that is right); it is kept
// only while the warning is still reported.

/// <summary>One thing a tool could not decide, in one shape for both tools.</summary>
/// <param name="Key">Stable across runs: the tool, the code, what it is about and where, never the message, which a tool
/// may reword. What a dismissal is kept against.</param>
/// <param name="Tool"><see cref="ModelWarningTools.Scaffold"/> or <see cref="ModelWarningTools.Import"/>.</param>
/// <param name="Kind">The scaffold's notice kind (<c>Edit</c>, <c>Warning</c>, <c>Skipped</c>, <c>UnknownTrigger</c>), or
/// <c>Callout</c> for the import.</param>
/// <param name="Code">The tool's stable code: <c>missing-stream-id-member</c>, <c>stream-start-from-unimported-chapter</c>….</param>
/// <param name="Slice">The slice (or aggregate or view) it is about; empty for one about the project.</param>
/// <param name="Path">The file it is about, when it names one.</param>
/// <param name="Fix">What settles it: the import's override flag or exact fix; null when the message says it all.</param>
public record ModelWarning(
    string Key,
    string Tool,
    string Kind,
    string Code,
    string Slice,
    string Message,
    string? Path,
    string? Fix,
    IReadOnlyList<string> Aggregates,
    IReadOnlyList<string> Events,
    IReadOnlyList<string> Examples,
    IReadOnlyList<string> Chapters);

public static class ModelWarningTools
{
    public const string Scaffold = "wolverine-scaffold";
    // The import's report keeps this id though the command is critterstack's now (critterstack#6): a dismissal's key
    // carries the tool, and a stored report from before the move must still match one pushed after it.
    public const string Import = "bobcat-import";
}

/// <summary>One tool's latest report, as it was pushed.</summary>
public record ModelWarningReport(string Source, string Tool, string? Model, DateTimeOffset ReportedAt, IReadOnlyList<ModelWarning> Warnings);

/// <summary>A person checked a warning and judged it fine: who, when and why.</summary>
public record ModelWarningDismissal(string Key, string Source, string By, DateTimeOffset At, string? Reason);

/// <summary>A warning as the page shows it: with its dismissal, if a person gave one, and the report it came from.</summary>
public record ModelWarningView(ModelWarning Warning, string Source, DateTimeOffset ReportedAt, ModelWarningDismissal? Dismissed);

/// <summary>Every source's latest report, and the warnings in them.</summary>
public record ModelWarningsView(IReadOnlyList<ModelWarningSourceView> Sources, IReadOnlyList<ModelWarningView> Warnings);

public record ModelWarningSourceView(string Source, string Tool, string? Model, DateTimeOffset ReportedAt, int Warnings, int Dismissed);

/// <summary>
/// The two tools' <c>--json</c> output, read into <see cref="ModelWarning"/>s. Pure. Told apart by shape: the scaffold
/// writes <c>notices</c>, the import writes <c>callouts</c>.
/// </summary>
public static class ModelWarningParser
{
    /// <summary>
    /// The scaffold kinds that ask something of a person. <c>Wrote</c> and <c>Exists</c> report what it did, and a
    /// report of what went right is not a warning.
    /// </summary>
    public static readonly IReadOnlySet<string> ScaffoldKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "Edit", "UnknownTrigger", "Skipped", "Warning"
    };

    /// <summary>
    /// The import codes that only say what it did: a spec project file kept, and what an additive re-import added. The
    /// rest are guesses or differences a person has to settle.
    /// </summary>
    public static readonly IReadOnlySet<string> ImportCodesThatReportOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "spec-project-file-kept", "merged-slice-declaration", "merged-aggregate-declaration", "merged-type", "merged-spec",
        "merged-using", "merged-slice-roles"
    };

    /// <summary>The tool, the model it names and its warnings; or the reason the body is neither tool's output.</summary>
    public static (string Tool, string? Model, IReadOnlyList<ModelWarning> Warnings)? Parse(string json, out string? error)
    {
        error = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            error = $"not JSON: {e.Message}";
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "expected the JSON object `wolverine scaffold --json` or `critterstack import-event-model --json` writes";
                return null;
            }

            var model = text(root, "model");
            if (root.TryGetProperty("notices", out var notices) && notices.ValueKind == JsonValueKind.Array)
            {
                return (ModelWarningTools.Scaffold, model, notices.EnumerateArray()
                    .Where(x => ScaffoldKinds.Contains(text(x, "kind") ?? ""))
                    .Select(x =>
                    {
                        var code = text(x, "code") ?? "";
                        var subject = text(x, "subject") ?? "";
                        var path = text(x, "path");
                        return new ModelWarning(KeyFor(ModelWarningTools.Scaffold, code, subject, [path]), ModelWarningTools.Scaffold,
                            text(x, "kind")!, code, subject, text(x, "message") ?? "", path, null, [], [], [], []);
                    })
                    .ToList());
            }

            if (root.TryGetProperty("callouts", out var callouts) && callouts.ValueKind == JsonValueKind.Array)
            {
                return (ModelWarningTools.Import, model, callouts.EnumerateArray()
                    .Where(x => !ImportCodesThatReportOnly.Contains(text(x, "code") ?? ""))
                    .Select(x =>
                    {
                        var code = text(x, "code") ?? "";
                        var slice = text(x, "slice") ?? "";
                        var file = text(x, "file");
                        var aggregates = strings(x, "aggregates");
                        var evidence = x.TryGetProperty("evidence", out var e) && e.ValueKind == JsonValueKind.Object ? e : default;

                        // A callout about one field of a type (a board title resolved by label, critterstack#78, or a field
                        // differing from the board) is told apart by the field: two fields of one type are two warnings. Only
                        // when it names one, so the key of every callout that names none is what it always was.
                        string?[] field = text(x, "field") is { } named ? [named] : [];
                        return new ModelWarning(
                            KeyFor(ModelWarningTools.Import, code, slice,
                                [file, text(x, "type"), .. aggregates, .. strings(x, "roles"), .. field]),
                            ModelWarningTools.Import, "Callout", code, slice, text(x, "message") ?? "", file,
                            text(x, "override") ?? text(x, "fix"), aggregates,
                            strings(evidence, "events"), strings(evidence, "examples"), strings(evidence, "chapters"));
                    })
                    .ToList());
            }

            error = "neither `notices` (wolverine scaffold --json) nor `callouts` (critterstack import-event-model --json) is in the body";
            return null;
        }
    }

    /// <summary>The same warning on every run, whatever the tool's wording: 16 hex characters of its identifying parts.</summary>
    public static string KeyFor(string tool, string code, string subject, IReadOnlyList<string?> where)
    {
        var identity = string.Join('\u001f', new[] { tool, code, subject }.Concat(where.Select(x => x ?? "")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
    }

    private static string? text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static IReadOnlyList<string> strings(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];
}

/// <summary>
/// The latest report per source and the dismissals, kept beside the Event Model's halves in the console's data
/// directory (<c>model-warnings.{source}.json</c>, <c>model-warnings-dismissed.json</c>), so a restart keeps them.
/// </summary>
public sealed class ModelWarningStore
{
    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _dataPath;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ModelWarningReport> _reports = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModelWarningDismissal> _dismissed = new(StringComparer.Ordinal);

    public ModelWarningStore(string dataPath)
    {
        Directory.CreateDirectory(dataPath);
        _dataPath = dataPath;

        foreach (var file in Directory.EnumerateFiles(dataPath, "model-warnings.*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<ModelWarningReport>(File.ReadAllText(file), json) is { } report) _reports[report.Source] = report;
            }
            catch (JsonException)
            {
                // A corrupt file must not stop the console booting; the next push from that source replaces it.
            }
        }

        try
        {
            if (File.Exists(dismissedFile)
                && JsonSerializer.Deserialize<List<ModelWarningDismissal>>(File.ReadAllText(dismissedFile), json) is { } dismissed)
            {
                foreach (var dismissal in dismissed) _dismissed[dismissal.Key] = dismissal;
            }
        }
        catch (JsonException)
        {
        }
    }

    private string dismissedFile => Path.Combine(_dataPath, "model-warnings-dismissed.json");

    /// <summary>
    /// Store a tool's report, replacing that source's last one. A dismissal of a warning this source no longer reports
    /// is dropped: it was about a warning that is gone, and keeping it would silently hide the warning if it came back
    /// for a different reason. Returns the report, or null with the reason.
    /// </summary>
    /// <param name="source">Who pushed it; null takes the tool's own name, so one app's scaffold and import each have one.</param>
    public ModelWarningReport? Store(string body, string? source, DateTimeOffset now, out string? error)
    {
        if (ModelWarningParser.Parse(body, out error) is not { } parsed) return null;

        source = string.IsNullOrWhiteSpace(source) ? parsed.Tool : source.Trim();
        if (source.Any(c => c == '.' || c == '/' || c == '\\' || Path.GetInvalidFileNameChars().Contains(c)))
        {
            error = $"'{source}' is not a usable source name: letters, digits, '-' and '_' only";
            return null;
        }

        // A tool reporting the same warning twice is one warning.
        var report = new ModelWarningReport(source, parsed.Tool, parsed.Model, now, parsed.Warnings.DistinctBy(x => x.Key).ToList());
        lock (_gate)
        {
            File.WriteAllText(Path.Combine(_dataPath, $"model-warnings.{source}.json"), JsonSerializer.Serialize(report, json));
            _reports[source] = report;

            var reported = report.Warnings.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            var gone = _dismissed.Values.Where(x => string.Equals(x.Source, source, StringComparison.OrdinalIgnoreCase) && !reported.Contains(x.Key))
                .Select(x => x.Key).ToList();
            if (gone.Count > 0)
            {
                foreach (var key in gone) _dismissed.Remove(key);
                saveDismissed();
            }
        }

        return report;
    }

    /// <summary>A person judged a reported warning fine. Null with the reason when nothing reports it.</summary>
    public ModelWarningDismissal? Dismiss(string key, string by, string? reason, DateTimeOffset now, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(by))
        {
            error = "'by' (who is dismissing it) is required";
            return null;
        }

        lock (_gate)
        {
            var report = _reports.Values.FirstOrDefault(x => x.Warnings.Any(w => w.Key == key));
            if (report is null)
            {
                error = $"no reported warning '{key}' — it may have been fixed and reported away already";
                return null;
            }

            if (_dismissed.TryGetValue(key, out var already)) return already;

            var dismissal = new ModelWarningDismissal(key, report.Source, by.Trim(), now, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim());
            _dismissed[key] = dismissal;
            saveDismissed();
            return dismissal;
        }
    }

    /// <summary>Take a dismissal back. True when there was one.</summary>
    public bool Restore(string key)
    {
        lock (_gate)
        {
            if (!_dismissed.Remove(key)) return false;
            saveDismissed();
            return true;
        }
    }

    public ModelWarningsView View()
    {
        lock (_gate)
        {
            var reports = _reports.Values.OrderBy(x => x.Source, StringComparer.OrdinalIgnoreCase).ToList();
            return new ModelWarningsView(
                reports.Select(x => new ModelWarningSourceView(x.Source, x.Tool, x.Model, x.ReportedAt, x.Warnings.Count,
                    x.Warnings.Count(w => _dismissed.ContainsKey(w.Key)))).ToList(),
                reports.SelectMany(r => r.Warnings.Select(w => new ModelWarningView(w, r.Source, r.ReportedAt, _dismissed.GetValueOrDefault(w.Key))))
                    .OrderBy(x => x.Warning.Slice, StringComparer.Ordinal)
                    .ThenBy(x => x.Warning.Code, StringComparer.Ordinal)
                    .ToList());
        }
    }

    private void saveDismissed()
        => File.WriteAllText(dismissedFile, JsonSerializer.Serialize(_dismissed.Values.OrderBy(x => x.Key, StringComparer.Ordinal).ToList(), json));
}
