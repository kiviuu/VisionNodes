using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Scripting;

namespace VisionNodes.Core.Nodes.Scripting;

/// <summary>The order of the colour channels the code sees.</summary>
public enum ColorOrder
{
    [Description("RGB(A): the order of scikit-image, matplotlib and Pillow. Colour images are converted on the way in and back on the way out.")]
    Rgb,

    [Description("BGR(A): OpenCV's order (cv2 in Python), the app's own - images pass unchanged.")]
    Bgr
}

/// <summary>
/// Runs the user's Python code - mainly scikit-image - as a step of the pipeline: the code's process() function gets
/// the inputs as numpy arrays and returns the outputs.
/// </summary>
/// <remarks>
/// <para>
/// PORTS follow the "Signature" parameter ("image: Image, mask: Mask -> result: Image, count: Number"), like the
/// Dataset node's follow its classes. A port's id contains its type: a wire whose port changed its type is removed
/// (Graph.DisconnectMissingPorts) instead of carrying data of the wrong kind.
/// </para>
/// <para>
/// The code runs in a separate, isolated worker process from <see cref="PythonRuntime"/> (see the Scripting
/// namespace and the help page "Python nodes: security and risks") - and ONLY when it is approved: the app's own
/// default code, or code whose SHA-256 is on the user's list (<see cref="PythonCodeTrust"/>). Code that came with a
/// project, a template or the clipboard is not, until the user reviews and approves it in the parameter panel.
/// </para>
/// <para>
/// <see cref="Runtime"/> is static: nodes are created by the registry with no arguments and evaluated without any
/// context, and there is one setup of Python per app (or command-line run), set at start.
/// </para>
/// </remarks>
[Node("script.python", "Python", Category = "Scripting", Experimental = true, ConfigurablePorts = true,
    Description = "Your own Python code (numpy, scikit-image) as a step: process() gets the inputs as arrays and returns the outputs. Runs isolated, and only after you approve the code.")]
public sealed partial class PythonNode : Node
{
    public const string DefaultSignature = "image: Image -> result: Image";

    /// <summary>
    /// The code of a new node: approved by being part of the app. It shows the three things to know at once - the
    /// variables that appear in the parameters (one of each kind: a slider, a drop-down, a check box), process() and
    /// what it gets and returns.
    /// </summary>
    public const string DefaultCode = """
        import numpy as np
        # scikit-image, e.g.: from skimage import filters, morphology, segmentation, exposure

        # Variables at the top (not indented, with a type) appear in the node's parameters - change them there.
        # The comment gives a range ("0..1" -> a slider) or choices ("a | b" -> a drop-down); the rest is the tooltip.
        amount: float = 1.0    # 0..1 how much of the inverted image is mixed in
        channel: str = "all"   # all | red | green | blue
        enabled: bool = True   # off: the image passes unchanged

        def process(image):
            # image: a numpy array, uint8 - H x W x 3 (RGB) for colour, H x W for grey. scikit-image takes it as it is
            # (e.g. filters.gaussian(image)); skimage.util.img_as_float(image) gives floats in 0..1 when you need them.
            # Return an array; floats in 0..1 (scikit-image's results) are scaled to 0..255.
            if not enabled:
                return image
            out = image.astype(np.float32)
            # Which channels to invert: all of them (also for a grey image), or one of R, G, B.
            part = (...,) if channel == "all" or image.ndim == 2 else (..., ["red", "green", "blue"].index(channel))
            out[part] = (1 - amount) * out[part] + amount * (255 - out[part])
            return out.astype(np.uint8)
        """;

