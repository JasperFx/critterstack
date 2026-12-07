using System.Security;
using System.Text;

namespace CritterStack.Hosting.Service;

/// <summary>Where the server is kept running at login (critterstack#30).</summary>
public enum ServicePlatform
{
    /// <summary>macOS: a launchd agent in <c>~/Library/LaunchAgents</c>.</summary>
    Launchd,

    /// <summary>Linux: a systemd user unit in <c>~/.config/systemd/user</c>.</summary>
    Systemd,

    /// <summary>
    /// Windows: a scheduled task that runs at logon as the user. Not a Windows service, which runs as another account with none of the
    /// user's <c>gh auth</c>, so the GitHub sweep would see nothing.
    /// </summary>
    WindowsTask
}

/// <summary>
/// Everything a service definition says, worked out once (<see cref="ServiceDefinitions.For"/>) and written by each platform's writer.
/// </summary>
/// <param name="Command">The executable and its arguments: the installed <c>critterstack</c> tool.</param>
/// <param name="Path">The PATH the server runs with: under launchd and systemd the GitHub token comes from <c>gh auth token</c> and nothing else,
/// so <c>gh</c>'s folder must be on it, with the dotnet tools folder and dotnet itself.</param>
/// <param name="Log">The file the server's output goes to.</param>
/// <param name="Environment">Variables carried over from the install, such as <c>CritterStack__Home</c>.</param>
public record ServiceDefinition(
    ServicePlatform Platform, IReadOnlyList<string> Command, string Path, string Log, string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>The definitions as files and the commands that load them. Pure: no file is written and nothing is run here.</summary>
public static class ServiceDefinitions
{
    /// <summary>The launchd label, and the systemd unit's and scheduled task's name.</summary>
    public const string Label = "net.jasperfx.critterstack";

    public const string UnitName = "critterstack.service";

    public const string TaskName = "critterstack";

    /// <summary>Seconds launchd and systemd wait before starting the server again after it failed.</summary>
    public const int RestartSeconds = 10;

    /// <summary>The folders a service's PATH holds, in order, without repeats: <c>gh</c>'s and <c>dotnet</c>'s folders as this shell finds
    /// them, the dotnet tools folder, then the platform's usual folders.</summary>
    public static string PathFor(ServicePlatform platform, string userHome, string? currentPath, Func<string, bool> fileExists)
    {
        var separator = platform == ServicePlatform.WindowsTask ? ';' : ':';
        var current = (currentPath ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries);
        string? folderOf(string command)
        {
            var names = platform == ServicePlatform.WindowsTask ? new[] { $"{command}.exe", $"{command}.cmd" } : [command];
            return current.FirstOrDefault(folder => names.Any(name => fileExists(System.IO.Path.Combine(folder, name))));
        }

        var tools = System.IO.Path.Combine(userHome, ".dotnet", "tools");
        IEnumerable<string?> folders = platform switch
        {
            ServicePlatform.WindowsTask => [folderOf("gh"), folderOf("dotnet"), tools, .. current],
            ServicePlatform.Launchd => [folderOf("gh"), folderOf("dotnet"), tools, "/opt/homebrew/bin", "/usr/local/bin", "/usr/local/share/dotnet",
                "/usr/bin", "/bin", "/usr/sbin", "/sbin"],
            _ => [folderOf("gh"), folderOf("dotnet"), tools, System.IO.Path.Combine(userHome, ".local", "bin"), "/usr/local/bin", "/usr/bin", "/bin"]
        };

        return string.Join(separator, folders.OfType<string>().Distinct(platform == ServicePlatform.WindowsTask ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
    }

    /// <summary>The launchd agent: started at login (<c>RunAtLoad</c>), started again when it fails but not when it exits cleanly, at most
    /// once every <see cref="RestartSeconds"/>, its output appended to <see cref="ServiceDefinition.Log"/>.</summary>
    public static string LaunchdPlist(ServiceDefinition service)
    {
        static string escape(string text) => SecurityElement.Escape(text);

        var text = new StringBuilder();
        text.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        text.AppendLine("""<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">""");
        text.AppendLine("""<plist version="1.0">""");
        text.AppendLine("<dict>");
        text.AppendLine($"  <key>Label</key>\n  <string>{Label}</string>");
        text.AppendLine("  <key>ProgramArguments</key>\n  <array>");
        foreach (var argument in service.Command) text.AppendLine($"    <string>{escape(argument)}</string>");
        text.AppendLine("  </array>");
        text.AppendLine($"  <key>WorkingDirectory</key>\n  <string>{escape(service.WorkingDirectory)}</string>");
        text.AppendLine("  <key>EnvironmentVariables</key>\n  <dict>");
        text.AppendLine($"    <key>PATH</key>\n    <string>{escape(service.Path)}</string>");
        foreach (var (name, value) in service.Environment.OrderBy(x => x.Key, StringComparer.Ordinal))
            text.AppendLine($"    <key>{escape(name)}</key>\n    <string>{escape(value)}</string>");
        text.AppendLine("  </dict>");
        text.AppendLine("  <key>RunAtLoad</key>\n  <true/>");
        text.AppendLine("  <key>KeepAlive</key>\n  <dict>\n    <key>SuccessfulExit</key>\n    <false/>\n  </dict>");
        text.AppendLine($"  <key>ThrottleInterval</key>\n  <integer>{RestartSeconds}</integer>");
        text.AppendLine($"  <key>StandardOutPath</key>\n  <string>{escape(service.Log)}</string>");
        text.AppendLine($"  <key>StandardErrorPath</key>\n  <string>{escape(service.Log)}</string>");
        text.AppendLine("</dict>");
        text.AppendLine("</plist>");
        return text.ToString();
    }

    /// <summary>The systemd user unit: started with the user's session, restarted on failure, its output appended to the log.</summary>
    public static string SystemdUnit(ServiceDefinition service)
    {
        static string quote(string text) => text.Any(c => char.IsWhiteSpace(c) || c is '"' or '\\') ? $"\"{text.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"" : text;

        var text = new StringBuilder();
        text.AppendLine("[Unit]");
        text.AppendLine("Description=critterstack: plans, runs and agents for the Critter Stack, on http://localhost:5525");
        text.AppendLine("After=network-online.target");
        text.AppendLine();
        text.AppendLine("[Service]");
        text.AppendLine($"ExecStart={string.Join(' ', service.Command.Select(quote))}");
        text.AppendLine($"WorkingDirectory={quote(service.WorkingDirectory)}");
        text.AppendLine($"Environment={quote($"PATH={service.Path}")}");
        foreach (var (name, value) in service.Environment.OrderBy(x => x.Key, StringComparer.Ordinal))
            text.AppendLine($"Environment={quote($"{name}={value}")}");
        text.AppendLine("Restart=on-failure");
        text.AppendLine($"RestartSec={RestartSeconds}");
        text.AppendLine($"StandardOutput=append:{service.Log}");
        text.AppendLine($"StandardError=append:{service.Log}");
        text.AppendLine();
        text.AppendLine("[Install]");
        text.AppendLine("WantedBy=default.target");
        return text.ToString();
    }

    /// <summary>The scheduled task's command line: the server through <c>cmd</c>, so its output is appended to the log.</summary>
    public static string WindowsTaskCommand(ServiceDefinition service)
        => $"cmd.exe /c \"{string.Join(' ', service.Command.Select(x => $"\"{x}\""))} >> \"{service.Log}\" 2>&1\"";

    /// <summary><c>schtasks</c>'s arguments to create the task: at logon, as this user, with no elevation, replacing one there.</summary>
    public static IReadOnlyList<string> WindowsTaskCreate(ServiceDefinition service)
        => ["/Create", "/TN", TaskName, "/TR", WindowsTaskCommand(service), "/SC", "ONLOGON", "/RL", "LIMITED", "/F"];
}
