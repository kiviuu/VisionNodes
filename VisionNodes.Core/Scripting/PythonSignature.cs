using System.Text.RegularExpressions;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// The ports of a Python node, written as one line: "image: Image, mask: Mask -> result: Image, count: Number".
/// Left of the arrow the inputs (= the parameters of process()), right of it the outputs (= what it returns).
/// </summary>
/// <remarks>
/// Types: Image (colour or grey), Gray, Mask, Labels, Number - case does not matter; a name without a type is an
/// Image. Names are Python identifiers, so they can be used as process()'s parameters as they are. An input ending
/// with "?" is optional ("mask: Mask?"): it may stay unconnected, and the code gets None there.
/// </remarks>
public sealed partial record PythonSignature(IReadOnlyList<PythonPort> Inputs, IReadOnlyList<PythonPort> Outputs)
{
    /// <summary>More ports than this are a mistake, not a pipeline step.</summary>
    public const int MaxPorts = 8;

    private static readonly HashSet<string> Keywords =
    [
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif",
        "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or",
        "pass", "raise", "return", "try", "while", "with", "yield"
    ];

    /// <summary>A name a port can have: a Python identifier that is not a keyword (it becomes process()'s parameter).</summary>
    public static bool IsPortName(string name) => Identifier().IsMatch(name) && !Keywords.Contains(name);

    /// <summary>Reads a signature.</summary>
    /// <exception cref="FormatException">What is wrong, in words for the user.</exception>
    public static PythonSignature Parse(string? text)
    {
        string[] sides = (text ?? "").Split("->");
        if (sides.Length != 2)
        {
            throw new FormatException("The signature needs exactly one \"->\": inputs -> outputs, e.g. image: Image -> result: Image.");
        }
        IReadOnlyList<PythonPort> inputs = Side(sides[0], "input");
        IReadOnlyList<PythonPort> outputs = Side(sides[1], "output");
        if (outputs.Count == 0)
        {
            throw new FormatException("The signature has no output: at least one after \"->\".");
        }
        return new PythonSignature(inputs, outputs);
    }

    /// <summary>The signature written back in its normal form ("image: Image -> result: Image").</summary>
    public override string ToString() =>
        $"{string.Join(", ", Inputs.Select(Text))} -> {string.Join(", ", Outputs.Select(Text))}";

    private static string Text(PythonPort port) => $"{port.Name}: {port.Type}{(port.Optional ? "?" : "")}";

    private static List<PythonPort> Side(string text, string kind)
    {
        var ports = new List<PythonPort>();
        foreach (string part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0)
            {
                if (text.Trim().Length == 0)
                {
                    break; // no inputs at all: allowed ("-> noise: Image")
                }
                throw new FormatException($"An empty {kind} in the signature (two commas, or a comma at the end?).");
            }
            // "?" at the end: an input that may stay unconnected ("mask: Mask?", or "image?" without a type).
            bool optional = part.EndsWith('?');
            if (optional && kind == "output")
            {
                throw new FormatException($"'{part}': an output cannot be optional - process() returns every output.");
            }
            string[] pieces = (optional ? part[..^1].TrimEnd() : part).Split(':', StringSplitOptions.TrimEntries);
            if (pieces.Length > 2)
            {
                throw new FormatException($"'{part}': one name and one type, like image: Image.");
            }
            string name = pieces[0];
            if (!IsPortName(name))
            {
                throw new FormatException($"'{name}' cannot be the name of an {kind}: use letters, digits and _, starting with a letter.");
            }
            PythonPortType type = PythonPortType.Image;
            // Letters only: Enum.TryParse would also take "2" as the third type.
            if (pieces.Length == 2 && (!pieces[1].All(char.IsLetter) || !Enum.TryParse(pieces[1], ignoreCase: true, out type)))
            {
                throw new FormatException($"'{pieces[1]}' is not a type: use Image, Gray, Mask, Labels or Number.");
            }
            if (ports.Any(p => p.Name == name))
            {
                throw new FormatException($"Two {kind}s are called '{name}'.");
            }
            ports.Add(new PythonPort(name, type, optional));
        }
        if (ports.Count > MaxPorts)
        {
            throw new FormatException($"More than {MaxPorts} {kind}s.");
        }
        return ports;
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();
}
