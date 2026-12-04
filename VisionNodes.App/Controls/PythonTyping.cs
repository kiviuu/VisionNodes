using System.Linq;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Document;

namespace VisionNodes.App.Controls;

/// <summary>
/// What a Python editor does while you type, for an AvaloniaEdit <see cref="TextEditor"/>: a new block after a line
/// ending with ":", and brackets and quotes that close themselves.
/// </summary>
/// <remarks>
/// <para>
/// AvaloniaEdit raises TextEntering BEFORE a typed character is inserted (handling it cancels the insertion) and
/// TextEntered AFTER. Overtyping and wrapping a selection replace the insertion (TextEntering); adding the closing
/// character and the indentation follow it (TextEntered). Backspace is a key, not text: it is caught as a key.
/// </para>
/// <para>
/// The rules are those of most code editors - and deliberately cautious: a closing character is added only where
/// nothing follows that it could belong to (end of line, space, another closing bracket), so typing inside existing
/// code does not scatter brackets around it.
/// </para>
/// </remarks>
public sealed class PythonTyping
{
    private readonly TextEditor _editor;

    private PythonTyping(TextEditor editor)
    {
        _editor = editor;
        editor.TextArea.TextEntering += OnTextEntering;
        editor.TextArea.TextEntered += OnTextEntered;
        // Tunnel: the key reaches this handler before AvaloniaEdit deletes one character.
        editor.TextArea.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Gives the editor Python's typing rules (for as long as the editor lives).</summary>
    public static void Attach(TextEditor editor) => _ = new PythonTyping(editor);

    private static char? ClosingOf(char c) => c switch
    {
        '(' => ')',
        '[' => ']',
        '{' => '}',
        '"' => '"',
        '\'' => '\'',
        _ => null
    };

    private TextDocument Document => _editor.Document;

    private int Caret => _editor.CaretOffset;

    private char? CharAt(int offset) => offset >= 0 && offset < Document.TextLength ? Document.GetCharAt(offset) : null;

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not { Length: 1 } text)
        {
            return;
        }
        char c = text[0];

        // A selection and an opening character: the selection is put in brackets (or quotes) and stays selected.
        if (_editor.SelectionLength > 0 && ClosingOf(c) is { } close)
        {
            int start = _editor.SelectionStart;
            string selected = _editor.SelectedText;
            Document.Replace(start, selected.Length, c + selected + close);
            _editor.Select(start + 1, selected.Length);
            e.Handled = true;
            return;
        }

        // A closing character typed right before the same one (the one added automatically): step over it.
        if (c is ')' or ']' or '}' or '"' or '\'' && _editor.SelectionLength == 0 && CharAt(Caret) == c)
        {
            _editor.CaretOffset = Caret + 1;
            e.Handled = true;
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text is "\n" or "\r\n" or "\r")
        {
            IndentNewBlock();
        }
        else if (e.Text is { Length: 1 } text && ClosingOf(text[0]) is { } close && ShouldClose(text[0]))
        {
            int caret = Caret;
            Document.Insert(caret, close.ToString());
            _editor.CaretOffset = caret; // between the two: where an insertion AT the caret leaves it is not ours to guess
        }
    }

    /// <summary>
    /// Whether the character just typed (now before the caret) gets its closing one: only where nothing follows that
    /// the pair could swallow; quotes not after a letter or digit (don't, x') except a string prefix (f"...", rb'...),
    /// and not after the same quote (the third of a """ docstring is the user's).
    /// </summary>
    private bool ShouldClose(char typed)
    {
        char? next = CharAt(Caret);
        if (next is { } n && !char.IsWhiteSpace(n) && n is not (')' or ']' or '}' or ':' or ',' or ';'))
        {
            return false;
        }
        if (typed is '"' or '\'')
        {
            int before = Caret - 2; // the character before the quote just typed
            if (CharAt(before) == typed)
            {
                return false;
            }
            int wordStart = before;
            while (CharAt(wordStart) is { } w && (char.IsLetterOrDigit(w) || w == '_'))
            {
                wordStart--;
            }
            string word = before >= wordStart + 1 ? Document.GetText(wordStart + 1, before - wordStart) : "";
            return word.Length == 0 || StringPrefixes.Contains(word.ToLowerInvariant());
        }
        return true;
    }

    private static readonly string[] StringPrefixes = ["f", "r", "b", "u", "rb", "br", "fr", "rf"];

    /// <summary>
    /// After Enter: AvaloniaEdit has already copied the previous line's indentation; a line ending with ":" (def, if,
    /// for, ...) opens a block, so one more level is added - as in every Python editor.
    /// </summary>
    private void IndentNewBlock()
    {
        DocumentLine? previous = Document.GetLineByOffset(Caret).PreviousLine;
        if (previous is null)
        {
            return;
        }
        string text = Document.GetText(previous).Trim();
        if (text.EndsWith(':') && !text.StartsWith('#'))
        {
            int caret = Caret;
            Document.Insert(caret, "    ");
            _editor.CaretOffset = caret + 4;
        }
    }

    /// <summary>Backspace between an empty pair - (), [], {}, "", '' - removes both.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Back || e.KeyModifiers != KeyModifiers.None || _editor.SelectionLength > 0)
        {
            return;
        }
        if (CharAt(Caret - 1) is { } open && ClosingOf(open) is { } close && CharAt(Caret) == close)
        {
            Document.Remove(Caret - 1, 2);
            e.Handled = true;
        }
    }
}
