using System.Reflection;
using System.Text.RegularExpressions;
using Bobcat.Ui.Repositories;
using JasperFx.CommandLine;
using Shouldly;
using CritterStack.Hosting;

namespace CritterStack.Tests;

/// <summary>
/// <c>critterstack help</c> and <c>--help</c> (the 1.0 docs audit): <c>--help</c> started the server, and <c>help</c> listed 27
/// host commands (<c>db-apply</c>, <c>resources</c> …) and none of the commands answered before the host. CliHelp answers them
/// with critterstack's own commands, and leaves <c>help host</c> and <c>help &lt;host command&gt;</c> to JasperFx.
/// </summary>
public class CliHelpTests
{
    private static (int Exit, string Output, string Log) run(params string[] args)
    {
        var output = new StringWriter();
        var log = new StringWriter();
        var exit = CliHelp.Run(args, output, log);
        return (exit, output.ToString(), log.ToString());
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("-?")]
    [InlineData("?")]
    [InlineData("help")]
    [InlineData("help plan")]
    [InlineData("help gate")]
    [InlineData("help gate exec")]
    [InlineData("help warnings push")]
    [InlineData("help model plan")]
    [InlineData("help setup")]
    [InlineData("help run")]
    [InlineData("gate")]
    [InlineData("warnings")]
    [InlineData("model")]
    [InlineData("plan --help")]
    [InlineData("voice -h")]
    [InlineData("setup --help")]
    [InlineData("db-compact --help")]
    [InlineData("import-event-model -h")]
    [InlineData("gate exec --help")]
    [InlineData("model plan --help")]
    [InlineData("run --help")]
    public void a_request_for_critterstacks_help_is_answered_before_any_host(string commandLine)
    {
        CliHelp.Matches(commandLine.Split(' ')).ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("run")]
    [InlineData("help host")]
    [InlineData("help db-apply")]
    [InlineData("help resources")]
    [InlineData("db-apply --help")]
    [InlineData("plan list")]
    [InlineData("gate exec -- dotnet test --help")]
    [InlineData("mcp call plan_status -h")]
    [InlineData("--urls http://localhost:6000")]
    public void anything_else_is_left_to_the_command_or_the_host(string commandLine)
    {
        CliHelp.Matches(commandLine.Length == 0 ? [] : commandLine.Split(' ')).ShouldBeFalse();
    }

    [Fact]
    public void help_lists_every_one_of_critterstacks_commands_and_says_where_the_hosts_are()
    {
        foreach (var asked in new[] { "help", "--help", "-h" })
        {
            var (exit, output, log) = run(asked);

            exit.ShouldBe(0);
            log.ShouldBeEmpty();
            foreach (var command in CliHelp.Commands) output.ShouldContain($"\n  {command.Name} ");
            output.ShouldContain("`critterstack help host` lists them");
        }
    }

