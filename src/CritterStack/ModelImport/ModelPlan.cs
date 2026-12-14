using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bobcat.Ui.EventModel;
using JasperFx.Events.EventModeling;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;
using CritterStack.Hosting;

namespace CritterStack.ModelImport;

/// <summary>
/// <c>critterstack model plan [&lt;model.json&gt;]</c> (critterstack#7): make or update a plan from the Event Model. It asks the
/// critterstack server (<c>--url</c>, else <c>CRITTERSTACK_URL</c>, else <c>http://localhost:5525</c>) to do it with
/// <c>POST /api/plans/from-model</c>, because the server holds both halves of the answer: the merged model it received and
/// the plan as it stands, with what has been worked on. A file, the JSON <c>GET /api/event-model</c> serves, is sent in place
/// of the model the server holds.
/// </summary>
/// <remarks>
/// <c>--dry-run</c> prints what would change and the plan's YAML, and imports nothing. With a file and no server answering, a
/// dry run still derives the plan here, as a new one, and says it was not compared with a stored plan. It never builds or runs
/// the application, and it starts no work: no claim, no session, no run (the rule of thumb on critterstack#1).
/// </remarks>
public static class ModelPlan
{
    public static async Task<int> RunAsync(ModelInput input, HttpClient? http, TextWriter output, TextWriter error,
        Func<string, string?> environment, CancellationToken token = default)
    {
        if (!PlanFromModelRun.TryGrouping(input.GatesFlag, out var grouping))
        {
            await error.WriteLineAsync($"critterstack model plan: --gates '{input.GatesFlag}' is not one of: auto, module, chapter");
            return 1;
        }

        JsonElement? descriptor = null;
        if (input.FilePath is { Length: > 0 } file)
        {
            if (!File.Exists(file))
            {
                await error.WriteLineAsync($"critterstack model plan: no file at {file}");
                return 1;
            }

            try
            {
                descriptor = JsonDocument.Parse(await File.ReadAllTextAsync(file, token)).RootElement.Clone();
            }
            catch (JsonException e)
            {
                await error.WriteLineAsync($"critterstack model plan: {file} is not the Event Model's JSON (what GET /api/event-model serves): {e.Message}");
                return 1;
            }
        }

        var request = new PlanFromModelRequest
        {
            Slug = input.SlugFlag,
            Title = input.TitleFlag,
            Branch = input.BranchFlag,
            Gates = input.GatesFlag,
            Model = input.ModelFlag,
            Repository = input.RepoFlag,
            Descriptor = descriptor,
            DryRun = input.DryRunFlag,
            IncludeDerived = input.IncludeDerivedFlag,
            By = input.ByFlag ?? Environment.UserName
        };

        var baseUrl = (input.UrlFlag ?? ProductSettings.Variable(environment, GateExec.UrlVariable) ?? CritterStackHostUrls.Coordination).TrimEnd('/');
        var url = $"{baseUrl}/api/plans/from-model";

        var owned = http is null;
        var client = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        try
        {
            using var response = await client.PostAsJsonAsync(url, request, Json, token);
            var body = await response.Content.ReadAsStringAsync(token);

            if (input.JsonFlag)
            {
                await output.WriteLineAsync(body);
                return response.IsSuccessStatusCode ? 0 : 1;
            }

            PlanFromModelResult? result = null;
            try
            {
                // A refusal is the one error body (critterstack#90): a ProblemDetails with `errors`, and the plan's slug and model beside them.
                result = response.IsSuccessStatusCode ? JsonSerializer.Deserialize<PlanFromModelResult>(body, Json) : refusalOf(body);
            }
            catch (JsonException)
            {
            }

            if (result is null)
            {
                await error.WriteLineAsync($"{url} answered {(int)response.StatusCode}: {body}");
                return 1;
            }

            await output.WriteAsync(Describe(result));
            return result.Succeeded && response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (HttpRequestException e) when (descriptor is { } model && input.DryRunFlag)
        {
            // No server, but the model is in hand: the plan as a new one, said as such
            await error.WriteLineAsync($"critterstack model plan: could not reach {url} ({e.Message}); this is the plan as a new one, not compared with any stored plan");
            return await offlineAsync(model, request, grouping, output, error);
        }
        catch (HttpRequestException e)
        {
            await error.WriteLineAsync($"critterstack model plan: could not reach {url}: {e.Message}. Is critterstack running? (critterstack, or --url)");
            return 1;
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            await error.WriteLineAsync($"critterstack model plan: {url} did not answer in time");
            return 1;
        }
        finally
        {
            if (owned) client.Dispose();
        }
    }

    /// <summary>A run's outcome as text: what the plan is, what changed (or would), what stayed and why, then the notes,
    /// and with a dry run the YAML.</summary>
    public static string Describe(PlanFromModelResult result)
    {
        var text = new StringBuilder();
        if (!result.Succeeded)
        {
            text.AppendLine($"critterstack model plan: nothing imported into plan '{result.Slug}'");
            foreach (var problem in result.Errors) text.AppendLine($"  ✕ {problem}");
            foreach (var note in result.Notes) text.AppendLine($"  note: {note}");
            return text.ToString();
        }

        var head = $"plan '{result.Slug}' from model '{result.Model}', a gate per {result.GroupedBy}";
        text.AppendLine(result.DryRun ? $"{head} (dry run: nothing imported)" : head);

        if (result.Creates)
        {
            text.AppendLine($"  {(result.DryRun ? "would create" : "created")} the plan with {result.Added.Count} node(s)");
        }
        else if (result.Added.Count + result.Changed.Count + result.Removed.Count == 0 && result.EventsAppended == 0)
        {
            text.AppendLine("  the plan already matches the model: nothing changed");
        }

        if (!result.Creates)
        {
            foreach (var id in result.Added) text.AppendLine($"  + {id}");
            foreach (var id in result.Changed) text.AppendLine($"  ~ {id}");
            foreach (var id in result.Removed) text.AppendLine($"  - {id}");
        }

        foreach (var kept in result.Kept) text.AppendLine($"  = {kept.Id}: {kept.Why}");

        if (result.LeftOut.Count > 0)
        {
            text.AppendLine($"  left out {result.LeftOut.Count} slice(s) only derived from code that bind no specification "
                            + "(--include-derived makes nodes for them):");
            foreach (var name in result.LeftOut) text.AppendLine($"    · {name}");
        }

        if (result.NeedsStep.Count > 0)
        {
            text.AppendLine($"  {result.NeedsStep.Count} gate(s) need a step, the test command that proves them, declared by hand:");
            foreach (var gate in result.NeedsStep) text.AppendLine($"    · {gate.Id}: {gate.Why}");
        }

        foreach (var note in result.Notes) text.AppendLine($"  note: {note}");

        if (!result.DryRun && result.EventsAppended > 0) text.AppendLine($"  recorded {result.EventsAppended} event(s)");
        if (result.DryRun && result.Yaml is { } yaml)
        {
            text.AppendLine();
            text.Append(yaml);
        }

        return text.ToString();
    }

    private static async Task<int> offlineAsync(JsonElement model, PlanFromModelRequest request, GateGrouping grouping, TextWriter output, TextWriter error)
    {
        EventModelDescriptor? descriptor;
        try
        {
            descriptor = model.Deserialize<EventModelDescriptor>(EventModelStore.Wire);
        }
        catch (JsonException e)
        {
            await error.WriteLineAsync($"critterstack model plan: the file does not read as an Event Model: {e.Message}");
            return 1;
        }

        if (descriptor is null || string.IsNullOrWhiteSpace(descriptor.Name))
        {
            await error.WriteLineAsync("critterstack model plan: the file holds an empty Event Model");
            return 1;
        }

        var derived = PlanFromModel.Derive(descriptor,
            new PlanFromModelOptions(request.Slug, request.Title, request.Branch, grouping, request.Repository, request.IncludeDerived));
        var merge = PlanFromModel.Merge(derived, null, _ => null);
        await output.WriteAsync(Describe(new PlanFromModelResult(merge.Slug, descriptor.Name, true, true, derived.GroupedBy, merge.Yaml,
            merge.Added, [], [], [], merge.Notes, 0, []) { LeftOut = derived.LeftOut, NeedsStep = merge.NeedsStep }));
        return 0;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The 400's ProblemDetails read back as a failed run, so it is said like one; null when it carries no <c>errors</c>.</summary>
    private static PlanFromModelResult? refusalOf(string body)
    {
        var problem = System.Text.Json.Nodes.JsonNode.Parse(body);
        if (problem?["errors"] is not System.Text.Json.Nodes.JsonArray errors) return null;

        static string[] strings(System.Text.Json.Nodes.JsonNode? node)
            => node is System.Text.Json.Nodes.JsonArray list ? list.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToArray() : [];

        return PlanFromModelResult.Failed(problem["slug"]?.GetValue<string>(), problem["model"]?.GetValue<string>(), strings(errors))
            with { Notes = strings(problem["notes"]) };
    }
}
