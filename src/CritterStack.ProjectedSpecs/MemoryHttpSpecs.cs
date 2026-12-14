using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Coordination.Memories;
using Wolverine.Tracking;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// Over REST: the memories screen's wire. Find a memory by searching or by filtering,
/// read it in full with its history, revise it with who and why, link it, archive it and bring it
/// back. The rules themselves live in <c>MemoryHandlerTests</c>; this pins what a screen sees.
/// </summary>
[BobcatFeature("Memory Http"), BobcatScenario]
public class MemoryHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private record Summary(string Id, string Title, string Kind, List<string> Tags, string Scope, bool Archived, string LastChangedBy, string Excerpt);
    private record Hit(Summary Memory, int Rank, List<string> MatchedBy);
    private record HistoryEntry(long Version, string Type, string By);
    private record Link(string Id, string Relationship, string? Title, bool Exists);
    private record Detail(Summary Summary, string Body, List<Link> Links, List<Link> LinkedFrom, List<HistoryEntry> History);
    private record Facet(string Value, int Count);
    private record Facets(List<Facet> Scopes, List<Facet> Kinds, List<Facet> Tags);
    private record Refusal(int Status, List<string> Errors);

    private Task remember(string id, string title, string body, string? kind = null, string[]? tags = null,
        string? scope = null, string? scopeKey = null, bool immutable = false)
        => Host.InvokeMessageAndWaitAsync(new RecordMemory(id, title, body, kind, tags, scope, scopeKey, null, "agent", immutable, "agent-a"));

    private async Task<T> post<T>(string url, object body, int status)
    {
        var result = await Host.Scenario(x =>
        {
            x.Post.Json(body).ToUrl(url);
            x.StatusCodeShouldBe(status);
        });
        return (await result.ReadAsJsonAsync<T>())!;
    }

    [Fact]
    public async Task A_memory_is_found_by_searching_and_by_filtering_on_its_scope_kind_and_tags()
    {
        // Given a gotcha about codegen filed under JasperFx/critterstack, and a global convention
        await remember("codegen-dynamic", "Dynamic codegen in host tests",
            "# Why\nOnly Dynamic can observe an invalid handler chain.", kind: "gotcha", tags: ["codegen", "tests"],
            scope: "repository", scopeKey: "JasperFx/critterstack");
        await remember("pascal-members", "Pascal casing for public members", "Accessibility is visible at the call site.",
            kind: "convention");

        // When anyone searches for codegen
        var hits = await Host.GetAsJson<List<Hit>>("/api/memories/search?q=codegen");

        // Then the gotcha is the hit, and says which leg found it
        hits!.ShouldHaveSingleItem().Memory.Id.ShouldBe("codegen-dynamic");
        hits[0].MatchedBy.ShouldContain("lexical");

        // When the list is filtered to the repository's scope, its kind and one of its tags
        var filtered = await Host.GetAsJson<List<Summary>>("/api/memories?scope=repository/JasperFx/critterstack&kind=gotcha&tag=codegen");

        // Then only the gotcha is there, with an excerpt that skips its heading
        filtered!.ShouldHaveSingleItem().Excerpt.ShouldBe("Only Dynamic can observe an invalid handler chain.");

        // And the facets offer both scopes and both kinds to filter by
        var facets = await Host.GetAsJson<Facets>("/api/memories/facets");
        facets!.Scopes.Select(f => f.Value).ShouldBe(["global", "repository/JasperFx/critterstack"], ignoreOrder: true);
        facets.Kinds.Select(f => f.Value).ShouldBe(["convention", "gotcha"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_revision_over_REST_is_recorded_with_who_made_it_and_kept_on_the_history()
    {
        // Given a memory an agent recorded
        await remember("lease", "Claims are leased", "Thirty minutes, renewed by report_node.");

        // When someone revises its body from the screen
        await post<object>("/api/memories/lease/revise",
            new ReviseMemoryRequest("jeremy", Body: "Thirty minutes by default; renewed by report_node.", Reason: "the default is configurable"), 200);

        // Then the memory reads the new body
        var detail = await Host.GetAsJson<Detail>("/api/memories/lease");
        detail!.Body.ShouldBe("Thirty minutes by default; renewed by report_node.");

        // And the history keeps both versions, with who did each
        detail.History.Select(h => $"{h.Type}:{h.By}").ShouldBe(["memory_recorded:agent-a", "memory_revised:jeremy"]);
    }

    [Fact]
    public async Task An_immutable_memory_refuses_a_revision_and_says_why()
    {
        // Given a record of something that happened
        await remember("incident-0917", "The 6.34 / 6.38 Wolverine split", "SqliteNodePersistence failed to load.", immutable: true);

        // When someone tries to revise it
        var refused = await post<Refusal>("/api/memories/incident-0917/revise",
            new ReviseMemoryRequest("jeremy", Title: "rewritten"), 400);

        // Then it is refused with the handler's own reason, in the one error body's `errors` (critterstack#90)
        refused.Errors.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Archiving_hides_a_memory_from_listings_and_search_and_restoring_brings_it_back()
    {
        // Given a stale how-to
        await remember("old-port", "The console used to be on 5000", "Before issue 200.", kind: "how-to");

        // When it is archived from the screen
        await post<object>("/api/memories/old-port/archive", new ArchiveMemoryRequest("jeremy", "stale"), 200);

        // Then it is gone from the listing and from search
        (await Host.GetAsJson<List<Summary>>("/api/memories"))!.ShouldBeEmpty();
        (await Host.GetAsJson<List<Hit>>("/api/memories/search?q=console"))!.ShouldBeEmpty();

        // And it is still there when archived memories are asked for
        (await Host.GetAsJson<List<Summary>>("/api/memories?archived=true"))!.ShouldHaveSingleItem().Archived.ShouldBeTrue();

        // When it is restored
        await post<object>("/api/memories/old-port/restore", new RestoreMemoryRequest("jeremy"), 200);

        // Then it is listed again
        (await Host.GetAsJson<List<Summary>>("/api/memories"))!.ShouldHaveSingleItem().Id.ShouldBe("old-port");
    }

    [Fact]
    public async Task A_link_reads_from_both_ends_with_the_other_memorys_title()
    {
        // Given two memories
        await remember("fold", "critterstack folded the console in", "One process, two ports.");
        await remember("ports", "5525 and 5526", "Publishers probe 5525.");

        // When one is linked to the other
        await post<object>("/api/memories/ports/links", new LinkMemoryRequest("jeremy", "fold", "explains"), 200);

        // Then the source names its target
        (await Host.GetAsJson<Detail>("/api/memories/ports"))!.Links.ShouldHaveSingleItem()
            .ShouldBe(new Link("fold", "explains", "critterstack folded the console in", true));

        // And the target names its source
        (await Host.GetAsJson<Detail>("/api/memories/fold"))!.LinkedFrom.ShouldHaveSingleItem().Title.ShouldBe("5525 and 5526");
    }

    [Fact]
    public async Task A_memory_that_is_not_here_is_a_404()
    {
        // When anyone asks for a memory that was never recorded
        // Then there is nothing to show
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/memories/nowhere");
            x.StatusCodeShouldBe(404);
        });
    }
}
