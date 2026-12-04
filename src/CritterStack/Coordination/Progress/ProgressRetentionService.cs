using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CritterStack.Coordination.Plans;
using CritterStack.Hosting;

namespace CritterStack.Coordination.Progress;

/// <summary>
/// Removes a progress finished, or reporting nothing, for longer than <see cref="RetentionSetting"/> (7 days by default), its stream
/// and its snapshot (critterstack#51). Nothing derives from a finished progress's history, so nothing else is told. Hourly.
/// </summary>
public sealed class ProgressRetentionService(IDocumentSessionFactory store, IStreamPurger streams, IConfiguration configuration,
    ILogger<ProgressRetentionService> logger) : BackgroundService
{
    /// <summary>The setting, in days (<c>CritterStack:ProgressRetentionDays</c>; the <c>CritterStack:</c> name works too).</summary>
    public const string RetentionSetting = "CritterStack:ProgressRetentionDays";

    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(7);

    /// <summary>The progresses past retention at <paramref name="now"/>: finished, or silent, for longer than <paramref name="retention"/>.</summary>
    public static IReadOnlyList<ProgressRecord> Expired(IEnumerable<ProgressRecord> records, TimeSpan retention, DateTimeOffset now)
        => records.Where(x => now - (x.FinishedAt ?? x.ReportedAt) > retention).ToList();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retention = configuration.GetValue<double?>(RetentionSetting) is { } days && days > 0 ? TimeSpan.FromDays(days) : DefaultRetention;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(retention, DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Removing expired progress failed; trying again in an hour");
            }

            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    /// <summary>One sweep: how many progresses it removed.</summary>
    public async Task<int> SweepAsync(TimeSpan retention, DateTimeOffset now, CancellationToken ct)
    {
        var expired = Expired(await ProgressReads.AllAsync(store, ct), retention, now);
        if (expired.Count == 0) return 0;

        await streams.PurgeAsync(expired.Select(x => x.Id).ToList(), ct);
        await using var session = store.LightweightSession();
        foreach (var record in expired) session.Delete<ProgressRecord>(record.Id);
        await session.SaveChangesAsync(ct);
        return expired.Count;
    }
}
