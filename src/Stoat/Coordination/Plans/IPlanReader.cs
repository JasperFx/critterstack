using Stoat.Console.Hosting;
using Stoat.Hosting;
using Wolverine;
using Wolverine.Runtime;

namespace Stoat.Coordination.Plans;

/// <summary>
/// Loads the active plans as a <see cref="PlanRegistry"/> snapshot — the same per-request
/// shape as <see cref="Observations.IObservationReader"/>: the store is the record, the
/// registry is a view of it, and everything downstream (status derivation, pollers, tools)
/// stays synchronous over the snapshot.
/// </summary>
public interface IPlanReader
{
    Task<PlanRegistry> LoadAsync(CancellationToken ct);
}

/// <summary>The production reader, over the <see cref="PlanRecord"/> snapshots. Archived plans
/// are not active and do not load; their streams remain.</summary>
public sealed class StoatPlanReader : IPlanReader
{
    private readonly IDocumentSessionFactory _store;

    public StoatPlanReader(IDocumentSessionFactory store)
    {
        _store = store;
    }

    public async Task<PlanRegistry> LoadAsync(CancellationToken ct)
    {
        await using var session = _store.QuerySession();
        var records = await session.Query<PlanRecord>().ToListAsync(ct);

        return new PlanRegistry(records.Where(x => !x.Archived).Select(x => x.ToRegisteredPlan()));
    }
}

/// <summary>Hands back a fixed registry — the test double.</summary>
public sealed class FixedPlanReader : IPlanReader
{
    private readonly PlanRegistry _plans;

    public FixedPlanReader(PlanRegistry plans)
    {
        _plans = plans;
    }

    public Task<PlanRegistry> LoadAsync(CancellationToken ct) => Task.FromResult(_plans);
}

/// <summary>One file's outcome in a directory import — the itemization stoat#20 asked for:
/// counts alone cannot say WHICH plan a rescan touched, and stoat#21's kept nodes must be
/// named loudly, never buried in a tally.</summary>
/// <param name="Outcome"><c>imported</c> (a plan the store had never had), <c>stored</c> (the store
/// already has it, so the file was ignored), <c>archived</c> (the same, for an archived plan),
/// <c>purged</c> (a person purged that plan, so the file is not brought back, stoat#96), or
/// <c>failed</c>.</param>
/// <param name="Note">For a file that was NOT imported, what would import it (stoat#158): a
/// <c>stored</c> or <c>archived</c> plan is the store's, so a rescan says so and names the
/// <c>PUT /api/plans/{slug}</c> that diffs the file in, instead of a bare 200 that reads as
/// "done" to the person who just edited the file.</param>
public record ImportEntry(
    string File, string? Plan, string Outcome, int EventsAppended, IReadOnlyList<string> Errors, string? Note = null)
{
    /// <summary>What diffs a file into a plan the store already has — the explicit import, never a rescan.</summary>
    public static string StoredNote(string file, string slug)
        => $"plan '{slug}' is store-sourced, so a rescan never changes it; to diff {file} in, PUT /api/plans/{slug} with the file as an application/x-yaml body (import_plan over MCP), or edit the plan directly";

    public static string ArchivedNote(string file, string slug)
        => $"plan '{slug}' is archived, and a rescan never re-opens a plan the store has; to re-open it from {file}, PUT /api/plans/{slug} with the file as an application/x-yaml body (import_plan over MCP), or delete the file";

    public static string PurgedNote(string file, string slug)
        => $"plan '{slug}' was purged, and a rescan never brings a purged plan back; to re-create it from {file}, PUT /api/plans/{slug} with the file as an application/x-yaml body (import_plan over MCP), or delete the file";
}

public record ImportReport(
    int Imported, int Unchanged, int Failed, IReadOnlyList<string> Errors,
    IReadOnlyList<ImportEntry> Entries)
{
    public ImportReport(int imported, int unchanged, int failed, IReadOnlyList<string> errors)
        : this(imported, unchanged, failed, errors, []) { }
}

/// <summary>
/// The directory feeder: every <c>*.yaml</c>/<c>*.yml</c> in the plans directory goes through
/// <see cref="ImportPlan"/>, so a file is a way to author a plan in bulk, never the record. Kept because it is how dogfood starts; the
/// directory is <c>Stoat:PlansPath</c> (or <c>CritterStack:PlansPath</c>), then <c>CRITTERSTACK_PLANS</c> (or <c>STOAT_PLANS</c>), then <c>~/.critterstack/plans</c>.
/// <para>
/// The feeder imports <see cref="ImportPlan.SeedOnly"/>: <b>the store is the master copy</b>, so a
/// file creates a plan the store has never had and is otherwise ignored — whatever it says, and
/// whether the stored plan is active or archived. Changing a stored plan from a document is an
/// explicit <c>import_plan</c> / <c>PUT</c>, or the node endpoints. That holds for
/// <c>POST /api/plans/rescan</c> too, so each ignored file's <see cref="ImportEntry.Note"/> says
/// the plan is store-sourced and names the <c>PUT</c> that would diff the edit in (stoat#158) —
/// a rescan that silently diffed a stale file into a plan edited since over the API would be the
/// data loss the seed-only rule closed.
/// </para>
/// </summary>
public sealed class PlanImporter
{
    public const string PlansPathKey = "Stoat:PlansPath";
    public const string PlansPathVariable = "CRITTERSTACK_PLANS";