    /// <summary>
    /// Default codes of earlier versions: a node saved with one of them is still the app's own code (approved) - a
    /// project must not ask for a review only because the app's default changed.
    /// </summary>
    private static readonly string[] EarlierDefaultCodes =
    [
        """
        import numpy as np
        # scikit-image, e.g.: from skimage import filters, morphology, segmentation, exposure

        # Variables at the top (not indented, with a type) appear in the node's parameters - change them there.
        # The comment gives a range ("0..1" -> a slider) or choices ("a | b" -> a drop-down); the rest is the tooltip.
        amount: float = 1.0    # 0..1 how much of the inverted image is mixed in
        channel: str = "all"   # all | red | green | blue
        enabled: bool = True   # off: the image passes unchanged

        def process(image):
            # image: a numpy array, uint8 - H x W x 3 (RGB) for colour, H x W for grey.
            # Return an array; floats in 0..1 (scikit-image's results) are scaled to 0..255.
            if not enabled:
                return image
            out = image.astype(np.float32)
            # Which channels to invert: all of them (also for a grey image), or one of R, G, B.
            part = (...,) if channel == "all" or image.ndim == 2 else (..., ["red", "green", "blue"].index(channel))
            out[part] = (1 - amount) * out[part] + amount * (255 - out[part])
            return out.astype(np.uint8)
        """,
        """
        import numpy as np
        # scikit-image, e.g.: from skimage import filters, morphology, segmentation, exposure

        def process(image):
            # image: a numpy array, uint8 - H x W x 3 (RGB) for colour, H x W for grey.
            # Return an array; floats in 0..1 (scikit-image's results) are scaled to 0..255.
            return 255 - image
        """
    ];

    /// <summary>The app's (or the command-line run's) setup of Python nodes; null = Python nodes cannot run here.</summary>
    public static PythonRuntime? Runtime { get; set; }

    public PythonNode()
    {
        BuildPorts();
    }

    /// <summary>The ports' signature, or null while it has a mistake (see <see cref="SignatureError"/>).</summary>
    public PythonSignature? ParsedSignature { get; private set; }

    /// <summary>What is wrong with the signature, or null. The ports stay as they were until it is fixed.</summary>
    public string? SignatureError { get; private set; }

    /// <summary>The id of a port: its name and type ("image.image"), so a port that changes its type gets a new id.</summary>
    public static string PortId(PythonPort port) => $"{port.Name}.{port.Type.ToString().ToLowerInvariant()}";

    public static PortType PortTypeOf(PythonPortType type) => type switch
    {
        PythonPortType.Gray => PortType.GrayImage,
        PythonPortType.Mask => PortType.BinaryMask,
        PythonPortType.Labels => PortType.Labels,
        PythonPortType.Number => PortType.Number,
        _ => PortType.Image
    };

    /// <summary>The ports from the signature: kept where they are unchanged (their wires stay), the rest replaced.</summary>
    private void BuildPorts()
    {
        PythonSignature signature;
        try
        {
            signature = PythonSignature.Parse(_signature);
        }
        catch (FormatException ex)
        {
            SignatureError = $"Signature: {ex.Message}";
            ParsedSignature = null;
            return;
        }
        SignatureError = null;
        ParsedSignature = signature;
        // Rebuilt in the signature's order: remove every port, then add them again with the same ids where unchanged.
        foreach (PortDefinition port in Inputs.ToList())
        {
            RemovePort(port.Id, input: true);
        }
        foreach (PortDefinition port in Outputs.ToList())
        {
            RemovePort(port.Id, input: false);
        }
        foreach (PythonPort port in signature.Inputs)
        {
            AddInput(PortId(port), port.Name, PortTypeOf(port.Type), optional: port.Optional);
        }
        foreach (PythonPort port in signature.Outputs)
        {
            AddOutput(PortId(port), port.Name, PortTypeOf(port.Type));
        }
    }

    /// <summary>The node's own name for its header ("Watershed"); empty: the type's name, "Python".</summary>
    [Param("Name", Description = "The node's own name, shown in its header (F2 renames it too). Empty: Python.",
        AffectsResult = false)]
    public string Title
    {
        get => _title;
        // Not SetParameter (AffectsResult = false): a new Version would mean "run the code again" - seconds of work
        // for a change the result does not depend on. Saving and undo still see the name: they read the parameters.
        set => _title = (value ?? "").Trim();
    }
    private string _title = "";

