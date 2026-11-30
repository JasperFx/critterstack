using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Nuke.Common;
using Nuke.Common.IO;
using Serilog;

// `./build.sh PackSmoke`: the tool as a stranger gets it. Pack with the SPA embedded, install the package
// from a local folder feed into a clean tool home, run `critterstack setup --dry-run`, start the server, and ask the SPA, the
// API and the MCP endpoint whether they answer.
//
// Everything a person's box carries is kept out of it, because each one has hidden a broken package before:
//   - the version is evicted from ~/.nuget/packages, and the install restores into a throwaway NUGET_PACKAGES too. A
//     warm cache satisfies the install without reading the feed, so the gate passes while testing whatever was cached
//     (CritterWatch #997, proven both ways there);
//   - the install reads a nuget.config holding the folder feed and nothing else, so nuget.org cannot answer for it;
//   - DOTNET_CLI_HOME, the Claude config folder, the repository and every data path are temp folders, so the
//     smoke reads and writes nothing of the box's own installed tool, and its port is a free one, never 5525 (or 5526/5527), which
//     a live server may own (CLAUDE.md, "Tests never bind 5525, 5526 or 5527").
partial class Build
{
    AbsolutePath SmokeFeed => RootDirectory / "artifacts" / "smoke-feed";

    string SmokeVersion => Regex.Match(File.ReadAllText(RootDirectory / "Directory.Build.props"), "<Version>([^<]+)</Version>").Groups[1].Value;

    const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    // publish.yml runs this, then pushes the very package it tested from SmokeFeed.
    Target PackSmoke => _ => _
        .Executes(() =>
        {
            var version = SmokeVersion;
            Assert.NotNullOrEmpty(version, "no <Version> in Directory.Build.props");

            // Not --no-build: the target that builds and embeds the SPA runs before the build, and so does its guard
            // against a hollow package (publish.yml says the same).
            SmokeFeed.CreateOrCleanDirectory();
            run("dotnet", $"pack src/Stoat/Stoat.csproj -c Release -p:EmbedFrontend=true -o \"{SmokeFeed}\"", RootDirectory);
            var package = SmokeFeed / $"critterstack.{version}.nupkg";
            Assert.FileExists(package, "the pack did not produce the version Directory.Build.props names");
            assertPackageEmbedsTheSpa(package);

            installAndBoot(version, SmokeFeed);
        });

    // The same checks against what nuget.org serves, after a publish: the package a stranger restores, on a cold
    // cache, from nuget.org alone. publish.yml runs it once the version is downloadable.
    Target PublishedSmoke => _ => _
        .Executes(() =>
        {
            var version = SmokeVersion;
            Assert.NotNullOrEmpty(version, "no <Version> in Directory.Build.props");
            installAndBoot(version, NuGetOrg);
        });

    void installAndBoot(string version, string source)
    {
        var cached = (AbsolutePath)Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) / ".nuget" / "packages" / "critterstack" / version.ToLowerInvariant();
        if (cached.DirectoryExists())
        {
            Log.Information("Evicting the cached {Path}", cached);
            cached.DeleteDirectory();
        }

