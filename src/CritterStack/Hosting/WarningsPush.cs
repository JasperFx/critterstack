using CritterStack.Hosting;
using System.Text;
using CritterStack.Coordination.EventModel;
using CritterStack.Coordination.Gates;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack warnings push [--source name] [--url url] [file]</c>: hand critterstack what <c>wolverine scaffold --json</c>
/// or <c>critterstack import-event-model --json</c> (earlier, <c>bobcat import-event-model --json</c>) wrote, from a file or a pipe, and print the warnings as text, since
/// <c>--json</c> took the tool's own report off the terminal. Answered in <c>Program.cs</c> before any host is built.
/// critterstack never runs either tool: this is the person's push, the same as an Event Model half.
/// </summary>
public static class WarningsPush
{
    public record Options(string? Source, string Url, string? File);

    public const string Usage = "usage: wolverine scaffold --json | critterstack warnings push [--source <name>] [--url <critterstack url>] [<file>]";

    public static bool Matches(string[] args) => args.Length >= 2 && args[0] == "warnings" && args[1] == "push";

    public static Options? Parse(IReadOnlyList<string> args, Func<string, string?> environment, List<string> errors)
    {
        string? source = null, url = null, file = null;
        for (var i = 2; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--source" when i + 1 < args.Count: source = args[++i]; break;
                case "--url" when i + 1 < args.Count: url = args[++i]; break;
                case var flag when flag.StartsWith("--", StringComparison.Ordinal): errors.Add($"unknown or incomplete option '{flag}'"); break;
                case var positional when file is null: file = positional; break;
                case var extra: errors.Add($"unexpected argument '{extra}'"); break;
            }
        }

        return errors.Count > 0 ? null : new Options(source, url ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination, file);
    }

    /// <summary>The entry point <c>Program.cs</c> calls.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var errors = new List<string>();
        var options = Parse(args, Environment.GetEnvironmentVariable, errors);
        if (options is null)
        {
            foreach (var error in errors) System.Console.Error.WriteLine($"critterstack warnings push: {error}");
            System.Console.Error.WriteLine(Usage);
            return 2;
        }

        var body = options.File is null ? await System.Console.In.ReadToEndAsync() : await File.ReadAllTextAsync(options.File);
        using var http = new HttpClient { BaseAddress = new Uri(options.Url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(10) };
        return await RunAsync(options, body, http, System.Console.Out, System.Console.Error);
    }

    /// <summary>Push the report and print its warnings. 0 when recorded, 1 when critterstack did not take it, 2 when the body is
    /// neither tool's output. Separate from the entry point so a test can hand it an in-process client.</summary>
    public static async Task<int> RunAsync(Options options, string body, HttpClient http, TextWriter output, TextWriter log)
    {
        if (ModelWarningParser.Parse(body, out var error) is not { } parsed)
        {
            await log.WriteLineAsync($"critterstack warnings push: {error}");
            return 2;
        }

        foreach (var warning in parsed.Warnings)
        {
            await output.WriteLineAsync($"⚠ {(warning.Slice.Length > 0 ? warning.Slice : "(project)")} [{warning.Code}] {warning.Message}");
            if (warning.Fix is { } fix) await output.WriteLineAsync($"    fix: {fix}");
            if (warning.Path is { } path) await output.WriteLineAsync($"    in: {path}");
        }

        var tool = parsed.Tool == ModelWarningTools.Scaffold ? "wolverine scaffold" : "import-event-model";
        var route = options.Source is { Length: > 0 } source ? $"api/event-model-warnings/{Uri.EscapeDataString(source)}" : "api/event-model-warnings";
        try
        {
            using var response = await http.PutAsync(route, new StringContent(body, Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode)
            {
                await log.WriteLineAsync(
                    $"critterstack warnings push: NOT recorded — critterstack refused it ({(int)response.StatusCode}): {Coordination.Refusals.ReasonIn(await response.Content.ReadAsStringAsync())}");
                return 1;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            await log.WriteLineAsync($"critterstack warnings push: NOT recorded — could not reach critterstack at {http.BaseAddress} ({e.Message})");
            return 1;
        }

        var model = parsed.Model is { } named ? $" for {named}" : "";
        await log.WriteLineAsync(parsed.Warnings.Count == 0
            ? $"critterstack: recorded {tool}{model} with nothing to work through — its earlier warnings are cleared"
            : $"critterstack: recorded {parsed.Warnings.Count} warning{(parsed.Warnings.Count == 1 ? "" : "s")} from {tool}{model} — the Event Model page lists them");
        return 0;
    }
}
