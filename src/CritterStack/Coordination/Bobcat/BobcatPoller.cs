using System.Text.Json;
using System.Text.Json.Serialization;
using CritterStack.Coordination.Observations;

namespace CritterStack.Coordination.Bobcat;

/// <summary>
/// The seam over Bobcat's run HTTP surface. An interface for the same reason
/// <c>IGitHubQueryClient</c> is one: the tests drive the derivation, not the transport.
/// </summary>
public interface IBobcatRunsClient
{
    Task<IReadOnlyList<BobcatRun>> FetchAsync(CancellationToken ct);

    /// <summary>The per-scenario results of one run — <c>GET /api/runs/{runId}</c>'s
    /// <c>scenarios</c>, projected to the three fields spec evidence needs. The summary list
    /// carries counts only; identities live on the detail.</summary>
    Task<IReadOnlyList<BobcatScenario>> FetchScenariosAsync(Guid runId, CancellationToken ct);

    /// <summary>
    /// Every run with its FINISHED scenarios (a scenario still running is progress, never evidence): what one sweep
    /// reads. Over the wire that is the summary list and then each run's detail, as it always was; the composed console
    /// answers it in one read of its registry (<see cref="LocalRunsClient.FetchBoardAsync"/>, critterstack#21).
    /// </summary>
    async Task<IReadOnlyList<BobcatBoardRun>> FetchBoardAsync(CancellationToken ct)
    {
        var runs = await FetchAsync(ct);
        var board = new List<BobcatBoardRun>(runs.Count);
        foreach (var run in runs)
        {
            var scenarios = await FetchScenariosAsync(run.RunId, ct);
            board.Add(new BobcatBoardRun(run, scenarios.Where(s => s.Outcome is not null).ToList()));
        }

        return board;
    }

    /// <summary>
    /// Every run id on the board, in its order, and the runs <paramref name="read"/> asks for with their FINISHED scenarios:
    /// what an incremental sweep reads (critterstack#21). Over the wire that is the summary list and then the detail of each
    /// run asked for; the composed console answers it in one read of its registry that copies only those runs
    /// (<see cref="LocalRunsClient.FetchBoardDeltaAsync"/>).
    /// </summary>
    async Task<BobcatBoardDelta> FetchBoardDeltaAsync(Func<Guid, bool> read, CancellationToken ct)
    {
        var runs = await FetchAsync(ct);
        var board = new List<Guid>(runs.Count);
        var copied = new List<BobcatBoardRun>();
        foreach (var run in runs)
        {
            board.Add(run.RunId);
            if (!read(run.RunId)) continue;

            var scenarios = await FetchScenariosAsync(run.RunId, ct);
            copied.Add(new BobcatBoardRun(run, scenarios.Where(s => s.Outcome is not null).ToList()));
        }

        return new BobcatBoardDelta(board, copied);
    }
}

/// <summary>One run and its finished scenarios, as one sweep read them.</summary>
public record BobcatBoardRun(BobcatRun Run, IReadOnlyList<BobcatScenario> Scenarios);

/// <summary>What an incremental sweep read: every run id on the board in its order, and the runs it asked for.</summary>
public record BobcatBoardDelta(IReadOnlyList<Guid> Board, IReadOnlyList<BobcatBoardRun> Read);

/// <summary>One scenario result as evidence: <see cref="Uid"/> is the spec identity
/// <c>{Feature}/{Scenario}</c>; <see cref="Outcome"/> is null while the scenario is still
/// running and one of CleanPass / PassOnRetry / Failed / Aborted once finished.</summary>
/// <param name="ParentSpecId">The method's identity when this scenario is one row of a data-driven
/// specification (bobcat#569), null otherwise. Evidence keeps each row as its own verdict
/// and folds them under this for anything bound to the method.</param>
/// <param name="Feature">The feature a Bobcat worker named when it started the scenario; empty or null for a test the
/// supervisor forwarded, which has none.</param>
/// <param name="State">The worker framework's own word for a FORWARDED test's verdict (Passed, Failed, ...): Bobcat.Ui's
/// public marker for a test the supervisor forwarded rather than a Bobcat worker published (issue #195), on the projection
/// and on the run detail wire alike. Null for a Bobcat scenario.</param>
public record BobcatScenario(string Uid, string? Outcome, DateTimeOffset? FinishedAt, string? ParentSpecId = null,
    string? Feature = null, string? State = null)
{
    /// <summary>
    /// A plain test the supervisor forwarded (<c>test_finished</c>), never a Bobcat spec: its uid is the worker's test
    /// id, which no slice can bind, so it is never spec evidence (critterstack#18). Bobcat.Ui's own flag,
    /// <c>ScenarioProjection.WorkerPublished</c>, is internal; <see cref="State"/> is set only by a forwarded test and
    /// <see cref="Feature"/> only by a worker's <c>scenario_started</c>, which also wins a uid both streams named.
    /// </summary>
    public bool Forwarded => State is not null && string.IsNullOrEmpty(Feature);
}

