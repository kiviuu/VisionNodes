using System.Globalization;
using System.Text;

namespace VisionNodes.Core.Export.Python;

/// <summary>Turning C# values and names into Python source text.</summary>
internal static class PythonCode
{
    /// <summary>A Python float literal that reads back to EXACTLY the same double ("R" = round-trip).</summary>
    public static string Float(double value)
    {
        if (double.IsNaN(value))
        {
            return "float(\"nan\")";
        }
        if (double.IsInfinity(value))
        {
            return value > 0 ? "float(\"inf\")" : "-float(\"inf\")";
        }
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        // "2" would be an int in Python: some OpenCV functions care, and it reads as a whole number. "2.0" is clear.
        return text.Contains('.') || text.Contains('E') ? text.Replace("E", "e") : text + ".0";
    }

    public static string Int(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Bool(bool value) => value ? "True" : "False";

    /// <summary>A Python string literal (double quotes, escaped) - safe for any text, also Windows paths.</summary>
    public static string String(string? value)
    {
        if (value is null)
        {
            return "None";
        }
        var text = new StringBuilder("\"");
        foreach (char c in value)
        {
            text.Append(c switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when c < ' ' => $"\\x{(int)c:x2}",
                _ => c.ToString()
            });
        }
        return text.Append('"').ToString();
    }

    /// <summary>"Gaussian blur" -> "gaussian_blur", "1 (B / H / L)" -> "_1_b_h_l": lowercase ASCII letters, digits, "_".</summary>
    public static string Identifier(string text)
    {
        var name = new StringBuilder();
        foreach (char c in text.Normalize(NormalizationForm.FormD)) // "e" + accent -> plain "e"
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                name.Append(c);
            }
            else if (c is >= 'A' and <= 'Z')
            {
                name.Append(char.ToLowerInvariant(c));
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
                     && name.Length > 0 && name[^1] != '_')
            {
                name.Append('_');
            }
        }
        string result = name.ToString().Trim('_');
        if (result.Length == 0)
        {
            return "value";
        }
        return char.IsDigit(result[0]) ? "_" + result : result;
    }

    /// <summary>
    /// Text inside a # comment or a docstring: one line, no characters that would end it. Every control character
    /// becomes a space - not only line breaks: a NUL byte anywhere makes Python refuse the whole file ("source code
    /// cannot contain null bytes"). Names come from the project file, which may hold anything.
    /// </summary>
    public static string CommentText(string text) =>
        new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Replace("\"\"\"", "'''");
}

/// <summary>
/// Hands out Python names that are unique in one scope (a function or the module) and never clash with
/// keywords, built-ins or the names the script itself uses.
/// </summary>
internal sealed class PythonNames
{
    // Keywords, built-ins a reader would not want shadowed, and the module's own names.
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del",
        "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda",
        "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield", "match", "case", "type",
        "abs", "all", "any", "bin", "bool", "bytes", "chr", "dict", "dir", "divmod", "enumerate", "eval", "exec",
        "filter", "float", "format", "hash", "hex", "id", "input", "int", "iter", "len", "list", "map", "max", "min",
        "next", "object", "oct", "open", "ord", "pow", "print", "range", "repr", "reversed", "round", "set", "slice",
        "sorted", "str", "sum", "tuple", "vars", "zip",
        "cv2", "np", "math", "argparse", "csv", "sys", "Path", "Table", "pipeline", "main", "results", "args"
    };

    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    /// <summary>A free name based on <paramref name="wanted"/>: "blur", then "blur_2", "blur_3"...</summary>
    public string Take(string wanted)
    {
        string name = PythonCode.Identifier(wanted);
        if (Reserved.Contains(name))
        {
            name += "_";
        }
        string candidate = name;
        for (int n = 2; !_used.Add(candidate); n++)
        {
            candidate = $"{name}_{n}";
        }
        return candidate;
    }

    /// <summary>Marks a name as taken (e.g. a function name, so that no variable shadows it).</summary>
    public void Reserve(string name) => _used.Add(name);
}

/// <summary>Lines of Python with indentation, plus the line ranges that belong to each node.</summary>
internal sealed class CodeWriter
{
    private readonly List<string> _lines = new();

    public int Indent { get; set; }

    public int Count => _lines.Count;

    public IReadOnlyList<string> Lines => _lines;

    public void Line(string text = "") => _lines.Add(text.Length == 0 ? "" : new string(' ', 4 * Indent) + text);

    public void AddLines(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            Line(line);
        }
    }

    /// <summary>Lines that already carry their own indentation (a helper's source), indented one level further.</summary>
    public void Block(string text)
    {
        foreach (string line in text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
        {
            Line(line);
        }
    }

    /// <summary>A docstring: the first line right after the quotes, the rest below (PEP 257).</summary>
    /// <remarks>
    /// Backslashes are doubled: a docstring is an ordinary (not raw) string, so a group called "C:\new" or "a\N" would
    /// otherwise be an escape - "\N" without braces, or "\x" without two hex digits, is a SyntaxError of the whole
    /// script, and a backslash right before the closing quotes would keep the string open.
    /// </remarks>
    public void Docstring(IReadOnlyList<string> lines)
    {
        static string Escaped(string line) => line.Replace("\\", "\\\\", StringComparison.Ordinal);
        if (lines.Count == 1)
        {
            Line($"\"\"\"{Escaped(lines[0])}\"\"\"");
            return;
        }
        Line($"\"\"\"{Escaped(lines[0])}");
        foreach (string line in lines.Skip(1))
        {
            Line(Escaped(line));
        }
        Line("\"\"\"");
    }
}
