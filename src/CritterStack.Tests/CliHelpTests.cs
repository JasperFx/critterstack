using System.Reflection;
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
}
