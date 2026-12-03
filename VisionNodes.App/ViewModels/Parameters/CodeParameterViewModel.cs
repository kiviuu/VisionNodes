using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;

namespace VisionNodes.App.ViewModels.Parameters;

/// <summary>
/// A Python node's code: a large editor, and - for code that is not approved - the review: a warning, a "read the whole
/// code" box and the Approve button.
/// </summary>
/// <remarks>
/// <para>
/// When code is approved (see PythonNode.IsApproved and the help page "Python nodes: security and risks"):
/// </para>
/// <list type="bullet">
/// <item>the app's default code always;</item>
/// <item>code the user types: an edit of APPROVED code is approved too - the user wrote the change;</item>
/// <item>NOT an edit of unapproved code: one changed character must not turn foreign code into "mine" - the rest of it
/// was still never reviewed. Such code needs the Approve button like before.</item>
/// </list>
/// <para>
/// The approval is stored before the new code is written into the node: the evaluation that the change starts already
/// finds it approved.
/// </para>
/// </remarks>
public sealed partial class CodeParameterViewModel(Node node, ParameterDescriptor descriptor, Action changed)
    : ParameterViewModel(node, descriptor, changed)
{
    public string? Text
    {
        get => (string?)GetValue();
        set
        {
            if (value is not null && IsApproved && value != Text)
            {
                TryApprove(value); // typed by the user into approved code: theirs
            }
            SetValue(value);
            RefreshApproval();
        }
    }

    public bool IsApproved => PythonNode.IsApproved(Text ?? "", PythonNode.Runtime);

    /// <summary>
    /// Opens the large editor window for this code - set by the editor when it creates the node's ViewModel (a
    /// parameter does not know the node's ViewModel or the window services). Null: no button.
    /// </summary>
    public Func<CodeParameterViewModel, Task>? OpenEditor
    {
        get;
        set
        {
            field = value;
            OpenEditorWindowCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanOpenEditor => OpenEditor is not null;

    [RelayCommand(CanExecute = nameof(CanOpenEditor))]
    private Task OpenEditorWindowAsync() => OpenEditor?.Invoke(this) ?? Task.CompletedTask;

    public bool NeedsApproval => !IsApproved;

    /// <summary>"42 lines, 1,830 characters" - how much there is to read (long code can hide something at its end).</summary>
    public string CodeSummary
    {
        get
        {
            string text = Text ?? "";
            int lines = text.Count(c => c == '\n') + 1;
            return $"{lines} line{(lines == 1 ? "" : "s")}, {text.Length:N0} characters - read all of it, to the end.";
        }
    }

    /// <summary>The "I have read the whole code" box: Approve works only when it is ticked.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    public partial bool HasReadCode { get; set; }

    /// <summary>Why the approval could not be stored, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasApprovalProblem))]
    public partial string? ApprovalProblem { get; set; }

    public bool HasApprovalProblem => ApprovalProblem is not null;

    /// <summary>The user reviewed the code and approves exactly this text: it runs from now on (also in batch runs).</summary>
    [RelayCommand(CanExecute = nameof(HasReadCode))]
    private void Approve()
    {
        if (Text is not { } code || !TryApprove(code))
        {
            return;
        }
        AppLog.Info($"Python node: code approved after review ({code.Length} characters)");
        Node.Invalidate();   // computed (and failed) before: compute again
        NotifyChanged();
        HasReadCode = false;
        RefreshApproval();
    }

    private bool TryApprove(string code)
    {
        if (PythonNode.Runtime is not { } runtime)
        {
            ApprovalProblem = "Python nodes are not available in this app.";
            return false;
        }
        try
        {
            runtime.Trust.Trust(code);
            ApprovalProblem = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ApprovalProblem = $"The approval could not be saved: {ex.Message}";
            return false;
        }
    }

    private void RefreshApproval()
    {
        OnPropertyChanged(nameof(IsApproved));
        OnPropertyChanged(nameof(NeedsApproval));
        OnPropertyChanged(nameof(CodeSummary));
    }

    protected override void ReloadValue()
    {
        OnPropertyChanged(nameof(Text));
        RefreshApproval();
    }
}
