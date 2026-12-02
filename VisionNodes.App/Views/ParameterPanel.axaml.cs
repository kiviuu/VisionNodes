using System.ComponentModel;
using Avalonia.Controls;
using VisionNodes.App.ViewModels.Parameters;

namespace VisionNodes.App.Views;

/// <summary>Parameter editors of the selected pipeline step (see ParameterPanel.axaml).</summary>
public partial class ParameterPanel : UserControl
{
    public ParameterPanel()
    {
        // Generated from ParameterPanel.axaml by Avalonia's source generator: builds the controls.
        InitializeComponent();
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