    /// <summary>
    /// The panel's values of the code's variables (see <see cref="Variables"/>), as JSON - only those that differ from
    /// the code: {"sigma": 3.5, "invert": true}. A stored value no longer fitting its variable is ignored.
    /// </summary>
    /// <remarks>
    /// One parameter for all of them: the set of variables follows the code, but [Param] properties are fixed per node
    /// type. As one parameter it is saved, undone, copied and shown on a group like any other. Declared first: the
    /// variables are what is tuned most often, so they are at the top of the panel - like Unity's inspector.
    /// </remarks>
    [Param("Variables", Kind = ParamKind.CodeVariables,
        Description = "The code's variables: declare one at the top of the code, e.g. sigma: float = 2.0  # 0..10 (a name starting with _ stays hidden).")]
    public string VariableValues
    {
        get => _variableValues;
        set => SetParameter(ref _variableValues, value ?? "");
    }
    private string _variableValues = "";

    /// <summary>The variables the code declares for the panel - read from the text, the code is not run.</summary>
    public IReadOnlyList<PythonVariable> Variables
    {
        get
        {
            // Parsed once per code text: the panel and every evaluation ask for it.
            (string Code, IReadOnlyList<PythonVariable> Variables) parsed = _parsedVariables;
            if (!ReferenceEquals(parsed.Code, _code))
            {
                parsed = (_code, PythonVariables.Parse(_code));
                _parsedVariables = parsed;
            }
            return parsed.Variables;
        }
    }
    private (string Code, IReadOnlyList<PythonVariable> Variables) _parsedVariables = ("", []);

    /// <summary>The value the code gets for this variable: the panel's, or the one written in the code.</summary>
    public object ValueOf(PythonVariable variable) =>
        StoredValues().TryGetPropertyValue(variable.Name, out JsonNode? stored) && variable.Accept(Scalar(stored)) is { } value
            ? value
            : variable.Default;

    /// <summary>Sets a variable's value (null: back to the code's own) - see <see cref="WithVariable"/>.</summary>
    public void SetVariable(string name, object? value) => VariableValues = WithVariable(name, value);

    /// <summary>
    /// The <see cref="VariableValues"/> text with this variable set (null: back to the code's own) - without changing
    /// the node: the panel writes it through the parameter's normal path (undo, re-evaluation). Values equal to the
    /// code's, and values of variables the code no longer declares, are not kept: the text holds only real changes.
    /// </summary>
    public string WithVariable(string name, object? value)
    {
        var values = new JsonObject();
        foreach (PythonVariable variable in Variables)
        {
            object? next = variable.Name == name ? (value is null ? null : variable.Accept(value)) : ValueOf(variable);
            if (next is not null && !Equals(next, variable.Default))
            {
                values[variable.Name] = JsonValue.Create(next);
            }
        }
        return values.Count == 0 ? "" : values.ToJsonString();
    }

    private JsonObject StoredValues()
    {
        if (_variableValues.Length == 0)
        {
            return [];
        }
        try
        {
            return JsonNode.Parse(_variableValues) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return []; // a damaged project file: the code's own values
        }
    }

    /// <summary>A stored JSON value as double / long / bool / string (Accept converts between the numbers).</summary>
    private static object? Scalar(JsonNode? node) => node is not JsonValue value ? null
        : value.TryGetValue(out bool b) ? b
        : value.TryGetValue(out long l) ? l
        : value.TryGetValue(out double d) ? d
        : value.TryGetValue(out string? s) ? s
        : null;

    [Param("Ports", Kind = ParamKind.Ports,
        Description = "The inputs and outputs, each with a name and a type (Image, Gray, Mask, Labels, Number). The input names are " +
                      "process()'s parameters (the code follows the list); an optional input may stay unconnected (None). Several " +
                      "outputs: return a tuple in this order (or a dict by name).")]
    public string Signature
    {
        get => _signature;
        set
        {
            if (SetParameter(ref _signature, value ?? ""))
            {
                BuildPorts();
            }
        }
    }
    private string _signature = DefaultSignature;

    [Param("Code", Kind = ParamKind.Code,
        Description = "Python code with a function process(...) whose parameters are the inputs. Runs only after it is approved.")]
    public string Code
    {
        get => _code;
        set => SetParameter(ref _code, value ?? "");
    }
    private string _code = DefaultCode.ReplaceLineEndings("\n");

