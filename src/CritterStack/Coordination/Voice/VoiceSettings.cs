using Microsoft.Extensions.Configuration;

namespace CritterStack.Coordination.Voice;

/// <summary>
/// The voice's settings (critterstack#53), the <c>CritterStack:Voice:</c> section. Off by default: nothing is spoken until a person turns
/// the voice on, from the top bar or <c>critterstack voice on</c>, or starts the server with <c>Enabled</c> true.
/// </summary>
/// <param name="Enabled">Whether the voice starts on. A person's toggle overrides it until the server restarts.</param>
/// <param name="Command">The command that speaks, <c>{text}</c> standing for the message as one argument: <c>say {text}</c> on macOS by
/// default, <c>spd-say {text}</c> or <c>espeak-ng {text}</c> on Linux, where there is no default; <c>none</c> for no voice at all. On Windows, left out, the voice is in
/// process (System.Speech), so no process is started. Empty or absent with no default: the voice is unavailable, and says so.</param>
/// <param name="MaxWait">A message that waited longer than this is dropped rather than read out late.</param>
/// <param name="MaxLength">The most characters of one message read out.</param>
/// <param name="PerAgent">At most one message per agent in this long.</param>
public record VoiceSettings(bool Enabled, string? Command, TimeSpan MaxWait, int MaxLength, TimeSpan PerAgent)
{
    public const string Section = "CritterStack:Voice";

    /// <summary>The in-process voice on Windows, named so the page and the command line can say which voice it is.</summary>
    public const string WindowsVoice = "System.Speech";

    /// <summary>The command that says there is no voice on this machine, over the platform's default.</summary>
    public const string NoCommand = "none";

    public static VoiceSettings Default { get; } = new(false, DefaultCommand(), TimeSpan.FromMinutes(2), 200, TimeSpan.FromSeconds(20));

    /// <summary><c>say {text}</c> on macOS, the in-process voice on Windows, none elsewhere.</summary>
    public static string? DefaultCommand()
        => OperatingSystem.IsMacOS() ? "say {text}" : OperatingSystem.IsWindows() ? WindowsVoice : null;

    public static VoiceSettings From(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        var command = section["Command"];
        return new VoiceSettings(
            section.GetValue("Enabled", false),
            command is null ? DefaultCommand() : string.IsNullOrWhiteSpace(command) || command.Trim() == NoCommand ? null : command.Trim(),
            TimeSpan.FromSeconds(Math.Max(1, section.GetValue("MaxWaitSeconds", 120))),
            Math.Max(20, section.GetValue("MaxLength", 200)),
            TimeSpan.FromSeconds(Math.Max(0, section.GetValue("PerAgentSeconds", 20))));
    }
}
