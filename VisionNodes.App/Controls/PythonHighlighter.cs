using System;
using System.Collections.Generic;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace VisionNodes.App.Controls;

public enum PythonToken
{
    Plain,
    Keyword,
    String,
    Comment,
    Number,
    Function
}

/// <summary>
/// A small syntax highlighter for the generated scripts and the Python node's code editor: keywords, strings
/// (docstrings across lines too), comments, numbers and the names after "def". Not a full Python tokenizer.
/// </summary>
public static class PythonHighlighter
{
    /// <summary>The colours of the tokens (Plain: none - the theme's text colour), for a dark or a light background.</summary>
    public static IReadOnlyDictionary<PythonToken, IBrush> Colours(bool dark) => dark ? Dark : Light;

    private static readonly Dictionary<PythonToken, IBrush> Dark = new()
    {
        [PythonToken.Keyword] = Brush("#569CD6"), [PythonToken.String] = Brush("#CE9178"),
        [PythonToken.Comment] = Brush("#6A9955"), [PythonToken.Number] = Brush("#B5CEA8"),
        [PythonToken.Function] = Brush("#DCDCAA")
    };

    private static readonly Dictionary<PythonToken, IBrush> Light = new()
    {
        [PythonToken.Keyword] = Brush("#0000FF"), [PythonToken.String] = Brush("#A31515"),
        [PythonToken.Comment] = Brush("#008000"), [PythonToken.Number] = Brush("#098658"),
        [PythonToken.Function] = Brush("#795E26")
    };

    // Immutable brushes: shared by every window, from any thread.
    private static IBrush Brush(string colour) => new ImmutableSolidColorBrush(Color.Parse(colour));

    private static readonly HashSet<string> Keywords =
    [
        "False", "None", "True", "and", "as", "assert", "break", "class", "continue", "def", "del", "elif", "else",
        "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or",
        "pass", "raise", "return", "try", "while", "with", "yield"
    ];

    /// <summary>The pieces of every line (lines without their "\n").</summary>
    public static List<List<(string Text, PythonToken Kind)>> Highlight(string code)
    {
        var lines = new List<List<(string, PythonToken)>>();
        bool inDocstring = false;
        foreach (string line in code.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
        {
            var pieces = new List<(string, PythonToken)>();
            int i = 0;
            if (inDocstring)
            {
                int end = line.IndexOf("\"\"\"", System.StringComparison.Ordinal);
                if (end < 0)
                {
                    pieces.Add((line, PythonToken.String));
                    lines.Add(pieces);
                    continue;
                }
                pieces.Add((line[..(end + 3)], PythonToken.String));
                i = end + 3;
                inDocstring = false;
            }
            bool afterDef = false;
            while (i < line.Length)
            {
                char c = line[i];
                if (c == '#')
                {
                    pieces.Add((line[i..], PythonToken.Comment));
                    break;
                }
                if (line.AsSpan(i).StartsWith("\"\"\""))
                {
                    int end = line.IndexOf("\"\"\"", i + 3, System.StringComparison.Ordinal);
                    if (end < 0)
                    {
                        pieces.Add((line[i..], PythonToken.String));
                        inDocstring = true;
                        break;
                    }
                    pieces.Add((line[i..(end + 3)], PythonToken.String));
                    i = end + 3;
                    continue;
                }
                if (c is '"' or '\'' || (c is 'f' or 'r' && i + 1 < line.Length && line[i + 1] is '"' or '\''))
                {
                    int start = i;
                    char quote = c is '"' or '\'' ? c : line[i + 1];
                    i = c == quote ? i + 1 : i + 2;
                    while (i < line.Length && line[i] != quote)
                    {
                        i += line[i] == '\\' ? 2 : 1;
                    }
                    i = System.Math.Min(i + 1, line.Length);
                    pieces.Add((line[start..i], PythonToken.String));
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_'))
                    {
                        i++;
                    }
                    string word = line[start..i];
                    PythonToken kind = afterDef ? PythonToken.Function : Keywords.Contains(word) ? PythonToken.Keyword : PythonToken.Plain;
                    afterDef = word == "def";
                    pieces.Add((word, kind));
                    continue;
                }
                if (char.IsDigit(c))
                {
                    int start = i;
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '.'))
                    {
                        i++;
                    }
                    pieces.Add((line[start..i], PythonToken.Number));
                    continue;
                }
                pieces.Add((c.ToString(), PythonToken.Plain));
                i++;
            }
            lines.Add(pieces);
        }
        return lines;
    }
}
