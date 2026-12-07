using System.Text;
using System.Text.Json;
using Bobcat.EventModel;
using Bobcat.EventModel.Emlang;

namespace CritterStack.ModelImport;

/// <summary>What one import did: whether it succeeded, the model it named, and the directory it wrote into.</summary>
/// <param name="Model">The model name the import used (the merge key); null when the input was refused before it was read.</param>
/// <param name="OutDirectory">The directory the C# went to, full path.</param>
public record BoardImportOutcome(bool Succeeded, string? Model, string OutDirectory);

/// <summary>
/// The import <c>critterstack import-event-model</c> and <c>critterstack model import</c> run: read an emlang model, an
/// eventmodelers.ai export, a dcb.events Playground model or ESDM documents, segment it, and write the C# through
/// <c>Bobcat.EventModel</c>'s <see cref="EventModelImport"/>. Ported from Bobcat's <c>ImportEventModelCommand</c> as it shipped
/// in 1.2.4, line for line where it could be: the text report, the <c>--json</c> body (<see cref="ImportJson"/>, so every
/// callout code is the library's own) and the refusals are the same.
/// </summary>
/// <remarks>
/// <para>
/// The only change is where it writes: to the <paramref name="output"/> and <paramref name="error"/> writers it is handed rather
/// than straight to the console, so a test reads what a person would see and <c>model import</c> can capture the JSON.
/// </para>
/// <para>
/// Every decision lives in <c>Bobcat.EventModel</c> and is tested there; this is file and HTTP orchestration, kept thin.
/// Nothing is overwritten without <c>--force</c>: a re-import merges into the existing files, adding the board's new slices
/// and types (<see cref="ImportFileWriter"/>).
/// </para>
/// </remarks>
public static class BoardImport
{
    /// <summary>The command a written file's header names (bobcat#894), where Bobcat's own import says <c>bobcat import-event-model</c>.</summary>
    public const string CommandName = "critterstack import-event-model";

    public static async Task<BoardImportOutcome> RunAsync(ImportEventModelInput input, TextWriter output, TextWriter error,
        HttpClient? http = null)
    {
        var outDirectory = OutDirectoryOf(input);

        // A directory is an ESDM model split one kind per file; its documents are sniffed as one text (bobcat#850)
        var directory = Directory.Exists(input.FilePath);
        if (!directory && !File.Exists(input.FilePath))
        {
            await error.WriteLineAsync($"No file at {input.FilePath}");
            return new BoardImportOutcome(false, null, outDirectory);
        }

        if (directory && EsdmFiles(input.FilePath).Count == 0)
        {
            await error.WriteLineAsync($"No *.esdm.yaml under {input.FilePath}. A directory is read only as an ESDM model, one kind per file.");
            return new BoardImportOutcome(false, null, outDirectory);
        }

        var yaml = directory
            ? string.Join("\n---\n", EsdmFiles(input.FilePath).Select(File.ReadAllText))
            : await File.ReadAllTextAsync(input.FilePath);

        // With --json nothing but the JSON reaches the output, so a tool can parse it whole
        var run = new ImportRun(input.JsonFlag ? TextWriter.Null : output, error);

        var imported = EventModelFileSniffer.Sniff(yaml) switch
        {
            EventModelFileKind.Emlang => importEmlang(input, yaml, run),
            EventModelFileKind.EventModelersBoard or EventModelFileKind.EventModelersConfig => importEmlang(input, yaml, run),
            EventModelFileKind.DcbPlayground => importDcb(input, yaml, run),
            EventModelFileKind.Esdm => importEsdm(input, run),
            EventModelFileKind.Curated => refuseCurated(input.FilePath, error),
            _ => describeUnrecognized(input.FilePath, error),
        };

        if (imported is null) return new BoardImportOutcome(false, null, outDirectory);

        // The layout the stubs were written with, so the pushed model declares every type where the code puts it
        var descriptor = ImportedModelMapper.ToDescriptor(imported.Model, imported.Generated.Layout, imported.Generated.Shapes);
        await run.Out.WriteLineAsync(
            $"Model '{descriptor.Name}': {descriptor.Slices.Count} slice(s), "
            + $"{descriptor.Slices.Sum(x => x.Specifications.Count)} bound specification(s).");

        // The checkout the stubs were written into is where this half came from
        var pushed = input.UrlFlag is null
                     || await pushAsync(input.UrlFlag, SourceOf(input), descriptor, PushProvenance.Discover(outDirectory), run, http);

        if (input.JsonFlag)
        {
            await output.WriteLineAsync(ImportJson.Write(imported.Model.Model, run.Callouts, run.Report, run.Files));
        }

        return new BoardImportOutcome(pushed, imported.Model.Model, outDirectory);
    }

