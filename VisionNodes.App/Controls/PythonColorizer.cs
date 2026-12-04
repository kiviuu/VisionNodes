using System;
using System.Collections.Generic;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace VisionNodes.App.Controls;

/// <summary>
/// Colours Python in AvaloniaEdit with the app's own <see cref="PythonHighlighter"/> - the same colours as the Python
/// export window, for a light or a dark theme (AvaloniaEdit's built-in Python colours are made for a light background).
/// </summary>
/// <remarks>
/// AvaloniaEdit asks for one line at a time, but a line's colours depend on the lines above it (a docstring may span
/// several). So the whole text is highlighted once per version of the document and the lines are taken from that -
/// a node's code is short, and this runs once per keystroke, not once per drawn line.
/// </remarks>
public sealed class PythonColorizer : DocumentColorizingTransformer
{
    private ITextSourceVersion? _version;
    private List<List<(string Text, PythonToken Kind)>> _lines = [];

    /// <summary>Set when the theme changes; the editor must then be redrawn (TextArea.TextView.Redraw).</summary>
    public bool Dark { get; set; }

    protected override void ColorizeLine(DocumentLine line)
    {
        TextDocument document = CurrentContext.Document;
        if (_version is null || !_version.Equals(document.Version))
        {
            _lines = PythonHighlighter.Highlight(document.Text);
            _version = document.Version;
        }
        if (line.LineNumber > _lines.Count)
        {
            return; // trailing empty lines: the highlighter leaves them out
        }
        IReadOnlyDictionary<PythonToken, IBrush> colours = PythonHighlighter.Colours(Dark);
        int offset = line.Offset;
        foreach ((string text, PythonToken kind) in _lines[line.LineNumber - 1])
        {
            // Clamped to the line: a piece never reaches into the next one (ChangeLinePart would throw).
            int start = Math.Min(offset, line.EndOffset);
            int end = Math.Min(offset + text.Length, line.EndOffset);
            if (end > start && colours.TryGetValue(kind, out IBrush? colour))
            {
                ChangeLinePart(start, end, element => element.TextRunProperties.SetForegroundBrush(colour));
            }
            offset += text.Length;
        }
    }
}
