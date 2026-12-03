using OpenCvSharp;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Collects the values a node produces during one evaluation.
/// </summary>
/// <remarks>
/// OWNERSHIP: every <see cref="Mat"/> registered here belongs to the evaluator from that moment on.
/// The evaluator disposes it when the result is no longer needed, also when the node throws
/// halfway through. A node therefore never has to Dispose its outputs.
/// </remarks>
public sealed class NodeOutputs
{
    private readonly Node _node;
    private readonly NodeInputs _inputs;
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    internal NodeOutputs(Node node, NodeInputs inputs)
    {
        _node = node;
        _inputs = inputs;
    }

    internal IReadOnlyDictionary<string, object> Values => _values;

    /// <summary>
    /// A short text the node reports WITH its results - shown on the node like an error, but the node succeeded.
    /// E.g. what a Python node's code printed. Null: nothing to say (almost every node). Ignored when the node fails.
    /// </summary>
    public string? Note { get; set; }

    /// <summary>
    /// PREFERRED way to produce an image: creates an empty Mat that is already registered
    /// as the output and owned by the evaluator. Pass it as the destination of an OpenCV call:
    /// <code>
    /// Mat dst = outputs.CreateImage("out");
    /// Cv2.GaussianBlur(src, dst, ...);   // OpenCV allocates dst's pixels as needed
    /// </code>
    /// Because the Mat is registered BEFORE any work is done, nothing can leak if the
    /// OpenCV call throws.
    /// </summary>
    public Mat CreateImage(string portId)
    {
        EnsureImagePort(portId);
        var mat = new Mat();
        Register(portId, mat);
        return mat;
    }

    /// <summary>
    /// Registers an already created Mat (e.g. returned by <c>Cv2.ImDecode</c>) as the output.
    /// Ownership moves to the evaluator: do not use or Dispose the Mat afterwards.
    /// </summary>
    public void SetImage(string portId, Mat image)
    {
        ArgumentNullException.ThrowIfNull(image);
        EnsureImagePort(portId);

        // Passing an input through as an output would give one Mat two owners:
        // it would be disposed twice, or freed while another node still reads it.
        if (_inputs.Contains(image))
        {
            throw new InvalidOperationException(
                $"Node '{_node.GetType().Name}' tried to output one of its inputs. Use Clone() instead.");
        }
        Register(portId, image);
    }

    public void SetNumber(string portId, double value)
    {
        PortDefinition port = GetPort(portId);
        if (port.Type != PortType.Number)
        {
            throw new InvalidOperationException($"Output '{portId}' is {port.Type}, not Number.");
        }
        Register(portId, value); // double is boxed into object here; negligible for one value per port
    }

    /// <summary>Sets a table output. Immutable, so no ownership rules: it may be shared freely.</summary>
    public void SetTable(string portId, MeasurementTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        PortDefinition port = GetPort(portId);
        if (port.Type != PortType.Table)
        {
            throw new InvalidOperationException($"Output '{portId}' is {port.Type}, not Table.");
        }
        Register(portId, table);
    }

    private void EnsureImagePort(string portId)
    {
        PortDefinition port = GetPort(portId);
        if (port.Type is PortType.Number or PortType.Table)
        {
            throw new InvalidOperationException($"Output '{portId}' is {port.Type}, not an image.");
        }
    }

    private PortDefinition GetPort(string portId) =>
        _node.FindOutput(portId)
        ?? throw new InvalidOperationException($"Node '{_node.GetType().Name}' has no output port '{portId}'.");

    private void Register(string portId, object value)
    {
        // The same Mat under two ports would also mean two owners (double Dispose).
        if (value is Mat && _values.Values.Any(v => ReferenceEquals(v, value)))
        {
            throw new InvalidOperationException($"The same image was set for more than one output of '{_node.GetType().Name}'.");
        }
        if (!_values.TryAdd(portId, value))
        {
            if (value is IDisposable disposable)
            {
                disposable.Dispose(); // we own it already, so we must not leak it
            }
            throw new InvalidOperationException($"Output '{portId}' was set more than once.");
        }
    }
}
