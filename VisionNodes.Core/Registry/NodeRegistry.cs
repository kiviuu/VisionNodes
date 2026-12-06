using System.Reflection;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Registry;

/// <summary>
/// Catalogue of available node types, built by reflection from [Node] / [Param] attributes.
/// Replaces SmartExchanger's NodeType enum + NodeTypeIds + NodeFactory switches:
/// adding a node is now ONE new class with an attribute, nothing else to update.
/// </summary>
/// <remarks>
/// <para>
/// Reflection is relatively slow, so everything is read once, when the registry is built,
/// and cached in descriptors. Build it once at startup and share it (it is immutable,
/// therefore thread-safe).
/// </para>
/// <para>
/// All attribute mistakes (duplicate id, unsupported parameter type, missing constructor, ...)
/// are reported when the registry is built, i.e. on the first start of the application or
/// in the first test, not later when a user happens to open a particular project.
/// </para>
/// <para>
/// Note: discovering types by reflection does not work with IL trimming / Native AOT without
/// extra annotations. VisionNodes is not trimmed, so this is fine for now.
/// </para>
/// </remarks>
public sealed class NodeRegistry
{
    private static readonly HashSet<Type> SupportedParameterTypes = [typeof(double), typeof(int), typeof(bool), typeof(string)];

    private readonly Dictionary<string, NodeDescriptor> _byTypeId;
    private readonly Dictionary<Type, NodeDescriptor> _byType;

    private NodeRegistry(List<NodeDescriptor> descriptors)
    {
        // Sorted for the palette: by category, then by name.
        Nodes = descriptors
            .OrderBy(d => d.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _byTypeId = descriptors.ToDictionary(d => d.TypeId, StringComparer.Ordinal);
        _byType = descriptors.ToDictionary(d => d.NodeType);
    }

    public IReadOnlyList<NodeDescriptor> Nodes { get; }

    /// <summary>Registry with all nodes shipped in VisionNodes.Core.</summary>
    public static NodeRegistry CreateDefault() => FromAssemblies(typeof(Node).Assembly);

    /// <summary>Registers every class marked with [Node] in the given assemblies (e.g. plugins later).</summary>
    public static NodeRegistry FromAssemblies(params Assembly[] assemblies) =>
        FromTypes(assemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => t.GetCustomAttribute<NodeAttribute>(inherit: false) is not null));