    [Param("Colour order")]
    public ColorOrder Colors
    {
        get => _colors;
        set => SetParameter(ref _colors, value);
    }
    private ColorOrder _colors = ColorOrder.Rgb;

    [Param("Time limit (s)", Min = 1, Max = 600,
        Description = "One call longer than this is stopped (its Python process is ended) and the node fails.")]
    public int TimeLimit
    {
        get => _timeLimit;
        set => SetParameter(ref _timeLimit, value);
    }
    private int _timeLimit = 30;

    /// <summary>
    /// New ports from the panel's list. When the inputs' names change, process()'s parameters in the code follow them
    /// (only a plain "def process(a, b):" line - see <see cref="PythonProcessDefinition"/>).
    /// </summary>
    /// <remarks>
    /// The rewritten code keeps the old code's approval - the same rule as for typing into approved code ("the user
    /// made the change"), and the change itself is only the list of names the signature parser checked. Code that was
    /// not approved stays not approved. The approval is stored BEFORE the code changes, so the evaluation this starts
    /// already finds it approved. Code first, then the ports: a new signature rebuilds the node's ports.
    /// </remarks>
    /// <exception cref="IOException">The approval could not be saved (the ports and the code are unchanged).</exception>
    public void ChangePorts(PythonSignature signature)
    {
        if (PythonProcessDefinition.WithParameters(_code, signature.Inputs.Select(port => port.Name).ToList()) is { } code
            && code != _code)
        {
            if (IsApproved(_code, Runtime))
            {
                Runtime?.Trust.Trust(code);
            }
            Code = code;
        }
        Signature = signature.ToString();
    }

    /// <summary>The code may run: it is the app's default or one of its examples, or the user approved exactly this text.</summary>
    public static bool IsApproved(string code, PythonRuntime? runtime) =>
        IsDefaultCode(code) || PythonExamples.IsExample(code) || runtime?.Trust.IsTrusted(code) == true;

    /// <summary>The app's default code - today's or an earlier version's (line endings do not count).</summary>
    public static bool IsDefaultCode(string code) => DefaultCodeHashes.Contains(PythonCodeTrust.Hash(code));

    private static readonly HashSet<string> DefaultCodeHashes =
        [PythonCodeTrust.Hash(DefaultCode), .. EarlierDefaultCodes.Select(PythonCodeTrust.Hash)];

