using System.Reflection;
using JasperFx.CommandLine;
using JasperFx.CommandLine.Parsing;
using JasperFx.Core.Reflection;
using Shouldly;
using CritterStack.Hosting.Setup;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#80: every JasperFx command critterstack defines has short flags that are unique within the command and
/// do not shadow the host's (<see cref="NetCoreInput"/>, for an input that is one).
/// </summary>
/// <remarks>
/// JasperFx.CommandLine gives every flag a short form, the lower-cased first letter of its name, unless
/// <c>[FlagAlias(long, true)]</c> makes it long-only. Two flags with one short form are not an error anywhere: the short
/// form just stops meaning either (see <see cref="RunPlanFlagAliasTests"/>). <c>setup</c> gave <c>-u</c> to both
/// <c>--uninstall</c> and <c>--url</c>, and <c>db-compact</c>'s <c>--adopt-rebuilt</c> took <c>-a</c>, which the host's
/// <c>--applicationName</c> already has. Both are long-only now. The host's own clash (<c>-v</c> is both
/// <c>--env-variable</c> and <c>--verbose</c>) is JasperFx's (JasperFx/jasperfx#1398), and this test does not count a clash
/// between two of the host's own flags.
/// </remarks>
public class CliShortFlagTests
{
    // CliHelp answers these before any command parses them (CliHelp.HelpFlags).
    private static readonly string[] Reserved = ["-h", "-?"];

    public static TheoryData<string> CommandInputs()
    {
        var data = new TheoryData<string>();
        foreach (var input in inputTypes()) data.Add(input.FullName!);
        return data;
    }

    [Fact]
    public void the_commands_are_found()
    {
        // Not vacuous: the four JasperFx commands critterstack defines today.
        inputTypes().Select(t => t.Name).ShouldBe(
            ["DbCompactInput", "ImportEventModelInput", "ModelInput", "SetupInput"], ignoreOrder: true);
    }

    [Theory]
    [MemberData(nameof(CommandInputs))]
    public void a_commands_short_flags_are_unique_and_never_shadow_the_hosts(string inputTypeName)
    {
        var input = inputTypes().Single(t => t.FullName == inputTypeName);
        Clashes(input).ShouldBeEmpty();
    }

    [Fact]
    public void a_clash_is_found()
    {
        Clashes(typeof(ClashingInput)).ShouldBe([
            "-u is both --uninstall and --url",
            "-a is --again, and the host's --applicationname",
            "-h is --hurry, which help answers first"
        ], ignoreOrder: true);
    }

    /// <summary>Each clash among <paramref name="input"/>'s short flags, said in words.</summary>
    public static IReadOnlyList<string> Clashes(Type input)
    {
        var host = typeof(NetCoreInput).IsAssignableFrom(input) ? shortForms(typeof(NetCoreInput)) : [];
        var own = flagMembers(input)
            .Where(m => m.DeclaringType != typeof(NetCoreInput))
            .Select(InputParser.ToFlagAliases)
            .Where(a => !a.LongFormOnly)
            .ToList();

        var clashes = new List<string>();
        foreach (var group in own.GroupBy(a => a.ShortForm).Where(g => g.Count() > 1))
        {
            clashes.Add($"{group.Key} is both {string.Join(" and ", group.Select(a => a.LongForm).Order())}");
        }

        foreach (var alias in own)
        {
            if (host.FirstOrDefault(h => h.ShortForm == alias.ShortForm) is { } hosts)
                clashes.Add($"{alias.ShortForm} is {alias.LongForm}, and the host's {hosts.LongForm}");
            if (Reserved.Contains(alias.ShortForm))
                clashes.Add($"{alias.ShortForm} is {alias.LongForm}, which help answers first");
        }

        return clashes;
    }

    private static List<FlagAliases> shortForms(Type input)
        => flagMembers(input).Select(InputParser.ToFlagAliases).Where(a => !a.LongFormOnly).ToList();

    // The members JasperFx.CommandLine reads as flags (InputParser.GetHandlers): writable public properties and public
    // instance fields, named *Flag or carrying [FlagAlias], unless [IgnoreOnCommandLine].
    private static IEnumerable<MemberInfo> flagMembers(Type input)
        => input.GetProperties().Where(p => p.CanWrite).Cast<MemberInfo>()
            .Concat(input.GetFields(BindingFlags.Public | BindingFlags.Instance))
            .Where(m => !m.HasAttribute<IgnoreOnCommandLineAttribute>())
            .Where(m => m.Name.EndsWith("Flag", StringComparison.Ordinal) || m.HasAttribute<FlagAliasAttribute>());

    // Every TInput of a JasperFxCommand<TInput> or JasperFxAsyncCommand<TInput> in critterstack's assembly.
    private static IEnumerable<Type> inputTypes()
        => typeof(SetupCommand).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Select(commandInputOf)
            .OfType<Type>()
            .Distinct();

    private static Type? commandInputOf(Type type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && (t.GetGenericTypeDefinition() == typeof(JasperFxAsyncCommand<>)
                                    || t.GetGenericTypeDefinition() == typeof(JasperFxCommand<>)))
                return t.GetGenericArguments()[0];
        }

        return null;
    }

    public class ClashingInput : NetCoreInput
    {
        public bool UninstallFlag { get; set; }
        public string? UrlFlag { get; set; }
        public bool AgainFlag { get; set; }
        public bool HurryFlag { get; set; }
        [FlagAlias("quiet", true)] public bool QuietFlag { get; set; }
    }
}
