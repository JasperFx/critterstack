using System.IO;
using Nuke.Common;
using Nuke.Common.IO;
using Serilog;

// `./build.sh PackLocal` (critterstack#29): the tool from this checkout, with the web UI embedded, in a folder feed beside a
// nuget.config to install it from. It installs nothing: it prints the command. `dotnet tool install --add-source` is refused on a
// machine that uses NuGet package source mapping, so the config maps critterstack to the folder and everything else to nuget.org,
// and the install reads it with --configfile.
partial class Build
{
    AbsolutePath LocalFeed => RootDirectory / "artifacts" / "local-feed";

    Target PackLocal => _ => _
        .Executes(() =>
        {
            var version = SmokeVersion;
            Assert.NotNullOrEmpty(version, "no <Version> in Directory.Build.props");

            LocalFeed.CreateOrCleanDirectory();
            run("dotnet", $"pack src/CritterStack/CritterStack.csproj -c Release -p:EmbedFrontend=true -o \"{LocalFeed}\"", RootDirectory);
            var package = LocalFeed / $"critterstack.{version}.nupkg";
            Assert.FileExists(package, "the pack did not produce the version Directory.Build.props names");
            assertPackageEmbedsTheSpa(package);

            var config = LocalFeed / "nuget.config";
            File.WriteAllText(config, LocalFeedConfig(LocalFeed));

            Log.Information("Packed {Package}", package);
            Log.Information("Install it (or `update` in place of `install` over an installed one):");
            Log.Information("  dotnet tool install -g critterstack --version {Version} --configfile \"{Config}\"", version, config);
        });

    // The folder answers for critterstack alone, nuget.org for its dependencies.
    public static string LocalFeedConfig(string folder) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <clear />
            <add key="critterstack-local" value="{folder}" />
            <add key="nuget.org" value="{NuGetOrg}" protocolVersion="3" />
          </packageSources>
          <packageSourceMapping>
            <packageSource key="critterstack-local">
              <package pattern="critterstack" />
            </packageSource>
            <packageSource key="nuget.org">
              <package pattern="*" />
            </packageSource>
          </packageSourceMapping>
        </configuration>
        """;
}