    /// <summary>The directory the C# is written to: <c>--out</c>, else the input's own directory. Full path.</summary>
    public static string OutDirectoryOf(ImportEventModelInput input)
        => Path.GetFullPath(input.OutFlag ?? Path.GetDirectoryName(Path.GetFullPath(input.FilePath))!);

    /// <summary>
    /// What the code under <c>--out</c> already calls the board's titles: the <c>[EventModelLabel]</c>s of the C# there
    /// (bobcat#935, critterstack#78). Every format resolves its titles against them before it infers a name, so a board drawn
    /// in the domain's language lands on the code's own types, fields and enum members. A title that matches no label, or the
    /// labels of several types, is a <c>title-matches-no-label</c> / <c>title-label-ambiguous</c> callout in the report and the
    /// <c>--json</c>. With no label under <c>--out</c> nothing is resolved and the import is what it always was.
    /// </summary>
    /// <remarks>
    /// <c>EventModelImport.Run</c> scans on its own for an emlang board or an eventmodelers.ai export, but the dcb.events and
    /// ESDM readers lower the model before that, so they must be handed the labels: one scan, given to every path alike.
    /// </remarks>
    public static ImportLabels LabelsOf(ImportEventModelInput input) => ImportLabels.Scan(OutDirectoryOf(input));

    /// <summary>The file given, or every <c>*.esdm.yaml</c> under the directory given, in name order.</summary>
    public static IReadOnlyList<string> EsdmFiles(string path)
        => Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*.esdm.yaml", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList()
            : [path];

    /// <summary>What one run reports: the text, or with --json the callouts, report and files the JSON carries.</summary>
    private sealed class ImportRun(TextWriter output, TextWriter error)
    {
        public TextWriter Out { get; } = output;
        public TextWriter Error { get; } = error;
        public IReadOnlyList<ImportCallout> Callouts { get; set; } = [];
        public List<string> Report { get; } = [];
        public List<ImportedFile> Files { get; set; } = [];
    }

    /// <summary>What an import produced: the model, and what was written for it.</summary>
    private sealed record Imported(ImportedEventModel Model, CSharpModelWriter.Output Generated);

    /// <summary>The file exists and is not a board export: say which shapes are read, rather than exit having said nothing.</summary>
    private static Imported? describeUnrecognized(string path, TextWriter error)
    {
        error.WriteLine(
            $"{path} is not an emlang file. Expected a top-level `slices:` map, each slice a list of "
            + "steps or a map of `steps:` and `tests:`. (An eventmodelers.ai export is a board backup or a config.json; "
            + "a dcb.events Playground model says dcbModelVersion; an ESDM document says apiVersion: schema.esdm.io/….)");
        return null;
    }

    /// <summary>A curated <c>.emodel.yaml</c>, which is no longer read: refused with where to go instead.</summary>
    private static Imported? refuseCurated(string path, TextWriter error)
    {
        error.WriteLine(
            $"{path} is a curated event-model file, which is no longer an authoring format "
            + "(jasperfx#955). The event model is declared in code now: write an "
            + "EventModelDefinition over stub types and register it with "
            + "services.AddEventModel<TDefinition>(). What this command imports is the "
            + "eventmodelers.ai board export, and what it writes is that C#.");
        return null;
    }

