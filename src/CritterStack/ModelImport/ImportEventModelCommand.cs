using JasperFx.CommandLine;

namespace CritterStack.ModelImport;

/// <summary>
/// The flags of <c>critterstack import-event-model</c>, exactly as <c>bobcat import-event-model</c> took them (critterstack#6), so
/// a script or a skill that drove the Bobcat command works unchanged with the new verb. The short aliases are JasperFx's
/// (<c>-m</c>, <c>-n</c>, <c>-o</c>, <c>-f</c>, <c>-u</c>); every other flag is long-only, as it was.
/// </summary>
public class ImportEventModelInput
{
    [Description("An emlang model (YAML), or an eventmodelers.ai export (a board backup or config.json), a dcb.events Playground model (JSON), or an ESDM document or a directory of them")]
    public string FilePath { get; set; } = string.Empty;

    [Description("Model name; defaults to the file name. It is the merge key, so it must match what the code-derived sources call the model")]
    [FlagAlias("model", 'm')]
    public string? ModelFlag { get; set; }

    [Description("Namespace for the generated stubs and definition; defaults to the model name")]
    public string? NamespaceFlag { get; set; }

    [Description("Directory the generated C# is written to, normally the application project: Features/{Chapter}/{Slice}.cs and the definition. Defaults beside the input")]
    [FlagAlias("out", 'o')]
    public string? OutFlag { get; set; }

    [Description("Write one EventModelDefinition for the whole model instead of one per chapter")]
    [FlagAlias("single-definition", true)]
    public bool SingleDefinitionFlag { get; set; }

    [Description("Give each aggregate a strong-typed identifier -- readonly record struct OrderId(Guid Value) in Identities.cs -- and type every Id and {Aggregate}Id member and the definition's IdentifiedBy with it. Without it an identity is a Guid")]
    [FlagAlias("strong-typed-ids", true)]
    public bool StrongTypedIdsFlag { get; set; }

    [Description("The aggregate a slice decides against, as Slice=Type, which wins over the one inferred from the examples. Several at once: --aggregate A=Order B=Order B=Customer")]
    // A List, not an array: JasperFx's enumerable flag assigns the List<T> it builds, and a string[] property refused it
    // with "List`1 cannot be converted to String[]", so --aggregate never parsed (found in Bobcat)
    [FlagAlias("aggregate", true)]
    public List<string> AggregateFlag { get; set; } = [];

    [Description("The aggregate whose stream a slice STARTS, as Slice=Type, which wins over the inference. Its --aggregate overrides are then what it decides against besides")]
    [FlagAlias("starts-stream", true)]
    public List<string> StartsStreamFlag { get; set; } = [];

    [Description("Import only these board chapters, space-separated: --chapter A B. The rest of the board is still read, so an example whose only earlier event comes from a chapter left out is called out")]
    [FlagAlias("chapter", true)]
    public List<string> ChapterFlag { get; set; } = [];

    [Description("Write the import to stdout as JSON -- every callout with its stable code, evidence and the flag that settles it, the report, and every file -- for tooling such as critterstack warnings push, instead of the text report")]
    [FlagAlias("json", true)]
    public bool JsonFlag { get; set; }

    [Description("Overwrite files that already exist. Without it an existing file is merged into: the board's new slices and types are added and nothing already there is changed")]
    public bool ForceFlag { get; set; }

    [Description("Base URL of a run console to push the assembled model to (e.g. http://localhost:5525, critterstack's own)")]
    [FlagAlias("url", 'u')]
    public string? UrlFlag { get; set; }

    [Description("With --url: the source name the model is pushed under, `import` when left out. A console keeps one half per source and model and a push replaces only its own, so the application's own export (source `default`) and the spec runs' halves are left as they were (critterstack#27)")]
    [FlagAlias("source", true)]
    public string? SourceFlag { get; set; }
}

/// <summary>
/// <c>critterstack import-event-model &lt;file&gt;</c>: read a board export, segment it, and write the design out as C#: stub
/// records in <c>Features/{Chapter}/{Slice}.cs</c> and an <c>EventModelDefinition</c> per chapter. It came here from
/// <c>bobcat import-event-model</c> (critterstack#6, bobcat#872) with the same flags and the same <c>--json</c> callout codes;
/// the reading, segmentation and writing are still Bobcat's <c>Bobcat.EventModel</c> library, which
/// <c>WolverineFx.Bobcat.EventModel</c>'s <c>write-specs</c> also reads the stubs with. See <see cref="BoardImport"/>.
/// </summary>
/// <remarks>
/// Answered in <c>Program.cs</c> before any host is built: it turns files into files, so it needs no store, no port and
/// no application that compiles. That last is why it moved here: the application it writes into may not build yet.
/// </remarks>
[Description("Import an Event Model board export as C# stubs and an EventModelDefinition per chapter, and optionally push it to a console", Name = "import-event-model")]
public class ImportEventModelCommand : JasperFxAsyncCommand<ImportEventModelInput>
{
    public ImportEventModelCommand()
    {
        Usage("Import a board export as C# and summarize the model").Arguments(x => x.FilePath);
    }

    public override async Task<bool> Execute(ImportEventModelInput input)
        => (await BoardImport.RunAsync(input, System.Console.Out, System.Console.Error)).Succeeded;
}
