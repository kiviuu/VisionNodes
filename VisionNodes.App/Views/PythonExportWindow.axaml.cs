using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using VisionNodes.App.Services;
using VisionNodes.App.Controls;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Views;

/// <summary>Shows the exported script with syntax colours, line numbers and the "may differ" lines highlighted.</summary>
public partial class PythonExportWindow : Window
{
    private PythonExportViewModel? _export;

    public PythonExportWindow()
    {
        InitializeComponent();
        // Light or dark: the colours follow the theme the window actually shows.
        ActualThemeVariantChanged += (_, _) => ShowCode();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_export is not null)
        {
            _export.PropertyChanged -= OnExportChanged;
        }
        _export = DataContext as PythonExportViewModel;
        if (_export is not null)
        {
            _export.PropertyChanged += OnExportChanged;
        }
        ShowCode();
    }

    private void OnExportChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PythonExportViewModel.Code) or nameof(PythonExportViewModel.MayDifferLines))
        {
            ShowCode();
        }
    }

    /// <summary>
    /// Builds the coloured text: one Run per token, a LineBreak per line. Runs of a "may differ" line get an orange
    /// background - SelectableTextBlock keeps all of it selectable and copyable as plain text.
    /// </summary>
    private void ShowCode()
    {
        if (_export is null)
        {
            return;
        }
        IReadOnlyDictionary<PythonToken, IBrush> colours = PythonHighlighter.Colours(ThemeService.IsDark(ActualThemeVariant)); // High contrast too
        IBrush mayDiffer = new SolidColorBrush(Color.FromArgb(0x50, 0xF0, 0x88, 0x3E));
        var highlighted = new HashSet<int>(_export.MayDifferLines.SelectMany(r => Enumerable.Range(r.First, r.Last - r.First + 1)));

        List<List<(string Text, PythonToken Kind)>> lines = PythonHighlighter.Highlight(_export.Code);
        var inlines = new InlineCollection();
        for (int i = 0; i < lines.Count; i++)
        {
            bool marked = highlighted.Contains(i + 1);
            if (lines[i].Count == 0 && marked)
            {
                inlines.Add(new Run(" ") { Background = mayDiffer });
            }
            foreach ((string text, PythonToken kind) in lines[i])
            {
                var run = new Run(text);
                if (colours.TryGetValue(kind, out IBrush? colour))
                {
                    run.Foreground = colour;
                }
                if (marked)
                {
                    run.Background = mayDiffer;
                }
                inlines.Add(run);
            }
            if (i < lines.Count - 1)
            {
                inlines.Add(new LineBreak());
            }
        }
        CodeText.Inlines = inlines;
        LineNumbers.Text = string.Join("\n", Enumerable.Range(1, lines.Count));
    }
}