    /// <summary>Registers exactly the given types (handy in tests).</summary>
    public static NodeRegistry FromTypes(IEnumerable<Type> nodeTypes)
    {
        ArgumentNullException.ThrowIfNull(nodeTypes);

        var descriptors = new List<NodeDescriptor>();
        var typeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Type type in nodeTypes)
        {
            NodeDescriptor descriptor = Describe(type);
            if (!typeIds.Add(descriptor.TypeId))
            {
                throw new InvalidOperationException($"Node type id '{descriptor.TypeId}' is used by more than one class ({type.Name}).");
            }
            descriptors.Add(descriptor);
        }
        return new NodeRegistry(descriptors);
    }

    public NodeDescriptor? Find(string typeId) => _byTypeId.GetValueOrDefault(typeId);

    /// <summary>Descriptor of a node class, e.g. <c>GetDescriptorOf&lt;LoadImageNode&gt;()</c>. Throws if unregistered.</summary>
    public NodeDescriptor GetDescriptorOf<TNode>() where TNode : Node =>
        _byType.GetValueOrDefault(typeof(TNode))
        ?? throw new InvalidOperationException($"Node class '{typeof(TNode).Name}' is not registered.");

    /// <summary>Descriptor of an existing node instance. Throws for unregistered classes.</summary>
    public NodeDescriptor GetDescriptor(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _byType.GetValueOrDefault(node.GetType())
            ?? throw new InvalidOperationException($"Node class '{node.GetType().Name}' is not registered (missing [Node] attribute?).");
    }

    private static NodeDescriptor Describe(Type type)
    {
        if (!type.IsSubclassOf(typeof(Node)) || type.IsAbstract)
        {
            throw new InvalidOperationException($"'{type.Name}' must be a non-abstract class derived from Node.");
        }

        // GetCustomAttribute creates the attribute object NOW: attribute constructors run only
        // when somebody asks for them, never at program start.
        NodeAttribute attribute = type.GetCustomAttribute<NodeAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"'{type.Name}' has no [Node] attribute.");

        if (string.IsNullOrWhiteSpace(attribute.Id) || string.IsNullOrWhiteSpace(attribute.DisplayName))
        {
            throw new InvalidOperationException($"[Node] on '{type.Name}' needs a type id and a display name.");
        }
        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException($"'{type.Name}' needs a public parameterless constructor.");
        }

        var parameters = new List<ParameterDescriptor>();
        // One throwaway instance, created only when the node has parameters: its property values right
        // after construction ARE the defaults (the field initializers ran), e.g. for "Reset to default".
        Node? sample = null;
        // MetadataToken order = declaration order in the source file in practice; GetProperties
        // itself does not guarantee any order.
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.MetadataToken))
        {
            ParamAttribute? param = property.GetCustomAttribute<ParamAttribute>(inherit: true);
            if (param is not null)
            {
                Validate(type, property, param);
                sample ??= (Node)Activator.CreateInstance(type)!;
                parameters.Add(new ParameterDescriptor(property, param, property.GetValue(sample)));
            }
        }

        PickDescriptor? pick = DescribePick(type, parameters, () => sample ??= (Node)Activator.CreateInstance(type)!);
        return new NodeDescriptor(type, attribute, parameters, pick);
    }

    /// <summary>
    /// Reads [PickOnImage] and checks it: every named coordinate must be an int [Param] of the node (a point
    /// list a string [Param]), and the input must exist. A mistake is reported when the registry is built,
    /// like any other attribute error.
    /// </summary>
    /// <param name="sample">Gives an instance of the node (created only when needed) to look at its inputs.</param>
    private static PickDescriptor? DescribePick(Type type, List<ParameterDescriptor> parameters, Func<Node> sample)
    {
        PickOnImageAttribute? pick = type.GetCustomAttribute<PickOnImageAttribute>(inherit: false);
        if (pick is null)
        {
            return null;
        }

        string where = $"[PickOnImage] on '{type.Name}'";
        ParameterDescriptor Coordinate(string? name) =>
            parameters.FirstOrDefault(p => p.Name == name && p.ValueType == typeof(int))
            ?? throw new InvalidOperationException($"{where}: '{name}' must be an int [Param] of the node.");

        Node node = sample();
        string input = pick.Input
                       ?? node.Inputs.FirstOrDefault()?.Id
                       ?? throw new InvalidOperationException($"{where}: the node has no input to pick on.");
        if (node.Inputs.All(port => port.Id != input))
        {
            throw new InvalidOperationException($"{where}: the node has no input '{input}'.");
        }

        if (pick.Output is { } output && node.Outputs.All(port => port.Id != output))
        {
            throw new InvalidOperationException($"{where}: the node has no output '{output}'.");
        }
        if (pick.Overlay is { } overlay && node.Outputs.FirstOrDefault(port => port.Id == overlay)?.Type != PortType.BinaryMask)
        {
            throw new InvalidOperationException($"{where}: the overlay '{overlay}' must be a mask output of the node.");
        }

        PickDescriptor descriptor = pick.Shape switch
        {
            PickShape.Points => PickDescriptor.ForPoints(input,
                parameters.FirstOrDefault(p => p.Name == pick.Points && p.ValueType == typeof(string))
                ?? throw new InvalidOperationException($"{where}: '{pick.Points}' must be a string [Param] of the node.")),
            PickShape.Point => PickDescriptor.ForPoint(input, Coordinate(pick.X), Coordinate(pick.Y)),
            PickShape.Strokes => PickDescriptor.ForStrokes(input,
                parameters.FirstOrDefault(p => p.Name == pick.Strokes && p.ValueType == typeof(string))
                ?? throw new InvalidOperationException($"{where}: '{pick.Strokes}' must be a string [Param] of the node."),
                Coordinate(pick.Brush)),
            PickShape.Rectangle => PickDescriptor.ForRectangle(input, Coordinate(pick.X), Coordinate(pick.Y),
                Coordinate(pick.Width), Coordinate(pick.Height)),
            _ => throw new InvalidOperationException($"{where}: unknown shape {pick.Shape}.")
        };
        return descriptor.WithPorts(pick.Output, pick.Overlay);
    }

    private static void Validate(Type nodeType, PropertyInfo property, ParamAttribute param)
    {
        string where = $"{nodeType.Name}.{property.Name}";
        Type valueType = property.PropertyType;

        if (property.GetGetMethod() is null || property.GetSetMethod() is null)
        {
            throw new InvalidOperationException($"Parameter {where} needs a public getter and setter.");
        }
        if (!SupportedParameterTypes.Contains(valueType) && !valueType.IsEnum)
        {
            throw new InvalidOperationException($"Parameter {where} has unsupported type {valueType.Name}.");
        }

        bool isNumeric = valueType == typeof(double) || valueType == typeof(int);
        bool hasRange = !double.IsNegativeInfinity(param.Min) || !double.IsPositiveInfinity(param.Max);
        if (hasRange && !isNumeric)
        {
            throw new InvalidOperationException($"Parameter {where}: Min/Max only make sense for numbers.");
        }
        if (param.Min > param.Max)
        {
            throw new InvalidOperationException($"Parameter {where}: Min is greater than Max.");
        }
        if (param.Kind is ParamKind.FilePath or ParamKind.FolderPath or ParamKind.Kernel or ParamKind.Code or ParamKind.CodeVariables or ParamKind.Ports or ParamKind.AnnotationCorrections && valueType != typeof(string))
        {
            throw new InvalidOperationException($"Parameter {where}: {param.Kind} requires a string property.");
        }
        // log(0) is -infinity and log of a negative number does not exist.
        if (param.Logarithmic && (!isNumeric || !(param.Min > 0) || !double.IsFinite(param.Max)))
        {
            throw new InvalidOperationException($"Parameter {where}: a logarithmic scale needs a number with 0 < Min <= Max < infinity.");
        }
        // Steps are counted from Min, on a linear slider; an int cannot take a step of 2.5.
        if (param.Step < 0 || (param.Step > 0 && (!isNumeric || param.Logarithmic || !double.IsFinite(param.Min)
                                                  || (valueType == typeof(int) && param.Step % 1 != 0))))
        {
            throw new InvalidOperationException($"Parameter {where}: a Step needs a linear number with a finite Min (a whole step for an int).");
        }
    }
}
