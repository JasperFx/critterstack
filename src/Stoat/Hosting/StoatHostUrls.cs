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
/// 5526 had exactly the same defect on Stoat's side until the fold.
/// </para>
/// </remarks>
public static class StoatHostUrls
{
    /// <summary>Coordination: plans, claims, the roster, the await tools.</summary>
    public const string Coordination = "http://localhost:5526";
}
