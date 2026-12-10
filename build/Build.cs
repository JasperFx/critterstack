using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.ProjectModel;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.DotNet;
using static Nuke.Common.Tools.DotNet.DotNetTasks;

// The local gate in front of a commit: `./build.sh CommitGate` runs what tests.yml runs on a push
// (every test project in the solution, then the frontend's type check and tests), so a commit made
// behind it has already passed the checks CI would, without waiting on CI.
partial class Build : NukeBuild
{
    public static int Main() => Execute<Build>(x => x.CommitGate);

    [Parameter("Configuration to build - Default is 'Debug' (local) or 'Release' (server)")]
    readonly Configuration Configuration = IsLocalBuild ? Configuration.Debug : Configuration.Release;

    [Solution] readonly Solution Solution;

    AbsolutePath FrontEndDirectory => RootDirectory / "src" / "CritterStack.FrontEnd";

    Target Restore => _ => _
        .Executes(() => DotNetRestore(s => s.SetProjectFile(Solution)));

    Target Compile => _ => _
        .DependsOn(Restore)
        .Executes(() => DotNetBuild(s => s
            .SetProjectFile(Solution)
            .SetConfiguration(Configuration)
            .EnableNoRestore()));

    // `--solution`, not the positional path: global.json puts `dotnet test` in its
    // Microsoft.Testing.Platform mode, which refuses a positional solution or project.
    Target Test => _ => _
        .DependsOn(Compile)
        .Executes(() => DotNetTest(s => s
            .SetProcessAdditionalArguments("--solution", Solution)
            .SetConfiguration(Configuration)
            .EnableNoBuild()
            .EnableNoRestore()));

    // Exactly what tests.yml's frontend job runs. `vue-tsc -b`, never `--noEmit`: the root
    // tsconfig.json is `"files": []`, so `--noEmit` type-checks nothing and passes (CLAUDE.md).
    // `npm ci` only when node_modules is missing, so the gate stays fast on a warm checkout.
    Target FrontEnd => _ => _
        .Executes(() =>
        {
            if (!Directory.Exists(FrontEndDirectory / "node_modules"))
            {
                npm("ci");
            }

            npm("exec -- vue-tsc -b");
            npm("exec -- vitest run");
        });

    AbsolutePath GeneratedCode => RootDirectory / "src" / "CritterStack" / "Internal" / "Generated";

    // critterstack runs on Static codegen, so a changed handler or endpoint means rewriting Internal/Generated. This
    // is that command, and the check below is what refuses an invalid chain: `codegen write` assembles every chain.
    Target Codegen => _ => _
        .Executes(() =>
        {
            writeGeneratedCode(Frameworks[0]);
            assertEveryFrameworkWritesTheSame();
        });

    // The target frameworks (net11.0 only since critterstack#77; critterstack#12 had both of the .NET 11 train's). The committed
    // code is written on the first; any other must write exactly the same files, since one Internal/Generated folder compiles
    // into every build.
    static readonly string[] Frameworks = ["net11.0"];

    // Static never looks at a chain again, so nothing at run time would notice code gone stale. It stops the gate before
    // the build, having already rewritten the code, so the fix is to commit what it wrote.
    Target CodegenCheck => _ => _
        .Before(Compile)
        .Executes(() =>
        {
            var committed = fingerprint(GeneratedCode);
            writeGeneratedCode(Frameworks[0]);
            Assert.True(fingerprint(GeneratedCode) == committed,
                "src/CritterStack/Internal/Generated was stale, and has been rewritten: commit it");
            assertEveryFrameworkWritesTheSame();
        });

    Target CommitGate => _ => _
        .DependsOn(CodegenCheck, Test, FrontEnd);

    void assertEveryFrameworkWritesTheSame()
    {
        var written = fingerprint(GeneratedCode);
        foreach (var framework in Frameworks.Skip(1))
        {
            writeGeneratedCode(framework);
            Assert.True(fingerprint(GeneratedCode) == written,
                $"codegen write on {framework} wrote different code than on {Frameworks[0]}: one folder cannot serve both builds");
        }
    }

    // Deleted first: stale code can stop the project compiling, and `codegen write` runs on that build. A temp data path
    // and a temp home folder because the command builds the real host, whose store and folder are otherwise this box's own.
    void writeGeneratedCode(string framework)
    {
        GeneratedCode.DeleteDirectory();

        var data = TemporaryDirectory / "codegen";
        data.CreateOrCleanDirectory();
        run("dotnet", $"run --project src/CritterStack --framework {framework} --no-launch-profile --configuration {Configuration} -- codegen write",
            RootDirectory, new Dictionary<string, string>
            {
                ["CritterStack__DataPath"] = data,
                ["CritterStack__Home"] = data / "home",
            });
    }

    static string fingerprint(AbsolutePath directory)
        => string.Join('\n', Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(x => $"{x} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x)))}"));

    void npm(string arguments)
        => ProcessTasks.StartProcess("npm", arguments, FrontEndDirectory).AssertZeroExitCode();
}
