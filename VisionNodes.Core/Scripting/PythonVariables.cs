using System.Globalization;
using System.Text.RegularExpressions;

namespace VisionNodes.Core.Scripting;

/// <summary>The kind of value a code variable holds - and so its editor in the parameter panel.</summary>
public enum PythonVariableType
{
    /// <summary><c>float</c>: a slider when a range is given, else a number box.</summary>
    Float,

    /// <summary><c>int</c>: whole numbers.</summary>
    Int,

    /// <summary><c>bool</c>: a check box.</summary>
    Bool,

    /// <summary><c>str</c>: a text box, or a drop-down when the comment lists the choices.</summary>
    Str
}

/// <summary>
/// A variable of a Python node's code that is shown in the parameter panel (like a public field in Unity's
/// inspector): a module-level assignment WITH a type annotation, e.g. <c>sigma: float = 2.0  # 0..10</c>.
/// </summary>
/// <param name="Default">The value written in the code: double, long, bool or string, as <see cref="Type"/> says.</param>
/// <param name="Min">Numbers: the lower end of the slider (from "# min..max"); NaN without a range.</param>
/// <param name="Max">Numbers: the upper end of the slider; NaN without a range.</param>
/// <param name="Choices">Str: the values of the drop-down (from "# a | b | c"); empty for free text.</param>
/// <param name="Description">The rest of the comment: shown as the variable's tooltip.</param>
/// <param name="Line">1-based line of the declaration in the code.</param>
public sealed record PythonVariable(string Name, PythonVariableType Type, object Default, double Min, double Max,
    IReadOnlyList<string> Choices, string? Description, int Line)
{
    public bool HasRange => double.IsFinite(Min) && double.IsFinite(Max);

    // Records compare lists by reference: two parses of the same code must be equal (the panel rebuilds its
    // editors only when the declarations really changed - not on every slider tick).
    public bool Equals(PythonVariable? other) =>
        other is not null && Name == other.Name && Type == other.Type && Equals(Default, other.Default) &&
        Min.Equals(other.Min) && Max.Equals(other.Max) && Choices.SequenceEqual(other.Choices) &&
        Description == other.Description && Line == other.Line;

    public override int GetHashCode() => HashCode.Combine(Name, Type, Default, Line);

    /// <summary>
    /// A value for this variable as the node may use it: the right type, inside the range, one of the choices - or
    /// null when it cannot be (a stored value of a variable whose type or choices changed since).
    /// </summary>
    public object? Accept(object? value)
    {
        object? typed = (Type, value) switch
        {
            (PythonVariableType.Float, double or long or int) => Convert.ToDouble(value, CultureInfo.InvariantCulture),
            (PythonVariableType.Int, long or int) => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            (PythonVariableType.Int, double d) when d == Math.Floor(d) && Math.Abs(d) < 1e15 => (long)d,
            (PythonVariableType.Bool, bool b) => b,
            (PythonVariableType.Str, string s) when Choices.Count == 0 || Choices.Contains(s) => s,
            _ => null
        };
        return typed switch
        {
            double d when !double.IsFinite(d) => null,
            double d when HasRange => Math.Clamp(d, Min, Max),
            long l when HasRange => (long)Math.Clamp(l, Math.Ceiling(Min), Math.Floor(Max)),
            _ => typed
        };
    }
}

/// <summary>
/// Finds the variables of a Python node's code that the parameter panel shows - by reading the text, never by running
/// it: the sliders appear also for code that is not approved yet, and nothing runs to find them.
/// </summary>
/// <remarks>
/// <para>
/// The rules, in Python's own terms: a variable at module level (no indentation) with a type annotation of float, int,
/// bool or str and a plain value - a number, True / False, a quoted string. A name starting with "_" is private (as in
/// Python's convention) and stays hidden. The comment after it may give a range ("# 0..10") or, for str, the choices
/// ("# otsu | li | yen"); anything else in it is the description.
/// </para>
/// <para>
/// The code itself stays plain Python: without the app the variables simply have the values written in it. The app
/// sets the module's variables to the panel's values before every call of process().
/// </para>
/// </remarks>
public static partial class PythonVariables
{
    /// <summary>More than this is not a panel any more: the rest is ignored.</summary>
    public const int MaxVariables = 24;

    public static IReadOnlyList<PythonVariable> Parse(string? code)
    {
        var variables = new List<PythonVariable>();
        string[] lines = (code ?? "").ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length && variables.Count < MaxVariables; i++)
        {
            Match match = Declaration().Match(lines[i]);
            if (!match.Success || variables.Any(v => v.Name == match.Groups["name"].Value))
            {
                continue; // not a declaration, or the same name again (Python: the later one wins at run time anyway)
            }
            if (Parse(match, i + 1) is { } variable)
            {
                variables.Add(variable);
            }
        }
        return variables;
    }

    private static PythonVariable? Parse(Match match, int line)
    {
        string name = match.Groups["name"].Value;
        string literal = match.Groups["value"].Value;
        string comment = match.Groups["comment"].Success ? match.Groups["comment"].Value.Trim() : "";
        PythonVariableType type = match.Groups["type"].Value switch
        {
            "float" => PythonVariableType.Float,
            "int" => PythonVariableType.Int,
            "bool" => PythonVariableType.Bool,
            _ => PythonVariableType.Str
        };
        object? value = type switch
        {
            PythonVariableType.Float => double.TryParse(literal.Replace("_", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null,
            PythonVariableType.Int => long.TryParse(literal.Replace("_", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l) ? l : null,
            PythonVariableType.Bool => literal switch { "True" => true, "False" => false, _ => null },
            _ => literal.Length >= 2 && literal[0] is '"' or '\'' && literal[^1] == literal[0] ? literal[1..^1] : null
        };
        if (value is null)
        {
            return null; // not a plain value (an expression, a call...): the code keeps it, the panel does not show it
        }

        double min = double.NaN, max = double.NaN;
        IReadOnlyList<string> choices = [];
        string? description = comment.Length > 0 ? comment : null;
        if (type is PythonVariableType.Float or PythonVariableType.Int && Range().Match(comment) is { Success: true } range)
        {
            double low = double.Parse(range.Groups["min"].Value, CultureInfo.InvariantCulture);
            double high = double.Parse(range.Groups["max"].Value, CultureInfo.InvariantCulture);
            if (low < high)
            {
                (min, max) = (low, high);
            }
            string rest = comment[range.Length..].Trim();
            description = rest.Length > 0 ? rest : null;
        }
        else if (type == PythonVariableType.Str && comment.Contains('|'))
        {
            choices = comment.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            description = null;
            if (!choices.Contains((string)value))
            {
                choices = [(string)value, .. choices]; // the code's own value is always one of them
            }
        }
        var variable = new PythonVariable(name, type, value, min, max, choices, description, line);
        return variable with { Default = variable.Accept(value)! }; // a default outside its range starts at the edge
    }

    // Module level (no indentation), a public name, a type, "=", one plain value, maybe a comment. A string value may
    // contain "#" - so it is matched as a whole before the comment.
    [GeneratedRegex("""^(?<name>[A-Za-z][A-Za-z0-9_]*)\s*:\s*(?<type>float|int|bool|str)\s*=\s*(?<value>"[^"]*"|'[^']*'|[^\s#]+)\s*(?:#(?<comment>.*))?$""")]
    private static partial Regex Declaration();

    // "0..10", "-1.5 .. 2", "1e-3..1" at the start of the comment.
    [GeneratedRegex("""^(?<min>[-+]?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)\s*\.\.\s*(?<max>[-+]?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)""")]
    private static partial Regex Range();
}
