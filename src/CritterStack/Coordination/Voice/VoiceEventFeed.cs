using CritterStack.Coordination.Supervisor;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CritterStack.Coordination.Voice;

/// <summary>
/// The supervisor stream's events, said aloud with no agent asking (critterstack#54): every event <see cref="VoiceEvents"/> says, of a kind a
/// person turned on, offered to the voice queue as critterstack's own, a question or a failure ahead of routine reports. Reads the stream as any
/// supervisor does, from now on, never its history. Only while the voice speaks; a start that serves only.
/// </summary>
public sealed class VoiceEventFeed : BackgroundService
{
    /// <summary>The name the voice says before an event.</summary>
    public const string Speaker = "critterstack";

    private readonly SupervisorLog _log;
    private readonly VoiceQueue _queue;
    private readonly VoiceSwitch _switch;
    private readonly ILogger<VoiceEventFeed> _logger;
    private readonly IServiceProvider? _services;

    public VoiceEventFeed(SupervisorLog log, VoiceQueue queue, VoiceSwitch voiceSwitch, ILogger<VoiceEventFeed> logger, IServiceProvider? services = null)
    {
        _log = log;
        _queue = queue;
        _switch = voiceSwitch;
        _logger = logger;
        _services = services;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_services is not null && !Hosting.DefaultAddress.BindsSockets(_services)) return;

        // From now on: the first read is the present's snapshot, which says nothing.
        string? cursor = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                SupervisorCursor.TryParse(cursor, out var position);
                var page = await _log.WaitAsync(position, TimeSpan.FromSeconds(30), 100, e => VoiceEvents.Of(e) is not null, stoppingToken);
                if (cursor is not null) Offer(page.Events);
                cursor = page.Cursor;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "The voice could not read the event stream");
                try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>Offer the events the voice says, of the kinds turned on, while it speaks. How many were queued. Public so tests drive it.</summary>
    public int Offer(IEnumerable<SupervisorEvent> events)
    {
        if (!_switch.Speaks) return 0;
        var kinds = _switch.Events;
        return events.Select(VoiceEvents.Of)
            .OfType<SpokenEvent>()
            .Where(x => kinds.Contains(x.Kind))
            .Count(x => _queue.Offer(Speaker, x.Text, x.Urgent) is null);
    }
}
