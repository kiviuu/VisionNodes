using System.Reflection;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Registry;

/// <summary>
/// Everything the UI and the serializer need to know about one node parameter,
/// read once from its property and <see cref="ParamAttribute"/>.
/// </summary>
public sealed class ParameterDescriptor
{
    private readonly PropertyInfo _property;

    internal ParameterDescriptor(PropertyInfo property, ParamAttribute attribute)
    {
        _property = property;
        DisplayName = attribute.DisplayName;
        Description = attribute.Description;
        Min = attribute.Min;
        Max = attribute.Max;
        Kind = attribute.Kind;
        IsLogarithmic = attribute.Logarithmic;
    }

    /// <summary>The UI slider should use a logarithmic scale (see <see cref="ParamAttribute.Logarithmic"/>).</summary>
    public bool IsLogarithmic { get; }

    /// <summary>Property name, e.g. "Sigma". Also the key in the saved node state (camelCase).</summary>
    public string Name => _property.Name;

    public string DisplayName { get; }

    public string? Description { get; }

    public Type ValueType => _property.PropertyType;

    public double Min { get; }

    public double Max { get; }

    public ParamKind Kind { get; }

    public bool IsNumeric => ValueType == typeof(double) || ValueType == typeof(int);

    /// <summary>
    /// Reads the value through reflection. Slower than a direct property access, which is fine
    /// for the UI and for saving files; the evaluator never goes through here.
    /// </summary>
    public object? GetValue(Node node) => _property.GetValue(node);

    /// <summary>Writes the value through the property setter (so SetParameter bumps the version).</summary>
    public void SetValue(Node node, object? value) => _property.SetValue(node, value);
}
