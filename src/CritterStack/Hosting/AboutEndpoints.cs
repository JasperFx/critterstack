using Wolverine.Http;

namespace CritterStack.Hosting;

/// <summary>What the About dialog shows: the version, and where the docs and release notes are.</summary>
public record AboutStatus(string Version, string Docs, string ReleaseNotes);

public static class AboutEndpoints
{
    /// <summary>
    /// The docs, published inside the JasperFx website from this repository's <c>docs/</c>. Every link the server gives into
    /// the docs is built from this (setup's next steps included), and the SPA's <c>lib/docs.ts</c> <c>DOCS_URL</c> says the same.
    /// </summary>
    public const string Docs = "https://jasperfx.net/critterstack";

    // The release-notes index, never a version's page, which can 404 before its docs are published.
    public const string ReleaseNotes = "https://github.com/JasperFx/critterstack/releases";

    [WolverineGet("/api/about")]
    public static AboutStatus About() => new(Setup.SetupCommand.ToolVersion(), Docs, ReleaseNotes);
}
