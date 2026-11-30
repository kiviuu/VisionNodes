using System;
using System.Runtime.CompilerServices;
using VisionNodes.App.Services;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Parameters;

/// <summary>
/// Base class for one editable node parameter in the parameter panel.
/// Each subclass matches one KIND of editor (number, checkbox, choice, text, path); the view
/// picks the right look automatically through a DataTemplate registered for that subclass.
/// </summary>
/// <remarks>
/// The ViewModel stores NO copy of the value: getters read straight from the node and setters
/// write straight into it (through the descriptor, i.e. the property setter, so SetParameter bumps
/// Node.Version). One source of truth means the panel and the node can never disagree.
/// </remarks>
public abstract class ParameterViewModel : ViewModelBase
{
    private readonly Action _changed;

    protected ParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
    {
        Node = node;
        Descriptor = descriptor;
        _changed = changed;
    }

    protected Node Node { get; }

    protected ParameterDescriptor Descriptor { get; }

    public string DisplayName => Descriptor.DisplayName;

    public string? Description => Descriptor.Description;

    /// <summary>
    /// Picks the editor for a parameter. The single place that maps "parameter type" to
    /// "editor ViewModel"; the view then maps "editor ViewModel" to "controls".
    /// </summary>
    public static ParameterViewModel Create(Node node, ParameterDescriptor descriptor, IFileDialogService dialogs,
        Action changed)
    {
        Type type = descriptor.ValueType;
        return descriptor switch
        {
            { Kind: ParamKind.FilePath or ParamKind.FolderPath } => new PathParameterViewModel(node, descriptor, dialogs, changed),
            { IsNumeric: true } => new NumberParameterViewModel(node, descriptor, changed),
            _ when type == typeof(bool) => new BoolParameterViewModel(node, descriptor, changed),
            _ when type.IsEnum => new ChoiceParameterViewModel(node, descriptor, changed),
            _ when type == typeof(string) => new TextParameterViewModel(node, descriptor, changed),
            _ => throw new NotSupportedException($"No editor for parameter type {type.Name}.")
        };
    }

    /// <summary>
    /// Re-reads the value after the node was changed from outside the panel
    /// (e.g. the "Open image" button sets the file path directly).
    /// </summary>
    public abstract void Reload();

    protected object? GetValue() => Descriptor.GetValue(Node);

    /// <summary>
    /// Writes a new value into the node, tells bindings about it and requests a re-evaluation.
    /// </summary>
    /// <param name="propertyName">
    /// Filled in by the compiler with the name of the calling property ([CallerMemberName]),
    /// so a setter can just call SetValue(value) without repeating its own name.
    /// </param>
    protected bool SetValue(object? value, [CallerMemberName] string? propertyName = null)
    {
        // object.Equals compares boxed values by value (1.5 equals 1.5), not by reference.
        if (Equals(GetValue(), value))
        {
            return false;
        }
        Descriptor.SetValue(Node, value);
        OnPropertyChanged(propertyName);
        _changed();
        return true;
    }
}
