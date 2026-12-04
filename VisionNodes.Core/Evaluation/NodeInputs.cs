using OpenCvSharp;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Read-only view of the values arriving at a node's input ports during one evaluation.
/// </summary>
/// <remarks>
/// OWNERSHIP: every <see cref="Mat"/> returned here is BORROWED. It belongs to the evaluator
/// (it is another node's output) and may be read by several downstream nodes. A node must
/// never Dispose it, modify it in place, or pass it on as its own output.
/// </remarks>
public sealed class NodeInputs
{
    private readonly Node _node;
    private readonly IReadOnlyDictionary<string, object> _values;

    internal NodeInputs(Node node, IReadOnlyDictionary<string, object> values)
    {
        _node = node;
        _values = values;
    }

    /// <summary>Returns the image connected to an image-typed input port.</summary>
    public Mat GetImage(string portId) => Get<Mat>(portId);

    /// <summary>The image at an OPTIONAL input, or null when nothing is connected there.</summary>
    public Mat? TryGetImage(string portId) => _values.ContainsKey(portId) ? Get<Mat>(portId) : null;

    /// <summary>Returns the number connected to a Number input port.</summary>
    public double GetNumber(string portId) => Get<double>(portId);

    /// <summary>The number at an OPTIONAL input, or null when nothing is connected there.</summary>
    public double? TryGetNumber(string portId) => _values.ContainsKey(portId) ? Get<double>(portId) : null;

    /// <summary>Returns the table connected to a Table input port.</summary>
    public MeasurementTable GetTable(string portId) => Get<MeasurementTable>(portId);

    /// <summary>True when the given Mat is one of this node's inputs (used by the ownership guard).</summary>
    internal bool Contains(Mat mat)
    {
        foreach (object value in _values.Values)
        {
            if (ReferenceEquals(value, mat))
            {
                return true;
            }
        }
        return false;
    }

    private T Get<T>(string portId)
    {
        // A wrong port id or kind is a bug in the node class, not a user error.
        if (_node.FindInput(portId) is null)
        {
            throw new InvalidOperationException($"Node '{_node.GetType().Name}' has no input port '{portId}'.");
        }
        if (!_values.TryGetValue(portId, out object? value))
        {
            // The evaluator skips nodes with unconnected inputs, so this means a logic error.
            throw new InvalidOperationException($"Input '{portId}' has no value.");
        }
        return value is T typed
            ? typed
            : throw new InvalidOperationException(
                $"Input '{portId}' holds {value.GetType().Name}, not {typeof(T).Name}.");
    }
}