    /// <summary>
    /// The line of the code a node's error points at: the last line number of the user's code in it - a traceback
    /// frame ('File "&lt;node code&gt;", line 7') or a syntax error ('invalid syntax (&lt;node code&gt;, line 3)'). The
    /// last one is where it failed (the frames go from the call down). Null: the error names no line of the code.
    /// </summary>
    public static int? LineOfError(string? message)
    {
        if (message is null)
        {
            return null;
        }
        MatchCollection matches = NodeCodeLine().Matches(message);
        return matches.Count == 0 ? null : int.Parse(matches[^1].Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // "<node code>" is the file name the worker compiles the code under (PythonWorkerScript).
    [GeneratedRegex("""<node code>"?, line (\d+)""")]
    private static partial Regex NodeCodeLine();

    /// <summary>How many of the last printed lines the node shows - it is 150 px wide, not a console.</summary>
    public const int PrintedLines = 12;

    private const int PrintedLineLength = 200;

    /// <summary>
    /// What the code printed, as the node shows it: the LAST lines (while trying things out, the latest print is the
    /// one that matters; a print in a loop must not push the node off the screen), long lines cut. Null: nothing.
    /// </summary>
    public static string? PrintedTail(string printed)
    {
        string[] lines = printed.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        if (lines is [""])
        {
            return null;
        }
        IEnumerable<string> shown = lines.TakeLast(PrintedLines)
            .Select(line => line.Length > PrintedLineLength ? line[..PrintedLineLength] + "..." : line);
        string header = lines.Length > PrintedLines ? $"Printed (last {PrintedLines} lines):" : "Printed:";
        return $"{header}\n{string.Join('\n', shown)}";
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        if (ParsedSignature is not { } signature)
        {
            throw new InvalidOperationException(SignatureError);
        }
        PythonRuntime runtime = Runtime ?? throw new InvalidOperationException("Python nodes cannot run here (no Python set up).");
        if (!IsApproved(_code, runtime))
        {
            throw new InvalidOperationException(
                "The code is not approved: it was not written here (it came with a project, a template or the clipboard). " +
                "Select the node, read the code and approve it in the parameters - only if you understand it or trust its author.");
        }

        // process() is called with the inputs by name: say plainly when its parameters are other names (e.g. after an
        // input was renamed in a def line the app could not rewrite) instead of Python's "unexpected keyword argument".
        if (PythonProcessDefinition.ParametersOf(_code) is { } parameters
            && !parameters.Order(StringComparer.Ordinal).SequenceEqual(signature.Inputs.Select(p => p.Name).Order(StringComparer.Ordinal)))
        {
            throw new InvalidOperationException(
                $"process({string.Join(", ", parameters)}) does not take the node's inputs ({string.Join(", ", signature.Inputs.Select(p => p.Name))}): " +
                "its parameters must be the inputs' names.");
        }

        var values = new List<(PythonPort, object?)>(signature.Inputs.Count);
        foreach (PythonPort port in signature.Inputs)
        {
            // An optional input that is not connected: None in the code (the evaluator ran the node without it).
            string id = PortId(port);
            object? value = port.Type == PythonPortType.Number
                ? port.Optional ? inputs.TryGetNumber(id) : inputs.GetNumber(id)
                : port.Optional ? inputs.TryGetImage(id) : inputs.GetImage(id);
            values.Add((port, value));
        }
        PythonCallResult result;
        for (int attempt = 1; ; attempt++)
        {
            using PythonWorkerPool.Lease lease = runtime.Rent(cancellationToken);
            try
            {
                result = lease.Worker.Run(_code, values, signature.Outputs, _colors == ColorOrder.Rgb, cancellationToken,
                    TimeSpan.FromSeconds(_timeLimit), Variables.Select(v => (v.Name, ValueOf(v))).ToList());
                break;
            }
            catch (PythonCodeException ex)
            {
                // A failed import (or one the guard stopped half-way) leaves half a package in the worker's Python: it
                // is ended, not reused (see PythonImports.SpoilsTheWorker). "partially initialized module" means a
                // reused worker already had such a leftover (e.g. from before the missing package was installed): once
                // more in a fresh Python - an error that is really in the code comes back the same, and is reported then.
                if (PythonImports.SpoilsTheWorker(ex.Message))
                {
                    lease.Discard();
                    if (attempt == 1 && PythonImports.IsHalfImported(ex.Message))
                    {
                        continue;
                    }
                }
                // The message the node shows: the error and the user's part of the traceback (where in THEIR code).
                // A missing package is not a mistake in the code: say why it is missing and how to install it - FIRST,
                // before the traceback, where the node's error box shows it.
                string trace = ex.PythonTraceback.Trim();
                string? fix = runtime.Interpreter?.ExplainMissingModule(ex.Message);
                string message = fix is null ? ex.Message : $"{ex.Message}\n{fix}";
                message = trace.Length == 0 ? message : $"{message}\n{trace}";
                // What it printed before failing is often the best clue (print debugging) - after the error itself.
                throw new InvalidOperationException(PrintedTail(ex.Printed) is { } printed ? $"{message}\n{printed}" : message);
            }
        }
        outputs.Note = PrintedTail(result.Printed);

        // The worker's results belong to this method until registered: one failure releases them all.
        int registered = 0;
        try
        {
            for (int i = 0; i < signature.Outputs.Count; i++)
            {
                PythonPort port = signature.Outputs[i];
                switch (result.Outputs[i])
                {
                    case null:
                        throw new InvalidOperationException($"process() returned None for the output '{port.Name}'.");
                    case double number:
                        outputs.SetNumber(PortId(port), number);
                        break;
                    case Mat mat:
                        outputs.SetImage(PortId(port), mat);
                        break;
                }
                registered = i + 1;
            }
        }
        finally
        {
            foreach (Mat mat in result.Outputs.Skip(registered).OfType<Mat>())
            {
                mat.Dispose();
            }
        }
    }
}
