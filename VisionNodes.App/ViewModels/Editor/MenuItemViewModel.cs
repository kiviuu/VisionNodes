using System.Collections.Generic;
using System.Windows.Input;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>
/// One entry of a menu built from data: either a submenu (<see cref="Items"/>) or an action
/// (<see cref="Command"/> + <see cref="CommandParameter"/>).
/// </summary>
/// <remarks>
/// Avalonia's MenuItem can show any object; a style in the view maps these properties onto it.
/// This is how a menu that depends on runtime data (here: the registered node types) is built
/// without writing MenuItems by hand.
/// </remarks>
public sealed class MenuItemViewModel(string header, IReadOnlyList<MenuItemViewModel>? items = null,
    ICommand? command = null, object? commandParameter = null)
{
    public string Header { get; } = header;

    public IReadOnlyList<MenuItemViewModel>? Items { get; } = items;

    public ICommand? Command { get; } = command;

    public object? CommandParameter { get; } = commandParameter;
}
