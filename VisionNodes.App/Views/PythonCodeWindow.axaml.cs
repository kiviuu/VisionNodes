using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaloniaEdit.Document;
using VisionNodes.App.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.Core.Nodes.Scripting;

namespace VisionNodes.App.Views;

/// <summary>
/// The Python node's code editor window (see PythonCodeWindow.axaml). The code-behind does what bindings cannot:
/// AvaloniaEdit's text is a document, not a bindable property - it is copied into the ViewModel's Draft here.
/// </summary>
public partial class PythonCodeWindow : Window
{
    private readonly PythonColorizer _colorizer = new();
    private PythonCodeEditorViewModel? _editor;

    public PythonCodeWindow()
    {
        InitializeComponent();

        // Python's indentation: Tab inserts spaces up to the next multiple of 4 (a real tab mixed with spaces is an
        // error in Python); Shift+Tab un-indents the selected lines (AvaloniaEdit's own).
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 4;
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.EnableHyperlinks = false; // a click on a URL in a comment must not open a browser
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.TextArea.TextView.LineTransformers.Add(_colorizer);
        PythonTyping.Attach(Editor); // a new block after ":", brackets and quotes that close themselves
        Editor.TextChanged += (_, _) =>
        {
            if (_editor is not null)
            {
                _editor.Draft = Editor.Text;
            }
        };

        // Light or dark: the colours follow the theme the window actually shows.
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();

        // Tunnel: these keys reach the window before the editor (which would insert a new line for Ctrl+Enter).
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => Editor.Focus();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_editor is not null)
        {
            _editor.DraftReplaced -= OnDraftReplaced;
        }
        _editor = DataContext as PythonCodeEditorViewModel;
        if (_editor is null)
        {
            return;
        }
        // A fresh document: no undo history reaching back into another node's code.
        Editor.Document = new TextDocument(_editor.Draft);
        _editor.DraftReplaced += OnDraftReplaced;
        // The dialog belongs to this window: the question appears above the editor, not above the main window.
        _editor.Confirm = async (title, message, confirmText) =>
            await new ConfirmDialog(title, message, confirmText).ShowDialog<bool?>(this) == true;

        var menu = new MenuFlyout();
        foreach (PythonExample example in _editor.Examples)
        {
            var item = new MenuItem { Header = example.Name, Command = _editor.UseExampleCommand, CommandParameter = example };
            ToolTip.SetTip(item, $"{example.Description}\nPorts: {example.Signature}");
            menu.Items.Add(item);
        }
        ExamplesButton.Flyout = menu;
    }

    /// <summary>An example replaced the code: the editor shows it (Ctrl+Z here does not go back - the main window's does).</summary>
    private void OnDraftReplaced(object? sender, EventArgs e)
    {
        if (_editor is not null)
        {
            Editor.Document = new TextDocument(_editor.Draft);
        }
    }

    private void ApplyTheme()
    {
        _colorizer.Dark = ActualThemeVariant == ThemeVariant.Dark;
        Editor.TextArea.TextView.Redraw();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (control && e.Key is Key.Enter or Key.S)
        {
            _editor?.Apply();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !Editor.TextArea.IsKeyboardFocusWithin)
        {
            Close();
            e.Handled = true;
        }
    }

    /// <summary>Jumps to the line the error points at and selects it.</summary>
    private void OnGoToErrorLine(object? sender, RoutedEventArgs e)
    {
        if (_editor?.ErrorLine is not { } number || Editor.Document.LineCount == 0)
        {
            return;
        }
        DocumentLine line = Editor.Document.GetLineByNumber(Math.Clamp(number, 1, Editor.Document.LineCount));
        Editor.Select(line.Offset, line.Length);
        Editor.ScrollToLine(line.LineNumber);
        Editor.Focus();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Closing applies what is not applied yet - as leaving the code box in the parameter panel does.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _editor?.Apply();
        base.OnClosing(e);
    } // the ViewModel is disposed by whoever created it (EditorViewModel), not by the window
}
