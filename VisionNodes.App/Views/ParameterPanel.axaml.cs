using System.ComponentModel;
using System;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using VisionNodes.App.ViewModels.Parameters;

namespace VisionNodes.App.Views;

/// <summary>Parameter editors of the selected pipeline step (see ParameterPanel.axaml).</summary>
public partial class ParameterPanel : UserControl
{
    public ParameterPanel()
    {
        // Generated from ParameterPanel.axaml by Avalonia's source generator: builds the controls.
        InitializeComponent();
        // Tunnel: the key reaches this handler BEFORE the TextBox - which would otherwise use Tab to move the focus.
        AddHandler(KeyDownEvent, OnCodeKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// In a code editor (TextBox.code): Tab inserts 4 spaces - Python's indentation, and a real tab mixed with spaces is
    /// an error there; Ctrl+Enter applies the code without leaving the box.
    /// </summary>
    private void OnCodeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not TextBox box || !box.Classes.Contains("code"))
        {
            return;
        }
        if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None)
        {
            int start = Math.Min(box.SelectionStart, box.SelectionEnd);
            int end = Math.Max(box.SelectionStart, box.SelectionEnd);
            string text = box.Text ?? "";
            box.Text = text[..start] + "    " + text[end..];
            box.CaretIndex = start + 4;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            // The binding writes on LostFocus; this writes now.
            BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
        }
    }

    /// <summary>
    /// A parameter's right-click menu is about to open: rebuild its items (a parameter may have been shown on a
    /// group meanwhile), and do not open an empty menu - most parameters have nothing to offer outside groups.
    /// </summary>
    /// <remarks>
    /// Opening is a CancelEventHandler: setting e.Cancel stops the menu before it appears. The menu's
    /// DataContext is the parameter's ViewModel, inherited from the row it is attached to.
    /// </remarks>
    private void OnParameterMenuOpening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu { DataContext: ParameterViewModel parameter })
        {
            e.Cancel = true;
            return;
        }
        parameter.RefreshMenu();
        e.Cancel = parameter.MenuItems.Count == 0;
    }
}
