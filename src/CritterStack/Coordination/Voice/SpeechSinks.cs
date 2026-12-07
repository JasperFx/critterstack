using System.Diagnostics;

namespace CritterStack.Coordination.Voice;

/// <summary>
/// Where the voice queue's messages are said (critterstack#53). A seam: the server's is the machine's voice, a test's records what it was
/// given, and ⚠️ no test ever makes the machine running it speak.
/// </summary>
public interface ISpeechSink
{
    /// <summary>Whether this machine has a voice: a command configured, or Windows' own.</summary>
    bool Available { get; }

    /// <summary>The voice, in words: "say {text}", "System.Speech", or why there is none.</summary>
    string Describe { get; }

    /// <summary>Say it, in <paramref name="voice"/> when a voice per agent is on, returning once it has been said.</summary>
    Task SpeakAsync(string text, string? voice, CancellationToken ct);
}

/// <summary>The machine's voice as the settings name it.</summary>
public static class SpeechSinks
{
    public const string NoVoice = "no voice: set CritterStack:Voice:Command, e.g. \"spd-say {text}\" or \"espeak-ng {text}\"";

    public static ISpeechSink For(VoiceSettings settings) => settings.Command switch
    {
        null => new NoSpeechSink(),
        VoiceSettings.WindowsVoice when OperatingSystem.IsWindows() => new WindowsSpeechSink(),
        var command => new CommandSpeechSink(command)
    };
}

/// <summary>No voice on this machine: nothing is said, and the page and the command line say why.</summary>
public sealed class NoSpeechSink : ISpeechSink
{
    public bool Available => false;
    public string Describe => SpeechSinks.NoVoice;
    public Task SpeakAsync(string text, string? voice, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// A configured command: <c>say {text}</c>, <c>spd-say {text}</c>, <c>espeak-ng {text}</c>. Split on spaces into the program and its
/// arguments, <c>{text}</c> replaced by the message as ONE argument, and run with no shell, so nothing an agent reports is ever parsed as a command.
/// </summary>
public sealed class CommandSpeechSink(string template) : ISpeechSink
{
    /// <summary>How long one message may take to say before it is cut off.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    public bool Available => Arguments(template, "").Count > 0;
    public string Describe => template;

    /// <summary>The program and its arguments for one message: the first is the program. <c>{voice}</c> is the agent's voice; with none,
    /// it is left out with the flag before it (<c>say -v {voice} {text}</c> becomes <c>say {text}</c>).</summary>
    public static IReadOnlyList<string> Arguments(string template, string text, string? voice = null)
    {
        var parts = template.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var at = parts.IndexOf("{voice}");
        if (at >= 0 && voice is null)
        {
            parts.RemoveAt(at);
            if (at > 0 && parts[at - 1].StartsWith('-')) parts.RemoveAt(at - 1);
        }

        return parts.Select(part => part == "{text}" ? text : part == "{voice}" ? voice! : part.Replace("{text}", text)).ToList();
    }

    public async Task SpeakAsync(string text, string? voice, CancellationToken ct)
    {
        var arguments = Arguments(template, text, voice);
        var start = new ProcessStartInfo(arguments[0]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments.Skip(1)) start.ArgumentList.Add(argument);

        using var process = Process.Start(start);
        if (process is null) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (ct.IsCancellationRequested) throw;
        }
    }
}

/// <summary>Windows' own voice, in process, so no process is started (critterstack#53).</summary>
public sealed class WindowsSpeechSink : ISpeechSink
{
    public bool Available => OperatingSystem.IsWindows();
    public string Describe => VoiceSettings.WindowsVoice;

    public Task SpeakAsync(string text, string? voice, CancellationToken ct)
    {
        return OperatingSystem.IsWindows() ? sayAsync(text, voice, ct) : Task.CompletedTask;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Task sayAsync(string text, string? voice, CancellationToken ct) => Task.Run(() => say(text, voice), ct);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void say(string text, string? voice)
    {
        using var synthesizer = new System.Speech.Synthesis.SpeechSynthesizer();
        synthesizer.SetOutputToDefaultAudioDevice();
        // A voice per agent (critterstack#54): one this machine has installed, else its default.
        if (voice is not null && synthesizer.GetInstalledVoices().Any(x => x.VoiceInfo.Name == voice)) synthesizer.SelectVoice(voice);
        synthesizer.Speak(text);
    }
}
