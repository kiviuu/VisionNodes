using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using VisionNodes.App.Services;

namespace VisionNodes.App.Views;

/// <summary>
/// Name and description of a template or a saved Python node - when saving a new one, and when renaming.
/// </summary>
public partial class TemplateDetailsDialog : Window
{
    private static readonly IBrush WarningBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x30));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x50, 0x50));

    private readonly IReadOnlyCollection<string> _existingNames;
    private readonly bool _allowReplace;
    private readonly string? _ownName;
    private readonly DetailsTexts _texts;

    // The XAML previewer and the XAML loader need a parameterless constructor.
    public TemplateDetailsDialog() : this("Template", "", "", [], allowReplace: true, ownName: null, DetailsTexts.Template)
    {
    }

    public TemplateDetailsDialog(string title, string name, string description,
        IReadOnlyCollection<string> existingNames, bool allowReplace, string? ownName, DetailsTexts texts)
    {
        InitializeComponent();
        Title = title;
        _texts = texts;
        NameLabel.Text = texts.NameLabel;
        DescriptionLabel.Text = texts.DescriptionLabel;
        Footnote.Text = texts.Footnote;
        _existingNames = existingNames;
        _allowReplace = allowReplace;
        _ownName = ownName;
        OkButton.Content = allowReplace ? "Save" : "OK";
        NameBox.Text = name;
        DescriptionBox.Text = description;
        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
        Validate();
    }

    private void OnNameChanged(object? sender, TextChangedEventArgs e) => Validate();

    /// <summary>
    /// Checks the name as it is typed: the OK button works only for a valid name, and a note says what
    /// happens (replace) or what is wrong (empty, too long, taken) - before the user presses anything.
    /// </summary>
    private void Validate()
    {
        string name = (NameBox.Text ?? "").Trim();
        bool taken = _existingNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                     && !string.Equals(name, _ownName, StringComparison.OrdinalIgnoreCase);

        (string? note, IBrush? brush, bool ok) = name switch
        {
            "" => ((string?)null, (IBrush?)null, false),
            _ when name.Length > _texts.MaxNameLength => ($"At most {_texts.MaxNameLength} characters.", ErrorBrush, false),
            _ when taken && _allowReplace => ($"A {_texts.Thing} with this name exists - it will be REPLACED.", WarningBrush, true),
            _ when taken => ($"Another {_texts.Thing} already has this name.", ErrorBrush, false),
            _ => (null, null, true)
        };

        NameNote.Text = note;
        NameNote.Foreground = brush;
        NameNote.IsVisible = note is not null;
        OkButton.IsEnabled = ok;
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        if (OkButton.IsEnabled) // a disabled button is not clicked anyway - only a safety net
        {
            Close(new TemplateDetails((NameBox.Text ?? "").Trim(), (DescriptionBox.Text ?? "").Trim()));
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
