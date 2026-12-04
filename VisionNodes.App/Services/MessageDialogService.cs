using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using VisionNodes.App.Views;

namespace VisionNodes.App.Services;

/// <summary>Avalonia implementation of <see cref="IMessageDialogService"/>.</summary>
/// <param name="owner">The window the dialog belongs to (it is centred on it and blocks it).</param>
public sealed class MessageDialogService(Window owner) : IMessageDialogService
{
    public async Task<UnsavedChangesChoice> AskSaveChangesAsync(string documentName)
    {
        // Avalonia has no built-in MessageBox: a dialog is just a Window shown with ShowDialog.
        // ShowDialog<T> returns a Task that completes when the dialog calls Close(result);
        // closing it with the X button gives default(T) - here null, treated as Cancel.
        var dialog = new SaveChangesDialog(documentName);
        UnsavedChangesChoice? choice = await dialog.ShowDialog<UnsavedChangesChoice?>(owner);
        return choice ?? UnsavedChangesChoice.Cancel;
    }

    public async Task<RecoveryChoice> AskRecoverAsync(string? projectPath, DateTime savedAt)
    {
        // Closed with the X: null - the same as "Later", the answer that loses nothing.
        RecoveryChoice? choice = await new RecoveryDialog(projectPath, savedAt).ShowDialog<RecoveryChoice?>(owner);
        return choice ?? RecoveryChoice.Later;
    }
}
