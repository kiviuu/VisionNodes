using VisionNodes.Core.Model;

namespace VisionNodes.Core.Export.Python;

/// <summary>
/// What an emitter (the Python translation of one node type) works with: the Python expressions of the node's
/// inputs, the variable names for its outputs, and the place to write its statements.
/// </summary>
/// <remarks>
/// An emitter is called only when every input of the node is connected (otherwise the app skips the node, and the
/// script does the same without asking the emitter). It must assign EVERY output variable.
/// </remarks>
internal sealed class NodeEmitContext
{
    private readonly Func<string, string> _input;
    private readonly Func<string, string> _output;
    private readonly ScriptParts _script;
    private readonly PythonNames _names;

    public NodeEmitContext(Node node, Func<string, string> input, Func<string, string> output, ScriptParts script,
        PythonNames names)
    {
        Node = node;
        _input = input;
        _output = output;
        _script = script;
        _names = names;
    }

    public Node Node { get; }

    /// <summary>The statements written so far (without indentation).</summary>
    public List<string> Lines { get; } = new();

    /// <summary>Set when the Python result may differ from the app's (and why) - shown to the user.</summary>
    public string? MayDifferReason { get; private set; }

    /// <summary>The Python expression (a variable) that holds the value arriving at an input.</summary>
    public string In(string portId) => _input(portId);

    /// <summary>The variable that must receive an output.</summary>
    public string Out(string portId) => _output(portId);

    /// <summary>A free name for a temporary variable of this node ("blur_kernel").</summary>
    public string Temp(string wanted) => _names.Take(wanted);

    public void Line(string code) => Lines.Add(code);

    /// <summary>The script needs this helper function (and whatever it needs).</summary>
    public void Use(string helper) => _script.UseHelper(helper);

    /// <summary>An extra import line ("import math").</summary>
    public void Import(string line) => _script.Import(line);

    /// <summary>A module-level constant (see <see cref="ScriptParts.Constant"/>); returns its name.</summary>
    public string Constant(string wanted, IReadOnlyList<string> value) => _script.Constant(wanted, value);

    public void MayDiffer(string why) => MayDifferReason = why;

    /// <summary>The node cannot run with its parameters (the app would fail too): the script raises the same error.</summary>
    public void Fail(string message)
    {
        Lines.Clear();
        Line($"raise ValueError({PythonCode.String(message)})");
    }
}

/// <summary>The module-level parts collected while the nodes are translated: imports and helper functions.</summary>
internal sealed class ScriptParts
{
    private readonly List<string> _imports = ["import cv2", "import numpy as np"];
    private readonly List<PythonHelper> _helpers = new();
    private readonly List<IReadOnlyList<string>> _constants = new();
    private readonly HashSet<string> _constantNames = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Imports => _imports;

    /// <summary>Module-level constants, each as its lines ("NAME = ..." first), in the order they were added.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Constants => _constants;

    /// <summary>
    /// A constant at the top of the script, written WITHOUT indentation - for text that must stay exactly as it is,
    /// like a Python node's code in a multi-line string (inside pipeline() every line would get 4 spaces more).
    /// The name is UPPER_CASE (PEP 8 for constants): variables of the functions are always lower case, so it never
    /// clashes with them. <paramref name="value"/>: the value's lines; the first follows "NAME = ".
    /// </summary>
    public string Constant(string wanted, IReadOnlyList<string> value)
    {
        string name = PythonCode.Identifier(wanted).ToUpperInvariant();
        string candidate = name;
        for (int n = 2; !_constantNames.Add(candidate); n++)
        {
            candidate = $"{name}_{n}";
        }
        var lines = new List<string> { $"{candidate} = {value[0]}" };
        lines.AddRange(value.Skip(1));
        _constants.Add(lines);
        return candidate;
    }

    /// <summary>In an order where every helper comes after the ones it uses.</summary>
    public IReadOnlyList<PythonHelper> Helpers => _helpers;

    public void Import(string line)
    {
        if (!_imports.Contains(line))
        {
            _imports.Add(line);
        }
    }

    public void UseHelper(string name)
    {
        if (_helpers.Any(h => h.Name == name))
        {
            return;
        }
        PythonHelper helper = PythonHelpers.Get(name);
        foreach (string required in helper.Requires)
        {
            UseHelper(required); // first what it needs: a reader meets every function before its first use
        }
        foreach (string line in helper.Imports)
        {
            Import(line);
        }
        _helpers.Add(helper);
    }
}
