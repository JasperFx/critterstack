namespace CritterStack.Coordination.Observations;

/// <summary>
/// Keeps the observed streams short while the server runs: once a day, every one is
/// compacted to its snapshot plus its newest <c>CritterStack:ObservationHistoryEvents</c> events
/// (default 100; a negative value turns this off).
/// </summary>
/// <remarks>
/// By count, not by age. The compactor knows each stream's version without reading it and cannot
/// know an event's timestamp without fetching it, which is exactly the read compacting exists to
/// avoid. No <c>VACUUM</c> here: SQLite reuses the freed pages, so the file stops growing, and
/// giving the space back needs the file to itself (<c>critterstack db-compact</c>). A failure is logged and
/// waits for the next day; a missed compaction costs disk, never correctness.
/// </remarks>
public sealed class ObservationRetentionService : BackgroundService
{
    private readonly ObservationCompactor _compactor;
    private readonly ILogger<ObservationRetentionService> _logger;
    private readonly int _keep;
    private readonly TimeSpan _delay;
    private readonly TimeSpan _interval;

    public ObservationRetentionService(
        ObservationCompactor compactor, IConfiguration configuration, ILogger<ObservationRetentionService> logger)
    {
        _compactor = compactor;
        _logger = logger;
        _keep = configuration.GetValue("CritterStack:ObservationHistoryEvents", 100);
        _delay = TimeSpan.FromSeconds(configuration.GetValue("CritterStack:ObservationRetentionDelaySeconds", 600d));
        _interval = TimeSpan.FromHours(configuration.GetValue("CritterStack:ObservationRetentionHours", 24d));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_keep < 0) return;

        try { await Task.Delay(_delay, stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var compacted = await _compactor.CompactAsync(_keep, ct: stoppingToken);
                if (compacted.Count > 0)
                {
                    _logger.LogInformation("Compacted {Count} observation stream(s) to their newest {Keep} events",
                        compacted.Count, _keep);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Observation retention failed; trying again in {Interval}", _interval);
            }

            try { await Task.Delay(_interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
