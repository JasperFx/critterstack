using System.Text;

namespace Stoat.Coordination.Gates;

/// <summary>
/// A command line split the way a shell would split it: whitespace separates arguments, single
/// quotes keep everything literally, double quotes keep whitespace and honour a backslash before
/// <c>"</c> or <c>\</c>, and a backslash outside quotes escapes the next character. What a gate
/// step's declared <c>run:</c> is compared and executed through.
/// </summary>
/// <remarks>
/// Splitting on spaces alone cuts a quoted value in two and leaves its quotes on, and neither
/// fails where it happens: the command starts with arguments nothing matches. An unterminated
/// quote is therefore an error, never a best guess.
/// </remarks>
public static class ShellWords
{
    public static IReadOnlyList<string> Split(string? text, List<string> errors)
    {
        var arguments = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return arguments;

        var current = new StringBuilder();
        var inArgument = false;
        char? quote = null;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (quote == '\'')
            {
                if (c == '\'') quote = null;
                else current.Append(c);
                continue;
            }

            if (quote == '"')
            {
                if (c == '"') quote = null;
                else if (c == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\') current.Append(text[++i]);
                else current.Append(c);
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (inArgument) arguments.Add(current.ToString());
                current.Clear();
                inArgument = false;
                continue;
            }

            inArgument = true;
            if (c is '\'' or '"') quote = c;
            else if (c == '\\' && i + 1 < text.Length) current.Append(text[++i]);
            else current.Append(c);
        }

        if (quote is not null)
        {
            errors.Add($"--agent-args has an unterminated {quote} quote: {text}");
            return [];
        }

        if (inArgument) arguments.Add(current.ToString());
        return arguments;
    }
}
