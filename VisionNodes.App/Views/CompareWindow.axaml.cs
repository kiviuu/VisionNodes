using System;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>The live comparison of a Compare node's inputs; all content comes from <see cref="CompareViewModel"/>.</summary>
public partial class CompareWindow : Window
{
    public CompareWindow()
    {
        InitializeComponent();
    }

    /// <summary>Closed (X button, or the main window closing): the editor stops feeding it and frees its images.</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        (DataContext as CompareViewModel)?.NotifyClosed();
    }
}
