using System.Collections.Generic;
using System.Threading.Tasks;
using VisionNodes.App.ViewModels;

namespace VisionNodes.App.Services;

/// <summary>What the template name dialog returns.</summary>
public sealed record TemplateDetails(string Name, string Description);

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
    Task<TemplateDetails?> AskDetailsAsync(string title, string name, string description,
        IReadOnlyCollection<string> existingNames, bool allowReplace, string? ownName = null);

    /// <summary>A yes / no question; true = the user confirmed with <paramref name="confirmText"/>.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>Shows the "My templates" window (modal) until the user closes it.</summary>
    Task ShowManagerAsync(TemplateManagerViewModel manager);
}
