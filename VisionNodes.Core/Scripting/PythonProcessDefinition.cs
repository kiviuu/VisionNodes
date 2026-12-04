using System.Text.RegularExpressions;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// The line "def process(image, mask):" of a Python node's code: which parameters it has, and the same code with
/// other parameters - so that the ports edited in the panel can follow into the code.
/// </summary>
/// <remarks>
/// <para>
/// Only ONE plain form is understood: "def process(" at the start of a line (top level, not indented), then nothing but
/// names separated by commas, "):" and at most a comment. Anything else - defaults (x=1), types (x: int), *args,
/// a parameter list over several lines, two such lines - is left alone (null), and the user changes it by hand.
/// </para>
/// <para>
/// Why so narrow: the rewritten code inherits the old code's approval (PythonNode.ChangePorts). A def line can run
/// code - a default value is an expression (x=__import__("os")...) evaluated when the function is defined. Because both
/// the old and the new line may hold only names, the one thing the app ever changes is a list of identifiers that the
/// signature parser already checked: nothing that runs.
/// </para>
/// </remarks>
public static partial class PythonProcessDefinition
{
    // "def process(a, b):  # comment" - group "parameters" is the inside of the brackets (may be empty).
    [GeneratedRegex(@"^def[ \t]+process[ \t]*\((?<parameters>[^()]*)\)[ \t]*:[ \t]*(?:#.*)?$")]
    private static partial Regex PlainDefinition();

    // Any top-level definition of process(), plain or not: two of them make the code ambiguous.
    [GeneratedRegex(@"^def[ \t]+process\b")]
    private static partial Regex AnyDefinition();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    /// <summary>The parameters of the code's plain "def process(...):" line, or null when there is no such one line.</summary>
    public static IReadOnlyList<string>? ParametersOf(string? code) =>
        Find(code ?? "") is { } found ? found.Parameters : null;

    /// <summary>
    /// The code with process()'s parameters replaced by <paramref name="names"/> (the rest of the line - a comment -
    /// and every other line kept as they are), or null when the code has no plain def line (see the remarks).
    /// Returns the code unchanged when the parameters already are these names.
    /// </summary>
    public static string? WithParameters(string? code, IReadOnlyList<string> names)
    {
        if (names.Any(name => !Identifier().IsMatch(name)) || Find(code ?? "") is not { } found)
        {
            return null;
        }
        if (found.Parameters.SequenceEqual(names, StringComparer.Ordinal))
        {
            return code;
        }
        string line = found.Line;
        int open = line.IndexOf('(');
        int close = line.IndexOf(')', open);
        string rewritten = line[..(open + 1)] + string.Join(", ", names) + line[close..];
        return code![..found.Start] + rewritten + code[(found.Start + line.Length)..];
    }

    private sealed record Definition(int Start, string Line, IReadOnlyList<string> Parameters);

    /// <summary>The one top-level def process line, if it is plain; null otherwise.</summary>
    private static Definition? Find(string code)
    {
        Definition? found = null;
        int start = 0;
        while (start <= code.Length)
        {
            int end = code.IndexOf('\n', start);
            int next = end < 0 ? code.Length + 1 : end + 1;
            // The line without its "\r" (Windows line ends): matched without it, rewritten with it kept after.
            string line = code[start..(end < 0 ? code.Length : end)].TrimEnd('\r');
            if (AnyDefinition().IsMatch(line))
            {
                if (found is not null || ParametersIn(line) is not { } parameters)
                {
                    return null; // a second definition, or one that is not plain: leave the code to the user
                }
                found = new Definition(start, line, parameters);
            }
            start = next;
        }
        return found;
    }

    private static IReadOnlyList<string>? ParametersIn(string line)
    {
        Match match = PlainDefinition().Match(line);
        if (!match.Success)
        {
            return null;
        }
        string inside = match.Groups["parameters"].Value.Trim();
        if (inside.Length == 0)
        {
            return [];
        }
        // "a, b," - a trailing comma is legal Python; an empty name in the middle ("a,,b") is not.
        List<string> names = inside.TrimEnd(',').Split(',').Select(part => part.Trim()).ToList();
        return names.All(name => Identifier().IsMatch(name)) && names.Distinct(StringComparer.Ordinal).Count() == names.Count
            ? names
            : null;
    }
}
