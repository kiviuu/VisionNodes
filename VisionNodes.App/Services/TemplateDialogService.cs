using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.ViewModels;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Avalonia implementation of <see cref="ITemplateDialogService"/>.</summary>
/// <param name="owner">The main window: dialogs are centred on it and block it while open.</param>
public sealed class TemplateDialogService(Window owner) : ITemplateDialogService
{
    public Task<TemplateDetails?> AskDetailsAsync(string title, string name, string description,
        IReadOnlyCollection<string> existingNames, bool allowReplace, string? ownName = null, DetailsTexts? texts = null) =>
        new TemplateDetailsDialog(title, name, description, existingNames, allowReplace, ownName, texts ?? DetailsTexts.Template)
            .ShowDialog<TemplateDetails?>(ActiveOwner());

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        await new ConfirmDialog(title, message, confirmText).ShowDialog<bool?>(ActiveOwner()) == true;

    public Task ShowManagerAsync(TemplateManagerViewModel manager) =>
        new TemplateManagerWindow { DataContext = manager }.ShowDialog(owner);

    public Task ShowPythonNodeManagerAsync(PythonNodeManagerViewModel manager) =>
        new PythonNodeManagerWindow { DataContext = manager }.ShowDialog(owner);

    /// <summary>
    /// The window a NEW dialog belongs to: the topmost dialog that is open (e.g. "My templates" when renaming
    /// from it), else the main window. A dialog owned by a window hidden behind another modal one would block
    /// the wrong window.
    /// </summary>
    private Window ActiveOwner()
    {
        Window current = owner;
        while (FindOwnedDialog(current) is { } child)
        {
            current = child;
        }
        return current;
    }

    private static Window? FindOwnedDialog(Window window)
    {
        foreach (Window child in window.OwnedWindows)
        {
            if (child.IsVisible)
            {
                return child;
            }
        }
        return null;
    }
}