    [Fact]
    public void help_lists_none_of_the_host_commands_as_its_own()
    {
        var (_, output, _) = run("help");

        foreach (var host in new[] { "db-apply", "db-patch", "db-dump", "resources", "projections", "clear-handled", "storage", "scaffold", "openapi" })
        {
            output.Split('\n').ShouldNotContain(line => line.TrimStart().StartsWith(host + " ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void help_for_a_command_prints_its_usage()
    {
        run("help", "plan").ShouldBe((0, PlanCommand.Usage + Environment.NewLine, ""));
        run("voice", "--help").Output.ShouldBe(VoiceCommand.Usage.TrimEnd() + Environment.NewLine);
        run("help", "gate", "exec").Output.ShouldBe(CritterStack.Coordination.Gates.GateExec.Usage + Environment.NewLine);
        run("help", "run").Output.ShouldBe(CliHelp.ServerUsage + Environment.NewLine);
    }

    [Fact]
    public void help_for_a_group_prints_each_verbs_usage()
    {
        var (exit, output, _) = run("help", "gate");

        exit.ShouldBe(0);
        output.ShouldBe(CritterStack.Coordination.Gates.GateExec.Usage + Environment.NewLine
                        + CritterStack.Coordination.Gates.GateRunCommand.Usage + Environment.NewLine);
    }

    [Fact]
    public void a_group_named_with_no_verb_is_a_usage_error()
    {
        var (exit, output, log) = run("gate");

        exit.ShouldBe(2);
        output.ShouldBeEmpty();
        log.ShouldStartWith("critterstack gate: name a verb");
        log.ShouldContain(CritterStack.Coordination.Gates.GateRunCommand.Usage);
    }

    [Fact]
    public void help_host_is_jasperfxs_list_and_nothing_else_is()
    {
        CliHelp.ListsHostCommands(["help", "host"]).ShouldBeTrue();
        CliHelp.ListsHostCommands(["help"]).ShouldBeFalse();
        CliHelp.ListsHostCommands(["host"]).ShouldBeFalse();
    }

    /// <summary>
    /// Every command <c>Program.cs</c> answers before the host is a static class with <c>Matches(string[])</c> and a <c>Usage</c>
    /// constant; each one's usage is in the list, so a new command cannot be left out of <c>help</c>.
    /// </summary>
    [Fact]
    public void every_command_answered_before_the_host_is_in_the_list()
    {
        var usages = typeof(CliHelp).Assembly.GetTypes()
            .Where(t => t.GetMethod("Matches", BindingFlags.Public | BindingFlags.Static, [typeof(string[])]) is not null)
            .Select(t => t.GetField("Usage", BindingFlags.Public | BindingFlags.Static))
            .OfType<FieldInfo>()
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        usages.Count.ShouldBeGreaterThanOrEqualTo(9);
        usages.Where(u => CliHelp.Commands.All(c => c.Usage != u)).ShouldBeEmpty();
    }

    private static string cliPage()
        => File.ReadAllText(Path.Combine(GitRemotes.FindRoot(AppContext.BaseDirectory)!, "docs", "reference", "cli.md"));

    // The page's section for one command: from its heading to the next heading.
    private static string sectionOf(string page, CliHelp.CliCommand command)
    {
        var heading = command.Name == "run" ? "### `critterstack` " : $"### `critterstack {command.Name}` ";
        var start = page.IndexOf(heading, StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0, $"docs/reference/cli.md has no section for {command.Name}");
        var end = page.IndexOf("\n#", start + heading.Length, StringComparison.Ordinal);
        return end < 0 ? page[start..] : page[start..end];
    }

    /// <summary>docs/reference/cli.md has a section per command, with a static command's usage as the command prints it.</summary>
    [Fact]
    public void the_cli_reference_has_every_command_and_its_usage_as_printed()
    {
        var page = cliPage();
        foreach (var command in CliHelp.Commands.Where(c => c.Usage is not null))
        {
            sectionOf(page, command).ShouldContain(command.Usage!.TrimEnd(), Case.Sensitive, $"the usage of {command.Name}");
        }
    }

    /// <summary>A JasperFx command's flags (its own, not the host's) are each named in its section.</summary>
    [Fact]
    public void the_cli_reference_names_every_flag_of_a_jasperfx_command()
    {
        var page = cliPage();
        var missing = new List<string>();
        foreach (var command in CliHelp.Commands.Where(c => c.Command is not null && c.Name != "model plan"))
        {
            var section = sectionOf(page, command);
            // The input's own flag properties (critterstack's, not NetCoreInput's host options); JasperFx's handlers may be
            // source generated, with no MemberInfo, so they are matched by member name.
            var input = command.Command!.BaseType!.GetGenericArguments().Single();
            var own = input.GetProperties()
                .Where(p => p.DeclaringType!.Assembly == typeof(CliHelp).Assembly && p.Name.EndsWith("Flag", StringComparison.Ordinal))
                .Select(p => p.Name)
                .ToHashSet();
            own.ShouldNotBeEmpty();
            var flags = ((IJasperFxCommand)Activator.CreateInstance(command.Command!)!).Usages.Flags
                .Where(f => own.Contains(f.MemberName))
                .Select(f => Regex.Match(f.ToUsageDescription(), "--[a-z-]+").Value)
                .ToList();
            flags.Count.ShouldBe(own.Count, $"the flags JasperFx reads for {command.Name}");
            missing.AddRange(flags.Where(f => !section.Contains(f, StringComparison.Ordinal)).Select(f => $"{command.Name} {f}"));
        }

        // model import names the import's flags by reference; every one of the model command's own is in one of its two sections.
        missing.Where(m => !m.StartsWith("model import ", StringComparison.Ordinal)
                           || !sectionOf(page, CliHelp.Commands.Single(c => c.Name == "model plan")).Contains(m["model import ".Length..])
                              && !sectionOf(page, CliHelp.Commands.Single(c => c.Name == "import-event-model")).Contains(m["model import ".Length..]))
            .ShouldBeEmpty();
    }
}