    private readonly IWolverineRuntime _runtime;
    private readonly ILogger<PlanImporter> _logger;

    public PlanImporter(IWolverineRuntime runtime, ILogger<PlanImporter> logger)
    {
        _runtime = runtime;
        _logger = logger;
    }

    public static string ResolvePlansPath(IConfiguration configuration)
        => configuration[PlansPathKey]
           ?? ProductSettings.Variable(Environment.GetEnvironmentVariable, PlansPathVariable)
           ?? CritterStackHome.PathTo(configuration, "plans");

    public async Task<ImportReport> ImportDirectoryAsync(string plansPath, CancellationToken ct)
    {
        Directory.CreateDirectory(plansPath);

        var files = Directory.EnumerateFiles(plansPath, "*.yaml")
            .Concat(Directory.EnumerateFiles(plansPath, "*.yml"))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        int imported = 0, unchanged = 0, failed = 0;
        var errors = new List<string>();
        var entries = new List<ImportEntry>();
        var bus = new MessageBus(_runtime);

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            string yaml;
            try
            {
                yaml = await File.ReadAllTextAsync(file, ct);
            }
            catch (Exception e)
            {
                failed++;
                errors.Add($"{name}: could not read — {e.Message}");
                entries.Add(new ImportEntry(name, null, "failed", 0, [$"could not read — {e.Message}"]));
                continue;
            }

            // The slug comes from the document; an unparseable file is reported by name.
            var parsed = PlanParser.Parse(yaml);
            if (!parsed.Succeeded)
            {
                failed++;
                errors.AddRange(parsed.Errors.Select(x => $"{name}: {x}"));
                entries.Add(new ImportEntry(name, null, "failed", 0, parsed.Errors));
                _logger.LogWarning("Plan file {File} did not import: {Errors}", name, string.Join("; ", parsed.Errors));
                continue;
            }

            var result = await bus.InvokeAsync<PlanCommandResult>(
                new ImportPlan(parsed.Document!.Plan, yaml, $"file:{name}", SeedOnly: true), ct);

            if (!result.Succeeded)
            {
                failed++;
                errors.AddRange(result.Errors.Select(x => $"{name}: {x}"));
                entries.Add(new ImportEntry(name, parsed.Document.Plan, "failed", 0, result.Errors));
                _logger.LogWarning("Plan file {File} did not import: {Errors}", name, string.Join("; ", result.Errors));
                continue;
            }

            if (result.Purged)
            {
                unchanged++;
                entries.Add(new ImportEntry(name, parsed.Document.Plan, "purged", 0, [], ImportEntry.PurgedNote(name, parsed.Document.Plan)));
                _logger.LogInformation(
                    "Plan file {File} is for purged plan {Plan} — not brought back. Import it explicitly to re-create it, or delete the file.",
                    name, parsed.Document.Plan);
                continue;
            }

            if (result.AlreadyStored)
            {
                unchanged++;
                var archived = result.Plan?.Archived == true;
                entries.Add(new ImportEntry(
                    name, parsed.Document.Plan, archived ? "archived" : "stored", 0, [],
                    archived ? ImportEntry.ArchivedNote(name, parsed.Document.Plan) : ImportEntry.StoredNote(name, parsed.Document.Plan)));
                if (archived)
                {
                    _logger.LogInformation(
                        "Plan file {File} is for archived plan {Plan} — left archived. Import it explicitly to re-open it, or delete the file.",
                        name, parsed.Document.Plan);
                }

                continue;
            }

            imported++;
            entries.Add(new ImportEntry(name, parsed.Document.Plan, "imported", result.EventsAppended, []));
        }

        return new ImportReport(imported, unchanged, failed, errors, entries);
    }
}

/// <summary>Imports the plans directory once at startup. Retries briefly, because the handlers
/// need the Wolverine runtime up and hosted services start in registration order.</summary>
public sealed class PlanFileImportService : BackgroundService
{
    private readonly PlanImporter _importer;
    private readonly string _plansPath;
    private readonly ILogger<PlanFileImportService> _logger;

    public PlanFileImportService(PlanImporter importer, IConfiguration configuration, ILogger<PlanFileImportService> logger)
    {
        _importer = importer;
        _plansPath = PlanImporter.ResolvePlansPath(configuration);
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; attempt <= 20 && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                var report = await _importer.ImportDirectoryAsync(_plansPath, stoppingToken);
                _logger.LogInformation(
                    "Plans directory {Path}: {Imported} imported, {Unchanged} unchanged, {Failed} failed",
                    _plansPath, report.Imported, report.Unchanged, report.Failed);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (attempt < 20)
            {
                _logger.LogDebug(e, "Plans directory import not ready yet (attempt {Attempt})", attempt);
                await Task.Delay(500, stoppingToken);
            }
        }
    }
}
