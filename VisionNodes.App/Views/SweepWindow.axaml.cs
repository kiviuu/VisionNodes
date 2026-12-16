using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>The sweep window; builds the result table's columns from the ViewModel (like TablePreview).</summary>
public partial class SweepWindow : Window
{
    private readonly List<Button> _headers = new();
    private SweepViewModel? _viewModel;

    public SweepWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
        _viewModel = DataContext as SweepViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        BuildColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SweepViewModel.Columns))
        {
            BuildColumns();
        }
        else if (e.PropertyName is nameof(SweepViewModel.SortColumn) or nameof(SweepViewModel.SortDescending) && _viewModel is { } viewModel)
        {
            for (int i = 0; i < _headers.Count; i++)
            {
                _headers[i].Content = viewModel.HeaderOf(i);
            }
        }
    }

    private void BuildColumns()
    {
        Table.Columns.Clear();
        _headers.Clear();
        if (_viewModel is not { } viewModel || viewModel.Columns.Count == 0)
        {
            return;
        }

        // First column: Apply - the row's values into the graph (the cell template is a button bound to the row).
        Table.Columns.Add(new TableViewColumn
        {
            Header = "",
            Width = new GridLength(72),
            CellTemplate = new FuncDataTemplate<SweepRowViewModel>((row, _) => new Button
            {
                Content = "Apply",
                Padding = new Thickness(8, 0),
                Command = viewModel.ApplyCommand,
                CommandParameter = row
            })
        });
        for (int i = 0; i < viewModel.Columns.Count; i++)
        {
            // Header = a flat button: clicking it sorts by the column, again reverses (SortByCommand(i)).
            var header = new Button
            {
                Content = viewModel.HeaderOf(i),
                Command = viewModel.SortByCommand,
                CommandParameter = i,
                Background = Brushes.Transparent,
                Padding = new Thickness(4, 2),
                FontWeight = FontWeight.SemiBold
            };
            // The header is shortened ("F1"); the full name says which node it comes from.
            if (i < viewModel.ColumnTips.Count && viewModel.ColumnTips[i] != viewModel.Columns[i])
            {
                ToolTip.SetTip(header, viewModel.ColumnTips[i]);
            }
            _headers.Add(header);
            // A fixed width, not the default star: a graph easily gives 40+ numbers, and star columns share the
            // window's width - every header and value would be cut to "...". Auto does not help either (TableView
            // does not size a column to its content). So: wide enough for the header with its sort arrow, or for
            // a number of ~10 characters, and the table scrolls sideways.
            int characters = Math.Max(viewModel.Columns[i].Length + 2, 10);
            Table.Columns.Add(new TableViewColumn
            {
                Header = header,
                Binding = new Binding($"Cells[{i}]"), // by index: resolved at runtime (see TablePreview)
                HorizontalContentAlignment = HorizontalAlignment.Right,
                Width = new GridLength(Math.Clamp(characters * 7.5 + 20, 80, 260))
            });
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
