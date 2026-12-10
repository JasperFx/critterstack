using JasperFx.CommandLine;
using CritterStack.Hosting;
using CritterStack.Persistence;

namespace CritterStack.Coordination.Observations;

public class DbCompactInput : NetCoreInput
{
    [Description("Newest events to keep on each observation stream, beside its snapshot. Default 0")]
    public int KeepFlag { get; set; }

    [Description("Events replaced per compaction step. Each step loads this many, so keep it small. Default 25")]
    public int BatchFlag { get; set; } = ObservationCompactor.DefaultBatch;

    [Description("Skip the VACUUM that gives the freed space back to the filesystem")]
    public bool NoVacuumFlag { get; set; }

    // Long form only (critterstack#80): -a is the host's --applicationName (NetCoreInput).
    [Description("Where a stream no longer rebuilds to its snapshot, store what it rebuilds to (what a projection rebuild would do)")]
    [FlagAlias("adopt-rebuilt", true)]
    public bool AdoptRebuiltFlag { get; set; }

    [Description("The critterstack server to check for. db-compact refuses while one answers there")]
    public string UrlFlag { get; set; } = CritterStackHostUrls.Coordination;
}

/// <summary>
/// <c>critterstack db-compact</c>: compact every observed stream to its snapshot plus its newest
/// <c>--keep</c> events, check each one still rebuilds to the snapshot the derivation reads, then
/// <c>VACUUM</c> the file and say what it saved.
/// </summary>
/// <remarks>
/// Offline on purpose. SQLite takes one writer per file and <c>VACUUM</c> needs the file to itself,
/// so a live server would turn this into a contest it can lose halfway through. The running server
/// keeps its streams short on its own afterwards (<see cref="ObservationRetentionService"/>); this is
/// for a store that grew before it did, and to give the space back.
/// </remarks>
[Description("Compact critterstack's observation streams to their snapshots and give the space back (run with the server stopped)", Name = "db-compact")]
public class DbCompactCommand : JasperFxAsyncCommand<DbCompactInput>
{
    public override async Task<bool> Execute(DbCompactInput input)
    {
        if (await answersAsync(input.UrlFlag))
        {
            System.Console.Error.WriteLine(
                $"A critterstack server is answering at {input.UrlFlag}. Stop it first: db-compact needs the database to itself.");
            return false;
        }

        using var host = input.HostBuilder.Build();
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        var connectionString = CritterStackStorage.ResolveConnectionString(configuration);
        var compactor = new ObservationCompactor(host.Services.GetRequiredService<IDocumentSessionFactory>());

        var sizeBefore = CritterStackDatabaseFile.SizeOf(connectionString);
        System.Console.WriteLine($"Compacting {CritterStackDatabaseFile.PathOf(connectionString)} ({megabytes(sizeBefore)}), keeping {input.KeepFlag} event(s) per stream");

        var compacted = await compactor.CompactAsync(input.KeepFlag, input.BatchFlag, stream =>
            System.Console.WriteLine($"  {stream.StreamKey}: through version {stream.Through} of {stream.Version} in {stream.Steps} step(s)"));

        if (compacted.Count == 0)
        {
            System.Console.WriteLine("Nothing to compact.");
        }

        System.Console.WriteLine($"{compacted.Count} stream(s) compacted. Checking every observed stream rebuilds to its snapshot...");

        var mismatched = await compactor.MismatchesAsync();
        if (mismatched.Count > 0 && input.AdoptRebuiltFlag)
        {
            var adopted = await compactor.AdoptRebuiltAsync(mismatched);
            System.Console.WriteLine($"Stored the rebuilt snapshot for {adopted} stream(s): {string.Join(", ", mismatched)}");
            mismatched = await compactor.MismatchesAsync();
        }

        if (mismatched.Count > 0)
        {
            // Compacting is one-way and has already happened, and it cannot have caused this: the
            // Compacted event is the fold of the events it replaced. What it says is that these
            // documents already disagreed with their streams, so the next projection rebuild would
            // change them. Stopping before VACUUM leaves the decision to a person.
            System.Console.Error.WriteLine("These streams do not rebuild to their snapshot documents, so a projection rebuild would change them:");
            foreach (var key in mismatched) System.Console.Error.WriteLine($"  {key}");
            System.Console.Error.WriteLine("Run again with --adopt-rebuilt to store what they rebuild to.");
            return false;
        }

        System.Console.WriteLine("Every observed stream rebuilds to its snapshot.");

        if (!input.NoVacuumFlag)
        {
            System.Console.WriteLine("Running VACUUM...");
            await CritterStackDatabaseFile.VacuumAsync(connectionString, CancellationToken.None);
        }

        var sizeAfter = CritterStackDatabaseFile.SizeOf(connectionString);
        System.Console.WriteLine($"Done: {megabytes(sizeBefore)} -> {megabytes(sizeAfter)}");
        return true;
    }

    private static async Task<bool> answersAsync(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            using var response = await http.GetAsync(url.TrimEnd('/') + "/api/about");
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private static string megabytes(long bytes) => $"{bytes / 1024d / 1024d:N0} MB";
}
