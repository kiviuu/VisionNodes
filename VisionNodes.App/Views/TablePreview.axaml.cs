using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using VisionNodes.App.ViewModels.Editor;

namespace VisionNodes.App.Views;

/// <summary>Shows a TablePreviewViewModel; builds the TableView's columns from the data.</summary>
public partial class TablePreview : UserControl
{
    private readonly List<Button> _headers = new();
    private TablePreviewViewModel? _viewModel;

    public TablePreview()
    {
        InitializeComponent();
    }

    /// <summary>A new table (another node, or recomputed): new columns, and listen to its sorting.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged; // never keep a dead ViewModel alive
        }
        _viewModel = DataContext as TablePreviewViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        BuildColumns();
    }

    private void BuildColumns()
    {
        Table.Columns.Clear();
        _headers.Clear();
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        for (int i = 0; i < viewModel.Columns.Count; i++)
        {
            // The header is a flat button: clicking it sorts by this column (SortByCommand(i)).
            var header = new Button
            {
                Content = viewModel.HeaderOf(i),
                Command = viewModel.SortByCommand,
                CommandParameter = i,
                Background = Brushes.Transparent,
                Padding = new Thickness(4, 2),
                FontWeight = FontWeight.SemiBold
            };
            _headers.Add(header);

            Table.Columns.Add(new TableViewColumn
            {
                Header = header,
                // A binding written in code: "Cells[i]" = the i-th text of the row (TableRowViewModel.Cells).
                // XAML bindings are compiled; this one is resolved by reflection at runtime, which is
                // what a path built from a number needs.
                Binding = new Binding($"Cells[{i}]"),
                HorizontalContentAlignment = HorizontalAlignment.Right // numbers line up by their last digit
            });
        }
    }

    /// <summary>Sorting changed: only the arrows in the headers change; the columns (and their widths) stay.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TablePreviewViewModel.SortColumn) or nameof(TablePreviewViewModel.SortDescending)
            && _viewModel is { } viewModel)
        {
            for (int i = 0; i < _headers.Count; i++)
            {
                _headers[i].Content = viewModel.HeaderOf(i);
            }
        }
    }
}
