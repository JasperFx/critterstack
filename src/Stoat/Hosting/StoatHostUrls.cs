namespace Stoat.Hosting;

/// <summary>
/// The addresses this host binds, as constants the server applies — not launchSettings.json
/// entries.
/// </summary>
/// <remarks>
/// <c>launchSettings.json</c> is a <c>dotnet run</c> file that no packaged tool ever reads, so a
/// port stated only there is a port the shipped host does not bind. The console found this the
/// hard way (issue #200): 5525 lived only in launch settings, the packaged tool fell to Kestrel's
/// bare :5000, and it was simultaneously invisible to every publisher — all of which probe 5525 —
/// and squatting on the port every other ASP.NET default host on the box wants.
/// <para>
/// Since critterstack#5 it is ONE address, 5525: the port every Bobcat publisher already targets, so critterstack's own
/// pages and API and the composed run console (Bobcat.Ui) share it, and a run reaches critterstack with no
/// configuration. 5526 and 5527 are retired; 5526 is still where an earlier STOAT server answers
/// (<see cref="CritterStackHome.EarlierServerUrl"/>).
/// </para>
/// </remarks>
public static class StoatHostUrls
{
    /// <summary>critterstack: its pages, the API, MCP and the run console. <c>bobcat ui</c>'s address too, on purpose.</summary>
    public const string Coordination = "http://localhost:5525";
}
