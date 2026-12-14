using System.Net.Http.Json;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Voice;
using CritterStack.Security;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack voice on|off|mute [duration]|unmute|status [--url] [--by]</c> (critterstack#53): a person at this machine switches the
/// machine's voice over the running server's routes, sending the header those routes ask of a person. Answered before any host, like
/// <c>progress</c>. Agents ask to be spoken with <c>report_progress</c>'s <c>speak</c>; this, like the page's toggle, is a person's.
/// </summary>
public static class VoiceCommand
{
    public const string Usage = """
        usage: critterstack voice on|off|unmute|status [--url <critterstack url>] [--by <your name>]
               critterstack voice mute [<duration>, e.g. 1h or 30m; default 1h] [--url <critterstack url>] [--by <your name>]
        """;

    public static bool Matches(string[] args) => args.Length >= 1 && args[0] == "voice";

    public static Task<int> RunAsync(string[] args)
        => RunAsync(args, name => Environment.GetEnvironmentVariable(name), null, Console.Out, Console.Error);

    public static async Task<int> RunAsync(string[] args, Func<string, string?> environment, HttpMessageHandler? handler, TextWriter output,
        TextWriter log)
    {
        var verb = args.Length >= 2 ? args[1] : null;
        string? url = null, by = null, duration = null;
        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--url" when i + 1 < args.Length: url = args[++i]; break;
                case "--by" when i + 1 < args.Length: by = args[++i]; break;
                default:
                    if (verb == "mute" && duration is null && !args[i].StartsWith('-')) duration = args[i];
                    else
                    {
                        await log.WriteLineAsync(Usage);
                        return 2;
                    }
                    break;
            }
        }

        var minutes = 60;
        if (duration is not null)
        {
            if (Durations.Parse(duration) is not { } span || span <= TimeSpan.Zero || span > TimeSpan.FromDays(1))
            {
                await log.WriteLineAsync($"'{duration}' is not a duration up to a day: 30m, 1h or 01:30:00");
                return 2;
            }

            minutes = Math.Max(1, (int)Math.Round(span.TotalMinutes));
        }

        (HttpMethod Method, string Route)? request = verb switch
        {
            "on" => (HttpMethod.Post, "api/voice/on"),
            "off" => (HttpMethod.Post, "api/voice/off"),
            "mute" => (HttpMethod.Post, $"api/voice/mute?minutes={minutes}"),
            "unmute" => (HttpMethod.Delete, "api/voice/mute"),
            "status" => (HttpMethod.Get, "api/voice"),
            _ => null
        };
        if (request is not { } call)
        {
            await log.WriteLineAsync(Usage);
            return 2;
        }

        var baseUrl = url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination;
        using var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        http.Timeout = TimeSpan.FromSeconds(5);

        var message = new HttpRequestMessage(call.Method, call.Route);
        // The routes that switch the voice are a person's at this machine: this command is that person, at the terminal.
        message.Headers.Add(LocalPersonRequest.Header, "critterstack voice");
        if (call.Method != HttpMethod.Get) message.Content = JsonContent.Create(new { by = by ?? Environment.UserName });

        try
        {
            using var response = await http.SendAsync(message);
            if (!response.IsSuccessStatusCode)
            {
                await log.WriteLineAsync($"critterstack voice {verb}: refused ({(int)response.StatusCode}): {Coordination.Refusals.ReasonIn(await response.Content.ReadAsStringAsync())}");
                return 1;
            }

            var status = await response.Content.ReadFromJsonAsync<VoiceStatus>();
            await output.WriteLineAsync(Describe(status!));
            return 0;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            await log.WriteLineAsync($"critterstack voice {verb}: no critterstack answered at {http.BaseAddress} ({e.Message})");
            return 1;
        }
    }

    /// <summary>"The voice is on (say {text}), muted until 14:05; 2 messages waiting."</summary>
    public static string Describe(VoiceStatus status)
    {
        if (!status.Available) return $"The voice is {(status.On ? "on" : "off")}, but this machine has none: {status.Voice}.";
        var state = !status.On ? "off" : status.MutedUntil is { } until ? $"on ({status.Voice}), muted until {until.ToLocalTime():HH:mm}" : $"on ({status.Voice})";
        return $"The voice is {state}; {status.Waiting} message{(status.Waiting == 1 ? "" : "s")} waiting.";
    }
}
