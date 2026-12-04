namespace CritterStack.Coordination;

public enum PlanSource
{
    /// <summary>Loaded from a file — a test fixture or the directory feeder on its way into the store.</summary>
    File,

    /// <summary>Loaded from the coordination store — the record (Coordination/Plans).</summary>
    Store
}

/// <summary>
/// One plan as the registry snapshot knows it. A file plan that does not parse registers WITH
/// its errors rather than dropped, so a fixture with a typo renders as broken rather than
/// silently vanishing; a store plan is always valid — the plan handler refuses anything else.
/// </summary>
public record RegisteredPlan(
    string Slug,
    PlanSource Source,
    PlanDocument? Document,
    string? SourcePath,
    DateTimeOffset LoadedAt,
    IReadOnlyList<string> Errors)
{
    public bool IsValid => Document is not null;
}

/// <summary>
/// The plans as the status derivation, the pollers and the tools see them — a SNAPSHOT
/// (decided 2026-08-21, issue #5). Plans are event-sourced in the coordination store
/// (<c>Coordination/Plans</c>); <see cref="Plans.IPlanReader"/> loads this per request from the
/// <c>PlanRecord</c> projections, exactly as <see cref="Observations.IObservationReader"/> loads
/// <see cref="ObservationStores"/>. The directory constructor parses YAML files into the same
/// shape — for tests, and for the importer that feeds files into the store — but a file is
/// never the record.
/// </summary>
public sealed class PlanRegistry
{
    private readonly Dictionary<string, RegisteredPlan> _plans = new();

    public PlanRegistry(IEnumerable<RegisteredPlan> plans)
    {
        foreach (var plan in plans) _plans[plan.Slug] = plan;
    }

    /// <summary>Parse every *.yaml/*.yml in a directory into a snapshot.</summary>
    public PlanRegistry(string plansPath)
    {
        Directory.CreateDirectory(plansPath);

        // Deterministic order so a slug declared by two files always resolves the same way:
        // the first file (ordinally by name) owns the slug, the second registers as an error.
        var files = Directory.EnumerateFiles(plansPath, "*.yaml")
            .Concat(Directory.EnumerateFiles(plansPath, "*.yml"))
            .OrderBy(x => x, StringComparer.Ordinal);

        foreach (var file in files) loadFile(file);
    }

    public static PlanRegistry Empty() => new([]);

    public RegisteredPlan? Find(string slug) => _plans.GetValueOrDefault(slug);

    public IReadOnlyList<RegisteredPlan> All()
        => _plans.Values.OrderBy(x => x.Slug, StringComparer.Ordinal).ToList();

    private void loadFile(string file)
    {
        string yaml;
        try
        {
            yaml = File.ReadAllText(file);
        }
        catch (Exception e)
        {
            register(freeKey(fileStem(file)), null, file, [$"could not read {file}: {e.Message}"]);
            return;
        }

        var result = PlanParser.Parse(yaml);
        if (!result.Succeeded)
        {
            // Keyed by filename stem — an unparseable document may not even have a slug.
            register(freeKey(fileStem(file)), null, file, result.Errors);
            return;
        }

        var document = result.Document!;
        if (_plans.TryGetValue(document.Plan, out var existing))
        {
            register(freeKey(fileStem(file)), null, file,
                [$"plan slug '{document.Plan}' is already declared by {existing.SourcePath}"]);
            return;
        }

        register(document.Plan, document, file, []);
    }

    private void register(string key, PlanDocument? document, string path, IReadOnlyList<string> errors)
        => _plans[key] = new RegisteredPlan(key, PlanSource.File, document, path, DateTimeOffset.UtcNow, errors);

    private static string fileStem(string file) => Path.GetFileNameWithoutExtension(file);

    /// <summary>An error entry's filename-stem key could collide with a real slug from
    /// another file; suffix rather than overwrite — every broken file deserves its own row.</summary>
    private string freeKey(string stem)
    {
        if (!_plans.ContainsKey(stem)) return stem;

        var n = 2;
        while (_plans.ContainsKey($"{stem}-{n}")) n++;
        return $"{stem}-{n}";
    }
}