/// <summary>
/// Reads <c>GET /api/runs</c> from a Bobcat viewer. Bobcat is a separate MIT repository and
/// critterstack holds no reference to it, so this speaks the documented wire shape and nothing else —
/// the same posture critterstack takes toward GitHub and nuget.org.
///
/// <para>
/// Registered only when <c>CritterStack:BobcatUrl</c> names a remote console. The default path reads this
/// composed console's registry in memory (<see cref="LocalRunsClient"/>): it listens on 5525, where every Bobcat
/// publisher sends by default.
/// </para>
/// </summary>
public sealed class BobcatRunsClient : IBobcatRunsClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly Uri _runsUri;
    private readonly Uri _baseUri;

    public BobcatRunsClient(HttpClient http, string baseUrl)
    {
        _http = http;
        _baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        _runsUri = new Uri(_baseUri, "api/runs");
    }

    public async Task<IReadOnlyList<BobcatRun>> FetchAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync(_runsUri, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonSerializer.DeserializeAsync<BobcatRun[]>(stream, Json, ct) ?? [];
    }

    public async Task<IReadOnlyList<BobcatScenario>> FetchScenariosAsync(Guid runId, CancellationToken ct)
    {
        using var response = await _http.GetAsync(new Uri(_baseUri, $"api/runs/{runId}"), ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var detail = await JsonSerializer.DeserializeAsync<runDetail>(stream, Json, ct);
        return detail?.Scenarios ?? [];
    }

    // The slice of Bobcat's RunDetail wire shape evidence reads; unknown members are ignored.
    private sealed record runDetail(BobcatScenario[] Scenarios);
}

/// <summary>
/// One sweep of the Bobcat viewer per interval, handing what it says about runs to the
/// recorder. Failure is recorded as an observation error, never thrown: Bobcat not running
/// is the normal state of a box that is not currently testing, and it must degrade a gate to
/// "unknown" rather than fault the plan.
/// </summary>
public sealed class BobcatPoller
{
    private readonly IBobcatRunsClient _client;
    private readonly IObservationRecorder _recorder;
    private readonly ILogger<BobcatPoller> _logger;
    private readonly RunBoardFold _fold = new();
    private readonly SemaphoreSlim _sweeping = new(1, 1);
    private long _runsRead;

    public BobcatPoller(IBobcatRunsClient client, IObservationRecorder recorder, ILogger<BobcatPoller> logger)
    {
        _client = client;
        _recorder = recorder;
        _logger = logger;
    }

    /// <summary>The runs a sweep has read and folded with their scenarios, every sweep counted, since this was made: the seam the
    /// tests count an incremental sweep through (critterstack#21).</summary>
    public long RunsRead => Interlocked.Read(ref _runsRead);

    /// <summary>A full sweep: every run on the board read and folded afresh. Returns true when either observation differed from
    /// the last one.</summary>
    public Task<bool> SweepAsync(CancellationToken ct) => SweepAsync(null, ct);

    /// <summary>
    /// A sweep. With <paramref name="touched"/> null, or nothing folded yet, or after a sweep that could not read the board,
    /// it reads the whole board; otherwise it reads only the runs in <paramref name="touched"/> and any the board lists that
    /// it does not hold yet, drops the runs the board no longer lists, and re-folds just those (critterstack#21). Either way it
    /// records the WHOLE board's runs and evidence, exactly what a full sweep would: only the reading and folding are
    /// incremental, so what the store holds and the events it appends cannot tell the two apart. Returns true when either
    /// observation differed from the last one.
    /// </summary>
    /// <param name="touched">The runs the batches since the last sweep named (<c>MonitorRunRegistry.RunsChanged</c>).</param>
    public async Task<bool> SweepAsync(IReadOnlySet<Guid>? touched, CancellationToken ct)
    {
        await _sweeping.WaitAsync(ct);
        try
        {
            BobcatObservation observation;
            SpecEvidenceObservation evidence;
            try
            {
                if (touched is null || !_fold.Primed)
                {
                    var board = await _client.FetchBoardAsync(ct);
                    _fold.Replace(board);
                    Interlocked.Add(ref _runsRead, board.Count);
                }
                else
                {
                    var delta = await _client.FetchBoardDeltaAsync(x => touched.Contains(x) || !_fold.Holds(x), ct);
                    _fold.Apply(delta.Board, delta.Read);
                    Interlocked.Add(ref _runsRead, delta.Read.Count);
                }

                var now = DateTimeOffset.UtcNow;
                observation = new BobcatObservation(_fold.Runs(), null, now);
                evidence = _fold.Evidence(now);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // What was folded may no longer be the board: the next sweep reads all of it.
                _fold.Reset();
                _logger.LogDebug(e, "Bobcat run sweep failed");
                observation = new BobcatObservation([], e.Message, DateTimeOffset.UtcNow);
                evidence = new SpecEvidenceObservation([], e.Message, DateTimeOffset.UtcNow);
            }

            var runsChanged = await _recorder.RecordAsync(observation, ct);
            var evidenceChanged = await _recorder.RecordAsync(evidence, ct);
            return runsChanged || evidenceChanged;
        }
        finally
        {
            _sweeping.Release();
        }
    }

