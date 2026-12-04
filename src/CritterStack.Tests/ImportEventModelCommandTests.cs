using System.Net;
using System.Text.Json;
using JasperFx.CommandLine;
using JasperFx.CommandLine.Help;
using JasperFx.CommandLine.Parsing;
using Shouldly;
using CritterStack.ModelImport;

namespace CritterStack.Tests;

/// <summary>
/// <c>critterstack import-event-model</c> is <c>bobcat import-event-model</c> moved (critterstack#6): the same flags, the same
/// short aliases, the same refusals and exit codes, and the same <c>--json</c> callout codes, so a script or a skill that
/// drove the Bobcat command works with the new verb. What the import decides is <c>Bobcat.EventModel</c>'s and tested there;
/// these pin the command around it. The boards are copies of Bobcat's own fixtures (<c>Fixtures/boards</c>).
/// </summary>
public class ImportEventModelCommandTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("critterstack-import-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    internal static string Board(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "critterstack.slnx"))) directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("no critterstack.slnx above the test assembly"),
            "src", "CritterStack.Tests", "Fixtures", "boards", name);
    }

    private static ImportEventModelInput parse(params string[] args)
        => (ImportEventModelInput)new ImportEventModelCommand().Usages.BuildInput(new Queue<string>(args), new ActivatorCommandCreator());

    private async Task<(BoardImportOutcome Outcome, string Output, string Error)> import(ImportEventModelInput input, HttpClient? http = null)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var outcome = await BoardImport.RunAsync(input, output, error, http);
        return (outcome, output.ToString(), error.ToString());
    }

    private ImportEventModelInput shop(params string[] flags)
    {
        var input = parse([Board("shop.yaml"), .. flags]);
        input.OutFlag ??= Path.Combine(_directory, "App");
        return input;
    }

    /// <summary><c>[-o, --out &lt;out&gt;]</c> → <c>-o</c> / <c>--out</c>; <c>[--json]</c> → long-only. Read the way Bobcat's
    /// ShortFlagTests read them, off the usage graph that parses a real command line.</summary>
    internal static List<(string Short, string Long)> FlagsOf(Type command)
        => new UsageGraph(command).Flags.Select(x =>
        {
            var words = x.ToUsageDescription().TrimStart('[').Split(' ', 3);
            return words[0].EndsWith(',') ? (words[0].TrimEnd(','), words[1].TrimEnd(']')) : ("", words[0].TrimEnd(']'));
        }).ToList();

    [Fact]
    public void the_verb_is_the_one_bobcat_used()
    {
        CommandFactory.CommandNameFor(typeof(ImportEventModelCommand)).ShouldBe("import-event-model");
    }

    [Fact]
    public void every_flag_bobcat_import_event_model_took_is_taken()
    {
        FlagsOf(typeof(ImportEventModelCommand)).Select(x => x.Long).ShouldBe(
        [
            "--model", "--namespace", "--out", "--single-definition", "--strong-typed-ids", "--aggregate",
            "--starts-stream", "--chapter", "--json", "--force", "--url", "--source"
        ], ignoreOrder: true);
    }

    [Theory]
    [InlineData("-m", "--model")]
    [InlineData("-n", "--namespace")]
    [InlineData("-o", "--out")]
    [InlineData("-f", "--force")]
    [InlineData("-u", "--url")]
    public void a_short_alias_is_where_bobcat_had_it(string shortForm, string longForm)
    {
        FlagsOf(typeof(ImportEventModelCommand)).Single(x => x.Long == longForm).Short.ShouldBe(shortForm);
    }

    [Theory]
    [InlineData("--single-definition")]
    [InlineData("--strong-typed-ids")]
    [InlineData("--aggregate")]
    [InlineData("--starts-stream")]
    [InlineData("--chapter")]
    [InlineData("--json")]
    [InlineData("--source")]
    public void a_long_only_flag_stays_long_only(string longForm)
    {
        FlagsOf(typeof(ImportEventModelCommand)).Single(x => x.Long == longForm).Short.ShouldBeEmpty();
    }

    [Fact]
    public void no_short_alias_means_two_things()
    {
        foreach (var command in new[] { typeof(ImportEventModelCommand), typeof(ModelCommand) })
        {
            FlagsOf(command).Where(x => x.Short.Length > 0).GroupBy(x => x.Short).Where(x => x.Count() > 1)
                .ShouldBeEmpty(CommandFactory.CommandNameFor(command));
        }
    }

    [Fact]
    public void the_list_flags_take_several_values_and_the_short_ones_parse()
    {
        // In Bobcat a string[] --aggregate never parsed: JasperFx assigns the List<T> it builds
        var input = parse("board.yaml", "--aggregate", "A=Order", "B=Customer", "--starts-stream", "A=Order",
            "--chapter", "Ordering", "Billing", "--strong-typed-ids", "--json", "-o", "app", "-m", "Shop", "-n", "Shop.Core", "-f");

        input.FilePath.ShouldBe("board.yaml");
        input.AggregateFlag.ShouldBe(["A=Order", "B=Customer"]);
        input.StartsStreamFlag.ShouldBe(["A=Order"]);
        input.ChapterFlag.ShouldBe(["Ordering", "Billing"]);
        input.StrongTypedIdsFlag.ShouldBeTrue();
        input.JsonFlag.ShouldBeTrue();
        input.OutFlag.ShouldBe("app");
        input.ModelFlag.ShouldBe("Shop");
        input.NamespaceFlag.ShouldBe("Shop.Core");
        input.ForceFlag.ShouldBeTrue();
    }

    [Fact]
    public async Task a_board_becomes_stubs_and_a_definition_per_chapter_with_the_text_report()
    {
        var (outcome, output, error) = await import(shop());

        outcome.Succeeded.ShouldBeTrue(error);
        outcome.Model.ShouldBe("Shop");
        outcome.OutDirectory.ShouldBe(Path.Combine(_directory, "App"));
        File.Exists(Path.Combine(_directory, "App", "Features", "Ordering", "PlaceOrder.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(_directory, "App", "Features", "Ordering", "OrderingModel.cs")).ShouldBeTrue();

        output.ShouldContain("chapter 'Ordering': Command slice 'PlaceOrder'.");
        output.ShouldContain("Wrote 4 stub file(s) under");
        output.ShouldContain("Wrote 1 event model definition(s)");
        output.ShouldContain("Model 'Shop': 3 slice(s)");
        error.ShouldBeEmpty();
    }

    [Fact]
    public async Task every_written_files_header_names_critterstack_import_event_model_not_bobcats()
    {
        var (outcome, _, error) = await import(shop("--strong-typed-ids"));
        outcome.Succeeded.ShouldBeTrue(error);

        // bobcat#894: the library names the command it was told to, in every file it writes
        var written = Directory.EnumerateFiles(Path.Combine(_directory, "App"), "*.cs", SearchOption.AllDirectories).ToList();
        written.ShouldContain(x => Path.GetFileName(x) == "Identities.cs");
        var headers = written.Select(File.ReadAllText).Where(x => x.Contains("Imported from")).ToList();
        headers.Count.ShouldBe(written.Count);
        headers.ShouldAllBe(x => x.Contains("`critterstack import-event-model") && !x.Contains("bobcat import-event-model"));

        // and a re-import still knows the definitions it wrote under that name
        var (again, _, againError) = await import(shop("--strong-typed-ids"));
        again.Succeeded.ShouldBeTrue(againError);
    }

    [Fact]
    public async Task json_puts_nothing_but_the_json_on_stdout_with_the_librarys_callout_codes()
    {
        var (outcome, output, _) = await import(shop("--json"));

        outcome.Succeeded.ShouldBeTrue();
        using var json = JsonDocument.Parse(output);
        var root = json.RootElement;

        root.GetProperty("model").GetString().ShouldBe("Shop");
        var callouts = root.GetProperty("callouts").EnumerateArray().ToList();
        callouts.Select(x => x.GetProperty("code").GetString()).ShouldBe(
            ["stream-start-unknown", "inferred-against", "inferred-against"], ignoreOrder: true);

        var start = callouts.Single(x => x.GetProperty("code").GetString() == "stream-start-unknown");
        start.GetProperty("slice").GetString().ShouldBe("PlaceOrder");
        start.GetProperty("override").GetString().ShouldBe("--starts-stream PlaceOrder=Order");
        start.GetProperty("evidence").GetProperty("events").EnumerateArray().Select(x => x.GetString()).ShouldBe(["OrderPlaced"]);

        root.GetProperty("report").GetArrayLength().ShouldBeGreaterThan(0);
        root.GetProperty("files").EnumerateArray().Select(x => x.GetProperty("mode").GetString()).ShouldAllBe(x => x == "write");
    }

    [Fact]
    public async Task an_override_settles_the_guess_it_names()
    {
        var (_, output, _) = await import(shop("--json", "--starts-stream", "PlaceOrder=Order"));

        using var json = JsonDocument.Parse(output);
        json.RootElement.GetProperty("callouts").EnumerateArray()
            .Select(x => x.GetProperty("code").GetString()).ShouldNotContain("stream-start-unknown");
    }

    [Fact]
    public async Task a_re_import_merges_and_says_so_with_the_merge_codes()
    {
        var first = parse(Board("noshow-v1.yaml"), "--model", "NoShow", "--out", Path.Combine(_directory, "App"));
        (await import(first)).Outcome.Succeeded.ShouldBeTrue();

        var second = parse(Board("noshow-v2.yaml"), "--model", "NoShow", "--out", Path.Combine(_directory, "App"), "--json");
        var (outcome, output, _) = await import(second);

        outcome.Succeeded.ShouldBeTrue();
        using var json = JsonDocument.Parse(output);
        var codes = json.RootElement.GetProperty("callouts").EnumerateArray().Select(x => x.GetProperty("code").GetString()).ToList();
        codes.ShouldContain("merged-type");
        codes.ShouldContain("merged-slice-roles");
        json.RootElement.GetProperty("files").EnumerateArray().Select(x => x.GetProperty("mode").GetString())
            .ShouldBe(["merge", "merge", "kept", "kept"], ignoreOrder: true);
    }

    [Fact]
    public async Task a_missing_file_is_said_and_fails()
    {
        var (outcome, output, error) = await import(parse(Path.Combine(_directory, "nope.yaml")));

        outcome.Succeeded.ShouldBeFalse();
        error.ShouldContain("No file at");
        output.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_directory_is_read_only_as_esdm_documents()
    {
        var (outcome, _, error) = await import(parse(_directory));

        outcome.Succeeded.ShouldBeFalse();
        error.ShouldContain("No *.esdm.yaml under");
    }

    [Fact]
    public async Task a_curated_model_is_refused_with_where_to_go_instead()
    {
        var file = Path.Combine(_directory, "orders.emodel.yaml");
        await File.WriteAllTextAsync(file, "schema: 1\nmodel: Orders\nslices:\n  - name: PlaceOrder\n");

        var (outcome, _, error) = await import(parse(file));

        outcome.Succeeded.ShouldBeFalse();
        error.ShouldContain("is a curated event-model file");
        error.ShouldContain("services.AddEventModel<TDefinition>()");
    }

    [Fact]
    public async Task a_file_of_no_known_shape_says_which_shapes_are_read()
    {
        var file = Path.Combine(_directory, "notes.yaml");
        await File.WriteAllTextAsync(file, "title: not a board\n");

        var (outcome, _, error) = await import(parse(file));

        outcome.Succeeded.ShouldBeFalse();
        error.ShouldContain("is not an emlang file");
    }

    [Fact]
    public async Task a_malformed_override_is_refused_before_anything_is_written()
    {
        var (outcome, _, error) = await import(shop("--aggregate", "nope"));

        outcome.Succeeded.ShouldBeFalse();
        error.ShouldContain("'nope' is not an aggregate override");
        Directory.Exists(Path.Combine(_directory, "App")).ShouldBeFalse();
    }

    [Fact]
    public async Task a_chapter_the_board_does_not_have_is_refused_naming_the_ones_it_has()
    {
        var (outcome, _, error) = await import(shop("--chapter", "Billing"));

        outcome.Succeeded.ShouldBeFalse();
        error.ShouldContain("No chapter named 'Billing'. The board has: Ordering");
    }

    [Fact]
    public async Task url_pushes_the_model_to_the_consoles_endpoint_with_where_it_came_from()
    {
        var handler = new Recording(HttpStatusCode.NoContent);
        var (outcome, output, _) = await import(shop("--url", "http://console.test/"), new HttpClient(handler));

        outcome.Succeeded.ShouldBeTrue();
        handler.Method.ShouldBe(HttpMethod.Put);
        handler.Uri!.AbsolutePath.ShouldBe("/api/event-model/import");
        handler.Uri.Query.ShouldContain("root=");
        handler.Body!.ShouldContain("\"PlaceOrder\"");
        output.ShouldContain("Pushed to http://console.test/api/event-model/import (source 'import')");
    }

    [Fact]
    public async Task url_never_pushes_to_the_bare_route_which_is_the_applications_own_source()
    {
        // critterstack#27: the bare PUT /api/event-model is source `default`, the application's own export, and it replaces that half
        var handler = new Recording(HttpStatusCode.NoContent);
        await import(shop("--url", "http://console.test"), new HttpClient(handler));

        handler.Uri!.AbsolutePath.ShouldNotBe("/api/event-model");
        BoardImport.DefaultSource.ShouldBe("import");
        BoardImport.DefaultSource.ShouldNotBe("default");
    }

    [Fact]
    public async Task source_names_the_half_the_model_is_pushed_under()
    {
        var handler = new Recording(HttpStatusCode.NoContent);
        var (outcome, output, _) = await import(shop("--url", "http://console.test", "--source", "wallet board/v2"), new HttpClient(handler));

        outcome.Succeeded.ShouldBeTrue();
        handler.Uri!.AbsolutePath.ShouldBe("/api/event-model/wallet%20board%2Fv2");
        output.ShouldContain("(source 'wallet board/v2')");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task an_empty_source_is_the_default_name(string source)
    {
        var handler = new Recording(HttpStatusCode.NoContent);
        await import(shop("--url", "http://console.test", "--source", source), new HttpClient(handler));

        handler.Uri!.AbsolutePath.ShouldBe("/api/event-model/import");
    }

    [Fact]
    public async Task a_console_that_refuses_the_push_fails_the_import()
    {
        var (outcome, _, error) = await import(shop("--url", "http://console.test"), new HttpClient(new Recording(HttpStatusCode.BadRequest)));

        outcome.Succeeded.ShouldBeFalse();
        error.ShouldContain("http://console.test/api/event-model/import answered 400");
    }

    [Fact]
    public async Task the_exit_code_is_zero_for_an_import_and_one_for_a_refusal()
    {
        (await CommandExecutor.ExecuteCommandAsync<ImportEventModelCommand>(
            ["import-event-model", Path.Combine(_directory, "nope.yaml")])).ShouldBe(1);

        (await CommandExecutor.ExecuteCommandAsync<ImportEventModelCommand>(
            ["import-event-model", Board("shop.yaml"), "--out", Path.Combine(_directory, "App"), "--json"])).ShouldBe(0);
    }

    private sealed class Recording(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent("") };
        }
    }
}