        var scratch = (AbsolutePath)Path.Combine(Path.GetTempPath(), "critterstack-pack-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        Process server = null;
        try
        {
            var cliHome = scratch / "cli-home";
            var tools = scratch / "tools";
            var claude = scratch / "claude";
            var repo = scratch / "repo";
            (repo / ".git").CreateDirectory();
            claude.CreateDirectory();
            cliHome.CreateDirectory();

            var config = scratch / "nuget.config";
            File.WriteAllText(config, $"""
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="smoke" value="{source}" />
                  </packageSources>
                </configuration>
                """);

            var environment = new Dictionary<string, string>
            {
                ["DOTNET_CLI_HOME"] = cliHome,
                ["NUGET_PACKAGES"] = scratch / "packages",
                ["DOTNET_NOLOGO"] = "1",
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
                ["CLAUDE_CONFIG_DIR"] = claude,
            };

            run("dotnet", $"tool install critterstack --version {version} --tool-path \"{tools}\" --configfile \"{config}\"", scratch, environment);
            var tool = tools / (OperatingSystem.IsWindows() ? "critterstack.exe" : "critterstack");
            Assert.FileExists(tool, "dotnet tool install put no critterstack command in the tool path");
            if (source == NuGetOrg)
            {
                // What was restored is what is checked: the package nuget.org served. A --tool-path install keeps it
                // in the tool path's own store, never in NUGET_PACKAGES.
                var lower = version.ToLowerInvariant();
                var restored = tools / ".store" / "critterstack" / lower / "critterstack" / lower / $"critterstack.{lower}.nupkg";
                Assert.FileExists(restored, "the install restored no critterstack package into the tool path's store");
                assertPackageEmbedsTheSpa(restored);
            }

            var coordination = $"http://localhost:{freePort()}";

            // setup --dry-run: says what it would write, writes nothing, and knows no server answers at this address.
            var setup = run(tool, $"setup --dry-run --claude-dir \"{claude}\" --repo \"{repo}\" --url {coordination}", repo, environment);
            Assert.True(setup.Contains($"critterstack setup {version}"), "setup did not print its version");
            Assert.True(setup.Contains("Dry run: nothing was written."), "setup --dry-run did not say it wrote nothing");
            Assert.True(setup.Contains("+ mcpServers.critterstack"), "setup --dry-run did not offer the MCP server entry");
            Assert.True(setup.Contains($"Server    {coordination}  not answering"),
                "setup reported a server where none runs");
            Assert.True(!Directory.EnumerateFileSystemEntries(claude).Any() && !File.Exists(repo / ".mcp.json"),
                "setup --dry-run wrote files");

            var serverEnvironment = new Dictionary<string, string>(environment)
            {
                ["ASPNETCORE_URLS"] = coordination,
                ["CritterStack__DataPath"] = scratch / "data",
                ["CritterStack__PlansPath"] = scratch / "plans",
                ["CritterStack__PurgedPath"] = scratch / "purged",
                ["CritterStack__IconsPath"] = scratch / "icons",
                ["CritterStack__Home"] = scratch / "home",
                ["CritterStack__Pollers"] = "false",
                ["CritterStack__GitHubTokenFromGh"] = "false",
                ["Monitor__DataPath"] = scratch / "monitor",
                ["BOBCAT_MONITOR_DATA"] = scratch / "monitor",
            };
            (scratch / "plans").CreateDirectory();

            var log = new StringBuilder();
            server = start(tool, "", scratch, serverEnvironment, log);

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            waitForAnswer(http, coordination + "/api/about", server, log);

            var index = http.GetStringAsync(coordination + "/").GetAwaiter().GetResult();
            Assert.True(index.Contains("<div id=\"app\"", StringComparison.OrdinalIgnoreCase),
                "GET / did not serve the embedded SPA's index.html");
            var deepLink = http.GetAsync(coordination + "/plans/some-plan").GetAwaiter().GetResult();
            Assert.True(deepLink.IsSuccessStatusCode, "a deep link did not fall back to the SPA");

            // The run console's own page, under critterstack's bar and stylesheet, and that stylesheet from critterstack's build.
            var runs = http.GetStringAsync(coordination + "/runs").GetAwaiter().GetResult();
            Assert.True(runs.Contains("data-critterstack-shell") && runs.Contains("/console-shell.css"),
                "GET /runs did not serve the run console's page under critterstack's shell");
            var shell = http.GetAsync(coordination + "/console-shell.css").GetAwaiter().GetResult();
            Assert.True(shell.IsSuccessStatusCode && shell.Content.Headers.ContentType?.MediaType == "text/css",
                "the console pages' stylesheet is not in the embedded SPA");

            var about = http.GetStringAsync(coordination + "/api/about").GetAwaiter().GetResult();
            Assert.True(about.Contains($"\"version\":\"{version}"), $"GET /api/about answered {about}");

            // The composed run console, on the same address: the probe every Bobcat publisher makes.
            var ping = http.GetStringAsync(coordination + "/api/ping").GetAwaiter().GetResult();
            Assert.True(ping.Contains("\"tool\":\"bobcat\""), $"the run console's /api/ping answered {ping}");

            var initialize = mcp(http, coordination, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"pack-smoke","version":"1"}}}""");
            Assert.True(initialize.Contains("\"serverInfo\":{\"name\":\"critterstack\""), $"MCP initialize answered {initialize}");
            var toolsList = mcp(http, coordination, """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
            Assert.True(toolsList.Contains("claim_node") && toolsList.Contains("next_ready_nodes"), "MCP tools/list did not list the coordination tools");