    /// <summary>
    /// Folds every run's completed Bobcat scenarios to the LATEST verdict per spec identity — the
    /// evidence a slice node's gate reads. A forwarded plain test is left out (<see cref="BobcatScenario.Forwarded"/>). A failed read fails the whole sweep to an error
    /// observation (in <see cref="SweepAsync(IReadOnlySet{Guid}, CancellationToken)"/>) rather than recording a partial fold: a partial read
    /// would silently un-prove specs whose evidence simply wasn't fetched, flipping done slices to
    /// waiting. Pure, and run OUTSIDE the console's lock: the board is a copy (critterstack#21).
    /// </summary>
    /// <remarks>
    /// The full rebuild, and the reference <see cref="RunBoardFold"/> is held to. Two verdicts for one identity and tag seen at
    /// the same moment are decided by run id (<see cref="RunBoardFold.Beats"/>), never by the order the board lists its runs,
    /// which a fold kept between sweeps cannot know (the registry's dictionary order); within one run the first stands.
    /// </remarks>
    public static SpecEvidenceObservation Evidence(IReadOnlyList<BobcatBoardRun> board)
    {
        // Keyed by identity AND run tag, not identity alone (issue #29). Several agents run the
        // same suite at once, each from a worktree holding only its own slice's work, so a fold
        // that kept one verdict per identity let whichever agent finished last speak for every
        // slice — and a slice that had gone green un-finished when a neighbour's run landed.
        // Which verdict a node may READ is the cache's business; the sweep's job is to stop
        // throwing the others away.
        var latest = new Dictionary<(string Uid, string? Tag), (SpecVerdict Verdict, DateTimeOffset At)>();

        foreach (var (run, scenarios) in board)
        {
            foreach (var scenario in scenarios)
            {
                // A forwarded plain test is never evidence (critterstack#18): it was most of what this kept, and no
                // slice reads it.
                if (!RunBoardFold.IsEvidence(scenario)) continue;

                var at = RunBoardFold.SeenAt(scenario, run);
                var key = (scenario.Uid, run.Tag);
                if (latest.TryGetValue(key, out var existing) && !RunBoardFold.Beats(at, run.RunId, existing.At, existing.Verdict.RunId))
                {
                    continue;
                }

                latest[key] = (
                    new SpecVerdict(scenario.Uid, scenario.Outcome!, run.RunId, scenario.FinishedAt, run.Tag, scenario.ParentSpecId),
                    at);
            }
        }

        var verdicts = latest.Values
            .Select(x => x.Verdict)
            .OrderBy(x => x.Identity, StringComparer.Ordinal)
            .ThenBy(x => x.Tag, StringComparer.Ordinal)
            .ToList();

        return new SpecEvidenceObservation(verdicts, null, DateTimeOffset.UtcNow);
    }
}

/// <summary>Periodic sweeps, default 15s (<c>CritterStack:BobcatPollSeconds</c>) — faster than the
/// GitHub and NuGet pollers because a running suite's progress is the one observation a
/// watcher actually stares at.</summary>
public class BobcatPollingService : BackgroundService
{
    private readonly BobcatPoller _poller;
    private readonly TimeSpan _interval;
    private readonly ILogger<BobcatPollingService> _logger;

    public BobcatPollingService(BobcatPoller poller, IConfiguration configuration, ILogger<BobcatPollingService> logger)
    {
        _poller = poller;
        _logger = logger;
        _interval = TimeSpan.FromSeconds(configuration.GetValue("CritterStack:BobcatPollSeconds", 15d));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _poller.SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Bobcat sweep failed");
            }

            try { await Task.Delay(_interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
