using System.Text;

namespace Stoat.Coordination.Runner;

/// <summary>
/// <c>--agent-args</c> split the way a shell would split it (stoat#89): whitespace separates
/// arguments, single quotes keep everything literally, double quotes keep whitespace and honour
/// a backslash before <c>"</c> or <c>\</c>, and a backslash outside quotes escapes the next
/// character.
/// </summary>
/// <remarks>
/// It used to be <c>Split(' ')</c>, so <c>--allowedTools "Bash(dotnet:*),Bash(git:*)"</c> reached
/// the agent WITH its quotes, and any value holding a space was cut in two. Neither fails: the
/// agent starts, reads a tool list nothing matches, and every unattended attempt stalls on its
/// first prompt — the failure #28 refuses up front, reached through the tokenizer instead.
/// An unterminated quote is therefore an error, never a best guess.
/// </remarks>
public static class AgentArguments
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
