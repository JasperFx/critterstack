using Microsoft.Extensions.Configuration;

namespace Stoat.Console.Hosting;

/// <summary>
/// Where Stoat receives Bobcat runs (stoat#128): its own port, <b>5527</b> by default, and never
/// 5525.
/// </summary>
/// <remarks>
/// <para>
/// 5525 is <c>bobcat ui</c>'s. The run board and the Event Model canvas live in Bobcat now
/// (bobcat#524), and every Bobcat publisher probes 5525 by default, so that is where the UI belongs.
/// Stoat still needs the runs themselves: a test-run gate resolves from them, and the run MCP tools
/// (<c>list_runs</c>, <c>failing_tests</c>, <c>await_run_completion</c>) read them. So Stoat keeps
/// its own receiver on its own port, and a run reaches both because <c>BOBCAT_MONITOR_URL</c> is a
/// list (bobcat#530): a publisher fans out to every URL in it. Reading the runs back from
/// <c>bobcat ui</c> over HTTP was the alternative, decided against on 2026-10-16: gates and the run
/// tools would then stop working whenever nobody had started the UI.
/// </para>
/// <para>
/// Both sides read the same names, so one setting moves both: the server binds
/// <see cref="ConfigurationKey"/> (or <see cref="UrlVariable"/>), and <c>gate exec</c> and
/// <c>gate run</c> add <see cref="UrlVariable"/> (or the default) to the
/// <c>BOBCAT_MONITOR_URL</c> of the command they start.
/// </para>
/// </remarks>
public static class RunReceiver
{
    /// <summary>Stoat's run receiver, by default.</summary>
    public const string DefaultUrl = "http://localhost:5527";

    /// <summary>The server's setting, <c>Stoat__RunReceiverUrl</c> in the environment.</summary>
    public const string ConfigurationKey = "Stoat:RunReceiverUrl";

    /// <summary>The one variable both the server and the gate commands read (<c>STOAT_RUN_RECEIVER_URL</c> still works).</summary>
    public const string UrlVariable = "CRITTERSTACK_RUN_RECEIVER_URL";

    /// <summary>
    /// <c>bobcat ui</c>'s address, and the default of every Bobcat publisher
    /// (<c>MonitorPublisher.DefaultUrl</c>). Stoat never binds it.
    /// </summary>
    public const string BobcatUiUrl = "http://localhost:5525";

    /// <summary>The URL the server binds for runs.</summary>
    public static string Resolve(IConfiguration configuration) => Resolve(configuration, Environment.GetEnvironmentVariable);

    /// <summary>The URL the server binds for runs, reading the environment through <paramref name="environment"/>.</summary>
    public static string Resolve(IConfiguration configuration, Func<string, string?> environment)
        => normalize(configuration[ConfigurationKey])
           ?? normalize(ProductSettings.Variable(environment, UrlVariable))
           ?? DefaultUrl;

    /// <summary>The URL a gate command adds to <c>BOBCAT_MONITOR_URL</c>.</summary>
    public static string Resolve(Func<string, string?> environment)
        => normalize(ProductSettings.Variable(environment, UrlVariable)) ?? DefaultUrl;

    private static string? normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('/');
}