    private static Imported? importEmlang(ImportEventModelInput input, string yaml, ImportRun run)
    {
        EmlangBoard board;
        try
        {
            board = EventModelersJsonReader.LooksLikeJson(yaml) ? EventModelersJsonReader.Read(yaml) : EmlangReader.Read(yaml);
        }
        catch (EmlangFormatException e)
        {
            run.Error.WriteLine($"Not readable: {e.Message}");
            return null;
        }

        var model = input.ModelFlag ?? EmlangImport.PascalName(Path.GetFileName(input.FilePath).Split('.')[0]);
        var labels = LabelsOf(input);
        return import(input, run, model, (options, outDirectory) => EventModelImport.Run(board, outDirectory, options with { Labels = labels }));
    }

    /// <summary>A dcb.events Playground model, lowered by its own reader, then written exactly as a board import is.</summary>
    private static Imported? importDcb(ImportEventModelInput input, string json, ImportRun run)
    {
        EmlangImportResult curated;
        try
        {
            // critterstack#78: the titles the code already labels resolve to its types before the lowering infers a name
            curated = Bobcat.EventModel.Dcb.DcbPlaygroundReader.ToCurated(json, input.ModelFlag, input.NamespaceFlag, LabelsOf(input));
        }
        catch (EmlangFormatException e)
        {
            run.Error.WriteLine($"Not readable: {e.Message}");
            return null;
        }

        return import(input, run, curated.Model.Model, (options, outDirectory) => EventModelImport.Run(curated, outDirectory, options));
    }

    /// <summary>ESDM documents, read-only: a file, or every <c>*.esdm.yaml</c> under a directory as one model.</summary>
    private static Imported? importEsdm(ImportEventModelInput input, ImportRun run)
    {
        EmlangImportResult curated;
        try
        {
            // critterstack#78, as for a dcb.events model
            curated = Bobcat.EventModel.Esdm.EsdmReader.ToCurated(EsdmFiles(input.FilePath).Select(File.ReadAllText), input.ModelFlag,
                input.NamespaceFlag, LabelsOf(input));
        }
        catch (EmlangFormatException e)
        {
            run.Error.WriteLine($"Not readable: {e.Message}");
            return null;
        }

        return import(input, run, curated.Model.Model, (options, outDirectory) => EventModelImport.Run(curated, outDirectory, options));
    }

    private static Imported? import(ImportEventModelInput input, ImportRun run, string model,
        Func<EventModelImportOptions, string, EventModelImportResult> importer)
    {
        IReadOnlyList<AggregateOverride> overrides;
        try
        {
            overrides = input.AggregateFlag.Select(AggregateOverride.Parse)
                .Concat(input.StartsStreamFlag.Select(AggregateOverride.ParseStartsStream))
                .ToList();
        }
        catch (FormatException e)
        {
            run.Error.WriteLine(e.Message);
            return null;
        }

        // --out names a DIRECTORY, the application project's, and may not exist yet: the import creates it
        EventModelImportResult import;
        try
        {
            import = importer(new EventModelImportOptions(
                model, input.NamespaceFlag, overrides, input.ChapterFlag,
                SingleDefinition: input.SingleDefinitionFlag, StrongTypedIds: input.StrongTypedIdsFlag, Force: input.ForceFlag)
            {
                // Every written file's header names the command that wrote it (bobcat#894)
                CommandName = CommandName
            }, OutDirectoryOf(input));
        }
        catch (ArgumentException e) when (e.ParamName == "chapters")
        {
            run.Error.WriteLine(e.Message.Replace($" (Parameter '{e.ParamName}')", ""));
            return null;
        }

        var result = import.Import;
        run.Callouts = result.Callouts;
        run.Report.AddRange(result.Report);

        foreach (var line in result.Report) run.Out.WriteLine(line);

        // An aggregate that could not be typed is a ⚠ line like any other guess the import reports
        var identities = import.Identities;
        if (identities.Callouts.Count > 0)
        {
            run.Callouts = run.Callouts.Concat(identities.Callouts).ToList();
            foreach (var callout in identities.Callouts)
            {
                run.Out.WriteLine($"⚠ [{callout.Code}] {callout.Message}");
                if (callout.Fix is not null) run.Out.WriteLine($"    {callout.Fix}");
            }
        }

        var outDirectory = OutDirectoryOf(input);
        var files = import.Files;
        run.Files = files.Files;

        var stubs = import.Stubs;
        run.Out.WriteLine(
            $"Wrote {stubs.Written} stub file(s) under {Path.Combine(outDirectory, ModelLayout.FeaturesFolder)}"
            + (stubs.Merged > 0 ? $"; merged new types into {stubs.Merged}" : "")
            + (stubs.Kept > 0 ? $"; kept {stubs.Kept} that already have every type the board names (--force overwrites them)." : "."));

        var definitions = import.Definitions;
        run.Out.WriteLine(
            $"Wrote {definitions.Written} event model definition(s)"
            + (definitions.Merged > 0 ? $", merged new slices or roles into {definitions.Merged}" : "")
            + (definitions.Kept > 0 ? $", kept {definitions.Kept}" : "")
            + ": " + string.Join(", ", import.DefinitionFiles.Select(x => x.Path))
            + ". Register them with AddEventModel<T>() (or let Wolverine discover them). The segmentation above is a set of "
            + "guesses, so correct one with an edit rather than a re-import.");

        reportMerge(files, run);

        return new Imported(result.Model, import.Generated);
    }

