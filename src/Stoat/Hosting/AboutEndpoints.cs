using Wolverine.Http;

namespace Stoat.Hosting;

/// <summary>What the About dialog shows: the version, and where the docs and release notes are.</summary>
public record AboutStatus(string Version, string Docs, string ReleaseNotes);

public static class AboutEndpoints
{
    /// <summary>
    /// The docs site. ⚠️ PLACEHOLDER for Jeremy: the address is not decided yet. Every link the server gives into the docs is
    /// built from this (setup's next steps included), and the SPA's <c>lib/docs.ts</c> <c>DOCS_URL</c> must say the same.
    /// </summary>
    public const string Docs = "https://critterstack.jasperfx.net";

    // The release-notes index, never a version's page, which can 404 before its docs are published.
    public const string ReleaseNotes = "https://github.com/JasperFx/critterstack/releases";

    [WolverineGet("/api/about")]
    public static AboutStatus About() => new(Setup.SetupCommand.ToolVersion(), Docs, ReleaseNotes);
}
