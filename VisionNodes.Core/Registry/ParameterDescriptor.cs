using System.ComponentModel;
using System.Reflection;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Registry;

/// <summary>One value of an enum parameter: the value itself, its name and what it means.</summary>
/// <param name="Description">From <see cref="DescriptionAttribute"/> on the enum member; null if it has none.</param>
public sealed record ChoiceDescriptor(object Value, string Name, string? Description);

/// <summary>
/// Everything the UI and the serializer need to know about one node parameter,
/// read once from its property and <see cref="ParamAttribute"/>.
/// </summary>
public sealed class ParameterDescriptor
{
    private readonly PropertyInfo _property;

    internal ParameterDescriptor(PropertyInfo property, ParamAttribute attribute, object? defaultValue)
    {
        _property = property;
        DefaultValue = defaultValue;
        DisplayName = attribute.DisplayName;
        Description = attribute.Description;
        Min = attribute.Min;
        Max = attribute.Max;
        Kind = attribute.Kind;
        Files = attribute.Files;
        IsLogarithmic = attribute.Logarithmic;
        Step = attribute.Step;
        AffectsResult = attribute.AffectsResult;
        Choices = ValueType.IsEnum ? ReadChoices(ValueType) : [];
    }

    /// <summary>
    /// Enum parameters: every value with its description, in declaration order (the order of the combo box).
    /// Empty for other types.
    /// </summary>
    /// <remarks>
    /// Why an attribute and not the XML comments (/// summary) above the members? XML comments exist only
    /// for the compiler and the IDE; they are not in the compiled program, so the UI cannot show them.
    /// An attribute is stored in the assembly and can be read through reflection - like [Param] and [Node].
    /// </remarks>
    public IReadOnlyList<ChoiceDescriptor> Choices { get; }

    private static IReadOnlyList<ChoiceDescriptor> ReadChoices(Type enumType) =>
        // GetFields(Public | Static): enum members are public static fields of the enum type.
        enumType.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => new ChoiceDescriptor(
                field.GetValue(null)!,
                field.Name,
                field.GetCustomAttribute<DescriptionAttribute>()?.Description))
            .ToList();

    /// <summary>The UI slider should use a logarithmic scale (see <see cref="ParamAttribute.Logarithmic"/>).</summary>
    public bool IsLogarithmic { get; }

    /// <summary>The size of the slider's steps (see <see cref="ParamAttribute.Step"/>); 0 = none.</summary>
    public double Step { get; }

    /// <summary>The outputs depend on it (see <see cref="ParamAttribute.AffectsResult"/>); false only for labels.</summary>
    public bool AffectsResult { get; }

    /// <summary>Property name, e.g. "Sigma". Also the key in the saved node state (camelCase).</summary>
    public string Name => _property.Name;

    public string DisplayName { get; }

    public string? Description { get; }

    public Type ValueType => _property.PropertyType;

    public double Min { get; }

    public double Max { get; }

    public ParamKind Kind { get; }

    /// <summary>For a file path: which files the file dialog offers.</summary>
    public FileKind Files { get; }

    /// <summary>The value of a freshly created node (boxed; null for an unset path).</summary>
    public object? DefaultValue { get; }

    /// <summary>True when <paramref name="node"/> still has the default value of this parameter.</summary>
    // object.Equals compares boxed values by value: 1.5 equals 1.5, MorphologyOperation.Open equals Open.
    public bool IsDefault(Node node) => Equals(GetValue(node), DefaultValue);

    public bool IsNumeric => ValueType == typeof(double) || ValueType == typeof(int);

    /// <summary>
    /// Reads the value through reflection. Slower than a direct property access, which is fine
    /// for the UI and for saving files; the evaluator never goes through here.
    /// </summary>
    public object? GetValue(Node node) => _property.GetValue(node);

    /// <summary>Writes the value through the property setter (so SetParameter bumps the version).</summary>
    public void SetValue(Node node, object? value) => _property.SetValue(node, value);
}