    /// <summary>What the additive re-import did: a line per file merged into, and every callout it raised.</summary>
    private static void reportMerge(ImportFileWriter files, ImportRun run)
    {
        foreach (var line in files.Lines)
        {
            run.Out.WriteLine(line);
            run.Report.Add(line);
        }

        foreach (var callout in files.Callouts.Where(x => !x.Code.StartsWith("merged-", StringComparison.Ordinal)))
        {
            run.Out.WriteLine($"⚠ [{callout.Code}] {callout.Message}");
            if (callout.Fix is not null) run.Out.WriteLine($"    {callout.Fix}");
        }

        run.Callouts = run.Callouts.Concat(files.Callouts).ToList();
    }

    /// <summary>
    /// The source name a board import pushes under when <c>--source</c> says none. <c>PUT /api/event-model/{source}</c> replaces
    /// one source's half, and a push to the bare route is source <c>default</c>, which is the application's own export
    /// (<c>event-model --url</c>): the import's one-chapter half used to replace the host's whole one (critterstack#27). So the
    /// import has a name of its own, beside the host's and a spec run's <c>{Model}-Specs</c>. It is fixed rather than made
    /// from the file name, because a board exported again under a new name is the same import: the new push replaces the old
    /// half, where a file-named source would leave the old board's slices in the model for good. A console keeps a half
    /// per source AND model, so two models imported this way never replace each other.
    /// </summary>
    public const string DefaultSource = "import";

    /// <summary>The source an import pushes under: <c>--source</c>, else <see cref="DefaultSource"/>.</summary>
    public static string SourceOf(ImportEventModelInput input)
        => string.IsNullOrWhiteSpace(input.SourceFlag) ? DefaultSource : input.SourceFlag.Trim();

    private static async Task<bool> pushAsync(string baseUrl, string source, JasperFx.Events.EventModeling.EventModelDescriptor descriptor,
        PushProvenance? provenance, ImportRun run, HttpClient? http)
    {
        // The PUT goes to the full endpoint, not the console's base URL: the base URL answers 404. And to the import's own
        // source, never the bare route, which is the host's
        var url = $"{baseUrl.TrimEnd('/')}/api/event-model/{Uri.EscapeDataString(source)}";
        var target = url + provenance?.ToQueryString();
        var json = JsonSerializer.Serialize(descriptor, EventModelWire.Json);

        var owned = http is null;
        var client = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var response = await client.PutAsync(target, new StringContent(json, Encoding.UTF8, "application/json"));
            if (response.IsSuccessStatusCode)
            {
                await run.Out.WriteLineAsync($"Pushed to {url} (source '{source}') — open {baseUrl.TrimEnd('/')}/event-model");
                return true;
            }

            await run.Error.WriteLineAsync($"{url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return false;
        }
        catch (HttpRequestException e)
        {
            await run.Error.WriteLineAsync($"Could not reach {url}: {e.Message}");
            return false;
        }
        finally
        {
            if (owned) client.Dispose();
        }
    }
}
