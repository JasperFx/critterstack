using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using System.Threading.Channels;
using Stoat.Coordination.PlanRunners;

namespace Stoat.Coordination.Runner;

/// <summary>
/// A resident run-plan's connection to Stoat (stoat#102): it registers, holds the command stream open
/// in the background (reconnecting with <c>Last-Event-ID</c>, and registering again if Stoat forgot
/// it), and reports state. The runner is always the client; Stoat never connects out.
/// </summary>
/// <remarks>
/// ⚠️ Stoat being unreachable never stops the loop. The runner works the plan exactly as it would
/// with no link at all; it only cannot be steered from the page until Stoat answers again.
/// </remarks>
public sealed class PlanRunnerLink : IAsyncDisposable
{
    private readonly HttpClient _http;
    private readonly HttpClient _stream;
    private readonly PlanRunnerRegistration _registration;
    private readonly Channel<PlanRunnerCommand> _commands = Channel.CreateUnbounded<PlanRunnerCommand>();
    private readonly CancellationTokenSource _stop = new();
    private Task? _listening;
    private string? _lastEventId;
    private PlanRunnerStatus? _lastReported;
    private DateTimeOffset _lastReportedAt;

    public PlanRunnerLink(Uri stoat, PlanRunnerRegistration registration)
    {
        _registration = registration;
        _http = new HttpClient { BaseAddress = stoat, Timeout = TimeSpan.FromSeconds(10) };
        _stream = new HttpClient { BaseAddress = stoat, Timeout = Timeout.InfiniteTimeSpan };
    }

    public string RunnerId => _registration.RunnerId;

    private string route(string tail) => $"api/plans/runners/{Uri.EscapeDataString(RunnerId)}/{tail}";

    /// <summary>Why Stoat refused this runner (stoat#198): another one already works this plan from this checkout.</summary>
    public string? Refusal { get; private set; }

    public async Task<bool> RegisterAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(route("register"), _registration, PlanRunnerEndpoints.Json, ct);
            if (response.StatusCode == HttpStatusCode.Conflict) Refusal = await response.Content.ReadAsStringAsync(ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>Start following the command stream in the background.</summary>
    public void Listen() => _listening = Task.Run(() => listenAsync(_stop.Token));

    /// <summary>Every command received since the last call, in order.</summary>
    public IReadOnlyList<PlanRunnerCommand> Drain()
    {
        var drained = new List<PlanRunnerCommand>();
        while (_commands.Reader.TryRead(out var command)) drained.Add(command);
        return drained;
    }

    /// <summary>Say where the run stands: when it changed, and at least every <paramref name="heartbeat"/>.</summary>
    public async Task ReportAsync(PlanRunnerStatus status, TimeSpan heartbeat, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (_lastReported is not null && same(_lastReported, status) && now - _lastReportedAt < heartbeat) return;

        try
        {
            using var response = await _http.PostAsJsonAsync(route("status"), status, PlanRunnerEndpoints.Json, ct);
            if (response.StatusCode == HttpStatusCode.NotFound && await RegisterAsync(ct))
            {
                using var again = await _http.PostAsJsonAsync(route("status"), status, PlanRunnerEndpoints.Json, ct);
            }

            _lastReported = status;
            _lastReportedAt = now;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // Stoat is away; the next poll says it again.
        }
    }

    public async Task AckAsync(PlanRunnerAck ack, CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(route("acks"), ack, PlanRunnerEndpoints.Json, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            // Unacknowledged, the command is sent again on the next stream; applying it twice is harmless.
        }
    }

    private async Task listenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, route("commands"));
                if (_lastEventId is not null) request.Headers.Add("Last-Event-ID", _lastEventId);

                using var response = await _stream.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    await RegisterAsync(ct);
                }
                else if (response.IsSuccessStatusCode)
                {
                    await using var body = await response.Content.ReadAsStreamAsync(ct);
                    await foreach (var item in SseParser.Create(body).EnumerateAsync(ct))
                    {
                        if (item.EventType != PlanRunnerEndpoints.CommandEvent) continue;
                        if (JsonSerializer.Deserialize<PlanRunnerCommand>(item.Data, PlanRunnerEndpoints.Json) is { } command)
                        {
                            _lastEventId = item.EventId;
                            await _commands.Writer.WriteAsync(command, ct);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or JsonException)
            {
                // Stoat restarted or the stream dropped: reconnect below.
            }

            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static bool same(PlanRunnerStatus a, PlanRunnerStatus b)
        => a.State == b.State && a.Detail == b.Detail && a.Running.SequenceEqual(b.Running)
           && a.Callouts.Select(x => (x.Kind, x.Node, x.Detail)).SequenceEqual(b.Callouts.Select(x => (x.Kind, x.Node, x.Detail)))
           // A resume on a node already running (a stall's restart) changes the worker, not the running list (stoat#271).
           && (a.Workers ?? []).SequenceEqual(b.Workers ?? []);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_listening is not null)
        {
            try { await _listening; }
            catch (OperationCanceledException) { }
        }

        _http.Dispose();
        _stream.Dispose();
        _stop.Dispose();
    }
}
