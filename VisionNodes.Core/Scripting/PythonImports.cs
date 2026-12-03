using System.Text.RegularExpressions;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// What a Python node's code imports - read from the text, without running it - and the pip package each module
/// comes from. Lets the app say "scikit-image is not installed" BEFORE the code runs into "No module named 'skimage'".
/// </summary>
/// <remarks>
/// A plain reading of the lines, not a Python parser: it finds "import x", "import x.y as z, w" and "from x.y import z"
/// anywhere (also inside a function), and only the top-level name of each (skimage, not skimage.filters). Asking
/// Python for a top-level name only looks for it; asking for skimage.filters would import skimage, running its code.
/// What it cannot see: imports made at run time (importlib.import_module("x"), __import__) - for those the error after
/// a run still explains what is missing (PythonInterpreter.ExplainMissingModule).
/// </remarks>
public static partial class PythonImports
{
    /// <summary>Import names whose pip package is called differently ("import skimage" needs "pip install scikit-image").</summary>
    private static readonly Dictionary<string, string> PackageOfModule = new(StringComparer.Ordinal)
    {
        ["skimage"] = "scikit-image", ["sklearn"] = "scikit-learn", ["PIL"] = "pillow", ["cv2"] = "opencv-python",
        ["yaml"] = "pyyaml", ["bs4"] = "beautifulsoup4", ["dateutil"] = "python-dateutil", ["attr"] = "attrs",
        ["dotenv"] = "python-dotenv", ["serial"] = "pyserial", ["docx"] = "python-docx"
    };

    // Python's own words when an import fails: "No module named 'skimage'" / "No module named 'skimage.filters'".
    [GeneratedRegex(@"No module named '(?<module>[A-Za-z0-9_.]+)'")]
    private static partial Regex MissingModuleError();

    // "import a.b as c, d" - group "names" is the list after "import".
    [GeneratedRegex(@"^\s*import\s+(?<names>.+)$")]
    private static partial Regex ImportStatement();

    // "from a.b import c" - an absolute module only: "from . import x" / "from .m import x" is the code's own package.
    [GeneratedRegex(@"^\s*from\s+(?<module>[A-Za-z_][A-Za-z0-9_.]*)\s+import\b")]
    private static partial Regex FromStatement();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    /// <summary>The pip package of a module: the known exceptions, otherwise the module's own name.</summary>
    public static string PackageOf(string module) => PackageOfModule.GetValueOrDefault(module, module);

    /// <summary>A name Python can be asked about: a plain ASCII identifier (also what is passed to the interpreter).</summary>
    public static bool IsModuleName(string name) => Identifier().IsMatch(name);

    /// <summary>
    /// The top-level module an error complains about ("No module named 'dateutil'" -> dateutil), or null. Also catches
    /// what reading the code cannot: a module that a package the code uses needs (pandas -> dateutil), or one imported
    /// at run time.
    /// </summary>
    public static string? MissingModuleIn(string? error)
    {
        Match match = MissingModuleError().Match(error ?? "");
        return match.Success ? TopLevel(match.Groups["module"].Value) : null;
    }

    // How an import failure starts in the worker's error ("ImportError: ...", "ModuleNotFoundError: ...").
    [GeneratedRegex(@"^\s*(ImportError|ModuleNotFoundError)\b")]
    private static partial Regex ImportErrorStart();

    /// <summary>
    /// The error of a failed import - after which the worker's Python must not be used again: Python removes the
    /// failed module itself from sys.modules, but not the parts of it that were already loaded (pandas._libs...), and
    /// the next import of it in the SAME process fails with nonsense like "partially initialized module 'pandas' has
    /// no attribute '_pandas_datetime_CAPI' (most likely due to a circular import)" - even after the missing package
    /// was installed. Also that nonsense itself counts.
    /// </summary>
    public static bool IsImportFailure(string? error) =>
        error is not null && (ImportErrorStart().IsMatch(error) || IsHalfImported(error));

    /// <summary>
    /// After this error the worker's Python must not be reused: a failed import (<see cref="IsImportFailure"/>), or the
    /// guard refusing something - which, during an import, also leaves the package half-imported (pandas, when the
    /// registry was refused to python-dateutil).
    /// </summary>
    public static bool SpoilsTheWorker(string? error) =>
        IsImportFailure(error) || error?.TrimStart().StartsWith("SecurityBlocked", StringComparison.Ordinal) == true;

    /// <summary>"partially initialized module": the symptom of a module half-imported earlier in the same process.</summary>
    public static bool IsHalfImported(string? error) =>
        error?.Contains("partially initialized module", StringComparison.Ordinal) == true;

    /// <summary>The top-level modules the code imports, each once, in the order of their first import.</summary>
    public static IReadOnlyList<string> Modules(string? code)
    {
        var modules = new List<string>();
        string? openString = null; // the quotes of a triple-quoted string that is still open (a docstring)
        foreach (string rawLine in (code ?? "").ReplaceLineEndings("\n").Split('\n'))
        {
            bool insideString = openString is not null;
            openString = StringStateAfter(rawLine, openString);
            if (insideString)
            {
                continue; // a line of a docstring: "import x" there is text, not code
            }
            // "import a; import b" - rare, but legal. A ';' or '#' inside a string literal on the same line would
            // cut it wrong; an import line hardly ever has one.
            string line = rawLine.Split('#')[0];
            foreach (string statement in line.Split(';'))
            {
                foreach (string module in ModulesOf(statement))
                {
                    if (IsModuleName(module) && !modules.Contains(module, StringComparer.Ordinal))
                    {
                        modules.Add(module);
                    }
                }
            }
        }
        return modules;
    }

    private static IEnumerable<string> ModulesOf(string statement)
    {
        Match from = FromStatement().Match(statement);
        if (from.Success)
        {
            yield return TopLevel(from.Groups["module"].Value);
            yield break;
        }
        Match import = ImportStatement().Match(statement);
        if (!import.Success)
        {
            yield break;
        }
        // "a.b as c, d" -> a, d. A parenthesised list is not allowed after a plain "import", so commas are enough.
        foreach (string part in import.Groups["names"].Value.Split(','))
        {
            string name = part.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            yield return TopLevel(name);
        }
    }

    private static string TopLevel(string dotted) => dotted.Split('.')[0];

    /// <summary>
    /// Which triple-quoted string is open after this line: an odd number of the open quotes closes it, an odd
    /// number of new ones opens one. Enough for docstrings, the usual multi-line strings in a node's code.
    /// </summary>
    private static string? StringStateAfter(string line, string? open)
    {
        int index = 0;
        while (index < line.Length)
        {
            if (open is null)
            {
                int single = line.IndexOf("'''", index, StringComparison.Ordinal);
                int doubled = line.IndexOf("\"\"\"", index, StringComparison.Ordinal);
                int hash = line.IndexOf('#', index);
                int start = (single, doubled) switch
                {
                    (< 0, < 0) => -1,
                    (< 0, _) => doubled,
                    (_, < 0) => single,
                    _ => Math.Min(single, doubled)
                };
                if (start < 0 || (hash >= 0 && hash < start))
                {
                    return null; // no string opens on this line (or only in a comment)
                }
                open = line.Substring(start, 3);
                index = start + 3;
            }
            else
            {
                int end = line.IndexOf(open, index, StringComparison.Ordinal);
                if (end < 0)
                {
                    return open; // still open at the end of the line
                }
                open = null;
                index = end + 3;
            }
        }
        return open;
    }
}
