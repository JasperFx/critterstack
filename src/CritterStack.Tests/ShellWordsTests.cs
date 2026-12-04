using Shouldly;
using CritterStack.Coordination.Gates;

namespace CritterStack.Tests;

/// <summary>A command line is split the way a shell splits it.</summary>
public class ShellWordsTests
{
    private static IReadOnlyList<string> split(string text)
    {
        var errors = new List<string>();
        var result = ShellWords.Split(text, errors);
        errors.ShouldBeEmpty();
        return result;
    }

    [Fact]
    public void a_double_quoted_value_arrives_without_its_quotes()
    {
        split("""--permission-mode acceptEdits --allowedTools "Bash(dotnet:*),Bash(git:*)" """)
            .ShouldBe(["--permission-mode", "acceptEdits", "--allowedTools", "Bash(dotnet:*),Bash(git:*)"]);
    }

    [Fact]
    public void a_quoted_value_with_a_space_stays_one_argument()
    {
        split("--allowedTools 'Bash(git commit:*)' --model  opus")
            .ShouldBe(["--allowedTools", "Bash(git commit:*)", "--model", "opus"]);
    }

    [Fact]
    public void escapes_work_inside_double_quotes_and_outside_them()
    {
        split("""a\ b "say \"hi\"" 'it''s' """).ShouldBe(["a b", "say \"hi\"", "its"]);
    }

    [Fact]
    public void an_empty_quoted_argument_is_still_an_argument()
    {
        split("--flag \"\"").ShouldBe(["--flag", ""]);
    }

    [Fact]
    public void an_unterminated_quote_is_refused_rather_than_guessed()
    {
        var errors = new List<string>();
        ShellWords.Split("--allowedTools \"Bash(git:*)", errors).ShouldBeEmpty();
        errors.ShouldHaveSingleItem().ShouldContain("unterminated");
    }
}
