using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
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
/// The window is modal: nothing else can rebuild the node's ViewModels under it (no undo, no other level), and the
/// node's outcome still arrives - the graph is computed behind the window. The one rebuild it causes itself - an
/// example with other ports - is followed by finding the node's NEW ViewModel (<see cref="Rebind"/>).
/// </para>
/// </remarks>
public sealed partial class PythonCodeEditorViewModel : ViewModelBase, IDisposable
{
    private readonly Func<Guid, NodeViewModel?> _find;

    /// <param name="find">The node's current ViewModel by the node's id (a changed signature replaces it).</param>
    public PythonCodeEditorViewModel(NodeViewModel node, CodeParameterViewModel code, Func<Guid, NodeViewModel?> find)
    {
        _find = find;
        Node = node;
        Code = code;
        Draft = code.Text ?? "";
        Node.PropertyChanged += OnNodeChanged;
    }

    public NodeViewModel Node { get; private set; }

    /// <summary>The node's Code parameter: its text, approval state and Approve command.</summary>
    public CodeParameterViewModel Code { get; private set; }

    /// <summary>Asks the user (title, message, confirm button) - set by the window, which owns the dialog.</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>The editor must show <see cref="Draft"/> anew (an example replaced the code).</summary>
    public event EventHandler? DraftReplaced;

    // ---- examples ----

    public IReadOnlyList<PythonExample> Examples => PythonExamples.All;

    /// <summary>
    /// Replaces the node's ports and code with an example, and its variables' values with the example's own. Asks
    /// first when the code is the user's own work (not the default, not an example); Ctrl+Z in the editor brings it back.
    /// </summary>
    [RelayCommand]
    private async Task UseExampleAsync(PythonExample example)
    {
        string current = Normalize(Draft);
        bool own = current.Trim().Length > 0 && current != Normalize(PythonNode.DefaultCode) && !PythonExamples.IsExample(current);
        if (own && Confirm is { } confirm && !await confirm("Use an example",
                $"Replace the code and the ports of this node with the example '{example.Name}'?\n\nYour code is replaced - " +
                "Ctrl+Z in the main window brings it back.", "Replace"))
        {
            return;
        }
        Guid id = Node.Node.Id;
        Code.Text = Normalize(example.Code);
        // The ports: a new signature rebuilds the node's ViewModel (other connectors) - find the new one.
        Node.Parameters.OfType<TextParameterViewModel>().FirstOrDefault(p => p.ParameterName == nameof(PythonNode.Signature))
            ?.Text = example.Signature;
        Rebind(_find(id));
        // Values set for the previous code mean nothing for the example: its own values.
        Node.Parameters.OfType<CodeVariablesParameterViewModel>().FirstOrDefault()?.ResetCommand.Execute(null);
        Draft = Normalize(example.Code);
        DraftReplaced?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(SignatureText));
    }

    /// <summary>Follows the node to its new ViewModel (after its ports were rebuilt).</summary>
    private void Rebind(NodeViewModel? node)
    {
        if (node is null || ReferenceEquals(node, Node) ||
            node.Parameters.OfType<CodeParameterViewModel>().FirstOrDefault() is not { } code)
        {
            return;
        }
        Node.PropertyChanged -= OnNodeChanged;
        Node = node;
        Code = code;
        Node.PropertyChanged += OnNodeChanged;
        OnPropertyChanged(nameof(Node));
        OnPropertyChanged(nameof(Code));
        OnNodeChanged(this, new PropertyChangedEventArgs(nameof(NodeViewModel.Message)));
    }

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
