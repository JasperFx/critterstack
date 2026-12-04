using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CritterStack.Hosting;

/// <summary>
/// Which process listens on a local TCP port (critterstack#31), asked of the operating system's own tool, since .NET
/// lists listeners with no process: <c>lsof</c> on macOS and Linux, <c>netstat -ano</c> on Windows. Null when the tool is
/// missing, says nothing, or takes longer than <see cref="Timeout"/>. Never throws, and never touches the process it finds.
/// </summary>
public static partial class ListeningProcess
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static async Task<int?> FindAsync(int port, CancellationToken cancellation = default)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? FromNetstat(await runAsync("netstat", "-ano -p TCP", cancellation), port)
                : FromLsof(await runAsync("lsof", $"-nP -iTCP:{port} -sTCP:LISTEN -Fp", cancellation));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The first <c>p&lt;pid&gt;</c> line of <c>lsof -Fp</c>.</summary>
    public static int? FromLsof(string? output)
        => output?.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith('p')) is { } line
           && int.TryParse(line[1..], out var pid) ? pid : null;

    /// <summary>The pid on the <c>LISTENING</c> line of <c>netstat -ano</c> whose local address ends in the port.</summary>
    public static int? FromNetstat(string? output, int port)
    {
        foreach (var line in output?.Split('\n') ?? [])
        {
            var match = NetstatLine().Match(line);
            if (match.Success && match.Groups["port"].Value == port.ToString() && int.TryParse(match.Groups["pid"].Value, out var pid)) return pid;
        }

        return null;
    }

    private static async Task<string?> runAsync(string file, string arguments, CancellationToken cancellation)
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        });
        if (process is null) return null;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(Timeout);
        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            return output;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch (Exception) { /* gone already */ }
            return null;
        }
    }

    [GeneratedRegex(@"^\s*TCP\s+\S+:(?<port>\d+)\s+\S+\s+LISTENING\s+(?<pid>\d+)\s*$")]
    private static partial Regex NetstatLine();
}