            // And now setup against the running server, for real, into the scratch folders.
            var wired = run(tool, $"setup --claude-dir \"{claude}\" --repo \"{repo}\" --url {coordination}", repo, environment);
            Assert.True(wired.Contains($"Server    {coordination}  answering"),
                "setup did not see the running server");
            Assert.FileExists(repo / ".mcp.json");
            Assert.True(File.ReadAllText(repo / ".mcp.json").Contains("\"critterstack\""), "setup did not write the critterstack MCP server");
            Assert.FileExists(claude / "critterstack" / "setup.json");

            Log.Information("Smoke: critterstack {Version} installed from {Source}, set up, booted, and answered on SPA, API, run console and MCP", version, source);
        }
        finally
        {
            if (server is { HasExited: false })
            {
                server.Kill(entireProcessTree: true);
                server.WaitForExit(10_000);
            }

            server?.Dispose();
            try { scratch.DeleteDirectory(); } catch (IOException) { }
        }
    }

    static void assertPackageEmbedsTheSpa(AbsolutePath package)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(package);
        var stoatDll = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/Stoat.dll", StringComparison.OrdinalIgnoreCase));
        Assert.True(stoatDll is not null, "the package carries no Stoat.dll");

        using var stream = stoatDll!.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        // An embedded resource's manifest name is in the assembly as plain UTF-8 text.
        var text = Encoding.UTF8.GetString(memory.ToArray());
        Assert.True(text.Contains("wwwroot") && text.Contains("index.html"), "Stoat.dll in the package embeds no SPA (wwwroot/index.html)");
    }

    static string mcp(HttpClient http, string coordination, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, coordination + "/api/mcp")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = http.Send(request);
        var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert.True(response.IsSuccessStatusCode, $"POST /api/mcp answered {(int)response.StatusCode}: {text}");
        return text;
    }

    static void waitForAnswer(HttpClient http, string url, Process server, StringBuilder log)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            if (server.HasExited) Assert.Fail($"the server exited with {server.ExitCode} before answering:{Environment.NewLine}{log}");
            try
            {
                using var response = http.GetAsync(url).GetAwaiter().GetResult();
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }

            Thread.Sleep(500);
        }

        Assert.Fail($"the server did not answer {url} within 90s:{Environment.NewLine}{log}");
    }

    static int freePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static ProcessStartInfo startInfo(string file, string arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment)
    {
        var info = new ProcessStartInfo(file, arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (environment is not null)
        {
            foreach (var (key, value) in environment) info.Environment[key] = value;
        }

        return info;
    }

    static string run(string file, string arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment = null)
    {
        Log.Information("> {File} {Arguments}", file, arguments);
        using var process = Process.Start(startInfo(file, arguments, workingDirectory, environment))!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { output.AppendLine(e.Data); Console.WriteLine(e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { output.AppendLine(e.Data); Console.Error.WriteLine(e.Data); } };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{Path.GetFileName(file)} {arguments} exited {process.ExitCode}");
        return output.ToString();
    }

    static Process start(string file, string arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment, StringBuilder log)
    {
        Log.Information("> {File} {Arguments} (background)", file, arguments);
        var process = Process.Start(startInfo(file, arguments, workingDirectory, environment))!;
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (log) log.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }
}
