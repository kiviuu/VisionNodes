using System.Collections.Generic;
using System.Threading.Tasks;
using VisionNodes.App.ViewModels;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Templates;

namespace VisionNodes.App.Services;

/// <summary>What the template name dialog returns.</summary>
public sealed record TemplateDetails(string Name, string Description);

/// <summary>
/// The words of the name / description dialog: it serves templates and saved Python nodes - the same two fields and
/// rules, only the labels and the longest name differ.
/// </summary>
/// <param name="Thing">What is named, for the notes: "template", "Python node".</param>
public sealed record DetailsTexts(string NameLabel, string DescriptionLabel, string Footnote, string Thing, int MaxNameLength)
{
    public static readonly DetailsTexts Template = new(
        "Name (shown in the Templates menu and as the frame's title)",
        "Description (what it does, what to connect)",
        "File and folder paths of the nodes are not stored - only the nodes, their parameters and the wires between them.",
        "template", TemplateFactory.MaxNameLength);

    public static readonly DetailsTexts PythonNode = new(
        "Name (shown in the palette under Scripting and in the node's header)",
        "Description (what it does - the palette shows it as a tooltip)",
        "Stored: the ports, the code and the values of its variables. The code runs on a new computer only after it is approved there.",
        "Python node", PythonNodeLibrary.MaxNameLength);
}

/// <summary>The template dialogs as seen by ViewModels (same idea as <see cref="IFileDialogService"/>).</summary>
public interface ITemplateDialogService
{
    /// <summary>
    /// Asks for a template's name and description; null = cancelled.
    /// </summary>
    /// <param name="existingNames">The user's templates. A name among them is flagged in the dialog.</param>
    /// <param name="allowReplace">
    /// True when saving: an existing name may be chosen - that template is then replaced (the dialog says so).
    /// False when renaming: another template's name is not allowed.
    /// </param>
    /// <param name="ownName">When renaming: the template's current name, which is of course not a conflict.</param>
    /// <param name="texts">The dialog's labels; null: those of a template.</param>
    Task<TemplateDetails?> AskDetailsAsync(string title, string name, string description,
        IReadOnlyCollection<string> existingNames, bool allowReplace, string? ownName = null, DetailsTexts? texts = null);

    /// <summary>A yes / no question; true = the user confirmed with <paramref name="confirmText"/>.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>Shows the "My templates" window (modal) until the user closes it.</summary>
    Task ShowManagerAsync(TemplateManagerViewModel manager);

    /// <summary>Shows the "My Python nodes" window (modal) until the user closes it.</summary>
    Task ShowPythonNodeManagerAsync(PythonNodeManagerViewModel manager);
}
