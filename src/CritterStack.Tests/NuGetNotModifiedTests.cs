using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// A feed answering 304 Not Modified (a caching proxy in the way) says nothing changed: it is not a failure
/// (critterstack#14), so the feed answers <c>null</c> and the sweep keeps the last observation, records nothing,
/// and logs nothing above debug. A false failure would reach an agent as a red fact on the event stream.
/// </summary>
public class NuGetNotModifiedTests
{
    private const string ServiceIndex =
        """{ "resources": [ { "@id": "https://feed.example/flat/", "@type": "PackageBaseAddress/3.0.0" } ] }""";

    private const string FlatPackage = "https://feed.example/flat/some.package/index.json";
    private const string NpmPackage = "https://registry.example/some-package";

    /// <summary>Answers by URL from a table the test can change between requests.</summary>
    private sealed class MutableHandler : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Body)> Answers { get; } = new();
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            var (status, body) = Answers.TryGetValue(url, out var known) ? known : (HttpStatusCode.NotFound, "");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception) + (exception is null ? "" : " " + exception)));
    }

    [Fact]
    public async Task a_304_from_the_flat_container_is_no_answer_not_an_error()
    {
        var handler = new MutableHandler();
        handler.Answers["https://feed.example/index.json"] = (HttpStatusCode.OK, ServiceIndex);
        handler.Answers[FlatPackage] = (HttpStatusCode.OK, """{ "versions": ["1.0.0"] }""");
        var feed = new FlatContainerFeed(new HttpClient(handler), "https://feed.example/index.json", null, null);
        var ct = TestContext.Current.CancellationToken;

        (await feed.GetVersionsAsync("Some.Package", ct)).ShouldBe(["1.0.0"]);

        handler.Answers[FlatPackage] = (HttpStatusCode.NotModified, "");
        (await feed.GetVersionsAsync("Some.Package", ct)).ShouldBeNull();

        // It is not remembered as anything: the next real answer reads as usual.
        handler.Answers[FlatPackage] = (HttpStatusCode.OK, """{ "versions": ["1.0.0", "1.1.0"] }""");
        (await feed.GetVersionsAsync("Some.Package", ct)).ShouldBe(["1.0.0", "1.1.0"]);
    }

    [Fact]
    public async Task a_304_from_the_service_index_is_no_answer_and_is_asked_again()
    {
        var handler = new MutableHandler();
        handler.Answers["https://feed.example/index.json"] = (HttpStatusCode.NotModified, "");
        handler.Answers[FlatPackage] = (HttpStatusCode.OK, """{ "versions": ["1.0.0"] }""");
        var feed = new FlatContainerFeed(new HttpClient(handler), "https://feed.example/index.json", null, null);
        var ct = TestContext.Current.CancellationToken;

        (await feed.GetVersionsAsync("Some.Package", ct)).ShouldBeNull();

        handler.Answers["https://feed.example/index.json"] = (HttpStatusCode.OK, ServiceIndex);
        (await feed.GetVersionsAsync("Some.Package", ct)).ShouldBe(["1.0.0"]);
    }

    [Fact]
    public async Task a_service_index_that_fails_is_asked_again_even_when_the_failure_is_immediate()
    {
        // A failure that completes synchronously used to be cached: the reset ran before the caller stored the
        // task, so the faulted task stayed for every later sweep.
        var handler = new MutableHandler();
        handler.Answers["https://feed.example/index.json"] = (HttpStatusCode.InternalServerError, "");
        handler.Answers[FlatPackage] = (HttpStatusCode.OK, """{ "versions": ["1.0.0"] }""");
        var feed = new FlatContainerFeed(new HttpClient(handler), "https://feed.example/index.json", null, null);
        var ct = TestContext.Current.CancellationToken;

        await Should.ThrowAsync<HttpRequestException>(() => feed.GetVersionsAsync("Some.Package", ct));

        handler.Answers["https://feed.example/index.json"] = (HttpStatusCode.OK, ServiceIndex);
        (await feed.GetVersionsAsync("Some.Package", ct)).ShouldBe(["1.0.0"]);
    }

    [Fact]
    public async Task a_304_from_the_npm_registry_is_no_answer_and_retracts_nothing()
    {
        var handler = new MutableHandler();
        handler.Answers[NpmPackage] = (HttpStatusCode.OK, """{ "versions": { "0.1.0": {} } }""");
        var feed = new NpmRegistryFeed(new HttpClient(handler), "https://registry.example", null);
        var ct = TestContext.Current.CancellationToken;

        (await feed.GetVersionsAsync("some-package", ct)).ShouldBe(["0.1.0"]);

        handler.Answers[NpmPackage] = (HttpStatusCode.NotModified, "");
        (await feed.GetVersionsAsync("some-package", ct)).ShouldBeNull();

        // What was seen stays seen: the next read is still unioned with it.
        handler.Answers[NpmPackage] = (HttpStatusCode.OK, """{ "versions": { "0.2.0": {} } }""");
        (await feed.GetVersionsAsync("some-package", ct)).ShouldBe(["0.1.0", "0.2.0"]);
    }

    [Theory]
    [InlineData("nuget.org", "https://api.nuget.org/v3/index.json", "https://api.nuget.org/v3/flat/some.package/index.json")]
    [InlineData("npmjs.org", null, "https://registry.npmjs.org/Some.Package")]
    public async Task a_sweep_that_meets_a_304_keeps_the_last_observation_and_says_nothing(
        string feedName, string? serviceIndexUrl, string packageUrl)
    {
        var handler = new MutableHandler();
        if (serviceIndexUrl is not null)
        {
            handler.Answers[serviceIndexUrl] = (HttpStatusCode.OK,
                """{ "resources": [ { "@id": "https://api.nuget.org/v3/flat/", "@type": "PackageBaseAddress/3.0.0" } ] }""");
        }

        handler.Answers[packageUrl] = (HttpStatusCode.OK, feedName == "npmjs.org"
            ? """{ "versions": { "1.0.0": {} } }"""
            : """{ "versions": ["1.0.0"] }""");

        var root = Path.Combine(Path.GetTempPath(), "critterstack-304-tests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "plan.yaml"),
                $"""
                schema: 1
                plan: ship-it
                nodes:
                  - id: ship
                    kind: publish
                    package: Some.Package
                    feed: {feedName}
                    bump: minor
                """, TestContext.Current.CancellationToken);

            var cache = new NuGetStatusCache();
            var baselines = new PublishBaselines();
            var logger = new CapturingLogger<NuGetPoller>();
            var recorder = new InMemoryObservationRecorder(
                ObservationStores.Empty() with { NuGet = cache, Baselines = baselines });
            var feeds = new NuGetFeeds(new ConfigurationBuilder().Build(), new HandlerFactory(handler));
            var poller = new NuGetPoller(new FixedPlanReader(new PlanRegistry(root)), feeds, recorder, logger);
            var ct = TestContext.Current.CancellationToken;

            (await poller.SweepAsync(ct)).ShouldBe(1);
            var before = cache.Find(feedName, "Some.Package")!;
            before.Versions.ShouldBe(["1.0.0"]);

            handler.Answers[packageUrl] = (HttpStatusCode.NotModified, "");
            (await poller.SweepAsync(ct)).ShouldBe(0);

            cache.Find(feedName, "Some.Package").ShouldBeSameAs(before);
            cache.Find(feedName, "Some.Package")!.Error.ShouldBeNull();
            logger.Entries.ShouldNotContain(x => x.Level >= LogLevel.Information);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch { }
        }
    }
}
