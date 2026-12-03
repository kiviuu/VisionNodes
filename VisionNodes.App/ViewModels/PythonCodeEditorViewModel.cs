using System;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.ViewModels.Editor;
using VisionNodes.App.ViewModels.Parameters;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Nodes.Scripting;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// The large code editor of one Python node: the code (a draft until applied), the approval of foreign code, and the
/// node's latest result - what it printed, or its error with the line it failed on.
/// </summary>
/// <remarks>
/// <para>
/// Everything about the code itself goes through the node's <see cref="CodeParameterViewModel"/> - the same object the
/// parameter panel uses: applying the draft is setting its Text, so the approval rules (typing into approved code
/// approves the change, editing foreign code does not) live in ONE place.
/// </para>
/// <para>
/// The window is modal: while it is open the node's ViewModels cannot be rebuilt under it (no undo, no signature
/// change, no other level), and the node's outcome still arrives - the graph is computed behind the window.
/// </para>
/// </remarks>
public sealed partial class PythonCodeEditorViewModel : ViewModelBase, IDisposable
{
    public PythonCodeEditorViewModel(NodeViewModel node, CodeParameterViewModel code)
    {
        Node = node;
        Code = code;
        Draft = code.Text ?? "";
        Node.PropertyChanged += OnNodeChanged;
    }

    public NodeViewModel Node { get; }

    /// <summary>The node's Code parameter: its text, approval state and Approve command.</summary>
    public CodeParameterViewModel Code { get; }

    public string Title => $"Python code - {Node.Title}";

    /// <summary>"Ports: image: Image -> result: Image" - what process() gets and returns (edited in the parameters).</summary>
    public string SignatureText => Node.Node is PythonNode python ? $"Ports: {python.Signature}" : "";

    /// <summary>The editor's text. The view keeps it current; it reaches the node only by <see cref="Apply"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnappliedChanges))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial string Draft { get; set; }

    /// <summary>
    /// The draft differs from the node's code. Line endings do not count: the editor may write "\r\n" - a change of
    /// line endings alone must not count as an edit (an approval belongs to the exact text).
    /// </summary>
    public bool HasUnappliedChanges => Normalize(Draft) != Normalize(Code.Text ?? "");

    /// <summary>Writes the draft into the node: it is computed again (and, for approved code, stays approved).</summary>
    [RelayCommand(CanExecute = nameof(HasUnappliedChanges))]
    public void Apply()
    {
        if (!HasUnappliedChanges)
        {
            return;
        }
        Code.Text = Normalize(Draft);
        OnPropertyChanged(nameof(HasUnappliedChanges));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    // ---- the node's latest result ----

    /// <summary>"Failed", "Computed", ... - what the result pane's heading says.</summary>
    public string ResultTitle => Node.Status switch
    {
        NodeStatus.Failed => "The node failed",
        NodeStatus.Succeeded => Node.Message is null ? "Computed - nothing printed" : "Computed",
        NodeStatus.Skipped => "Not computed",
        NodeStatus.Bypassed => "Bypassed",
        _ => "Not computed yet"
    };

    /// <summary>The node's message: what the code printed, or the error with the traceback.</summary>
    public string ResultText => Node.Message ?? "";

    public bool IsFailed => Node.Status == NodeStatus.Failed;

    /// <summary>The line of the code the error points at (the last frame of the user's code), or null.</summary>
    public int? ErrorLine => IsFailed ? PythonNode.LineOfError(Node.Message) : null;

    public bool HasErrorLine => ErrorLine is not null;

    public string GoToErrorText => ErrorLine is { } line ? $"Go to line {line}" : "";

    private void OnNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NodeViewModel.Message) or nameof(NodeViewModel.Status))
        {
            OnPropertyChanged(nameof(ResultTitle));
            OnPropertyChanged(nameof(ResultText));
            OnPropertyChanged(nameof(IsFailed));
            OnPropertyChanged(nameof(ErrorLine));
            OnPropertyChanged(nameof(HasErrorLine));
            OnPropertyChanged(nameof(GoToErrorText));
        }
        else if (e.PropertyName == nameof(NodeViewModel.Title))
        {
            OnPropertyChanged(nameof(Title));
        }
    }

    private static string Normalize(string text) => text.ReplaceLineEndings("\n");

    public void Dispose() => Node.PropertyChanged -= OnNodeChanged;
}
