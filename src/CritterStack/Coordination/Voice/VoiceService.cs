using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CritterStack.Coordination.Voice;

/// <summary>
/// The voice itself (critterstack#53): takes the queue's messages one at a time and says each through the machine's <see cref="ISpeechSink"/>,
/// while a person has the voice on and not muted. Turned off or muted, what was waiting is dropped. Hosted only for a start that serves, and
/// it stands down unless Kestrel binds, so an in-process test host never speaks.
/// </summary>
public sealed class VoiceService : BackgroundService
{
    private readonly VoiceQueue _queue;
    private readonly VoiceSwitch _switch;
    private readonly ISpeechSink _sink;
    private readonly ILogger<VoiceService> _logger;
    private readonly IServiceProvider? _services;
    private readonly BrowserVoice? _browser;

    public VoiceService(VoiceQueue queue, VoiceSwitch voiceSwitch, ISpeechSink sink, ILogger<VoiceService> logger, IServiceProvider? services = null,
        BrowserVoice? browser = null)
    {
        _browser = browser;
        _queue = queue;
        _switch = voiceSwitch;
        _sink = sink;
        _logger = logger;
        _services = services;
        _switch.Silenced += _queue.Clear;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_services is not null && !Hosting.DefaultAddress.BindsSockets(_services)) return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var arrived = _queue.Arrived;
                if (await SayNextAsync(stoppingToken)) continue;
                await Task.WhenAny(arrived, Task.Delay(TimeSpan.FromSeconds(5), stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "The voice could not say a message");
            }
        }
    }

    /// <summary>Says the next waiting message, if the voice speaks now; whether it said one. Public so tests drive it.</summary>
    public async Task<bool> SayNextAsync(CancellationToken ct)
    {
        // A page that holds the voice speaks it (critterstack#54), with or without a voice on this machine; the server stays quiet meanwhile.
        var inBrowser = _browser?.Holder is not null;
        if (!_switch.Speaks || !(_sink.Available || inBrowser))
        {
            // Nothing waits for a voice that is off or muted: when it comes back it starts from what is said then.
            if (_queue.Count > 0) _queue.Clear();
            return false;
        }

        if (_queue.Next() is not { } message) return false;
        if (inBrowser) _browser!.Hand(message);
        else await _sink.SpeakAsync(message.Spoken, message.Voice, ct);
        return true;
    }
}
