using System.Net;
using System.Text;
using Shouldly;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary><c>critterstack voice</c> (critterstack#53): a person at the terminal switches the machine's voice, as the person's routes require.</summary>
public class VoiceCommandTests
{
    private sealed class Recording : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            const string body = """{"on":true,"mutedUntil":null,"available":true,"voice":"say {text}","speaking":true,"waiting":2,"by":"jeremy","at":null}""";
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static async Task<(int Exit, string Output, string Log, Recording Http)> run(params string[] args)
    {
        var http = new Recording();
        var output = new StringWriter();
        var log = new StringWriter();
        var exit = await VoiceCommand.RunAsync(args, _ => null, http, output, log);
        return (exit, output.ToString(), log.ToString(), http);
    }

    [Theory]
    [InlineData("on", "POST", "/api/voice/on")]
    [InlineData("off", "POST", "/api/voice/off")]
    [InlineData("unmute", "DELETE", "/api/voice/mute")]
    [InlineData("status", "GET", "/api/voice")]
    public async Task each_verb_is_one_call_to_the_running_server_as_a_person_at_this_machine(string verb, string method, string path)
    {
        var (exit, output, _, http) = await run("voice", verb);

        exit.ShouldBe(0);
        var request = http.Requests.Single();
        request.Method.Method.ShouldBe(method);
        request.RequestUri!.AbsolutePath.ShouldBe(path);
        request.RequestUri.Authority.ShouldBe("localhost:5525");
        request.Headers.Contains(CritterStack.Security.LocalPersonRequest.Header).ShouldBeTrue();
        output.ShouldBe("The voice is on (say {text}); 2 messages waiting.\n", StringCompareShould.IgnoreLineEndings);
    }

    [Fact]
    public async Task mute_takes_a_duration_and_an_hour_by_default()
    {
        (await run("voice", "mute")).Http.Requests.Single().RequestUri!.Query.ShouldBe("?minutes=60");
        (await run("voice", "mute", "30m")).Http.Requests.Single().RequestUri!.Query.ShouldBe("?minutes=30");

        var (exit, _, log, http) = await run("voice", "mute", "forever");
        exit.ShouldBe(2);
        log.ShouldContain("'forever' is not a duration");
        http.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task an_unknown_verb_prints_the_usage()
        => (await run("voice", "louder")).Log.ShouldContain("usage: critterstack voice on|off");
}
