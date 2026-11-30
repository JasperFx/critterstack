using Wolverine.Http;

namespace Stoat.Hosting;

/// <summary>What the About dialog shows: the version, and where the docs and release notes are.</summary>
public record AboutStatus(string Version, string Docs, string ReleaseNotes);

public static class AboutEndpoints
{
    public const string Docs = "https://stoat.jasperfx.net";

    // The release-notes index, never a version's page, which can 404 before its docs are published.
    public const string ReleaseNotes = "https://github.com/JasperFx/stoat/releases";

    [WolverineGet("/api/about")]
    public static AboutStatus About() => new(Setup.SetupCommand.ToolVersion(), Docs, ReleaseNotes);
}
