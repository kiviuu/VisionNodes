using System.ComponentModel;
using System.Globalization;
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
[Node("script.python", "Python", Category = "Scripting",
    Description = "Your own Python code (numpy, scikit-image) as a step: process() gets the inputs as arrays and returns the outputs. Runs isolated, and only after you approve the code.")]
public sealed partial class PythonNode : Node
{
    public const string DefaultSignature = "image: Image -> result: Image";

    /// <summary>The code of a new node: approved by being part of the app.</summary>
    public const string DefaultCode = """
        import numpy as np
        # scikit-image, e.g.: from skimage import filters, morphology, segmentation, exposure

        def process(image):
            # image: a numpy array, uint8 - H x W x 3 (RGB) for colour, H x W for grey.
            # Return an array; floats in 0..1 (scikit-image's results) are scaled to 0..255.
            return 255 - image
        """;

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
            AddInput(PortId(port), port.Name, PortTypeOf(port.Type));
        }
        foreach (PythonPort port in signature.Outputs)
        {
            AddOutput(PortId(port), port.Name, PortTypeOf(port.Type));
        }
    }

    [Param("Signature",
        Description = "The ports: inputs -> outputs, each \"name: Type\" (Image, Gray, Mask, Labels, Number). The input names are " +
                      "process()'s parameters; several outputs are returned as a tuple in this order (or a dict by name).")]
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

    /// <summary>The code may run: it is the app's default, or the user approved exactly this text.</summary>
    public static bool IsApproved(string code, PythonRuntime? runtime) =>
        PythonCodeTrust.Hash(code) == DefaultCodeHash || runtime?.Trust.IsTrusted(code) == true;

    private static readonly string DefaultCodeHash = PythonCodeTrust.Hash(DefaultCode);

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

        var values = new List<(PythonPort, object?)>(signature.Inputs.Count);
        foreach (PythonPort port in signature.Inputs)
        {
            values.Add((port, port.Type == PythonPortType.Number ? inputs.GetNumber(PortId(port)) : inputs.GetImage(PortId(port))));
        }
        PythonCallResult result;
        using (PythonWorkerPool.Lease lease = runtime.Rent(cancellationToken))
        {
            try
            {
                result = lease.Worker.Run(_code, values, signature.Outputs, _colors == ColorOrder.Rgb, cancellationToken,
                    TimeSpan.FromSeconds(_timeLimit));
            }
            catch (PythonCodeException ex)
            {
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
