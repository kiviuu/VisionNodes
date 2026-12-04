using System;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Input;
using System.Collections.Generic;
using VisionNodes.App.Services;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.Core.Groups;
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
public abstract partial class ParameterViewModel : ViewModelBase
{
    private readonly Action _changed;

    protected ParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
    {
        Node = node;
        Descriptor = descriptor;
        _changed = changed;
        DisplayName = descriptor.DisplayName;
    }

    protected Node Node { get; }

    protected ParameterDescriptor Descriptor { get; }

    /// <summary>The label. On a group "Node: Parameter" - several inner nodes may have a "Sigma".</summary>
    public string DisplayName { get; set; }

    /// <summary>The node whose value this edits (for a parameter shown on a group: the inner node).</summary>
    public Node TargetNode => Node;

    /// <summary>The parameter's property name (ParameterDescriptor.Name).</summary>
    public string ParameterName => Descriptor.Name;

    /// <summary>Set when this is an inner node's parameter shown on that group (the group's panel).</summary>
    public GroupNode? ExposedOn { get; set; }

    /// <summary>
    /// Builds the right-click menu of the parameter (show on / remove from a group); set by the editor. Built
    /// when the menu opens, so it always matches the current state.
    /// </summary>
    public Func<ParameterViewModel, IReadOnlyList<MenuItemViewModel>>? MenuFactory { get; set; }

    /// <summary>The right-click menu: empty = no menu.</summary>
    public IReadOnlyList<MenuItemViewModel> MenuItems => MenuFactory?.Invoke(this) ?? [];

    /// <summary>Called by the view right before the menu opens: rebuild the items (the state may have changed).</summary>
    public void RefreshMenu() => OnPropertyChanged(nameof(MenuItems));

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
            { Kind: ParamKind.Code } => new CodeParameterViewModel(node, descriptor, changed),
            { Kind: ParamKind.CodeVariables } => new CodeVariablesParameterViewModel(node, descriptor, changed),
            { Kind: ParamKind.Ports } => new PortsParameterViewModel(node, descriptor, changed),
            { Kind: ParamKind.AnnotationCorrections } => new AnnotationCorrectionsParameterViewModel(node, descriptor, changed),
            { IsNumeric: true } => new NumberParameterViewModel(node, descriptor, changed),
            _ when type == typeof(bool) => new BoolParameterViewModel(node, descriptor, changed),
            _ when type.IsEnum => new ChoiceParameterViewModel(node, descriptor, changed),
            _ when type == typeof(string) => new TextParameterViewModel(node, descriptor, changed),
            _ => throw new NotSupportedException($"No editor for parameter type {type.Name}.")
        };
    }

    /// <summary>False while the parameter has its default value: the view hides the reset button then.</summary>
    public bool IsDefault => Descriptor.IsDefault(Node);

    /// <summary>
    /// Re-reads the value after the node was changed from outside the panel
    /// (e.g. the "Open image" button sets the file path directly).
    /// </summary>
    /// <remarks>
    /// Template method: the common part (IsDefault) is here, the editor-specific part in each subclass's
    /// <see cref="ReloadValue"/> - so no subclass can forget to refresh the reset button.
    /// </remarks>
    public void Reload()
    {
        ReloadValue();
        OnPropertyChanged(nameof(IsDefault));
    }

    /// <summary>Raises PropertyChanged for the properties the editor's controls are bound to.</summary>
    protected abstract void ReloadValue();

    /// <summary>
    /// The reset button. Goes through SetValue like any edit, so it re-evaluates the graph and can be undone.
    /// [RelayCommand] needs the class to be partial: the generator adds ResetCommand to it.
    /// </summary>
    [RelayCommand]
    private void Reset()
    {
        if (ResetValue())
        {
            Reload(); // the slider / text box / check box show the default again
        }
    }

    /// <summary>
    /// Writes the default value; true when it changed. Virtual for an editor whose change does more than setting the
    /// value (a Python node's ports: the code's process() follows them).
    /// </summary>
    protected virtual bool ResetValue() => SetValue(Descriptor.DefaultValue, nameof(IsDefault));

    protected object? GetValue() => Descriptor.GetValue(Node);

    /// <summary>The node changed without a new value (e.g. code approved): re-evaluate, like after an edit.</summary>
    protected void NotifyChanged() => _changed();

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
        OnPropertyChanged(nameof(IsDefault)); // may have changed with any edit
        _changed();
        return true;
    }
}
